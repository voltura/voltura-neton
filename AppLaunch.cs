using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Voltura.NetOn;

internal static class AppLaunch
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    internal static ProcessStartInfo Elevated(string processPath, string assemblyPath)
    {
        bool hosted = UsesFrameworkHost(processPath, assemblyPath);
        var start = new ProcessStartInfo(processPath)
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(processPath)
        };
        if (hosted) start.ArgumentList.Add(assemblyPath);
        return start;
    }

    internal static string StartupCommand(string processPath, string assemblyPath)
    {
        string command = $"\"{processPath}\"" + (UsesFrameworkHost(processPath, assemblyPath) ? $" \"{assemblyPath}\"" : "");
        // Windows limits a Run value to 260 characters, including quotes and arguments.
        if (command.Length > 260)
            throw new InvalidOperationException("The startup command is too long. Move NetOn to a shorter path and try again.");
        return command;
    }

    private static bool UsesFrameworkHost(string processPath, string assemblyPath)
    {
        if (string.IsNullOrWhiteSpace(processPath))
            throw new InvalidOperationException("Windows could not locate the running NetOn executable.");
        if (!Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrWhiteSpace(assemblyPath))
            throw new InvalidOperationException("Windows could not locate Voltura.NetOn.dll.");
        return true;
    }

    internal static int Elevate(Func<ProcessStartInfo, Process?>? start = null, Action<Exception>? report = null)
    {
        try
        {
            using var process = (start ?? Process.Start)(Elevated(Environment.ProcessPath!, typeof(AppLaunch).Assembly.Location))
                ?? throw new InvalidOperationException("Windows did not start the elevated NetOn process.");
            return 0;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return 0; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            if (report is not null) report(ex);
            else ShowFailure(ex, "Windows could not grant NetOn permission to switch network connections.");
            return 1;
        }
    }

    internal static void ShowFailure(Exception error, string message)
    {
        AppTheme.Set(AppSettings.Load().Theme);
        using var font = new Font("Segoe UI", 10);
        using var form = CreateFailureForm(error, message, font);
        form.ShowDialog();
    }

    internal static Form CreateFailureForm(Exception error, string message, Font font)
    {
        var form = new Form
        {
            Text = "NetOn could not start", Font = font,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = new Size(480, 260), MinimumSize = new Size(460, 240),
            StartPosition = FormStartPosition.CenterScreen, ShowIcon = false,
            MaximizeBox = false, MinimizeBox = false, BackColor = AppTheme.Paper, ForeColor = AppTheme.Ink
        };
        form.Load += (_, _) => WindowFit.Constrain(form, Screen.FromControl(form).WorkingArea);
        form.DpiChanged += (_, _) => WindowFit.Constrain(form, Screen.FromControl(form).WorkingArea);
        form.HandleCreated += (_, _) => { int dark = AppTheme.Dark ? 1 : 0; DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int)); };
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(24) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty, BackColor = AppTheme.Paper };
        var description = new Label { AutoSize = true, Dock = DockStyle.Top, BackColor = AppTheme.Paper,
            ForeColor = AppTheme.Ink, UseMnemonic = false, Text = message + "\n\n" + error.Message };
        body.ClientSizeChanged += (_, _) => description.MaximumSize = new Size(Math.Max(1, body.ClientSize.Width - SystemInformation.VerticalScrollBarWidth), 0);
        body.Controls.Add(description);
        var close = new ModernButton { Text = "Close", DialogResult = DialogResult.OK, Anchor = AnchorStyles.Right, BackColor = AppTheme.Paper, Margin = new Padding(0, 12, 0, 0) };
        root.Controls.Add(body, 0, 0); root.Controls.Add(close, 0, 1);
        form.Controls.Add(root); form.AcceptButton = form.CancelButton = close;
        return form;
    }
}
