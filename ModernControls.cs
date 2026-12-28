using System.Drawing.Drawing2D;
using System.ComponentModel;

namespace Voltura.NetOn;

internal static class WindowFit
{
    // At high DPI the scaled minimum can itself exceed a laptop or remote desktop.
    // Let the scrollable body shrink so that the footer remains reachable.
    internal static void Constrain(Form form, Rectangle workArea)
    {
        if (form.WindowState != FormWindowState.Normal || workArea.Width <= 0 || workArea.Height <= 0) return;
        if (form.Width <= workArea.Width && form.Height <= workArea.Height) return;
        int width = Math.Min(form.Width, workArea.Width);
        int height = Math.Min(form.Height, workArea.Height);
        int x = Math.Clamp(form.Left, workArea.Left, workArea.Right - width);
        int y = Math.Clamp(form.Top, workArea.Top, workArea.Bottom - height);
        form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, width), Math.Min(form.MinimumSize.Height, height));
        form.Bounds = new Rectangle(x, y, width, height);
    }
}

internal static class AppTheme
{
    public static bool Dark { get; private set; }
    public static bool HighContrast { get; private set; }
    public static bool SystemThemeChanged => HighContrast != SystemInformation.HighContrast || Dark != ResolveDark("System");
    // Keep Windows contrast-theme foregrounds paired with their corresponding backgrounds.
    public static Color Paper => HighContrast ? SystemColors.Window : Dark ? Color.FromArgb(17, 27, 23) : Color.FromArgb(255, 251, 246);
    public static Color Surface => HighContrast ? SystemColors.Window : Dark ? Color.FromArgb(32, 48, 41) : Color.White;
    public static Color Ink => HighContrast ? SystemColors.WindowText : Dark ? Color.FromArgb(246, 249, 246) : Color.FromArgb(24, 25, 22);
    public static Color Muted => HighContrast ? SystemColors.WindowText : Dark ? Color.FromArgb(186, 202, 193) : Color.FromArgb(82, 86, 82);
    public static Color Border => HighContrast ? SystemColors.WindowText : Dark ? Color.FromArgb(101, 121, 111) : Color.FromArgb(172, 175, 167);
    public static Color Hover => HighContrast ? SystemColors.Highlight : Dark ? Color.FromArgb(43, 69, 58) : Color.FromArgb(230, 241, 232);
    public static Color Disabled => HighContrast ? SystemColors.Window : Dark ? Color.FromArgb(39, 52, 46) : Color.FromArgb(231, 229, 225);
    public static Color DisabledText => HighContrast ? SystemColors.GrayText : Muted;
    public static Color Selection => HighContrast ? SystemColors.Highlight : Green;
    public static Color SelectionText => HighContrast ? SystemColors.HighlightText : Color.White;
    public static Color Positive => HighContrast ? Ink : Dark ? Color.FromArgb(137, 230, 184) : Color.FromArgb(5, 85, 52);
    public static Color Negative => HighContrast ? Ink : Dark ? Color.FromArgb(255, 166, 154) : Color.FromArgb(146, 41, 31);
    public static Color Link => HighContrast ? SystemColors.HotTrack : Positive;
    public static readonly Color Green = Color.FromArgb(12, 104, 64);
    public static readonly Color Red = Color.FromArgb(177, 52, 41);
    public static Color StatusBackground(bool? state) => HighContrast ? Paper : state switch
    {
        true => Dark ? Color.FromArgb(23, 57, 43) : Color.FromArgb(215, 243, 225),
        false => Dark ? Color.FromArgb(64, 36, 33) : Color.FromArgb(252, 227, 222),
        _ => Disabled
    };
    public static bool ResolveDark(string choice, Func<object?>? readPreference = null)
    {
        if (choice == "Dark") return true;
        if (choice == "Light") return false;
        try { return (readPreference ?? (() => Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1)))() is int value && value == 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }
    public static void Set(string choice, bool? highContrast = null)
    {
        Dark = ResolveDark(choice);
        HighContrast = choice == "System" && (highContrast ?? SystemInformation.HighContrast);
    }
    // ButtonBase already tracks mouse capture, Space, canceled clicks and focus loss.
    public static bool IsPressed(ButtonBase control) => control.Enabled && control.IsHandleCreated &&
        (control.AccessibilityObject.State & AccessibleStates.Pressed) != 0;
    public static GraphicsPath Rounded(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float diameter = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        if (diameter <= 0) return path;
        path.AddArc(rect.Left, rect.Top, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Top, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure(); return path;
    }
}

// Keep native keyboard navigation, layout and accessibility for all child controls.
internal sealed class InsetRow : TableLayoutPanel
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Outlined { get; init; }

