using System.Globalization;

namespace Slate;

internal sealed class MainForm : Form
{
    // Key bindings live inside mpv, so they work whether the video or our controls have focus.
    // Playback commands run directly in mpv; UI actions come back to us as "script-message slate ...".
    private const string Bindings = """
        SPACE          script-message slate play-pause
        f              script-message slate fullscreen
        ENTER          script-message slate fullscreen
        Alt+ENTER      script-message slate fullscreen
        ESC            script-message slate exit-fullscreen
        o              script-message slate open
        Ctrl+o         script-message slate open
        s              script-message slate toggle-subs
        S              screenshot
        n              script-message slate next
        p              script-message slate prev
        PGDWN          script-message slate next
        PGUP           script-message slate prev
        BS             script-message slate restart
        PLAYPAUSE      script-message slate media PlayPause
        PLAY           script-message slate media Play
        PAUSE          script-message slate media Pause
        STOP           script-message slate media Stop
        NEXT           script-message slate media Next
        PREV           script-message slate media Previous
        LEFT           seek -5
        RIGHT          seek 5
        Shift+LEFT     seek -30
        Shift+RIGHT    seek 30
        UP             add volume 5
        DOWN           add volume -5
        WHEEL_UP       add volume 5
        WHEEL_DOWN     add volume -5
        m              cycle mute
        .              frame-step
        ,              frame-back-step
        c              cycle sub
        a              cycle audio
        """;

    private const string Hint =
        @"{\an5\bord0\fs34\1c&HE0E0E0&}Drop a video here\N{\fs20\1c&H808080&}or press O to open a file";

    private const string VideoFilter =
        "Video files|*.mkv;*.mp4;*.m4v;*.mov;*.avi;*.webm;*.wmv;*.flv;*.ts;*.m2ts;*.mpg;*.mpeg;*.ogv;*.3gp|" +
        "Audio files|*.mp3;*.flac;*.wav;*.m4a;*.aac;*.ogg;*.opus|All files|*.*";

