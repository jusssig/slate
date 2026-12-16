using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Slate;

internal static class Theme
{
    public static readonly Color Window = Color.FromArgb(12, 12, 14);
    public static readonly Color Bar = Color.FromArgb(20, 20, 23);
    public static readonly Color Hover = Color.FromArgb(44, 44, 50);
    public static readonly Color Pressed = Color.FromArgb(60, 60, 68);
    public static readonly Color Track = Color.FromArgb(62, 62, 70);
    public static readonly Color Fill = Color.FromArgb(240, 240, 245);
    public static readonly Color Icon = Color.FromArgb(225, 225, 232);
    public static readonly Color Text = Color.FromArgb(160, 160, 170);

    // Greens from the Slate logo: darker at rest, brighter on hover.
    public static readonly Color Accent = Color.FromArgb(0x18, 0xBA, 0x90);
    public static readonly Color AccentHover = Color.FromArgb(0x52, 0xEA, 0xB1);
    public static readonly Color AccentLight = Color.FromArgb(0xAD, 0xFF, 0xDC);

    private static Font? _iconFont;

    /// <summary>Windows 11 icon font, falling back to the Windows 10 one.</summary>
    public static Font IconFont
    {
        get
        {
            if (_iconFont != null) return _iconFont;
            var f = new Font("Segoe Fluent Icons", 12f);
            if (f.Name != "Segoe Fluent Icons")
            {
                f.Dispose();
                f = new Font("Segoe MDL2 Assets", 12f);
            }
            return _iconFont = f;
        }
    }
}

internal static class Glyphs
{
    public const string Play = "";
    public const string Pause = "";
    public const string Volume = "";
    public const string Mute = "";
    public const string Open = "";
    public const string FullScreen = "";
    public const string ExitFullScreen = "";
}

/// <summary>Round, flat icon button that never takes keyboard focus.</summary>
internal sealed class IconButton : Control
{
    private string _glyph;
    private bool _hover, _down;

    public IconButton(string glyph)
    {
        _glyph = glyph;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        BackColor = Theme.Bar;
        ForeColor = Theme.Icon;
        Cursor = Cursors.Hand;
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph
    {
        get => _glyph;
        set { if (_glyph != value) { _glyph = value; Invalidate(); } }
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_hover || _down)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = Math.Min(Width, Height) - 2;
            using var b = new SolidBrush(_down ? Theme.Pressed : Theme.Hover);
            g.FillEllipse(b, (Width - d) / 2f, (Height - d) / 2f, d, d);
        }
        TextRenderer.DrawText(g, _glyph, Theme.IconFont, ClientRectangle, _hover ? Theme.AccentHover : ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }
}

/// <summary>Round, flat button showing a picture (used for the Slate logo).</summary>
internal sealed class ImageButton : Control
{
    private readonly Image _image;
    private bool _hover, _down;

    public ImageButton(Image image)
    {
        _image = image;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        BackColor = Theme.Bar;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_hover || _down)
        {
            int d = Math.Min(Width, Height) - 2;
            using var b = new SolidBrush(_down ? Theme.Pressed : Theme.Hover);
            g.FillEllipse(b, (Width - d) / 2f, (Height - d) / 2f, d, d);
        }
        int size = LogicalToDeviceUnits(18);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(_image, (Width - size) / 2, (Height - size) / 2, size, size);
    }
}

/// <summary>Thin rounded slider used for both the seek bar and the volume.</summary>
internal sealed class Slider : Control
{
    private double _max = 1, _value;
    private bool _hover, _drag;
    private double[] _marks = [];

    /// <summary>Raised continuously while the user drags.</summary>
    public event Action<double>? Scrubbing;
    /// <summary>Raised once when the user releases the mouse.</summary>
    public event Action<double>? Committed;
    /// <summary>Value under the mouse pointer, or null when the pointer leaves.</summary>
    public event Action<double?>? Hovering;