    public InsetRow()
    {
        DoubleBuffered = true;
        AutoSize = true;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        RowCount = 1;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(AppTheme.Paper);
        if (Width < 4 || Height < 4) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = DeviceDpi / 96f;
        using var shape = AppTheme.Rounded(new RectangleF(1, 1, Width - 3, Height - 3), (Outlined ? 8 : 13) * scale);
        using var fill = new SolidBrush(BackColor);
        e.Graphics.FillPath(fill, shape);
        if (!Outlined && !AppTheme.HighContrast) return;
        using var border = new Pen(AppTheme.Border, Math.Max(1, scale * .8f));
        e.Graphics.DrawPath(border, shape);
    }
}

internal enum ButtonSymbol { None, Expand, Collapse, Refresh, Tray, Settings, Exit }

internal class ModernButton : Button
{
    private const TextFormatFlags LabelFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Color Accent { get; set; } = AppTheme.Green;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Quiet { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal ButtonSymbol Symbol { get; set; }
    private bool hovered;
    public ModernButton()
    {
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand;
        Padding = new Padding(17, 12, 17, 12);
        AutoSize = false; Size = new Size(160, 46); MinimumSize = new Size(110, 40);
    }
    public override Size GetPreferredSize(Size proposedSize)
    {
        var preferred = base.GetPreferredSize(proposedSize);
        if (AutoSize && MaximumSize.Width > 0)
        {
            int width = Math.Max(1, Math.Min(preferred.Width, MaximumSize.Width) - 3);
            int textHeight = TextRenderer.MeasureText(Text, Font, new Size(width, int.MaxValue), LabelFlags).Height;
            preferred.Height = Math.Max(preferred.Height, textHeight + Padding.Vertical + 3);
        }
        return preferred;
    }
    protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnPaintBackground(PaintEventArgs e) { using var background = new SolidBrush(BackColor); e.Graphics.FillRectangle(background, ClientRectangle); }
    protected Color ButtonInk => !Enabled ? AppTheme.DisabledText :
        AppTheme.HighContrast ? (hovered || AppTheme.IsPressed(this) ? SystemColors.HighlightText : SystemColors.ControlText) :
        Quiet ? AppTheme.Ink : Color.White;
    protected override void OnPaint(PaintEventArgs e)
    {
        // ButtonBase's native background can leave black pixels outside our rounded face.
        using var background = new SolidBrush(BackColor); e.Graphics.FillRectangle(background, ClientRectangle);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(1, 1, Width - 3, Height - 3);
        using var shape = AppTheme.Rounded(rect, 9 * DeviceDpi / 96f);
        bool pressed = AppTheme.IsPressed(this);
        Color fill = !Enabled ? AppTheme.Disabled : AppTheme.HighContrast ? (hovered || pressed ? AppTheme.Hover : SystemColors.Control)
            : pressed ? (Quiet ? AppTheme.Border : ControlPaint.Dark(Accent, .25f))
            : Quiet ? (hovered ? AppTheme.Hover : AppTheme.Paper) : hovered ? ControlPaint.Dark(Accent, .12f) : Accent;
        using var brush = new SolidBrush(fill); e.Graphics.FillPath(brush, shape);
        if (Quiet || AppTheme.HighContrast) { using var border = new Pen(AppTheme.Border, Math.Max(1, DeviceDpi / 120f)); e.Graphics.DrawPath(border, shape); }
        var textColor = ButtonInk;
        if (Text.Length > 0 && rect.Width > 0 && rect.Height > 0)
        {
            Rectangle label = Rectangle.Round(rect);
            TextFormatFlags flags = LabelFlags;
            if (Symbol != ButtonSymbol.None)
            {
                int gap = LogicalToDeviceUnits(7), size = LogicalToDeviceUnits(16);
                int width = TextRenderer.MeasureText(Text, Font).Width;
                bool disclosure = Symbol is ButtonSymbol.Expand or ButtonSymbol.Collapse;
                if (width + size + gap * 2 <= label.Width)
                {
                    int left = disclosure ? label.Right - size - 2 * gap : (Width - width - gap - size) / 2;
                    DrawSymbol(e.Graphics, textColor, left, (Height - size) / 2, size);
                    label.X = disclosure ? gap * 2 : left + size + gap;
                    label.Width = Math.Max(1, disclosure ? left - gap - label.X : Width - label.X);
                    flags = TextFormatFlags.Left | TextFormatFlags.WordBreak;
                }
            }
            int textHeight = TextRenderer.MeasureText(Text, Font, new Size(label.Width, int.MaxValue), flags).Height;
            label.Y += Math.Max(0, (label.Height - textHeight) / 2);
            TextRenderer.DrawText(e.Graphics, Text, Font, label, textColor, flags);
        }
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -5, -5), textColor, fill);
    }

    private void DrawSymbol(Graphics graphics, Color color, int left, int top, int size)
    {
        var saved = graphics.Save();
        graphics.TranslateTransform(left, top);
        graphics.ScaleTransform(size / 20f, size / 20f);
        using var pen = new Pen(color, 1.8f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        switch (Symbol)
        {
            case ButtonSymbol.Expand:
            case ButtonSymbol.Collapse:
                bool down = Symbol == ButtonSymbol.Expand;
                graphics.DrawLines(pen, new Point[] { new(3, down ? 7 : 13), new(10, down ? 14 : 6), new(17, down ? 7 : 13) });
                break;
            case ButtonSymbol.Refresh:
                graphics.DrawArc(pen, 2, 2, 16, 16, 30, 285);
                graphics.DrawLines(pen, new Point[] { new(17, 1), new(17, 6), new(12, 6) });
                break;
            case ButtonSymbol.Tray:
                graphics.DrawLines(pen, new Point[] { new(2, 11), new(2, 17), new(18, 17), new(18, 11) });
                graphics.DrawLine(pen, 10, 2, 10, 12);
                graphics.DrawLines(pen, new Point[] { new(6, 8), new(10, 12), new(14, 8) });
                break;
            case ButtonSymbol.Settings:
                graphics.DrawEllipse(pen, 7, 7, 6, 6);
                graphics.DrawPolygon(pen, Enumerable.Range(0, 32).Select(i =>
                {
                    double angle = (i - .5) * Math.PI / 16;
                    float radius = i % 4 < 2 ? 9f : 7f;
                    return new PointF(10 + radius * (float)Math.Cos(angle), 10 + radius * (float)Math.Sin(angle));
                }).ToArray());
                break;
            case ButtonSymbol.Exit:
                graphics.DrawLines(pen, new Point[] { new(9, 2), new(2, 2), new(2, 18), new(9, 18) });
                graphics.DrawLine(pen, 8, 10, 18, 10);
                graphics.DrawLines(pen, new Point[] { new(14, 6), new(18, 10), new(14, 14) });
                break;
        }
        graphics.Restore(saved);
    }
}

