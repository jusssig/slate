using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Slate;

/// <summary>
/// Keeps one Slate window: a second launch (e.g. double-clicking another file in Explorer)
/// hands its file to the running window over a named pipe and exits.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private static readonly string PipeName = "Slate.Player." + Environment.UserName;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly Mutex _mutex;

    public bool IsFirst { get; }

    /// <summary>Raised on a background thread with the file path (or null to just focus the window).</summary>
    public event Action<string?>? MessageReceived;

    public SingleInstance()
    {
        _mutex = new Mutex(true, @"Local\Slate.Player." + Environment.UserName, out bool created);
        IsFirst = created;
    }

    public void StartListening() =>
        new Thread(Listen) { IsBackground = true, Name = "Slate single-instance pipe" }.Start();

    private void Listen()
    {
        while (true)
        {
            try
            {
                using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1);
                server.WaitForConnection();
                using var reader = new StreamReader(server, Utf8);
                string message = reader.ReadToEnd();
                MessageReceived?.Invoke(message.Length == 0 ? null : message);
            }
            catch (IOException) { /* client went away; keep listening */ }
        }
    }

    public static void SendToFirst(string? file)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(2000);
            using var writer = new StreamWriter(client, Utf8);
            writer.Write(file ?? "");
        }
        catch { /* first instance is closing; nothing useful to do */ }
    }

    public void Dispose()
    {
        if (IsFirst)
            try { _mutex.ReleaseMutex(); } catch { }
        _mutex.Dispose();
    }
}

/// <summary>
/// Per-user registration so Slate appears in "Open with" and in Settings › Default apps.
/// Windows doesn't let apps make themselves the default; the user picks Slate in Settings.
/// </summary>
internal static class FileAssociations
{
    private const string ProgId = "Slate.Media";
    private const string CapabilitiesKey = @"Software\Slate\Capabilities";

    public static readonly string[] Extensions =
    [
        ".mkv", ".mp4", ".m4v", ".mov", ".avi", ".webm", ".wmv", ".flv", ".ts", ".m2ts", ".mts",
        ".mpg", ".mpeg", ".ogv", ".3gp", ".vob",
        ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus",
    ];

    private static string Exe => Environment.ProcessPath ?? Application.ExecutablePath;

    public static bool IsRegistered
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgId}\shell\open\command");
            return key?.GetValue("") is string cmd && cmd.Contains(Exe, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Register()
    {
        string command = $"\"{Exe}\" \"%1\"";
        using var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");

        using (var prog = classes.CreateSubKey(ProgId))
        {
            prog.SetValue("", "Slate media file");
            using (var icon = prog.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{Exe}\",0");
            using (var cmd = prog.CreateSubKey(@"shell\open\command")) cmd.SetValue("", command);
        }

        using (var app = classes.CreateSubKey(@"Applications\Slate.exe"))
        {
            app.SetValue("FriendlyAppName", "Slate");
            using (var cmd = app.CreateSubKey(@"shell\open\command")) cmd.SetValue("", command);
            using var types = app.CreateSubKey("SupportedTypes");
            foreach (var ext in Extensions) types.SetValue(ext, "");
        }

        foreach (var ext in Extensions)
        {
            using var openWith = classes.CreateSubKey($@"{ext}\OpenWithProgids");
            openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }

        using (var caps = Registry.CurrentUser.CreateSubKey(CapabilitiesKey))
        {
            caps.SetValue("ApplicationName", "Slate");
            caps.SetValue("ApplicationDescription", "A clean, simple video player");
            using var assoc = caps.CreateSubKey("FileAssociations");
            foreach (var ext in Extensions) assoc.SetValue(ext, ProgId);
        }

        using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue("Slate", CapabilitiesKey);

        NotifyShell();
    }

    public static void Unregister()
    {
        using (var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", writable: true))
        {
            if (classes != null)
            {
                classes.DeleteSubKeyTree(ProgId, throwOnMissingSubKey: false);
                classes.DeleteSubKeyTree(@"Applications\Slate.exe", throwOnMissingSubKey: false);
                foreach (var ext in Extensions)
                {
                    using var openWith = classes.OpenSubKey($@"{ext}\OpenWithProgids", writable: true);
                    openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
                }
            }
        }
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Slate", throwOnMissingSubKey: false);
        using (var registered = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true))
            registered?.DeleteValue("Slate", throwOnMissingValue: false);

        NotifyShell();
    }

    /// <summary>Opens Settings › Default apps on Slate's page so the user can pick it.</summary>
    public static void OpenDefaultAppsSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=Slate") { UseShellExecute = true }); }
        catch { /* Settings unavailable */ }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    private static void NotifyShell() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
}

/// <summary>Finds the next/previous media file in a folder, in the same order as Explorer.</summary>
internal static class FolderNavigation
{
    private static readonly HashSet<string> MediaExtensions = new(FileAssociations.Extensions, StringComparer.OrdinalIgnoreCase);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    public static string? Sibling(string? path, int direction)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            string full = Path.GetFullPath(path);
            string? dir = Path.GetDirectoryName(full);
            if (dir == null) return null;

            var files = Directory.EnumerateFiles(dir)
                .Where(f => MediaExtensions.Contains(Path.GetExtension(f)))
                .ToList();
            files.Sort((a, b) => StrCmpLogicalW(Path.GetFileName(a), Path.GetFileName(b)));

            int i = files.FindIndex(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase));
            int j = i + direction;
            return i >= 0 && j >= 0 && j < files.Count ? files[j] : null;
        }
        catch
        {
            return null;
        }
    }
}
