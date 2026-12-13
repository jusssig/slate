using Windows.Media;

namespace Slate;

internal enum MediaCommand { PlayPause, Play, Pause, Stop, Next, Previous }

/// <summary>
/// Slate's entry in the Windows media controls (keyboard media keys and the media flyout).
/// Events are raised on a background thread.
/// </summary>
internal sealed class MediaControls : IDisposable
{
    private readonly SystemMediaTransportControls? _smtc;

    public event Action<MediaCommand>? CommandReceived;
    public event Action<double>? SeekRequested;

    public MediaControls(IntPtr windowHandle)
    {
        try
        {
            _smtc = SystemMediaTransportControlsInterop.GetForWindow(windowHandle);
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.IsStopEnabled = true;
            _smtc.IsNextEnabled = true;
            _smtc.IsPreviousEnabled = true;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            _smtc.ButtonPressed += OnButtonPressed;
            _smtc.PlaybackPositionChangeRequested += OnPositionChangeRequested;
            _smtc.IsEnabled = true;
        }
        catch
        {
            _smtc = null;   // media controls unavailable; Slate still works without them
        }
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        MediaCommand? command = args.Button switch
        {
            SystemMediaTransportControlsButton.Play => MediaCommand.Play,
            SystemMediaTransportControlsButton.Pause => MediaCommand.Pause,
            SystemMediaTransportControlsButton.Stop => MediaCommand.Stop,
            SystemMediaTransportControlsButton.Next => MediaCommand.Next,
            SystemMediaTransportControlsButton.Previous => MediaCommand.Previous,
            _ => null,
        };
        if (command is MediaCommand c) CommandReceived?.Invoke(c);
    }

    private void OnPositionChangeRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args) =>
        SeekRequested?.Invoke(args.RequestedPlaybackPosition.TotalSeconds);

    /// <summary>Updates the play state and title shown in the Windows media flyout.</summary>
    public void Update(bool idle, bool paused, string? title)
    {
        if (_smtc == null) return;
        try
        {
            _smtc.PlaybackStatus = idle ? MediaPlaybackStatus.Closed
                : paused ? MediaPlaybackStatus.Paused
                : MediaPlaybackStatus.Playing;

            var display = _smtc.DisplayUpdater;
            display.Type = MediaPlaybackType.Video;
            display.VideoProperties.Title = idle ? "" : title ?? "";
            display.Update();
        }
        catch { /* never let the flyout break playback */ }
    }

    /// <summary>Updates the progress bar in the flyout. Windows recommends roughly every 5 seconds.</summary>
    public void UpdateTimeline(double position, double duration)
    {
        if (_smtc == null || duration <= 0) return;
        try
        {
            var end = TimeSpan.FromSeconds(duration);
            _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                EndTime = end,
                MaxSeekTime = end,
                Position = TimeSpan.FromSeconds(Math.Clamp(position, 0, duration)),
            });
        }
        catch { }
    }

    public void Dispose()
    {
        if (_smtc == null) return;
        try
        {
            _smtc.ButtonPressed -= OnButtonPressed;
            _smtc.PlaybackPositionChangeRequested -= OnPositionChangeRequested;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            _smtc.IsEnabled = false;
        }
        catch { }
    }
}