    public Slider()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        BackColor = Theme.Bar;
        Cursor = Cursors.Hand;
    }

    public bool IsDragging => _drag;

    /// <summary>Positions to mark on the track, e.g. chapter starts.</summary>
    public void SetMarks(double[] marks)
    {
        _marks = marks;
        Invalidate();
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Maximum
    {
        get => _max;
        set { _max = Math.Max(0, value); Invalidate(); }
    }

    /// <summary>Ignored while the user is dragging, so playback updates don't fight the mouse.</summary>
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Value
    {
        get => _value;
        set { if (_drag) return; _value = Math.Clamp(value, 0, _max); Invalidate(); }
    }

    private int Radius => LogicalToDeviceUnits(6);

    private double ValueAt(int x)
    {
        float left = Radius, right = Width - Radius;
        if (right <= left || _max <= 0) return 0;
        return Math.Clamp((x - left) / (right - left), 0, 1) * _max;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        if (!_drag) Hovering?.Invoke(null);
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _max <= 0) return;
        _drag = true;
        Capture = true;
        _value = ValueAt(e.X);
        Invalidate();
        Scrubbing?.Invoke(_value);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_max > 0) Hovering?.Invoke(ValueAt(e.X));
        if (!_drag) return;
        _value = ValueAt(e.X);
        Invalidate();
        Scrubbing?.Invoke(_value);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_drag) return;
        _drag = false;
        Capture = false;
        Invalidate();
        Committed?.Invoke(_value);
        if (!ClientRectangle.Contains(e.Location)) Hovering?.Invoke(null);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        bool active = _hover || _drag;
        float r = Radius;
        float thickness = LogicalToDeviceUnits(active ? 5 : 3);
        float left = r, right = Width - r, cy = Height / 2f;
        float frac = _max > 0 ? (float)(_value / _max) : 0;
        float x = left + frac * (right - left);

        using (var track = new Pen(Theme.Track, thickness) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(track, left, cy, right, cy);

        if (frac > 0)
            using (var fill = new Pen(active ? Theme.AccentHover : Theme.Accent, thickness) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(fill, left, cy, x, cy);

        // Chapter marks: small gaps cut into the track.
        if (_marks.Length > 0 && _max > 0)
        {
            using var gap = new Pen(BackColor, LogicalToDeviceUnits(2));
            foreach (double m in _marks)
            {
                if (m <= 0 || m >= _max) continue;
                float mx = left + (float)(m / _max) * (right - left);
                g.DrawLine(gap, mx, cy - thickness, mx, cy + thickness);
            }
        }

        if (active)
            using (var thumb = new SolidBrush(Theme.AccentLight))
                g.FillEllipse(thumb, x - r, cy - r, r * 2, r * 2);
    }
}

/// <summary>Dark styling for the right-click menu and its submenus.</summary>
internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    private static readonly Font CheckFont = new(Theme.IconFont.FontFamily, 9f);

    public DarkMenuRenderer() : base(new DarkColors()) { RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Icon : Theme.Text;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Theme.Text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, "", CheckFont, e.ImageRectangle, Theme.AccentHover,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private sealed class DarkColors : ProfessionalColorTable
    {
        private static readonly Color Menu = Color.FromArgb(32, 32, 36);
        private static readonly Color Selected = Color.FromArgb(52, 52, 60);

        public override Color ToolStripDropDownBackground => Menu;
        public override Color ImageMarginGradientBegin => Menu;
        public override Color ImageMarginGradientMiddle => Menu;
        public override Color ImageMarginGradientEnd => Menu;
        public override Color MenuBorder => Color.FromArgb(58, 58, 66);
        public override Color MenuItemBorder => Selected;
        public override Color MenuItemSelected => Selected;
        public override Color MenuItemSelectedGradientBegin => Selected;
        public override Color MenuItemSelectedGradientEnd => Selected;
        public override Color MenuItemPressedGradientBegin => Selected;
        public override Color MenuItemPressedGradientEnd => Selected;
        public override Color SeparatorDark => Color.FromArgb(52, 52, 58);
        public override Color SeparatorLight => Menu;
        public override Color CheckBackground => Menu;
        public override Color CheckSelectedBackground => Selected;
        public override Color CheckPressedBackground => Selected;
    }
}

