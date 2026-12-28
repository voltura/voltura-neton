using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Voltura.NetOn;

// Retain the native popup, keyboard input and accessibility.
internal sealed class ThemedComboBox : ComboBox
{
    private readonly PopupFrame frame = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct ComboInfo
    {
        public int Size;
        public Rectangle Item, Button;
        public uint State;
        public IntPtr Combo, Edit, List;
    }

    [DllImport("user32.dll")] private static extern bool GetComboBoxInfo(IntPtr combo, ref ComboInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rectangle rect);

    // The list is a separate HWND. Owner drawing the rows leaves its one-pixel
    // non-client border in the Windows accent color.
    private sealed class PopupFrame : NativeWindow
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            const int nonClientPaint = 0x85, print = 0x317;
            if (m.Msg != nonClientPaint && !(m.Msg == print && (m.LParam.ToInt64() & 2) != 0)) return;
            if (AppTheme.HighContrast || Handle == IntPtr.Zero || !GetWindowRect(Handle, out var r)) return;
            int width = r.Width - r.X, height = r.Height - r.Y; // native RECT stores right and bottom
            if (width < 2 || height < 2) return;
            IntPtr dc = m.Msg == print ? m.WParam : GetWindowDC(Handle);
            if (dc == IntPtr.Zero) return;
            try
            {
                using var graphics = Graphics.FromHdc(dc);
                using var pen = new Pen(AppTheme.Border);
                graphics.DrawRectangle(pen, 0, 0, width - 1, height - 1);
            }
            finally { if (m.Msg != print) ReleaseDC(Handle, dc); }
        }
    }
    private const TextFormatFlags TextFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool SizeToContents { get; set; }

    private string emptyText = "No adapters found";
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string EmptyText
    {
        get => emptyText;
        set
        {
            bool changed = value != emptyText;
            emptyText = value;
            if (SizeToContents) AccessibleDescription = Items.Count == 0 ? emptyText : null;
            if (changed && Items.Count == 0) { Parent?.PerformLayout(); Invalidate(); }
        }
    }

    public ThemedComboBox()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        FormattingEnabled = true;
        AutoSize = true;
        IntegralHeight = false;
        MaxDropDownItems = 8;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); UpdateMetrics(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdateMetrics(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); UpdateMetrics(); }
    protected override void OnDropDown(EventArgs e)
    {
        UpdatePopupSize(ItemHeight);
        var info = new ComboInfo { Size = Marshal.SizeOf<ComboInfo>() };
        if (GetComboBoxInfo(Handle, ref info) && info.List != frame.Handle)
        {
            if (frame.Handle != IntPtr.Zero) frame.ReleaseHandle();
            if (info.List != IntPtr.Zero) frame.AssignHandle(info.List);
        }
        base.OnDropDown(e);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (frame.Handle != IntPtr.Zero) frame.ReleaseHandle();
        base.OnHandleDestroyed(e);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        Size preferred = base.GetPreferredSize(proposedSize);
        // TableLayoutPanel must reserve the real owner-drawn field height, not just the font height.
        int width = preferred.Width;
        if (SizeToContents)
        {
            width = ContentWidth();
            int available = proposedSize.Width is > 0 and < int.MaxValue ? proposedSize.Width : Parent?.ClientSize.Width ?? width;
            if (available > 0) width = Math.Min(width, available);
        }
        return new Size(width, Math.Max(preferred.Height, Height));
    }

    private int ContentWidth()
    {
        int text = Items.Cast<object>().Select(item => GetItemText(item)).DefaultIfEmpty(EmptyText)
            .Max(label => TextRenderer.MeasureText(label, Font, Size.Empty, TextFlags).Width);
        return Math.Max((int)Math.Ceiling(160 * DeviceDpi / 96f), text + (int)Math.Ceiling(46 * DeviceDpi / 96f));
    }

    private void UpdateMetrics()
    {
        if (!IsHandleCreated) return;
        // ItemHeight is in physical pixels; the font is already scaled by WinForms.
        int rowHeight = Math.Max((int)Math.Ceiling(30 * DeviceDpi / 96f), Font.Height + (int)Math.Ceiling(10 * DeviceDpi / 96f));
        ItemHeight = rowHeight; // Updates both the native selection field and list rows.
        Height = PreferredHeight;
        UpdatePopupSize(rowHeight);
        Invalidate();
    }

    private void UpdatePopupSize(int rowHeight)
    {
        var area = Screen.FromControl(this).WorkingArea;
        int rows = Math.Clamp(Items.Count, 1, MaxDropDownItems);
        int height = rowHeight * rows + 2;
        if (DropDownHeight != height) DropDownHeight = height;
        // A voice or adapter can have a longer name than the space available in the form.
        int width = Math.Min(Math.Max(Width, ContentWidth()), Math.Max(1, area.Width - 20));
        if (DropDownWidth != width) DropDownWidth = width;
    }

    // Keep trailing numbers and other distinguishing suffixes visible even on narrow screens.
    // The full label remains available through the native control and accessibility APIs.
    internal string FitLabel(string text, int width)
    {
        bool Fits(string value) => TextRenderer.MeasureText(value, Font, Size.Empty, TextFlags).Width <= width;
        if (Fits(text)) return text;
        var starts = StringInfo.ParseCombiningCharacters(text);
        int low = 0, high = starts.Length;
        string best = "…";
        while (low < high)
        {
            int count = (low + high + 1) / 2;
            int end = (count + 1) / 2;
            string candidate = text[..starts[count - end]] + "…" + text[starts[^end]..];
            if (Fits(candidate)) { low = count; best = candidate; }
            else high = count - 1;
        }
        return best;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var fill = new SolidBrush(selected ? AppTheme.Selection : AppTheme.Surface);
        e.Graphics.FillRectangle(fill, e.Bounds);
        string text = e.Index >= 0 && e.Index < Items.Count ? GetItemText(Items[e.Index]) ?? "" : Text;
        var bounds = Rectangle.Inflate(e.Bounds, -(int)Math.Ceiling(10 * DeviceDpi / 96f), 0);
        TextRenderer.DrawText(e.Graphics, FitLabel(text, bounds.Width), Font, bounds, selected ? AppTheme.SelectionText : AppTheme.Ink,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFlags);
        if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
        base.OnDrawItem(e);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintData
    {
        public IntPtr Hdc;
        public int Erase, Left, Top, Right, Bottom, Restore, IncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
    }
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr window, out PaintData data);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr window, ref PaintData data);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x14) { m.Result = (IntPtr)1; return; }
        if (m.Msg is 0x0f or 0x317 or 0x318)
        {
            bool painting = m.Msg == 0x0f;
            PaintData data = default;
            IntPtr dc = painting ? BeginPaint(Handle, out data) : m.WParam;
            try
            {
                if (dc == IntPtr.Zero) return;
                if (painting && ClientSize.Width > 0 && ClientSize.Height > 0)
                {
                    using var buffer = BufferedGraphicsManager.Current.Allocate(dc, ClientRectangle);
                    PaintFace(buffer.Graphics);
                    buffer.Render(dc);
                }
                else
                {
                    using var graphics = Graphics.FromHdc(dc);
                    PaintFace(graphics);
                }
            }
            finally { if (painting) EndPaint(Handle, ref data); }
            m.Result = IntPtr.Zero; return;
        }
        base.WndProc(ref m);
        if (m.Msg is 0x7 or 0x8 or 0xA or 0x14e or 0x14f) Invalidate();
    }

    internal void PaintFace(Graphics graphics)
    {
        using var paper = new SolidBrush(Parent?.BackColor ?? AppTheme.Paper);
        graphics.FillRectangle(paper, ClientRectangle);
        using var background = new SolidBrush(AppTheme.Surface);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = DeviceDpi / 96f;
        float thickness = Math.Max(1, scale * (Focused ? 1.5f : 1f));
        using var border = new Pen(Focused ? AppTheme.Positive : AppTheme.Border, thickness);
        using var face = AppTheme.Rounded(new RectangleF(thickness / 2, thickness / 2, Width - thickness - 1, Height - thickness - 1), 5 * scale);
        graphics.FillPath(background, face);
        graphics.DrawPath(border, face);
        Color ink = Enabled ? AppTheme.Ink : AppTheme.DisabledText;
        int right = Width - (int)(28 * scale);
        string text = SelectedItem is null ? (Items.Count == 0 ? EmptyText : "Select an item") : GetItemText(SelectedItem) ?? "";
        var bounds = new Rectangle((int)(10 * scale), 0, Math.Max(1, right - (int)(14 * scale)), Height);
        TextRenderer.DrawText(graphics, FitLabel(text, bounds.Width), Font, bounds, ink, TextFormatFlags.VerticalCenter | TextFlags);
        if (Focused && ShowFocusCues && AppTheme.HighContrast)
            ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(ClientRectangle, -4, -4), ink, AppTheme.Surface);
        float x = Width - 17 * scale, y = Height / 2f, span = 5 * scale;
        using var chevron = new Pen(ink, Math.Max(1, 1.35f * scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        graphics.DrawLines(chevron, [new PointF(x - span, y - span / 2), new PointF(x, y + span / 2), new PointF(x + span, y - span / 2)]);
    }
}
