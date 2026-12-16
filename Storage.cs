using System.Text.Json;

namespace Slate;

internal static class AppPaths
{
    public static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Slate");

    /// <summary>Writes via a temp file so a crash mid-write never leaves a corrupt file.</summary>
    public static void WriteAtomic(string path, string contents)
    {
        Directory.CreateDirectory(Dir);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, contents);
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>Small user preferences, stored in %APPDATA%\Slate\settings.json.</summary>
internal sealed class AppSettings
{
    public bool AutoPlayNext { get; set; } = true;
    public bool ShowFrame { get; set; } = true;
    public bool ShowPreviews { get; set; } = true;
    public double Volume { get; set; } = 100;

    private static string FilePath => Path.Combine(AppPaths.Dir, "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try { AppPaths.WriteAtomic(FilePath, JsonSerializer.Serialize(this)); }
        catch { /* preferences are best-effort */ }
    }
}

/// <summary>
/// Remembers where you stopped in each file, in %APPDATA%\Slate\resume.json.
/// Files are identified by name + size, so moving a file to another folder keeps its position.
/// Thread-safe: mpv's load hook reads it from a background thread.
/// </summary>
internal sealed class ResumeStore
{
    private const int MaxEntries = 1000;
    private const double MinDuration = 180;   // don't bother for clips under 3 minutes
    private const double MinPosition = 30;    // stopped in the first 30 s = not really started

    private readonly object _lock = new();
    private readonly Dictionary<string, ResumeEntry> _entries;
    private bool _dirty;

    private static string FilePath => Path.Combine(AppPaths.Dir, "resume.json");

    public ResumeStore()
    {
        try
        {
            _entries = JsonSerializer.Deserialize<Dictionary<string, ResumeEntry>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch
        {
            _entries = new();
        }
    }

    public static string? Key(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            var info = new FileInfo(path);
            if (info.Exists) return $"{info.Name.ToLowerInvariant()}|{info.Length}";
        }
        catch { /* not a local file (e.g. a URL) */ }
        return path.ToLowerInvariant();
    }

    public double? Get(string? path)
    {
        string? key = Key(path);
        if (key == null) return null;
        lock (_lock) return _entries.TryGetValue(key, out var e) ? e.Position : null;
    }

    /// <summary>Records a position, or forgets the file if it was finished / barely started.</summary>
    public void Update(string? path, double position, double duration)
    {
        string? key = Key(path);
        if (key == null || duration <= 0) return;

        bool finished = position >= duration - Math.Max(60, duration * 0.05);
        bool keep = duration >= MinDuration && position >= MinPosition && !finished;

        lock (_lock)
        {
            if (keep)
                _entries[key] = new ResumeEntry { Position = position, Updated = DateTime.UtcNow };
            else if (!_entries.Remove(key))
                return;
            _dirty = true;
        }
    }

    public void Remove(string? path)
    {
        string? key = Key(path);
        if (key == null) return;
        lock (_lock) _dirty |= _entries.Remove(key);
    }

    public void SaveIfDirty()
    {
        string json;
        lock (_lock)
        {
            if (!_dirty) return;
            if (_entries.Count > MaxEntries)
                foreach (var old in _entries.OrderBy(kv => kv.Value.Updated).Take(_entries.Count - MaxEntries).ToList())
                    _entries.Remove(old.Key);
            json = JsonSerializer.Serialize(_entries);
            _dirty = false;
        }
        try { AppPaths.WriteAtomic(FilePath, json); }
        catch { lock (_lock) _dirty = true; }
    }
}

internal sealed class ResumeEntry
{
    public double Position { get; set; }
    public DateTime Updated { get; set; }
}