internal sealed class CopyButton : ModernButton
{
    public CopyButton()
    {
        Quiet = true; MinimumSize = Size.Empty; Size = new Size(34, 30);
        AccessibleName = "Copy external IP address";
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        float scale = Math.Min(Width / 34f, Height / 30f);
        float left = (Width - 16 * scale) / 2, top = (Height - 18 * scale) / 2;
        using var pen = new Pen(ButtonInk, Math.Max(1, 1.4f * scale));
        e.Graphics.DrawRectangle(pen, left + 4 * scale, top, 12 * scale, 14 * scale);
        e.Graphics.DrawLines(pen, [new PointF(left + 2 * scale, top + 4 * scale), new PointF(left, top + 4 * scale), new PointF(left, top + 18 * scale), new PointF(left + 12 * scale, top + 18 * scale), new PointF(left + 12 * scale, top + 16 * scale)]);
    }
}

internal sealed class SwitchGlyph : Button
{
    private bool? state;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal AppSettings Preferences { get; set; } = new();
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool? State
    {
        get => state;
        set
        {
            bool changed = state != value;
            state = value;
            AccessibleName = value switch { true => "Turn internet off", false => "Turn internet on", null => "Internet status unavailable" };
            AccessibleDescription = value is null ? null : $"Internet is {(value.Value ? "on" : "off")}";
            if (changed) Invalidate();
        }
    }
    public SwitchGlyph()
    {
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Size = new Size(130, 80); Cursor = Cursors.Hand;
        AccessibleName = "Toggle internet access";
    }
    protected override void OnPaintBackground(PaintEventArgs e) { using var background = new SolidBrush(BackColor); e.Graphics.FillRectangle(background, ClientRectangle); }
    protected override void OnPaint(PaintEventArgs e)
    {
        using var background = new SolidBrush(BackColor); e.Graphics.FillRectangle(background, ClientRectangle);
        int size = Math.Min(Width, Height);
        if (size <= 0) return;
        using var bitmap = StatusIcons.Draw(State, Preferences, size);
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        int offset = AppTheme.IsPressed(this) ? Math.Max(1, DeviceDpi / 96) : 0;
        e.Graphics.DrawImage(bitmap, new Rectangle((Width - size) / 2, (Height - size) / 2 + offset, size, size));
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), AppTheme.Ink, BackColor);
    }
}

