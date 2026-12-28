using System.Management;
using System.Runtime.InteropServices;

namespace Voltura.NetOn;

// Windows' NetAdapter provider is also used by Get-NetAdapter. Query it directly so that
// PowerShell policies, module loading, localized text and command-line length do not affect switching.
internal static class WindowsAdapterProvider
{
    internal sealed record Device(Adapter Adapter, string Path, bool Legacy = false, bool Protected = false);
    private const string Standard = @"root\StandardCimv2";
    private const string Legacy = @"root\CIMV2";
    private const string ModernQuery = "SELECT * FROM MSFT_NetAdapter";
    private const string LegacyQuery = "SELECT * FROM Win32_NetworkAdapter WHERE NetConnectionID IS NOT NULL";

    internal static bool IsProviderError(Exception ex) =>
        ex is ManagementException or COMException or UnauthorizedAccessException or InvalidOperationException
            or System.Security.SecurityException or TimeoutException or System.ComponentModel.Win32Exception;

    internal static List<Device> Scan(CancellationToken token)
    {
        var excluded = new HashSet<Guid>();
        return Combine(() => Query(false, token, excluded), () => Query(true, token), excluded);
    }

    internal static List<Device> Combine(Func<List<Device>> modern, Func<List<Device>> legacy, HashSet<Guid>? excluded = null)
    {
        // Win32_NetworkAdapter can still see a disabled physical device after it disappears
        // from the modern provider. Use the same GUID for discovery, switching and recovery.
        List<Device> primary = [], secondary = [];
        Exception? firstFailure = null;
        try { primary = modern(); }
        catch (Exception ex) when (IsProviderError(ex)) { firstFailure = ex; }
        try { secondary = legacy(); }
        catch (Exception ex) when (IsProviderError(ex) && primary.Count > 0) { /* Primary inventory is usable. */ }
        catch (Exception ex) when (IsProviderError(ex)) { throw DiscoveryFailure(firstFailure ?? ex); }
        if (primary.Count == 0 && secondary.Count == 0 && firstFailure is not null) throw DiscoveryFailure(firstFailure);
        var devices = primary.Concat(secondary.Where(d => excluded?.Contains(d.Adapter.Id) != true))
            .GroupBy(d => d.Adapter.Id)
            .Select(group =>
            {
                var first = group.First();
                if (first.Protected || first.Adapter.AdminStatus != 0) return first;
                var fallback = group.FirstOrDefault(d => d.Legacy && (d.Adapter.Disabled ||
                    d.Adapter is { Enabled: true, Status: "Connected" }));
                return fallback is null ? first : fallback with { Adapter = fallback.Adapter with { IsVirtual = first.Adapter.IsVirtual } };
            })
            .OrderBy(d => d.Adapter.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(d => d.Adapter.Id).ToList();
        // Win32 alone can miss active software adapters. It is still useful for a
        // targeted ON, but cannot prove that the entire machine is switched off.
        if (primary.Count == 0)
        {
            for (int i = 0; i < devices.Count; i++)
                devices[i] = devices[i] with { Adapter = devices[i].Adapter with { IncompleteInventory = true } };
        }
        // A missing alias often falls back to the same hardware description on
        // two identical USB devices. Give the selector and error text stable labels.
        var labels = new HashSet<string>(devices.Select(d => d.Adapter.Name), StringComparer.CurrentCultureIgnoreCase);
        foreach (var group in devices.Select((d, index) => (d.Adapter, index))
            .GroupBy(item => item.Adapter.Name, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1))
        {
            foreach (var (adapter, index) in group)
            {
                string suffix = adapter.Id.ToString("N");
                string label = $"{adapter.Name} ({suffix[..8]})";
                if (!labels.Add(label))
                {
                    label = $"{adapter.Name} ({suffix})";
                    while (!labels.Add(label)) label += "*";
                }
                devices[index] = devices[index] with { Adapter = adapter with { Name = label } };
            }
        }
        return devices;
    }

    private static InvalidOperationException DiscoveryFailure(Exception error) =>
        new($"Windows could not list network adapters. Check Windows Management Instrumentation and refresh. {error.Message}", error);

    internal static List<Device> Query(bool legacy, CancellationToken token, HashSet<Guid>? excluded = null)
    {
        token.ThrowIfCancellationRequested();
        using var search = new ManagementObjectSearcher(legacy ? Legacy : Standard, legacy ? LegacyQuery : ModernQuery);
        // A named Win32 connection alone cannot override an explicit infrastructure flag.
        if (!legacy) search.Options.Context.Add("IncludeHidden", true);
        search.Options.Rewindable = false;
        search.Options.Timeout = TimeSpan.FromSeconds(5);
        using var rows = search.Get();
        var result = new List<Device>();
        foreach (ManagementObject row in rows)
        {
            using (row)
            {
                token.ThrowIfCancellationRequested();
                if (!legacy && (row["Hidden"] is true || row["IMFilter"] is true ||
                    row["EndPointInterface"] is true || row["InterfaceType"] is 24u))
                {
                    if (Guid.TryParse(row["InterfaceGuid"] as string, out var id)) excluded?.Add(id);
                    continue;
                }
                if (ReadDevice(row, legacy) is { } device) result.Add(device);
            }
        }
        return result;
    }

    // The WMI object is never kept alive across a refresh or an await.
    private static Device? ReadDevice(ManagementObject row, bool legacy)
    {
        string? Text(string name) => row[name] as string;
        int Number(string name) => row[name] switch
        {
            uint value when value <= int.MaxValue => (int)value, ushort value => value, byte value => value,
            int value => value, _ => 0
        };
        var adapter = legacy
            ? FromLegacy(Text("GUID"), Text("NetConnectionID"), Text("Name"), Number("NetConnectionStatus"),
                Number("ConfigManagerErrorCode"), row["NetEnabled"] as bool?)
            : FromModern(Text("InterfaceGuid"), Text("Name"), Text("InterfaceDescription"),
                Number("InterfaceAdminStatus"), Number("InterfaceOperationalStatus"), Number("State"),
                Number("InterfaceType"), row["Hidden"] is true, row["IMFilter"] is true, row["EndPointInterface"] is true);
        if (!legacy && adapter != null && row["Virtual"] is true) adapter = adapter with { IsVirtual = true };
        return adapter == null ? null : new Device(adapter, row.Path.RelativePath, legacy,
            !legacy && (row["AdminLocked"] is true || row["iSCSIInterface"] is true));
    }

    internal static Adapter? FromModern(string? guid, string? name, string? description, int admin, int operational,
        int pnpState, int type, bool hidden, bool filter, bool endpoint)
    {
        if (hidden || filter || endpoint || type == 24) return null;
        // A disabled PCI/USB adapter can report IF_OPER_STATUS.NotPresent (6). PnP State
        // Disabled (3) distinguishes it from a removed dock or an old Wi-Fi profile.
        if (pnpState == 3) admin = 2;
        else if (operational == 6) return null;
        return Create(guid, name, description, admin, operational);
    }

    internal static Adapter? FromLegacy(string? guid, string? name, string? description, int connection, int problem, bool? enabled)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        // NetEnabled is also false for a disconnected, administratively UP radio.
        if (problem == 22 || connection == 5) return Create(guid, name, description, 2, 2);
        if (connection == 4 || problem == 24) return null;
        int admin = problem != 0 || connection == 6 ? 0
            : enabled == true || connection is 1 or 2 or 3 or 7 or 8 or 9 or 10 or 11 or 12 ? 1 : 0;
        return Create(guid, name, description, admin, connection == 2 ? 1 : 2);
    }

