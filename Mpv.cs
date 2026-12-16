using System.Runtime.InteropServices;

namespace Slate;

/// <summary>Raw libmpv client API (see mpv's client.h). x64 only.</summary>
internal static class MpvNative
{
    private const string Lib = "libmpv-2.dll";

    [DllImport(Lib)] public static extern IntPtr mpv_create();
    [DllImport(Lib)] public static extern int mpv_initialize(IntPtr ctx);
    [DllImport(Lib)] public static extern void mpv_terminate_destroy(IntPtr ctx);
    [DllImport(Lib)] public static extern IntPtr mpv_error_string(int error);
    [DllImport(Lib)] public static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);
    [DllImport(Lib)] public static extern int mpv_command(IntPtr ctx, IntPtr[] args);
    [DllImport(Lib)] public static extern int mpv_command_ret(IntPtr ctx, IntPtr[] args, IntPtr result);
    [DllImport(Lib)] public static extern void mpv_free_node_contents(IntPtr node);

    [DllImport(Lib)]
    public static extern int mpv_set_option_string(IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(Lib)]
    public static extern int mpv_set_property_string(IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(Lib)]
    public static extern IntPtr mpv_get_property_string(IntPtr ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(Lib)] public static extern void mpv_free(IntPtr data);

    [DllImport(Lib)]
    public static extern int mpv_hook_add(IntPtr ctx, ulong replyUserdata,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int priority);

    [DllImport(Lib)] public static extern int mpv_hook_continue(IntPtr ctx, ulong id);

    [DllImport(Lib)]
    public static extern int mpv_observe_property(IntPtr ctx, ulong userdata,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, MpvFormat format);
}

internal enum MpvFormat { None = 0, String = 1, Flag = 3, Int64 = 4, Double = 5 }

internal enum MpvEventId
{
    None = 0, Shutdown = 1, StartFile = 6, EndFile = 7, FileLoaded = 8,
    ClientMessage = 16, PropertyChange = 22, Hook = 25,
}

/// <summary>
/// Thin managed wrapper around one mpv instance rendering into a native window.
/// Events are raised on a background thread; the UI must marshal them itself.
/// </summary>
internal sealed class Mpv : IDisposable
{
    private IntPtr _handle;
    private readonly Thread _eventThread;

    public event Action<string, object?>? PropertyChanged;
    public event Action<string[]>? ClientMessage;

    /// <summary>
    /// Called on the event thread just before each file opens, while mpv waits.
    /// Use it to set per-file options such as the start position.
    /// </summary>
    public Action? BeforeFileLoad { get; set; }

