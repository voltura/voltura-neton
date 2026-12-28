namespace Voltura.NetOn;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 0) return 2;
        ApplicationConfiguration.Initialize();
        return RunSession(Start, ex => AppLaunch.ShowFailure(ex, "Windows could not start the NetOn tray app. Close any other copies and try again."));
    }

    internal static int RunSession(Func<int> start, Action<Exception> report)
    {
        try { return start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or UnauthorizedAccessException or
            WaitHandleCannotBeOpenedException or System.Security.SecurityException or IOException)
        {
            report(ex);
            return 1;
        }
    }

    private static int Start()
    {
        // Keep the launcher asInvoker for Windows startup, then elevate the whole tray session.
        if (!NetworkAdapters.IsAdministrator())
            return AppLaunch.Elevate();
        using var instance = new SingleInstance();
        if (!instance.IsPrimary)
        {
            instance.RequestActivation();
            if (!instance.IsPrimary) return 0;
        }
        using var form = new MainForm();
        _ = form.Handle;
        instance.Listen(form.RequestShow);
        instance.ListenForExit(form.RequestExit);
        form.Start();
        Application.Run(form);
        return 0;
    }
}
