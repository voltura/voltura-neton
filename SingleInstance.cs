using System.Security.Principal;

namespace Voltura.NetOn;

internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle activate;
    private readonly string key;
    private EventWaitHandle? exit;
    private bool ownsMutex;
    private RegisteredWaitHandle? listener;
    private RegisteredWaitHandle? exitListener;
    private bool disposed;
    public bool IsPrimary => !disposed && ownsMutex;

    public SingleInstance(string? name = null)
    {
        key = name ?? UserKey();
        // Keep the activation event alive before publishing ownership. Otherwise a
        // second launch can create, signal and destroy it before the primary opens it.
        activate = new EventWaitHandle(false, EventResetMode.AutoReset, key + ".Activate");
        try
        {
            mutex = new Mutex(false, key);
            TryBecomePrimary();
        }
        catch
        {
            mutex?.Dispose();
            activate.Dispose();
            throw;
        }
    }

    private void TryBecomePrimary()
    {
        try { if (!mutex.WaitOne(0)) return; }
        catch (AbandonedMutexException) { /* The calling thread now owns it. */ }
        try
        {
            exit = new EventWaitHandle(false, EventResetMode.AutoReset, key + $".Exit.{Environment.ProcessId}");
            ownsMutex = true;
        }
        catch { mutex.ReleaseMutex(); throw; }
    }

    private static string UserKey()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return $"Local\\Voltura.NetOn.v2.{identity.User?.Value}";
    }

    public void RequestActivation()
    {
        activate.Set();
        // The previous tray may have exited after the first ownership check.
        // Take over and queue the open request for our own upcoming listener.
        if (ownsMutex) return;
        TryBecomePrimary();
        if (ownsMutex) activate.Set();
    }
    public void Listen(Action show) => listener = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => show(), null, Timeout.Infinite, false);
    public void ListenForExit(Action close) => exitListener = ThreadPool.RegisterWaitForSingleObject(
        exit ?? throw new InvalidOperationException("Only the primary instance can listen for exit."), (_, _) => close(), null, Timeout.Infinite, false);
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        listener?.Unregister(null);
        exitListener?.Unregister(null);
        if (ownsMutex) mutex.ReleaseMutex();
        mutex.Dispose();
        activate.Dispose();
        exit?.Dispose();
    }
}