    private static Adapter? Create(string? guid, string? alias, string? description, int admin, int operational)
    {
        if (!Guid.TryParse(guid, out Guid id) || id == Guid.Empty) return null;
        string name = !string.IsNullOrWhiteSpace(alias) ? alias.Trim()
            : !string.IsNullOrWhiteSpace(description) ? description.Trim() : $"Adapter {id:D}";
        string status = admin switch
        {
            2 => "Disabled", 3 => "Testing", 1 => operational switch
            {
                1 => "Connected", 3 => "Testing", 5 => "Dormant", 7 => "Lower layer down",
                2 => "Disconnected", _ => "Link status unknown"
            },
            _ => "Status unknown"
        };
        return new Adapter(name, id, description?.Trim() ?? "", status, admin);
    }

    internal static ManagementObject Open(Device target)
    {
        var scope = new ManagementScope(target.Legacy ? Legacy : Standard);
        return new ManagementObject(scope, new ManagementPath(target.Path),
            new ObjectGetOptions { Timeout = TimeSpan.FromSeconds(5) });
    }

    internal static Device? Refresh(ManagementObject row, bool legacy)
    {
        row.Get();
        return ReadDevice(row, legacy);
    }

    internal static void Change(Device target, bool enable, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var row = Open(target);
        // Win32 device indices are reusable. Never write using an old index, an alias,
        // or an object whose identity or eligibility has changed since enumeration.
        ValidateTarget(target.Adapter.Id, Refresh(row, target.Legacy), enable, () =>
        {
            token.ThrowIfCancellationRequested();
            using var result = row.InvokeMethod(enable ? "Enable" : "Disable", null,
                new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(20) });
            if (result?["ReturnValue"] is not uint code)
                throw new InvalidOperationException("Windows did not return an adapter result.");
            if (code != 0) throw new InvalidOperationException($"Windows returned error {code}.");
        });
    }

    internal static void ValidateTarget(Guid expected, Device? current, bool enable, Action change)
    {
        if (current is null || current.Adapter.Id != expected || expected == Guid.Empty)
            throw new InvalidOperationException("The adapter is no longer available. Refresh its status.");
        if (!current.Adapter.Known) throw new InvalidOperationException("Windows has not reported the adapter state.");
        if (current.Adapter.Enabled == enable) return;
        if (current.Protected) throw new InvalidOperationException("Windows has locked this adapter or uses it for storage.");
        change();
    }
}
