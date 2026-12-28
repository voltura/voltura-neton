using System.Drawing.Drawing2D;

namespace Voltura.NetOn;

// Match Worlds' flat surfaces, comfortable rows, muted separators, and clear selected items.
internal sealed class ThemedMenuRenderer : ToolStripProfessionalRenderer
{
    public ThemedMenuRenderer() : base(new MenuColors()) { RoundedEdges = true; }
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var fill = new SolidBrush(AppTheme.Surface); e.Graphics.FillRectangle(fill, e.AffectedBounds);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        // Padded dropdown items can extend past the visible right edge of their owner.
        int width = Math.Min(e.Item.Width, e.ToolStrip is { } menu ? menu.ClientSize.Width - e.Item.Bounds.Left : e.Item.Width);
        float scale = (e.ToolStrip?.DeviceDpi ?? 96) / 96f;
        float inset = Math.Max(1, scale);
        using var shape = AppTheme.Rounded(new RectangleF(4, inset, width - 8, e.Item.Height - 2 * inset), 5 * scale);
        using var fill = new SolidBrush(AppTheme.Hover);
        using var outline = new Pen(AppTheme.Positive, inset);
        var old = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.FillPath(fill, shape);
        e.Graphics.DrawPath(outline, shape);
        e.Graphics.SmoothingMode = old;
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var rect = e.TextRectangle;
        e.TextRectangle = new Rectangle(rect.X, 0, rect.Width, e.Item.Height);
        if (e.Item.Enabled)
        {
            e.TextColor = AppTheme.HighContrast && e.Item.Selected ? AppTheme.SelectionText : AppTheme.Ink;
            base.OnRenderItemText(e);
            return;
        }
        // WinForms forces GrayText on disabled items, including the read-only schedule summary.
        TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, AppTheme.DisabledText, e.TextFormat);
    }
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(AppTheme.Border);
        e.Graphics.DrawLine(pen, 13, e.Item.Height / 2, e.Item.Width - 13, e.Item.Height / 2);
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = AppTheme.HighContrast && e.Item?.Selected == true ? AppTheme.SelectionText : AppTheme.Muted;
        base.OnRenderArrow(e);
    }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var image = e.ImageRectangle;
        float scale = (e.ToolStrip?.DeviceDpi ?? 96) / 96f;
        float size = Math.Min(14 * scale, Math.Min(image.Width, image.Height));
        var r = new RectangleF(image.Left + (image.Width - size) / 2, image.Top + (image.Height - size) / 2, size, size);
        Color ink = AppTheme.HighContrast && e.Item.Selected ? AppTheme.SelectionText : AppTheme.Positive;
        using var pen = new Pen(ink, Math.Max(1.5f, 1.7f * scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        e.Graphics.DrawLines(pen, [new PointF(r.Left + r.Width * .18f, r.Top + r.Height * .5f), new PointF(r.Left + r.Width * .42f, r.Top + r.Height * .73f), new PointF(r.Left + r.Width * .83f, r.Top + r.Height * .25f)]);
    }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(AppTheme.Border); e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }
    private sealed class MenuColors : ProfessionalColorTable
    {
        public override Color CheckBackground => AppTheme.Hover;
        public override Color CheckSelectedBackground => AppTheme.Hover;
        public override Color ImageMarginGradientBegin => AppTheme.Surface;
        public override Color ImageMarginGradientMiddle => AppTheme.Surface;
        public override Color ImageMarginGradientEnd => AppTheme.Surface;
    }
}