    public Mpv(IntPtr windowHandle)
    {
        _handle = MpvNative.mpv_create();
        if (_handle == IntPtr.Zero) throw new InvalidOperationException("mpv_create failed.");

        // Render into our panel instead of mpv's own window.
        SetOption("wid", windowHandle.ToInt64().ToString());

        // Behaviour: stay open on the last frame, keep a black window when idle.
        SetOption("force-window", "yes");
        SetOption("idle", "yes");
        SetOption("keep-open", "yes");

        // Media keys and the Windows media flyout are handled by Slate itself (MediaControls.cs),
        // so mpv's built-in version is switched off to avoid both reacting to the same key.
        SetOption("media-controls", "no");
        // Opening one file fills the playlist with the other files of the same kind in its folder,
        // so Next/Previous (keys, flyout, N/P) move through the folder.
        SetOption("autocreate-playlist", "same");

        // We own the UI: no on-screen controller, no stock key bindings.
        SetOption("osc", "no");
        SetOption("input-default-bindings", "no");
        SetOption("input-vo-keyboard", "yes");

        // Quality-of-life.
        SetOption("hwdec", "auto-safe");
        // Resume is handled by Slate itself (see ResumeStore), not mpv's watch-later files.
        SetOption("resume-playback", "no");
        SetOption("save-position-on-quit", "no");
        SetOption("volume-max", "100");
        SetOption("osd-font-size", "30");
        SetOption("osd-border-size", "2");
        SetOption("screenshot-directory",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Slate"));
        SetOption("screenshot-format", "png");

        Check(MpvNative.mpv_initialize(_handle), "mpv_initialize");
        MpvNative.mpv_hook_add(_handle, 0, "on_load", 50);

        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv events" };
        _eventThread.Start();
    }

    public void SetOption(string name, string value) =>
        MpvNative.mpv_set_option_string(_handle, name, value);

    public void SetProperty(string name, string value) =>
        MpvNative.mpv_set_property_string(_handle, name, value);

    /// <summary>Reads a property as a string, or null if it isn't available.</summary>
    public string? GetString(string name)
    {
        if (_handle == IntPtr.Zero) return null;
        IntPtr p = MpvNative.mpv_get_property_string(_handle, name);
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); }
        finally { MpvNative.mpv_free(p); }
    }

    public void Observe(string name, MpvFormat format) =>
        MpvNative.mpv_observe_property(_handle, 0, name, format);

    public int Command(params string[] args)
    {
        if (_handle == IntPtr.Zero) return -1;
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++)
                ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            return MpvNative.mpv_command(_handle, ptrs);
        }
        finally
        {
            foreach (var p in ptrs)
                if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
        }
    }

    private void EventLoop()
    {
        while (true)
        {
            IntPtr ev = MpvNative.mpv_wait_event(_handle, -1);
            // struct mpv_event { int event_id; int error; uint64 reply_userdata; void* data; }
            var id = (MpvEventId)Marshal.ReadInt32(ev, 0);
            IntPtr data = Marshal.ReadIntPtr(ev, 16);

            switch (id)
            {
                case MpvEventId.Shutdown:
                    return;

                case MpvEventId.PropertyChange:
                {
                    // struct mpv_event_property { const char* name; mpv_format format; void* data; }
                    string name = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(data, 0)) ?? "";
                    var format = (MpvFormat)Marshal.ReadInt32(data, 8);
                    IntPtr value = Marshal.ReadIntPtr(data, 16);
                    PropertyChanged?.Invoke(name, ReadValue(format, value));
                    break;
                }

                case MpvEventId.Hook:
                {
                    // struct mpv_event_hook { const char* name; uint64 id; }
                    ulong hookId = (ulong)Marshal.ReadInt64(data, 8);
                    try { BeforeFileLoad?.Invoke(); }
                    catch { /* never block playback */ }
                    finally { MpvNative.mpv_hook_continue(_handle, hookId); }
                    break;
                }

                case MpvEventId.ClientMessage:
                {
                    // struct mpv_event_client_message { int num_args; const char** args; }
                    int count = Marshal.ReadInt32(data, 0);
                    IntPtr argv = Marshal.ReadIntPtr(data, 8);
                    var args = new string[count];
                    for (int i = 0; i < count; i++)
                        args[i] = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
                    ClientMessage?.Invoke(args);
                    break;
                }
            }
        }
    }

    private static object? ReadValue(MpvFormat format, IntPtr p)
    {
        if (p == IntPtr.Zero) return null;
        return format switch
        {
            MpvFormat.Double => BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p)),
            MpvFormat.Flag => Marshal.ReadInt32(p) != 0,
            MpvFormat.Int64 => Marshal.ReadInt64(p),
            MpvFormat.String => Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(p)),
            _ => null,
        };
    }

    private static void Check(int error, string what)
    {
        if (error >= 0) return;
        string msg = Marshal.PtrToStringUTF8(MpvNative.mpv_error_string(error)) ?? error.ToString();
        throw new InvalidOperationException($"{what} failed: {msg}");
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        // "quit" writes the resume position, then mpv sends SHUTDOWN and the event loop ends.
        Command("quit");
        _eventThread.Join(3000);
        MpvNative.mpv_terminate_destroy(_handle);
        _handle = IntPtr.Zero;
    }
}
