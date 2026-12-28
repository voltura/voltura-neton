using System.Net.NetworkInformation;
using System.Security.Principal;
using static Voltura.NetOn.WindowsAdapterProvider;

namespace Voltura.NetOn;

internal sealed record Adapter(string Name, Guid Id, string Description, string Status, int AdminStatus)
{
    public bool Enabled => AdminStatus == 1;
    public bool Disabled => AdminStatus == 2;
    public bool Known => Enabled || Disabled;
    internal bool IsVirtual { get; init; }
    internal bool IncompleteInventory { get; init; }
    public override string ToString() => Name;
}

internal interface IAdapterService
{
    string SwitchScope => $@"Local\Voltura.NetOn.Switch.{Environment.ProcessId}";
    bool ChangePending => false;
    Task<List<Adapter>> ReadAsync(CancellationToken cancellationToken);
    Task<List<Adapter>> PollAsync(CancellationToken cancellationToken) => ReadAsync(cancellationToken);
    Task SetEnabledAsync(IReadOnlyCollection<Guid> ids, bool enabled, CancellationToken cancellationToken);
}

internal sealed class NetworkAdapters : IAdapterService
{
    // IP Helper sees filter drivers as well as real devices, and loses some disabled
    // interfaces. Use it as a cheap change signal only, never as the switch target list.
    private sealed record Link(string Id, string Name, string Description, OperationalStatus Status);
    private sealed record Snapshot(Link[] Signal, List<Adapter> Adapters, long Timestamp);
    private volatile Snapshot? cache;
    private int revision;
    private int writing;
    public string SwitchScope => @"Global\Voltura.NetOn.Switch";
    public bool ChangePending => Volatile.Read(ref writing) != 0;

    private static Link[]? ChangeSignal()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Select(n => new Link(n.Id, n.Name, n.Description, n.OperationalStatus)).ToArray();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public Task<List<Adapter>> ReadAsync(CancellationToken token) => ReadAsync(false, token);
    public Task<List<Adapter>> PollAsync(CancellationToken token) => ReadAsync(true, token);

    private async Task<List<Adapter>> ReadAsync(bool allowCache, CancellationToken token)
    {
        int request = Interlocked.Increment(ref revision);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var requestToken = limit.Token;
        try
        {
            return await Task.Run(() =>
            {
                Link[]? signal = ChangeSignal();
                var previous = cache;
                if (allowCache && signal != null && previous != null &&
                    Environment.TickCount64 - previous.Timestamp < 15000 && signal.SequenceEqual(previous.Signal))
                    return previous.Adapters.ToList();

                if (request == Volatile.Read(ref revision)) cache = null;
                var adapters = Read(requestToken);
                requestToken.ThrowIfCancellationRequested();
                if (request == Volatile.Read(ref revision))
                    cache = signal == null || adapters.Count == 0 || adapters.Any(a => a.IncompleteInventory)
                        ? null : new(signal, adapters.ToList(), Environment.TickCount64);
                return adapters;
            }, requestToken).WaitAsync(requestToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            if (request == Volatile.Read(ref revision)) cache = null;
            throw new TimeoutException("Windows took too long to list network adapters. Refresh and try again.");
        }
        catch
        {
            if (request == Volatile.Read(ref revision)) cache = null;
            throw;
        }
    }

    internal static List<Adapter> Read(CancellationToken token = default) =>
        Scan(token).Select(d => d.Adapter).ToList();

    public async Task SetEnabledAsync(IReadOnlyCollection<Guid> ids, bool enabled, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ids.Count == 0) return;
        if (!IsAdministrator())
            throw new InvalidOperationException("Restart NetOn and accept the administrator prompt before switching internet access.");
        if (Interlocked.Exchange(ref writing, 1) != 0)
            throw new InvalidOperationException("Windows is still changing network connections. Refresh and try again.");

        Interlocked.Increment(ref revision);
        cache = null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        var requestToken = limit.Token;
        // A driver can block inside COM even after cancellation. Do not launch any further
        // changes until that call returns and the original worker has stopped.
        var worker = Task.Run(async () =>
        {
            try
            {
                // Keep the cross-session guard until a slow native call has actually
                // returned, even if the caller has already timed out.
                requestToken.ThrowIfCancellationRequested();
                EventWaitHandle.TryOpenExisting(SwitchScope, out var operation);
                using var guard = operation;
                var devices = Scan(requestToken);
                await SwitchAsync(ids, enabled, devices, Change, ReadAsync, requestToken).ConfigureAwait(false);
            }
            finally { Volatile.Write(ref writing, 0); }
        });
        try { await worker.WaitAsync(requestToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Windows took too long to change the adapters. Refresh before trying again.");
        }
    }

    internal static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static async Task SwitchAsync(IReadOnlyCollection<Guid> ids, bool enabled, IReadOnlyList<Device> devices,
        Action<Device, bool, CancellationToken> change, Func<CancellationToken, Task<List<Adapter>>> read,
        CancellationToken token, int attempts = 12)
    {
        var targets = ids.Distinct().ToArray();
        if (!enabled && devices.Any(d => d.Adapter.IncompleteInventory))
            throw new InvalidOperationException("Windows returned an incomplete adapter list. Refresh before switching off.");
        if (targets.Contains(Guid.Empty)) throw new InvalidOperationException("Invalid adapter identifier. Refresh and try again.");
        var failure = new Dictionary<Guid, string>();
        foreach (var id in targets)
        {
            token.ThrowIfCancellationRequested();
            var device = devices.FirstOrDefault(d => d.Adapter.Id == id);
            if (device == null)
            {
                failure[id] = "A network adapter is no longer available.";
                continue;
            }
            try { change(device, enabled, token); }
            catch (Exception ex) when (IsProviderError(ex)) { failure[id] = $"{device.Adapter.Name} — {ex.Message}"; }
        }

        // Re-enumeration can briefly remove a device or leave an old state after the
        // method returns. A missing, testing or unreadable row never proves OFF.
        var pending = targets;
        string? discoveryFailure = null;
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (attempt > 0) await Task.Delay(Math.Min(800, 150 * attempt), token).ConfigureAwait(false);
            try
            {
                var current = await read(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!enabled && current.Any(a => a.IncompleteInventory))
                    throw new InvalidOperationException("The adapter list is incomplete. Windows could not confirm OFF.");
                pending = targets.Where(id => !current.Any(a => a.Id == id && (enabled ? a.Enabled : a.Disabled))).ToArray();
                if (pending.Length == 0) return;
                discoveryFailure = null;
                if (pending.All(failure.ContainsKey) && attempt >= 1) break;
            }
            catch (Exception ex) when (IsProviderError(ex) || ex is IOException) { discoveryFailure = ex.Message; }
        }
        var messages = pending.Select(id => failure.GetValueOrDefault(id) ??
            $"{devices.FirstOrDefault(d => d.Adapter.Id == id)?.Adapter.Name ?? "Network adapter"} — state not confirmed.").ToList();
        if (discoveryFailure != null) messages.Add(discoveryFailure);
        throw new InvalidOperationException(pending.Length > 1
            ? $"Windows could not confirm the change for {pending.Length} adapters."
            : messages[0]);
    }
}