/// <summary>
/// Borderless window that holds the control bar over the video in fullscreen and fades in and out.
/// It never takes keyboard focus, so shortcuts keep working.
/// </summary>
internal sealed class OverlayForm : Form
{
    private const double ShownOpacity = 0.94;
    private readonly System.Windows.Forms.Timer _fade = new() { Interval = 15 };
    private double _target, _current;

    public OverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Bar;
        Opacity = 0;
        _fade.Tick += (_, _) => Step();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x00000080 /* WS_EX_TOOLWINDOW */;
            return cp;
        }
    }

    public void FadeIn()
    {
        if (!Visible) { _current = 0; Opacity = 0; Show(); }
        _target = ShownOpacity;
        _fade.Start();
    }

    public void FadeOut()
    {
        _target = 0;
        _fade.Start();
    }

    public void HideNow()
    {
        _fade.Stop();
        _target = _current = 0;
        Opacity = 0;
        Hide();
    }

    private void Step()
    {
        const double step = 0.14;
        // Track opacity ourselves: Form.Opacity rounds to 1/255 steps when read back.
        _current = _current < _target ? Math.Min(_target, _current + step) : Math.Max(_target, _current - step);
        Opacity = _current;
        if (_current != _target) return;
        _fade.Stop();
        if (_target == 0) Hide();
    }
}

/// <summary>Small label (with an optional preview frame) that floats above the seek bar while hovering.</summary>
internal sealed class HoverTip : Form
{
    private string _text = "";
    private Image? _image;

    public HoverTip()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;   // pure black so it stands apart from the grey control bar
        ForeColor = Theme.Icon;
        Font = new Font("Segoe UI", 9f);
        DoubleBuffered = true;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // No activation, no taskbar entry, and clicks pass straight through.
            cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00000020;
            return cp;
        }
    }

    private Size ImageSize =>
        _image == null ? Size.Empty
            : new Size(LogicalToDeviceUnits(224), LogicalToDeviceUnits(224) * _image.Height / Math.Max(1, _image.Width));

    /// <summary>
    /// Shows the label (and preview frame, if any) centred horizontally on <paramref name="anchor"/>,
    /// sitting just above it and kept on the same screen.
    /// </summary>
    public void ShowAt(string text, Point anchor, Image? image = null)
    {
        _text = text;
        _image = image;

        int pad = LogicalToDeviceUnits(4);
        Size textSize = TextRenderer.MeasureText(text, Font);
        textSize = new Size(textSize.Width + LogicalToDeviceUnits(14), textSize.Height + LogicalToDeviceUnits(6));
        Size imageSize = ImageSize;
        int width = Math.Max(textSize.Width, imageSize.Width + pad * 2);
        int height = textSize.Height + (_image == null ? 0 : imageSize.Height + pad);

        var bounds = new Rectangle(anchor.X - width / 2, anchor.Y - height - LogicalToDeviceUnits(6), width, height);
        Rectangle screen = Screen.FromPoint(anchor).Bounds;
        bounds.X = Math.Clamp(bounds.X, screen.Left, Math.Max(screen.Left, screen.Right - width));
        Bounds = bounds;

        if (!Visible) Show();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);

        int textTop = 0;
        if (_image != null)
        {
            int pad = LogicalToDeviceUnits(4);
            Size size = ImageSize;
            var dest = new Rectangle((Width - size.Width) / 2, pad, size.Width, size.Height);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            g.DrawImage(_image, dest);
            textTop = dest.Bottom;
        }

        var textArea = new Rectangle(0, textTop, Width, Height - textTop);
        TextRenderer.DrawText(g, _text, Font, textArea, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}
