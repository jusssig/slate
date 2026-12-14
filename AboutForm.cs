using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Slate;

/// <summary>Small "About Slate" window: logo, version and links.</summary>
internal sealed class AboutForm : Form
{
    private const string RepoUrl = "https://github.com/jusssig/slate";

    private readonly Font _titleFont = new("Segoe UI Semibold", 20f);
    private readonly Font _bodyFont = new("Segoe UI", 9.5f);
    private readonly Font _smallFont = new("Segoe UI", 8.5f);

    /// <summary>The logo picture copied next to Slate.exe, or null if it's missing.</summary>
    public static Image? LoadLogo()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "slate.png");
            if (!File.Exists(path)) return null;
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            using var image = Image.FromStream(stream);
            return new Bitmap(image);   // a copy that doesn't depend on the stream
        }
        catch
        {
            return null;
        }
    }

    public static string AppVersion =>
        typeof(AboutForm).Assembly.GetName().Version is System.Version v ? v.ToString(3) : "";

    public AboutForm(Image? logo)
    {
        Text = "About Slate";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Theme.Window;
        ForeColor = Theme.Icon;

        int width = L(360);
        int y = L(28);

        if (logo != null)
        {
            int size = L(88);
            var picture = new PictureBox
            {
                Image = logo,
                SizeMode = PictureBoxSizeMode.Zoom,
                Bounds = new Rectangle((width - size) / 2, y, size, size),
                BackColor = Theme.Window,
            };
            Controls.Add(picture);
            y = picture.Bottom + L(12);
        }

        y = AddLabel("Slate", _titleFont, Theme.Icon, y, L(44));
        y = AddLabel($"Version {AppVersion}", _bodyFont, Theme.Text, y, L(22));
        y = AddLabel("A clean, lightweight video player for Windows.", _bodyFont, Theme.Icon, y + L(8), L(24));

        y += L(14);
        y = AddLink("GitHub page", RepoUrl, y);
        y = AddLink("Check for updates", RepoUrl + "/releases/latest", y);
        y = AddLink("Licence (GNU GPL v3)", RepoUrl + "/blob/main/LICENSE", y);

        y += L(14);
        y = AddLabel("Playback powered by mpv and FFmpeg", _smallFont, Theme.Text, y, L(20));
        y = AddLink("mpv.io", "https://mpv.io", y);

        y += L(18);
        var close = new Button
        {
            Text = "Close",
            DialogResult = DialogResult.OK,
            FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Hover,
            ForeColor = Theme.Icon,
            Font = _bodyFont,
            Cursor = Cursors.Hand,
            Bounds = new Rectangle((width - L(96)) / 2, y, L(96), L(32)),
        };
        close.FlatAppearance.BorderSize = 0;
        close.FlatAppearance.MouseOverBackColor = Theme.Pressed;
        Controls.Add(close);
        AcceptButton = close;
        CancelButton = close;   // Esc closes too

        ClientSize = new Size(width, close.Bottom + L(24));

        int L(int value) => LogicalToDeviceUnits(value);

        int AddLabel(string text, Font font, Color color, int top, int height)
        {
            var label = new Label
            {
                Text = text,
                Font = font,
                ForeColor = color,
                BackColor = Theme.Window,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Bounds = new Rectangle(0, top, width, height),
            };
            Controls.Add(label);
            return label.Bottom;
        }

        int AddLink(string text, string url, int top)
        {
            var link = new LinkLabel
            {
                Text = text,
                Font = _bodyFont,
                BackColor = Theme.Window,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Bounds = new Rectangle(0, top, width, L(24)),
                LinkColor = Theme.AccentHover,
                ActiveLinkColor = Theme.AccentLight,
                VisitedLinkColor = Theme.AccentHover,
                LinkBehavior = LinkBehavior.HoverUnderline,
            };
            link.LinkClicked += (_, _) => OpenUrl(url);
            Controls.Add(link);
            return link.Bottom;
        }
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* no browser available */ }
    }

    // Dark title bar to match the main window.
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        if (DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)) != 0)
            DwmSetWindowAttribute(Handle, 19, ref on, sizeof(int));
        int caption = Theme.Window.R | (Theme.Window.G << 8) | (Theme.Window.B << 16);
        int text = Theme.Icon.R | (Theme.Icon.G << 8) | (Theme.Icon.B << 16);
        DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
        DwmSetWindowAttribute(Handle, 36, ref text, sizeof(int));
        DwmSetWindowAttribute(Handle, 34, ref caption, sizeof(int));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleFont.Dispose();
            _bodyFont.Dispose();
            _smallFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
