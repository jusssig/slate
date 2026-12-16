using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Slate;

/// <summary>
/// Seek-bar preview frames. A second, hidden mpv (no window, no sound, small and paused)
/// jumps to the hovered time and hands back one small frame.
/// It only starts when you hover the seek bar, and shuts itself down after 30 seconds unused.
/// Everything mpv-related runs on one background thread.
/// </summary>
internal sealed class ThumbnailProvider : IDisposable
{
    private const int Width = 256;          // preview width in pixels (height follows the video)
    private const int MaxCached = 120;      // ~18 MB at most

    private readonly object _lock = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _thread;
    private volatile bool _disposed;

    // Shared with the UI thread (under _lock).
    private string? _path;
    private double _requested = -1;

    // Worker thread only.
    private IntPtr _mpv;
    private string? _loadedPath;
    private double _step = 2;
    private readonly Dictionary<long, Bitmap> _cache = new();
    private readonly Queue<long> _cacheOrder = new();

    /// <summary>Raised on a background thread with the time the frame shows and the frame.</summary>
    public event Action<string, double, Bitmap>? FrameReady;

    public ThumbnailProvider()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Slate previews" };
        _thread.Start();
    }

    /// <summary>The file currently playing (null when nothing local is open).</summary>
    public void SetFile(string? path)
    {
        lock (_lock)
        {
            _path = path;
            _requested = -1;
        }
    }

    /// <summary>Asks for a preview at this time. Only the latest request matters.</summary>
    public void Request(double seconds)
    {
        lock (_lock) _requested = seconds;
        _signal.Set();
    }

    private void Run()
    {
        while (!_disposed)
        {
            bool woke = _signal.WaitOne(30000);
            if (_disposed) break;
            if (!woke)
            {
                DestroyHelper();   // unused for 30 s: free the memory
                continue;
            }

            string? path;
            double seconds;
            lock (_lock)
            {
                path = _path;
                seconds = _requested;
            }
            if (path == null || seconds < 0 || !File.Exists(path)) continue;

            try
            {
                if (!EnsureLoaded(path)) continue;

                long key = (long)Math.Round(seconds / _step);
                if (!_cache.TryGetValue(key, out Bitmap? frame))
                {
                    frame = Grab(key * _step);
                    if (frame == null) continue;
                    _cache[key] = frame;
                    _cacheOrder.Enqueue(key);
                    if (_cacheOrder.Count > MaxCached) _cache.Remove(_cacheOrder.Dequeue());
                }
                FrameReady?.Invoke(path, key * _step, frame);
            }
            catch
            {
                DestroyHelper();   // start fresh next time
            }
        }
        DestroyHelper();
    }

    private bool EnsureLoaded(string path)
    {
        if (_mpv == IntPtr.Zero && !CreateHelper()) return false;
        if (_loadedPath == path) return true;

        _cache.Clear();
        _cacheOrder.Clear();
        _loadedPath = null;
        Command("loadfile", path, "replace");
        // Note: the previous file's END_FILE arrives first when switching files, so only FILE_LOADED counts.
        if (!WaitFor(MpvEventId.FileLoaded, 10000)) return false;

        // Spread the cached positions over the file: roughly 300 slots, at least 2 s apart.
        double duration = double.TryParse(GetString("duration"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : 0;
        _step = Math.Max(2, duration / 300);
        _loadedPath = path;
        return true;
    }

    private Bitmap? Grab(double seconds)
    {
        Command("seek", seconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "absolute+keyframes");
        WaitFor((MpvEventId)21 /* PLAYBACK_RESTART */, 4000);   // grab whatever is there even on timeout
        return Screenshot("video", "bgr0") ?? Screenshot("video");
    }

    private bool CreateHelper()
    {
        _mpv = MpvNative.mpv_create();
        if (_mpv == IntPtr.Zero) return false;

        foreach (var (name, value) in new[]
        {
            ("config", "no"), ("load-scripts", "no"), ("osc", "no"), ("ytdl", "no"),
            ("vo", "null"), ("ao", "null"), ("aid", "no"), ("sid", "no"),
            ("pause", "yes"), ("keep-open", "always"), ("idle", "yes"),
            ("hwdec", "no"), ("hr-seek", "no"), ("cache", "no"),
            ("vf", $"scale=w={Width}:h=-2"),
            ("vd-lavc-skiploopfilter", "all"), ("vd-lavc-threads", "2"),
            ("input-default-bindings", "no"), ("resume-playback", "no"), ("save-position-on-quit", "no"),
            ("autocreate-playlist", "no"), ("media-controls", "no"),
        })
        {
            MpvNative.mpv_set_option_string(_mpv, name, value);
        }

        if (MpvNative.mpv_initialize(_mpv) < 0)
        {
            MpvNative.mpv_terminate_destroy(_mpv);
            _mpv = IntPtr.Zero;
            return false;
        }
        return true;
    }

    private void DestroyHelper()
    {
        if (_mpv == IntPtr.Zero) return;
        MpvNative.mpv_terminate_destroy(_mpv);
        _mpv = IntPtr.Zero;
        _loadedPath = null;
        _cache.Clear();
        _cacheOrder.Clear();
    }

    private bool WaitFor(MpvEventId wanted, int timeoutMs, MpvEventId? failure = null)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs && !_disposed)
        {
            IntPtr ev = MpvNative.mpv_wait_event(_mpv, 0.1);
            var id = (MpvEventId)Marshal.ReadInt32(ev, 0);
            if (id == wanted) return true;
            if (id == MpvEventId.Shutdown || (failure != null && id == failure)) return false;
        }
        return false;
    }

    private void Command(params string[] args)
    {
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++) ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            MpvNative.mpv_command(_mpv, ptrs);
        }
        finally
        {
            foreach (var p in ptrs) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
        }
    }

    private string? GetString(string name)
    {
        IntPtr p = MpvNative.mpv_get_property_string(_mpv, name);
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); }
        finally { MpvNative.mpv_free(p); }
    }

    // mpv_node layout (x64): 8-byte union, then int format. Formats per client.h: NODE_ARRAY = 7, NODE_MAP = 8, BYTE_ARRAY = 9.
    private const int NodeSize = 16, FormatString = 1, FormatInt64 = 4, FormatMap = 8, FormatByteArray = 9;

    /// <summary>Runs "screenshot-raw" and turns the returned pixels into a Bitmap.</summary>
    private Bitmap? Screenshot(params string[] flags)
    {
        var args = new List<string> { "screenshot-raw" };
        args.AddRange(flags);

        var ptrs = new IntPtr[args.Count + 1];
        IntPtr node = Marshal.AllocHGlobal(NodeSize);
        try
        {
            for (int i = 0; i < args.Count; i++) ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            if (MpvNative.mpv_command_ret(_mpv, ptrs, node) < 0) return null;
            try { return ReadImage(node); }
            finally { MpvNative.mpv_free_node_contents(node); }
        }
        finally
        {
            foreach (var p in ptrs) if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
            Marshal.FreeHGlobal(node);
        }
    }

    private static Bitmap? ReadImage(IntPtr node)
    {
        if (Marshal.ReadInt32(node, 8) != FormatMap) return null;

        // struct mpv_node_list { int num; mpv_node* values; char** keys; }
        IntPtr list = Marshal.ReadIntPtr(node, 0);
        int count = Marshal.ReadInt32(list, 0);
        IntPtr values = Marshal.ReadIntPtr(list, 8);
        IntPtr keys = Marshal.ReadIntPtr(list, 16);

        long w = 0, h = 0, stride = 0, size = 0;
        string format = "bgr0";
        IntPtr data = IntPtr.Zero;

        for (int i = 0; i < count; i++)
        {
            string key = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(keys, i * IntPtr.Size)) ?? "";
            IntPtr value = values + i * NodeSize;
            int kind = Marshal.ReadInt32(value, 8);
            switch (key)
            {
                case "w" when kind == FormatInt64: w = Marshal.ReadInt64(value, 0); break;
                case "h" when kind == FormatInt64: h = Marshal.ReadInt64(value, 0); break;
                case "stride" when kind == FormatInt64: stride = Marshal.ReadInt64(value, 0); break;
                case "format" when kind == FormatString:
                    format = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(value, 0)) ?? format;
                    break;
                case "data" when kind == FormatByteArray:
                    // struct mpv_byte_array { void* data; size_t size; }
                    IntPtr array = Marshal.ReadIntPtr(value, 0);
                    data = Marshal.ReadIntPtr(array, 0);
                    size = Marshal.ReadInt64(array, 8);
                    break;
            }
        }

        if (format != "bgr0" || data == IntPtr.Zero || w <= 0 || h <= 0 || w > 4096 || h > 4096
            || stride < w * 4 || size < stride * h)
            return null;

        var bitmap = new Bitmap((int)w, (int)h, PixelFormat.Format32bppRgb);
        var bits = bitmap.LockBits(new Rectangle(0, 0, (int)w, (int)h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            var row = new byte[w * 4];
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(data + (int)(y * stride), row, 0, row.Length);
                Marshal.Copy(row, 0, bits.Scan0 + y * bits.Stride, row.Length);
            }
        }
        finally
        {
            bitmap.UnlockBits(bits);
        }
        return bitmap;
    }

    public void Dispose()
    {
        _disposed = true;
        _signal.Set();
        _thread.Join(2000);
    }
}