internal sealed class ArtworkPanel : Control
{
    private readonly Image artwork;
    public ArtworkPanel()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        using var stream = typeof(ArtworkPanel).Assembly.GetManifestResourceStream("Voltura.NetOn.Artwork")!;
        using var image = Image.FromStream(stream);
        artwork = new Bitmap(image);
        Dock = DockStyle.Fill; Margin = new Padding(0, 0, 30, 0);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var clip = AppTheme.Rounded(new RectangleF(0, 0, Width - 1, Height - 1), 18 * DeviceDpi / 96f);
        var old = e.Graphics.Save(); e.Graphics.SetClip(clip);
        float scale = Math.Max(Width / (float)artwork.Width, Height / (float)artwork.Height);
        float w = artwork.Width * scale, h = artwork.Height * scale;
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.DrawImage(artwork, (Width - w) / 2, (Height - h) / 2, w, h);
        float unit = DeviceDpi / 96f;
        using var font = new Font("Segoe UI", 17, FontStyle.Regular);
        using var brush = new SolidBrush(Color.FromArgb(245, 249, 230));
        e.Graphics.DrawString("Internet on.\nInternet off.", font, brush, 18 * unit, Height - 94 * unit);
        using var small = new Font("Segoe UI", 8, FontStyle.Bold);
        e.Graphics.DrawString("NETWORK ACCESS", small, brush, 18 * unit, 22 * unit);
        e.Graphics.Restore(old);
    }
    protected override void Dispose(bool disposing) { if (disposing) artwork.Dispose(); base.Dispose(disposing); }
}
