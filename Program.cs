namespace Slate;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Used by the installer to register/unregister Slate with Windows.
        if (args.Length == 1 && args[0] == "--register") { FileAssociations.Register(); return; }
        if (args.Length == 1 && args[0] == "--unregister") { FileAssociations.Unregister(); return; }

        string? file = args.FirstOrDefault();
        if (file != null && File.Exists(file)) file = Path.GetFullPath(file);

        // Only one Slate window: a second launch passes its file to the first and exits.
        using var instance = new SingleInstance();
        if (!instance.IsFirst)
        {
            SingleInstance.SendToFirst(file);
            return;
        }

        ApplicationConfiguration.Initialize();

        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll")))
        {
            MessageBox.Show(
                "libmpv-2.dll is missing.\n\nPut it next to Slate.exe (or next to Slate.csproj and rebuild). " +
                "See README.md for where to download it.",
                "Slate", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var form = new MainForm(file);
        instance.MessageReceived += form.OpenFromOtherInstance;
        instance.StartListening();
        Application.Run(form);
    }
}
