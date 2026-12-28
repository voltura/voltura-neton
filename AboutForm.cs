using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Voltura.NetOn;

internal sealed class AboutForm : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public AboutForm()
    {
        SuspendLayout();
        Text = "About NetOn";
        Font = new Font("Segoe UI", 10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(350, 232);
        AutoSize = true;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = AppTheme.Paper;
        ForeColor = AppTheme.Ink;
        Icon = StatusIcons.Create(true, new AppSettings());

        var layout = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(20, 14, 20, 18), ColumnCount = 1, RowCount = 7 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < layout.RowCount; i++)
            layout.RowStyles.Add(i == 5 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        var title = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        var mark = new PictureBox { Image = StatusIcons.Draw(true, new AppSettings(), 128), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(40, 40), Margin = new Padding(0, 0, 8, 0) };
        mark.Disposed += (_, _) => mark.Image?.Dispose();
        title.Controls.Add(mark);
        title.Controls.Add(new Label { Text = "NetOn", AutoSize = true, Font = new Font("Segoe UI", 19, FontStyle.Bold), Anchor = AnchorStyles.Left, Margin = Padding.Empty });
        layout.Controls.Add(title);
        layout.Controls.Add(new DialogDivider { Name = "AboutHeadingRule", Margin = new Padding(0, 8, 0, 13) });
        string version = typeof(MainForm).Assembly.GetName().Version?.ToString(3) ?? "";
        var bold = new Font(Font, FontStyle.Bold);
        layout.Controls.Add(new Label { Text = $"By Voltura AB · Version {version}", AutoSize = true, Font = bold, Margin = new Padding(0, 0, 0, 8) });
        var website = new LinkLabel { Text = "Visit the NetOn website", AutoSize = true, LinkColor = AppTheme.Link, ActiveLinkColor = AppTheme.Link, VisitedLinkColor = AppTheme.Link, Margin = new Padding(0, 0, 0, 8) };
        website.LinkClicked += (_, _) => OpenWebsite(website, () => Process.Start(new ProcessStartInfo("https://neton.voltura.se/") { UseShellExecute = true }));
        layout.Controls.Add(website);
        layout.Controls.Add(new Label { Name = "AboutLicense", Text = "Free for all.", AutoSize = true, ForeColor = AppTheme.Muted, Margin = Padding.Empty });
        layout.Controls.Add(new DialogDivider { Name = "AboutFooterRule", Dock = DockStyle.Bottom, Margin = new Padding(0, 12, 0, 12) });
        var close = new ModernButton
        {
            Name = "AboutClose", Text = "OK", DialogResult = DialogResult.OK, Font = bold, Anchor = AnchorStyles.Right,
            MinimumSize = Size.Empty, Size = new Size(104, 39), Margin = Padding.Empty
        };
        layout.Controls.Add(close);
        AcceptButton = CancelButton = close;
        Controls.Add(layout);
        ApplyTheme();
        ResumeLayout(true);
    }

    internal static void OpenWebsite(LinkLabel website, Action open)
    {
        try { open(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            website.Text = "Website: neton.voltura.se";
            website.LinkVisited = false;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTheme();
    }

    internal void ApplyTheme()
    {
        void Paint(Control control)
        {
            control.BackColor = AppTheme.Paper;
            control.ForeColor = control.Name == "AboutLicense" ? AppTheme.Muted : AppTheme.Ink;
            if (control is LinkLabel link) link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = AppTheme.Link;
            foreach (Control child in control.Controls) Paint(child);
            control.Invalidate();
        }
        Paint(this);
        if (IsHandleCreated) { int dark = AppTheme.Dark ? 1 : 0; DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Icon?.Dispose();
        base.Dispose(disposing);
    }
}