    private readonly Panel _video = new() { Dock = DockStyle.Fill, BackColor = Color.Black };
    private readonly Panel _bar = new() { Dock = DockStyle.Bottom, BackColor = Theme.Bar };
    private readonly Slider _seek = new();
    private readonly Slider _volume = new() { Maximum = 100, Value = 100 };
    private readonly IconButton _play = new(Glyphs.Play);
    private readonly IconButton _mute = new(Glyphs.Volume);
    private readonly IconButton _open = new(Glyphs.Open);
    private readonly IconButton _full = new(Glyphs.FullScreen);
    private readonly Label _time = new() { AutoSize = true, ForeColor = Theme.Text, BackColor = Theme.Bar, Text = "0:00 / 0:00" };
    private readonly ToolTip _tips = new();
    private readonly System.Windows.Forms.Timer _hideTimer = new() { Interval = 2500 };
    private readonly OverlayForm _overlay = new();
    private readonly DarkMenuRenderer _menuRenderer = new();
    private ContextMenuStrip? _menu;
    private readonly HoverTip _hoverTip = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly ResumeStore _resume = new();
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 15000 };

    // Resume tracking for the file that's currently open.
    private string? _resumePath;
    private double _resumePos, _resumeDur;
    private bool _resumeHaveTime;
    private string? _pendingResumeMessage;

    private readonly Image? _logoImage;
    private readonly ImageButton? _logo;
    private readonly List<(double Time, string Title)> _chapters = new();

    // Seek-bar preview frames (see Thumbnails.cs).
    private readonly ThumbnailProvider _thumbs = new();
    private string? _previewPath;
    private Bitmap? _hoverImage;
    private double _hoverSeconds = -1;

    // Windows media controls (keyboard media keys, media flyout).
    private MediaControls? _media;
    private string? _mediaTitle;
    private double _lastTimelinePosition = double.NegativeInfinity;
    private string? _lastMediaKind;
    private long _lastMediaTick;

    private readonly string? _startFile;
    private Mpv? _mpv;
    private double _position, _duration;
    private bool _idle = true, _eof, _paused = true;
    private bool _fullscreen;
    private FormWindowState _prevState;
    private Rectangle _prevBounds;
    private int _barHeight;

    public MainForm(string? startFile)
    {
        _startFile = startFile;

        Text = "Slate";
        BackColor = Theme.Window;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(LogicalToDeviceUnits(1120), LogicalToDeviceUnits(680));
        MinimumSize = new Size(LogicalToDeviceUnits(480), LogicalToDeviceUnits(320));
        AllowDrop = true;
        KeyPreview = true;

        // Window/taskbar icon: uses slate.ico if it's next to the exe.
        string iconPath = Path.Combine(AppContext.BaseDirectory, "slate.ico");
        if (File.Exists(iconPath))
            Icon = new Icon(iconPath);

        _bar.Controls.AddRange([_seek, _play, _time, _mute, _volume, _open, _full]);

        // Slate logo at the right of the control bar opens the About window.
        _logoImage = AboutForm.LoadLogo();
        if (_logoImage != null)
        {
            _logo = new ImageButton(_logoImage);
            _bar.Controls.Add(_logo);
            _tips.SetToolTip(_logo, "About Slate");
            _logo.Click += (_, _) => ShowAbout();
        }
        _bar.Resize += (_, _) => LayoutBar();
        Controls.Add(_video);
        Controls.Add(_bar);
        _barHeight = LogicalToDeviceUnits(68);
        _bar.Height = _barHeight;

        // Mouse over the video (see "mouse on the video").
        _video.MouseDown += OnVideoMouseDown;
        _video.MouseMove += OnVideoMouseMove;
        _video.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowMenu(); };
        _video.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleFullscreen(); };
        _video.MouseLeave += (_, _) => ShowCursor();

        _tips.SetToolTip(_play, "Play / Pause (Space)");
        _tips.SetToolTip(_mute, "Mute (M)");
        _tips.SetToolTip(_open, "Open file (O)");
        _tips.SetToolTip(_full, "Fullscreen (F, double-click)");

        _play.Click += (_, _) => TogglePlay();
        _mute.Click += (_, _) => _mpv?.Command("cycle", "mute");
        _open.Click += (_, _) => OpenDialog();
        _full.Click += (_, _) => ToggleFullscreen();

        _seek.Scrubbing += t => Seek(t, "absolute+keyframes");
        _seek.Committed += t => Seek(t, "absolute+exact");
        _volume.Scrubbing += SetVolume;
        _volume.Committed += SetVolume;

        _hideTimer.Tick += (_, _) => MaybeHideBar();
        _overlay.Owner = this;
        _hoverTip.Owner = this;
        _seek.Hovering += OnSeekHover;
        _thumbs.FrameReady += (path, _, frame) => Post(() => OnPreviewFrame(path, frame));

        // Save the playback position regularly, so even a crash loses at most 15 seconds.
        _saveTimer.Tick += (_, _) => SaveProgress();
        _saveTimer.Start();

        // Right-click on the control bar background opens the menu too.
        _bar.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowMenu(); };
        _time.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowMenu(); };
    }

    // ---------- mpv setup ----------

    // ---------- dark title bar ----------

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;   // Windows 10 20H1+ and Windows 11
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19; // older Windows 10 builds
    private const int DWMWA_BORDER_COLOR = 34;               // Windows 11 only (ignored elsewhere)
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;

    private static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    // The window is kept invisible ("cloaked") until everything inside it has painted once,
    // so you never see half-drawn white controls while Slate starts.
    private const int DWMWA_CLOAK = 13;
    private bool _revealed;

    private void Reveal()
    {
        if (_revealed || !IsHandleCreated) return;
        _revealed = true;
        Refresh();   // paint the form and every control now
        int off = 0;
        DwmSetWindowAttribute(Handle, DWMWA_CLOAK, ref off, sizeof(int));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        if (!_revealed)
        {
            int cloak = 1;
            DwmSetWindowAttribute(Handle, DWMWA_CLOAK, ref cloak, sizeof(int));
        }

        int on = 1;
        if (DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int)) != 0)
            DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref on, sizeof(int));

        // On Windows 11, match the title bar exactly to the app's colours.
        int caption = ColorRef(Theme.Bar);
        int text = ColorRef(Theme.Icon);
        int border = ColorRef(Theme.Bar);
        DwmSetWindowAttribute(Handle, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
        DwmSetWindowAttribute(Handle, DWMWA_TEXT_COLOR, ref text, sizeof(int));
        DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref border, sizeof(int));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        LayoutBar();

        // Runs once startup below has finished: paint everything, then make the window visible.
        BeginInvoke(Reveal);

        try
        {
            _mpv = new Mpv(_video.Handle);
        }
        catch (Exception ex)
        {
            Reveal();
            MessageBox.Show(this, "Couldn't start mpv:\n\n" + ex.Message, "Slate",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }

        _mpv.BeforeFileLoad = OnBeforeFileLoad;
        _mpv.PropertyChanged += (name, value) => Post(() => OnMpvProperty(name, value));
        _mpv.ClientMessage += args => Post(() => OnMpvMessage(args));

        _mpv.Observe("time-pos", MpvFormat.Double);
        _mpv.Observe("duration", MpvFormat.Double);
        _mpv.Observe("pause", MpvFormat.Flag);
        _mpv.Observe("volume", MpvFormat.Double);
        _mpv.Observe("mute", MpvFormat.Flag);
        _mpv.Observe("media-title", MpvFormat.String);
        _mpv.Observe("idle-active", MpvFormat.Flag);
        _mpv.Observe("eof-reached", MpvFormat.Flag);
        _mpv.Observe("path", MpvFormat.String);
        _mpv.Observe("chapter-list", MpvFormat.None);

        _mpv.SetProperty("volume", _settings.Volume.ToString("0", CultureInfo.InvariantCulture));
        ApplyAutoPlayNext();

        _media = new MediaControls(Handle);
        _media.CommandReceived += command => Post(() => HandleMediaCommand(command));
        _media.SeekRequested += seconds => Post(() => Seek(seconds, "absolute+exact"));

        _mpv.Command("define-section", "slate", Bindings, "default");
        _mpv.Command("enable-section", "slate");

        // Start frameless if that's how Slate was last used.
        ApplyWindowChrome();

        if (!string.IsNullOrWhiteSpace(_startFile))
            LoadFile(_startFile);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _hideTimer.Stop();
        _saveTimer.Stop();
        ShowCursor();
        _hoverTip.Hide();
        SaveProgress();
        _settings.Save();
        _media?.Dispose();
        _thumbs.Dispose();
        _media = null;
        _mpv?.Dispose();
        _mpv = null;
        base.OnFormClosing(e);
    }

    private void Post(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void OnMpvProperty(string name, object? value)
    {
        switch (name)
        {
            case "time-pos":
                if (value is double t && !_idle)
                {
                    _resumePos = t;
                    _resumeHaveTime = true;
                    if (_pendingResumeMessage != null)
                    {
                        _mpv?.Command("show-text", _pendingResumeMessage, "4000");
                        _pendingResumeMessage = null;
                    }
                }
                _position = value as double? ?? 0;
                _seek.Value = _position;
                if (!_idle && Math.Abs(_position - _lastTimelinePosition) >= 5)
                {
                    _media?.UpdateTimeline(_position, _duration);
                    _lastTimelinePosition = _position;
                }
                UpdateTime();
                break;
            case "duration":
                if (value is double d && d > 0) _resumeDur = d;
                _duration = value as double? ?? 0;
                _seek.Maximum = _duration;
                UpdateTime();
                break;
            case "pause":
                _paused = value is true;
                _play.Glyph = _paused ? Glyphs.Play : Glyphs.Pause;
                UpdateMediaControls();
                break;
            case "volume":
                if (value is double v) _settings.Volume = v;
                _volume.Value = value as double? ?? 0;
                break;
            case "mute":
                _mute.Glyph = value is true ? Glyphs.Mute : Glyphs.Volume;
                break;
            case "media-title":
                _mediaTitle = value as string;
                Text = value is string title && title.Length > 0 && !_idle ? $"{title} - Slate" : "Slate";
                UpdateMediaControls();
                break;
            case "chapter-list":
                LoadChapters();
                break;
            case "idle-active":
                _idle = value is true;
                ShowHint(_idle);
                UpdateMediaControls();
                if (_idle)
                {
                    _chapters.Clear();
                    _seek.SetMarks([]);
                    Text = "Slate";
                    _position = _duration = 0;
                    _seek.Maximum = 0;
                    _play.Glyph = Glyphs.Play;
                    UpdateTime();
                }
                break;
            case "eof-reached":
                _eof = value is true;
                if (_eof && !_idle && _settings.AutoPlayNext) PlayAdjacent(+1, quiet: true);
                break;
            case "path":
                string? newPath = value as string;
                if (newPath != _resumePath)
                {
                    CommitResume();   // remember where we were in the previous file
                    _resumePath = newPath;
                    _resumePos = _resumeDur = 0;
                    _resumeHaveTime = false;

                    // Previews only work for files on this PC.
                    _previewPath = newPath != null && File.Exists(newPath) ? Path.GetFullPath(newPath) : null;
                    _thumbs.SetFile(_previewPath);
                    _hoverImage = null;
                }
                break;
        }
    }

    private void OnMpvMessage(string[] args)
    {
        if (args.Length < 2 || args[0] != "slate") return;
        switch (args[1])
        {
            case "play-pause": TogglePlay(); break;
            case "fullscreen": ToggleFullscreen(); break;
            case "exit-fullscreen": if (_fullscreen) ToggleFullscreen(); break;
            case "open": OpenDialog(); break;
            case "activity": ShowBarBriefly(); break;
            case "menu": ShowMenu(); break;
            case "click": _menu?.Close(); break;
            case "next": PlayAdjacent(+1); break;
            case "prev": PlayAdjacent(-1); break;
            case "restart": Restart(); break;
            case "toggle-subs": ToggleSubtitles(); break;
            case "media":
                if (args.Length > 2 && Enum.TryParse(args[2], out MediaCommand command)) HandleMediaCommand(command);
                break;
        }
    }

    // ---------- actions ----------

    private void LoadFile(string path, bool append = false)
    {
        if (File.Exists(path)) path = Path.GetFullPath(path);
        _mpv?.Command("loadfile", path, append ? "append" : "replace");
    }

    /// <summary>Called when another launch of Slate (e.g. from Explorer) hands over a file.</summary>
    public void OpenFromOtherInstance(string? path) => Post(() =>
    {
        if (!string.IsNullOrWhiteSpace(path)) LoadFile(path);
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        bool top = TopMost;
        TopMost = true;   // nudge the window to the front
        TopMost = top;
        Activate();
    });

    /// <summary>Next/previous item: the playlist first, then the neighbouring file in the folder.</summary>
    private void PlayAdjacent(int direction, bool quiet = false)
    {
        if (_mpv == null || _idle) return;
        int count = int.TryParse(_mpv.GetString("playlist-count"), out int c) ? c : 0;
        int pos = int.TryParse(_mpv.GetString("playlist-pos"), out int p) ? p : -1;
        if (pos >= 0 && pos + direction >= 0 && pos + direction < count)
        {
            _mpv.Command(direction > 0 ? "playlist-next" : "playlist-prev", "force");
            return;
        }

        string? sibling = FolderNavigation.Sibling(_resumePath, direction);
        if (sibling != null) LoadFile(sibling);
        else if (!quiet) _mpv.Command("show-text", direction > 0 ? "No next file" : "No previous file", "1500");
    }

    /// <summary>
    /// "yes" lets mpv move on to the next playlist item when a file ends; "always" stops on the last frame.
    /// </summary>
    private void ApplyAutoPlayNext() =>
        _mpv?.SetProperty("keep-open", _settings.AutoPlayNext ? "yes" : "always");

    private string? _lastSubtitleId;

    /// <summary>
    /// S: subtitles on/off. Turning them off remembers the track, so S brings the same one back;
    /// if none was chosen yet, the first subtitle track is used.
    /// </summary>
    private void ToggleSubtitles()
    {
        if (_mpv == null || _idle) return;

        var subtitleIds = new List<string>();
        int count = int.TryParse(_mpv.GetString("track-list/count"), out int n) ? n : 0;
        for (int i = 0; i < count; i++)
            if (_mpv.GetString($"track-list/{i}/type") == "sub" && _mpv.GetString($"track-list/{i}/id") is string trackId)
                subtitleIds.Add(trackId);

        if (subtitleIds.Count == 0)
        {
            _mpv.Command("show-text", "No subtitles", "1500");
            return;
        }

        string? current = _mpv.GetString("sid");
        bool showing = current != null && current != "no" && current != "auto"
            && _mpv.GetString("sub-visibility") != "no";

        if (showing)
        {
            _lastSubtitleId = current;
            _mpv.SetProperty("sid", "no");
            _mpv.Command("show-text", "Subtitles off", "1500");
        }
        else
        {
            string id = _lastSubtitleId != null && subtitleIds.Contains(_lastSubtitleId)
                ? _lastSubtitleId
                : subtitleIds[0];
            _mpv.SetProperty("sid", id);
            _mpv.SetProperty("sub-visibility", "yes");
            _mpv.Command("show-text", "Subtitles on", "1500");
        }
    }

    private void Restart()
    {
        if (_mpv == null || _idle) return;
        _mpv.Command("seek", "0", "absolute");
        _resume.Remove(_resumePath);
        _mpv.Command("show-text", "Starting from the beginning", "1500");
    }

    // ---------- resume ----------

    /// <summary>Runs on mpv's thread just before a file opens: start it where it was left.</summary>
    private void OnBeforeFileLoad()
    {
        if (_mpv == null) return;
        double? saved = _resume.Get(_mpv.GetString("path"));
        if (saved is not double position) return;
        _mpv.SetProperty("file-local-options/start", position.ToString("0.###", CultureInfo.InvariantCulture));
        string message = $"Resumed at {FormatTime(position)}  ·  Backspace to start over";
        Post(() => _pendingResumeMessage = message);
    }

    private void CommitResume()
    {
        if (_resumePath != null && _resumeHaveTime)
            _resume.Update(_resumePath, _resumePos, _resumeDur);
    }

    private void SaveProgress()
    {
        CommitResume();
        _resume.SaveIfDirty();
    }

    private void OnSeekHover(double? seconds)
    {
        if (seconds is not double s || _duration <= 0)
        {
            _hoverSeconds = -1;
            _hoverTip.Hide();
            return;
        }
        _hoverSeconds = s;
        if (_settings.ShowPreviews && _previewPath != null) _thumbs.Request(s);
        ShowHoverTip();
    }

    /// <summary>
    /// Draws the hover label for the current hover position. Until the new preview frame arrives,
    /// the previous one stays up, so the picture never flickers.
    /// </summary>
    private void ShowHoverTip()
    {
        if (_hoverSeconds < 0) return;
        var anchor = new Point(Cursor.Position.X, _seek.PointToScreen(Point.Empty).Y);
        string? chapter = ChapterAt(_hoverSeconds);
        string text = chapter == null ? FormatTime(_hoverSeconds) : $"{FormatTime(_hoverSeconds)}  ·  {chapter}";
        _hoverTip.ShowAt(text, anchor, _settings.ShowPreviews ? _hoverImage : null);
    }

    private void OnPreviewFrame(string path, Bitmap frame)
    {
        if (path != _previewPath || !_settings.ShowPreviews) return;
        _hoverImage = frame;
        if (_hoverSeconds >= 0 && _hoverTip.Visible) ShowHoverTip();
    }

    // ---------- chapters ----------

    private void LoadChapters()
    {
        _chapters.Clear();
        if (_mpv != null)
        {
            int count = int.TryParse(_mpv.GetString("chapter-list/count"), out int n) ? n : 0;
            for (int i = 0; i < count; i++)
            {
                double time = ParseDouble(_mpv.GetString($"chapter-list/{i}/time"), -1);
                if (time < 0) continue;
                string? title = _mpv.GetString($"chapter-list/{i}/title");
                _chapters.Add((time, string.IsNullOrWhiteSpace(title) ? $"Chapter {i + 1}" : title.Trim()));
            }
        }
        _seek.SetMarks(_chapters.Select(c => c.Time).ToArray());
    }

    /// <summary>Title of the chapter playing at the given time, if the file has chapters.</summary>
    private string? ChapterAt(double seconds)
    {
        string? title = null;
        foreach (var (time, name) in _chapters)
        {
            if (time > seconds) break;
            title = name;
        }
        return title;
    }

    // ---------- about ----------

    private void ShowAbout()
    {
        using var about = new AboutForm(_logoImage);
        about.ShowDialog(this);
    }

    private void OpenDialog()
    {
        using var dlg = new OpenFileDialog { Filter = VideoFilter, Title = "Open", Multiselect = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        for (int i = 0; i < dlg.FileNames.Length; i++)
            LoadFile(dlg.FileNames[i], append: i > 0);
    }

    private void TogglePlay()
    {
        if (_mpv == null) return;
        if (_idle) { OpenDialog(); return; }
        if (_eof)
        {
            _mpv.Command("seek", "0", "absolute");
            _mpv.SetProperty("pause", "no");
            return;
        }
        _mpv.Command("cycle", "pause");
    }

    private void Seek(double seconds, string mode)
    {
        _lastTimelinePosition = double.NegativeInfinity;   // refresh the flyout's progress bar
        _position = seconds;
        UpdateTime();
        _mpv?.Command("seek", seconds.ToString("0.###", CultureInfo.InvariantCulture), mode);
    }

    private void SetVolume(double volume)
    {
        if (_mpv == null) return;
        _mpv.SetProperty("volume", volume.ToString("0", CultureInfo.InvariantCulture));
        _mpv.SetProperty("mute", "no");
    }

    private void ShowHint(bool show)
    {
        if (show) _mpv?.Command("osd-overlay", "1", "ass-events", Hint);
        else _mpv?.Command("osd-overlay", "1", "none", "");
    }

    private void UpdateTime() =>
        _time.Text = $"{FormatTime(_position)} / {FormatTime(_duration)}";

    private static string FormatTime(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{(int)t.TotalMinutes}:{t:ss}";
    }

    // ---------- window modes: framed, frameless, fullscreen ----------
    //
    // mpv deliberately ignores mouse input when it's embedded, so every click, double-click,
    // right-click and movement over the video arrives at _video (our panel) and is handled here.

    private const int WM_NCCALCSIZE = 0x0083;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private bool _frameHidden;           // frameless window (when not fullscreen)
    private bool IsFloatingBar => _fullscreen || _frameHidden;
    private bool _cursorHidden;
    private Point _mouseDownAt;
    private Point _lastMousePosition;

    private void ToggleFullscreen()
    {
        _fullscreen = !_fullscreen;
        if (_fullscreen)
        {
            _prevState = WindowState;
            _prevBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = Screen.FromControl(this).Bounds;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = _prevBounds;
            WindowState = _prevState;
        }
        _full.Glyph = _fullscreen ? Glyphs.ExitFullScreen : Glyphs.FullScreen;
        ApplyWindowChrome();
    }

    /// <summary>B / right-click menu: show or hide the window frame. Remembered between sessions.</summary>
    private void ToggleFrame()
    {
        _settings.ShowFrame = !_settings.ShowFrame;
        _settings.Save();
        ApplyWindowChrome();
        if (!_fullscreen)
            _mpv?.Command("show-text", _settings.ShowFrame ? "Window frame shown" : "Window frame hidden  ·  press B to show it", "1500");
    }

    /// <summary>Puts the frame and control bar into the right state for the current mode.</summary>
    private void ApplyWindowChrome()
    {
        bool wasHidden = _frameHidden;
        _frameHidden = !_settings.ShowFrame && !_fullscreen;

        // Ask Windows to recalculate the frame (see WM_NCCALCSIZE in WndProc).
        if (wasHidden != _frameHidden && IsHandleCreated)
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);   // NOSIZE | NOMOVE | NOZORDER | NOACTIVATE | FRAMECHANGED

        if (IsFloatingBar)
        {
            // The control bar floats over the bottom of the video and fades away.
            if (_bar.Parent != _overlay)
            {
                _bar.Parent = _overlay;
                _bar.Dock = DockStyle.Fill;
            }
            PositionOverlay();
        }
        else if (_bar.Parent != this)
        {
            _hoverTip.Hide();
            _overlay.HideNow();
            _bar.Parent = this;
            _bar.Dock = DockStyle.Bottom;
            _bar.Height = _barHeight;
        }

        if (!_frameHidden) _video.Cursor = Cursors.Default;

        // Fullscreen and frameless start with nothing but the picture; the controls appear
        // when the mouse goes to the bottom of the video.
        if (IsFloatingBar) _overlay.HideNow();
        ShowBarBriefly(revealBar: !IsFloatingBar);
    }

    private void PositionOverlay()
    {
        if (!IsFloatingBar) return;
        Rectangle client = RectangleToScreen(ClientRectangle);
        _overlay.Bounds = new Rectangle(client.Left, client.Bottom - _barHeight, client.Width, _barHeight);
    }

    protected override void OnMove(EventArgs e)
    {
        base.OnMove(e);
        PositionOverlay();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        PositionOverlay();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        ShowCursor();
    }

    /// <summary>
    /// Shows the mouse pointer (and, unless told not to, the floating controls),
    /// then restarts the countdown that hides them again.
    /// </summary>
    private void ShowBarBriefly(bool revealBar = true)
    {
        ShowCursor();
        if (IsFloatingBar && revealBar) _overlay.FadeIn();
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void MaybeHideBar()
    {
        bool overBar = IsFloatingBar
            ? _overlay.Visible && _overlay.Bounds.Contains(Cursor.Position)
            : _bar.RectangleToScreen(_bar.ClientRectangle).Contains(Cursor.Position);
        bool menuOpen = _menu?.Visible == true;
        if (overBar || menuOpen || _seek.IsDragging || _volume.IsDragging) return;

        _hideTimer.Stop();
        if (IsFloatingBar)
        {
            _overlay.FadeOut();
            _hoverTip.Hide();
        }

        // Hide the mouse pointer over the video while something is playing.
        bool overVideo = _video.RectangleToScreen(_video.ClientRectangle).Contains(Cursor.Position);
        if (overVideo && !_idle && ActiveForm == this) HideCursor();
    }

    private void HideCursor()
    {
        if (_cursorHidden) return;
        Cursor.Hide();
        _cursorHidden = true;
    }

    private void ShowCursor()
    {
        if (!_cursorHidden) return;
        Cursor.Show();
        _cursorHidden = false;
    }

    // ---------- mouse on the video ----------

    private void OnVideoMouseDown(object? sender, MouseEventArgs e)
    {
        _menu?.Close();
        if (e.Button != MouseButtons.Left) return;
        _mouseDownAt = e.Location;

        // Frameless: grabbing an edge resizes the window.
        if (_frameHidden)
        {
            int edge = EdgeHitTest(e.Location);
            if (edge != 0) StartWindowDrag(edge);
        }
    }

    private void OnVideoMouseMove(object? sender, MouseEventArgs e)
    {
        // Windows sends repeat move messages when the pointer is shown or hidden; ignore those.
        if (Cursor.Position == _lastMousePosition) return;
        _lastMousePosition = Cursor.Position;

        // In fullscreen and frameless mode the controls only come up when the mouse is near the
        // bottom of the video, so nudging the mouse while watching just shows the pointer.
        int zone = Math.Min(LogicalToDeviceUnits(160), _video.Height / 3);
        bool nearBottom = e.Y >= _video.Height - zone;
        ShowBarBriefly(revealBar: !IsFloatingBar || nearBottom);

        if (!_frameHidden) return;
        if (e.Button == MouseButtons.Left)
        {
            // Frameless: dragging the video moves the window (only once it really moves,
            // so a double-click still goes fullscreen).
            Size drag = SystemInformation.DragSize;
            if (Math.Abs(e.X - _mouseDownAt.X) > drag.Width || Math.Abs(e.Y - _mouseDownAt.Y) > drag.Height)
                StartWindowDrag(HTCAPTION);
        }
        else
        {
            _video.Cursor = EdgeCursor(EdgeHitTest(e.Location));
        }
    }

    /// <summary>Hands the drag to Windows: HTCAPTION moves the window (with snapping), edges resize it.</summary>
    private void StartWindowDrag(int hitTest)
    {
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)hitTest, IntPtr.Zero);
    }

    /// <summary>Which window edge (as a Windows hit-test code) the point is on, or 0.</summary>
    private int EdgeHitTest(Point p)
    {
        if (WindowState == FormWindowState.Maximized) return 0;
        int b = LogicalToDeviceUnits(8);
        bool left = p.X < b, right = p.X >= _video.Width - b;
        bool top = p.Y < b, bottom = p.Y >= _video.Height - b;
        if (top && left) return 13;       // HTTOPLEFT
        if (top && right) return 14;      // HTTOPRIGHT
        if (bottom && left) return 16;    // HTBOTTOMLEFT
        if (bottom && right) return 17;   // HTBOTTOMRIGHT
        if (left) return 10;              // HTLEFT
        if (right) return 11;             // HTRIGHT
        if (top) return 12;               // HTTOP
        if (bottom) return 15;            // HTBOTTOM
        return 0;
    }

    private static Cursor EdgeCursor(int hitTest) => hitTest switch
    {
        10 or 11 => Cursors.SizeWE,
        12 or 15 => Cursors.SizeNS,
        13 or 17 => Cursors.SizeNWSE,
        14 or 16 => Cursors.SizeNESW,
        _ => Cursors.Default,
    };

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Delta != 0) _mpv?.Command("keypress", e.Delta > 0 ? "WHEEL_UP" : "WHEEL_DOWN");
    }

    // ---------- right-click menu ----------

    private void ShowMenu()
    {
        _menu?.Close();
        var menu = new ContextMenuStrip { Renderer = _menuRenderer, Font = Font };
        var items = menu.Items;

        AddItem(items, "Open file…", OpenDialog, shortcut: "O");
        if (!_idle)
        {
            AddItem(items, _paused ? "Play" : "Pause", TogglePlay, shortcut: "Space");
            items.Add(new ToolStripSeparator());
            BuildTrackMenus(items);
            BuildSpeedMenu(items);
            BuildAspectMenu(items);
            items.Add(new ToolStripSeparator());
            AddItem(items, "Previous file", () => PlayAdjacent(-1), shortcut: "P");
            AddItem(items, "Next file", () => PlayAdjacent(+1), shortcut: "N");
            AddItem(items, "Take screenshot", () => _mpv?.Command("screenshot"), shortcut: "Shift+S");
        }
        AddItem(items, "Seek bar previews", () =>
        {
            _settings.ShowPreviews = !_settings.ShowPreviews;
            _settings.Save();
            if (!_settings.ShowPreviews) _hoverImage = null;
        }, isChecked: _settings.ShowPreviews);
        AddItem(items, "Play next file automatically", () =>
        {
            _settings.AutoPlayNext = !_settings.AutoPlayNext;
            _settings.Save();
            ApplyAutoPlayNext();
        }, isChecked: _settings.AutoPlayNext);
        BuildWindowsMenu(items);
        AddItem(items, "About Slate", ShowAbout);
        items.Add(new ToolStripSeparator());
        AddItem(items, "Always on top", () => TopMost = !TopMost, isChecked: TopMost);
        AddItem(items, "Show window frame", ToggleFrame, shortcut: "B", isChecked: _settings.ShowFrame);
        AddItem(items, _fullscreen ? "Exit fullscreen" : "Fullscreen", ToggleFullscreen, shortcut: "F");

        menu.Closed += (_, _) =>
        {
            if (_menu == menu) _menu = null;
            BeginInvoke(menu.Dispose);
            ShowBarBriefly();
        };
        _menu = menu;
        menu.Show(Cursor.Position);
    }

    private void BuildWindowsMenu(ToolStripItemCollection items)
    {
        var windows = AddSubmenu(items, "Windows integration");
        if (FileAssociations.IsRegistered)
        {
            AddItem(windows.DropDownItems, "Set Slate as default player…", FileAssociations.OpenDefaultAppsSettings);
            AddItem(windows.DropDownItems, "Remove Slate from Windows", () => RunRegistry(FileAssociations.Unregister,
                "Slate has been removed from \"Open with\" and Default apps."));
        }
        else
        {
            AddItem(windows.DropDownItems, "Add Slate to Windows…", () =>
            {
                if (RunRegistry(FileAssociations.Register, null)) FileAssociations.OpenDefaultAppsSettings();
            });
        }
    }

    private bool RunRegistry(Action action, string? doneMessage)
    {
        try
        {
            action();
            if (doneMessage != null)
                MessageBox.Show(this, doneMessage, "Slate", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Couldn't update Windows settings:\n\n" + ex.Message, "Slate",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void BuildTrackMenus(ToolStripItemCollection items)
    {
        if (_mpv == null) return;
        var audio = AddSubmenu(items, "Audio track");
        var subs = AddSubmenu(items, "Subtitles");
        bool anySubSelected = false;

        int count = int.TryParse(_mpv.GetString("track-list/count"), out int n) ? n : 0;
        for (int i = 0; i < count; i++)
        {
            string type = _mpv.GetString($"track-list/{i}/type") ?? "";
            if (type != "audio" && type != "sub") continue;

            string id = _mpv.GetString($"track-list/{i}/id") ?? "";
            bool selected = _mpv.GetString($"track-list/{i}/selected") == "yes";
            string label = TrackLabel(i, id);

            if (type == "audio")
                AddItem(audio.DropDownItems, label, () => _mpv?.SetProperty("aid", id), isChecked: selected);
            else
            {
                anySubSelected |= selected;
                AddItem(subs.DropDownItems, label, () => _mpv?.SetProperty("sid", id), isChecked: selected);
            }
        }

        if (audio.DropDownItems.Count == 0)
            audio.DropDownItems.Add(new ToolStripMenuItem("No audio tracks") { Enabled = false });

        subs.DropDownItems.Insert(0, MakeItem("Off", () => _mpv?.SetProperty("sid", "no"), isChecked: !anySubSelected));
        subs.DropDownItems.Add(new ToolStripSeparator());
        AddItem(subs.DropDownItems, "Load subtitle file…", LoadSubtitle);
    }

    private string TrackLabel(int index, string id)
    {
        string? title = _mpv?.GetString($"track-list/{index}/title");
        string? lang = _mpv?.GetString($"track-list/{index}/lang");
        string? codec = _mpv?.GetString($"track-list/{index}/codec");

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(title)) parts.Add(title);
        if (!string.IsNullOrWhiteSpace(lang)) parts.Add(lang.ToUpperInvariant());
        string label = parts.Count > 0 ? string.Join(" · ", parts) : $"Track {id}";
        return string.IsNullOrWhiteSpace(codec) ? label : $"{label}  ({codec})";
    }

    private void BuildSpeedMenu(ToolStripItemCollection items)
    {
        var speed = AddSubmenu(items, "Speed");
        double current = ParseDouble(_mpv?.GetString("speed"), 1);
        foreach (double s in new[] { 0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 1.75, 2.0 })
        {
            string label = s == 1.0 ? "Normal" : s.ToString("0.##", CultureInfo.InvariantCulture) + "×";
            string value = s.ToString(CultureInfo.InvariantCulture);
            AddItem(speed.DropDownItems, label, () => _mpv?.SetProperty("speed", value),
                isChecked: Math.Abs(current - s) < 0.001);
        }
    }

    private void BuildAspectMenu(ToolStripItemCollection items)
    {
        var aspect = AddSubmenu(items, "Aspect ratio");
        double current = ParseDouble(_mpv?.GetString("video-aspect-override"), -1);
        (string Label, double Value)[] options =
        [
            ("Default", -1), ("16:9", 16.0 / 9), ("4:3", 4.0 / 3), ("21:9 (2.39:1)", 2.39), ("1:1", 1),
        ];
        foreach (var (label, value) in options)
        {
            string v = value.ToString("0.######", CultureInfo.InvariantCulture);
            AddItem(aspect.DropDownItems, label, () => _mpv?.SetProperty("video-aspect-override", v),
                isChecked: Math.Abs(current - value) < 0.01);
        }
    }

    private void LoadSubtitle()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Load subtitles",
            Filter = "Subtitle files|*.srt;*.ass;*.ssa;*.vtt;*.sub;*.sup|All files|*.*",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            _mpv?.Command("sub-add", dlg.FileName, "select");
    }

    private ToolStripMenuItem AddSubmenu(ToolStripItemCollection items, string text)
    {
        var item = new ToolStripMenuItem(text);
        item.DropDown.Renderer = _menuRenderer;
        items.Add(item);
        return item;
    }

    private static ToolStripMenuItem MakeItem(string text, Action onClick, string? shortcut = null, bool isChecked = false)
    {
        var item = new ToolStripMenuItem(text) { Checked = isChecked };
        if (shortcut != null) item.ShortcutKeyDisplayString = shortcut;
        item.Click += (_, _) => onClick();
        return item;
    }

    private static void AddItem(ToolStripItemCollection items, string text, Action onClick,
        string? shortcut = null, bool isChecked = false) =>
        items.Add(MakeItem(text, onClick, shortcut, isChecked));

    private static double ParseDouble(string? s, double fallback) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : fallback;

    // ---------- layout ----------

    private void LayoutBar()
    {
        int L(int v) => LogicalToDeviceUnits(v);
        int pad = L(12), button = L(34), rowY = L(28);

        _seek.SetBounds(pad, L(4), Math.Max(0, _bar.Width - pad * 2), L(20));
        _play.SetBounds(pad, rowY, button, button);
        _time.Location = new Point(_play.Right + L(6), rowY + (button - _time.Height) / 2);

        int x = _bar.Width - pad - button;
        if (_logo != null)
        {
            _logo.SetBounds(x, rowY, button, button);
            x -= button + L(10);
        }
        _full.SetBounds(x, rowY, button, button);
        x -= button + L(2);
        _open.SetBounds(x, rowY, button, button);
        x -= L(14) + L(100);
        _volume.SetBounds(x, rowY + (button - L(20)) / 2, L(100), L(20));
        x -= button + L(2);
        _mute.SetBounds(x, rowY, button, button);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        _barHeight = LogicalToDeviceUnits(68);
        if (IsFloatingBar) PositionOverlay();
        else _bar.Height = _barHeight;
        LayoutBar();
    }

    // ---------- keyboard & drag-drop when our own controls have focus ----------

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // App-level shortcuts are handled here directly, so they never depend on mpv.
        switch (keyData)
        {
            // Keyboard media keys while Slate is the active window always control Slate,
            // even if another app (e.g. a browser) played media more recently.
            case Keys.MediaPlayPause:
                HandleMediaCommand(MediaCommand.PlayPause);
                return true;
            case Keys.MediaNextTrack:
                HandleMediaCommand(MediaCommand.Next);
                return true;
            case Keys.MediaPreviousTrack:
                HandleMediaCommand(MediaCommand.Previous);
                return true;
            case Keys.MediaStop:
                HandleMediaCommand(MediaCommand.Stop);
                return true;
            case Keys.O:
            case Keys.Control | Keys.O:
                OpenDialog();
                return true;
            case Keys.Space:
                TogglePlay();
                return true;
            case Keys.F:
            case Keys.Enter:
            case Keys.Alt | Keys.Enter:
                ToggleFullscreen();
                return true;
            case Keys.Escape:
                if (_fullscreen) ToggleFullscreen();
                return true;
            case Keys.B:
                ToggleFrame();
                return true;
            case Keys.S:
                ToggleSubtitles();
                return true;
            case Keys.Shift | Keys.S:
                _mpv?.Command("screenshot");
                return true;
        }

        // Everything else is forwarded to mpv as a key press so the same bindings apply everywhere.
        string? key = ToMpvKey(keyData);
        if (key != null && _mpv != null)
        {
            _mpv.Command("keypress", key);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // Media keys can also arrive as WM_APPCOMMAND (including from the video surface).
    // Handling it here stops Windows passing the key on to another app's media session.
    private const int WM_APPCOMMAND = 0x0319;

    protected override void WndProc(ref Message m)
    {
        // Frameless mode: the whole window is client area (keeps the shadow, snapping and rounded corners).
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero && _frameHidden)
        {
            if (WindowState == FormWindowState.Maximized)
            {
                // A maximised window hangs over the screen edge by its frame; pull it back in.
                int fx = GetSystemMetrics(32) + GetSystemMetrics(92);   // SM_CXFRAME + SM_CXPADDEDBORDER
                int fy = GetSystemMetrics(33) + GetSystemMetrics(92);   // SM_CYFRAME + SM_CXPADDEDBORDER
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 0, System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 0) + fx);
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 4, System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 4) + fy);
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 8, System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 8) - fx);
                System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 12, System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 12) - fy);
            }
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == WM_APPCOMMAND)
        {
            int appCommand = (int)(((long)m.LParam >> 16) & 0x0FFF);
            MediaCommand? command = appCommand switch
            {
                14 => MediaCommand.PlayPause,   // APPCOMMAND_MEDIA_PLAY_PAUSE
                46 => MediaCommand.Play,        // APPCOMMAND_MEDIA_PLAY
                47 => MediaCommand.Pause,       // APPCOMMAND_MEDIA_PAUSE
                13 => MediaCommand.Stop,        // APPCOMMAND_MEDIA_STOP
                11 => MediaCommand.Next,        // APPCOMMAND_MEDIA_NEXTTRACK
                12 => MediaCommand.Previous,    // APPCOMMAND_MEDIA_PREVIOUSTRACK
                _ => null,
            };
            if (command is MediaCommand c)
            {
                HandleMediaCommand(c);
                m.Result = (IntPtr)1;
                return;
            }
        }
        base.WndProc(ref m);
    }

    /// <summary>
    /// The single place every media key ends up, however it arrived (Windows media controls,
    /// the Slate window or the video surface). One key press can arrive by more than one route,
    /// so a repeat of the same kind of command within 400 ms is ignored.
    /// </summary>
    private void HandleMediaCommand(MediaCommand command)
    {
        if (_mpv == null || _idle) return;

        string kind = command is MediaCommand.PlayPause or MediaCommand.Play or MediaCommand.Pause
            ? "play-pause" : command.ToString();
        long now = Environment.TickCount64;
        if (kind == _lastMediaKind && now - _lastMediaTick < 400) return;
        _lastMediaKind = kind;
        _lastMediaTick = now;

        switch (command)
        {
            case MediaCommand.PlayPause:
                TogglePlay();
                break;
            case MediaCommand.Play:
                if (_paused || _eof) TogglePlay();
                break;
            case MediaCommand.Pause:
            case MediaCommand.Stop:
                _mpv.SetProperty("pause", "yes");
                break;
            case MediaCommand.Next:
                PlayAdjacent(+1);
                break;
            case MediaCommand.Previous:
                PlayAdjacent(-1);
                break;
        }
    }

    private void UpdateMediaControls()
    {
        _media?.Update(_idle, _paused, _mediaTitle);
        if (!_idle) _media?.UpdateTimeline(_position, _duration);
    }

    private static string? ToMpvKey(Keys keyData)
    {
        Keys code = keyData & Keys.KeyCode;
        Keys mods = keyData & Keys.Modifiers;
        string? key = code switch
        {
            Keys.Space => "SPACE",
            Keys.Left => "LEFT",
            Keys.Right => "RIGHT",
            Keys.Up => "UP",
            Keys.Down => "DOWN",
            Keys.Escape => "ESC",
            Keys.Back => "BS",
            Keys.PageDown => "PGDWN",
            Keys.PageUp => "PGUP",
            Keys.Enter => "ENTER",
            Keys.OemPeriod => ".",
            Keys.Oemcomma => ",",
            >= Keys.A and <= Keys.Z => ((char)('a' + (code - Keys.A))).ToString(),
            _ => null,
        };
        if (key == null) return null;

        if (key.Length == 1 && char.IsLetter(key[0]) && mods.HasFlag(Keys.Shift))
        {
            key = key.ToUpperInvariant();
            mods &= ~Keys.Shift;
        }
        if (mods.HasFlag(Keys.Shift)) key = "Shift+" + key;
        if (mods.HasFlag(Keys.Alt)) key = "Alt+" + key;
        if (mods.HasFlag(Keys.Control)) key = "Ctrl+" + key;
        return key;
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files) return;
        for (int i = 0; i < files.Length; i++)
            LoadFile(files[i], append: i > 0);
    }
}
