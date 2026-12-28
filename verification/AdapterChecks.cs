using Voltura.NetOn;
using static Voltura.NetOn.WindowsAdapterProvider;

internal static class AdapterChecks
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }

    // Read-only, including the identity recheck used immediately before an adapter method.
    internal static void CheckLive()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var excluded = new HashSet<Guid>();
        var primary = Query(false, default, excluded);
        var secondary = Query(true, default);
        var all = Combine(() => primary, () => secondary, excluded);
        Console.WriteLine($"Scan {clock.ElapsedMilliseconds}ms, modern {primary.Count}, fallback {secondary.Count}, combined {all.Count}");
        foreach (var target in primary.Concat(secondary))
        {
            using var row = Open(target);
            var current = Refresh(row, target.Legacy);
            Check(current != null && current.Adapter.Id == target.Adapter.Id,
                $"{(target.Legacy ? "Win32" : "NetAdapter")} resolves {target.Adapter.Name} by exact object path");
        }
        foreach (var d in all)
            Console.WriteLine($"{d.Adapter.Id:D}\t{d.Adapter.Name}\t{d.Adapter.Status}\t{d.Adapter.AdminStatus}");
    }

    internal static async Task RunAsync()
    {
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        Adapter? Modern(int admin = 1, int oper = 1, int state = 2, int type = 6, bool hidden = false, bool filter = false,
            bool endpoint = false) => FromModern(id.ToString("B"), "WLAN", "Wireless", admin, oper, state, type, hidden, filter, endpoint);
        var up = Modern()!;
        var down = Modern(2, 6, 3)!;
        Check(down is { Disabled: true, Status: "Disabled" }, "PnP disabled survives NotPresent on Windows 11");
        Check(Modern(1, 1, 3) is { Disabled: true }, "PnP disabled wins over a stale operational state");
        Check(Modern(2, 6, 2) is null && Modern(2, 6, 0) is null, "removed adapters and obsolete radio profiles stay out");
        Check(Modern(1, 2) is { Enabled: true, Status: "Disconnected" }, "unplugging Ethernet does not administratively disable it");
        Check(Modern(type: 53) is { Enabled: true } && Modern(type: 243) != null && Modern(type: 244) != null,
            "visible VPN, mobile and virtual adapters do not depend on a hardware flag or type allow-list");
        Check(Modern(type: 24) == null && Modern(hidden: true) == null && Modern(filter: true) == null && Modern(endpoint: true) == null,
            "loopback, hidden infrastructure, filter drivers and endpoints are excluded");
        Check(Modern(3) is { Known: false, Status: "Testing" } && Modern(0) is { Known: false }, "testing and unavailable states never imply OFF");
        Check(Modern(1, 5)!.Status == "Dormant" && Modern(1, 7)!.Status == "Lower layer down", "driver link states retain useful distinctions");
        Check(FromModern("bad", "bad", "", 1, 1, 2, 6, false, false, false) == null &&
            FromModern(Guid.Empty.ToString(), "bad", "", 1, 1, 2, 6, false, false, false) == null, "invalid and zero GUIDs cannot become switch targets");
        Check(FromModern(id.ToString(), "  ", "Dock", 1, 1, 2, 6, false, false, false)?.Name == "Dock" &&
            FromModern(id.ToString(), null, null, 1, 1, 2, 6, false, false, false)!.Name.Contains(id.ToString()), "unnamed connections always have a readable label");
        Check(FromLegacy(id.ToString(), "Wi-Fi", "Wireless", 7, 0, false) is { Enabled: true }, "Win32 disconnected radio is still enabled");
        Check(FromLegacy(id.ToString(), "Ethernet", "Wired", 4, 22, false) is { Disabled: true } &&
            FromLegacy(id.ToString(), "Dock", "USB", 4, 24, false) == null, "Win32 distinguishes disabled from removed hardware");
        Check(FromLegacy(id.ToString(), null, "WAN Miniport", 2, 0, true) == null, "driver-only Win32 rows stay out");
        var first = new Device(up, "first");
        var spare = new Device(down with { Id = other, Name = "USB" }, "second", true);
        var twin = first with { Adapter = up with { Id = other, Name = "wlan" }, Path = "twin" };
        var paired = Combine(() => [first, twin], () => []);
        Check(paired.Select(d => d.Adapter.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).Count() == 2 &&
            paired.SequenceEqual(Combine(() => [twin, first], () => [])) &&
            paired.Select(d => d.Adapter.Id).ToHashSet().SetEquals([id, other]), "same-name adapters have unique, stable labels without changing identity");
        Check(Combine(() => [first], () => [first with { Adapter = down }, spare]).Select(d => d.Adapter).ToHashSet().SetEquals([up, spare.Adapter]),
            "the secondary provider fills omissions without duplicating or overriding a current modern entry");
        Check(Combine(() => throw new UnauthorizedAccessException(), () => [spare]).Single().Adapter is { IncompleteInventory: true, Disabled: true } &&
            Combine(() => [first], () => throw new System.Management.ManagementException()).Single() == first, "either provider can recover from failure of the other");
        Check(Combine(() => [], () => [spare]).Single().Adapter is { IncompleteInventory: true } fallback && fallback.Id == other,
            "an empty primary inventory still exposes legacy IDs without promising complete coverage");
        Check(Combine(() => [first], () => [spare], [other]).Single() == first,
            "a named legacy connection cannot reintroduce a hidden infrastructure GUID");
        var uncertain = first with { Adapter = Modern(0)! };
        var disabled = new Device(down, "verified", true);
        var connected = new Device(up, "connected", true);
        Check(Combine(() => [uncertain], () => [connected]).Single() == connected &&
            Combine(() => [uncertain with { Protected = true }], () => [connected]).Single().Protected,
            "a live legacy link resolves a missing admin value without overriding a protected device");
        Check(Combine(() => [uncertain], () => [disabled]).Single() == disabled &&
            Combine(() => [uncertain with { Protected = true }], () => [disabled]).Single().Protected,
            "conclusive PnP evidence fills an unknown admin state without bypassing a Windows lock");

        int calls = 0;
        foreach (Device? invalid in new Device?[] { null, spare, first with { Protected = true }, first with { Adapter = Modern(3)! } })
        {
            try { ValidateTarget(id, invalid, false, () => calls++); throw new Exception("Invalid target accepted"); }
            catch (InvalidOperationException) { }
        }
        ValidateTarget(id, first, true, () => calls++);
        Check(calls == 0, "missing, reused, protected, testing or already satisfied targets are never written");
        ValidateTarget(id, first, false, () => calls++);
        Check(calls == 1, "an identified and eligible change is executed once through the injected writer");
        var many = Enumerable.Range(0, 360).Select(i => new Device(up with { Id = Guid.NewGuid(), Name = $"Ethernet {i}" }, $"row {i}")).ToArray();
        var seen = new HashSet<Guid>();
        await NetworkAdapters.SwitchAsync(many.Select(d => d.Adapter.Id).ToArray(), false, many, (d, _, _) => seen.Add(d.Adapter.Id),
            _ => Task.FromResult(many.Select(d => d.Adapter with { AdminStatus = 2 }).ToList()), default);
        Check(seen.Count == many.Length, "large batches work without the encoded PowerShell command-line limit");

        int reads = 0;
        Task<List<Adapter>> Delayed(CancellationToken token) => ++reads switch
        {
            1 => throw new System.Management.ManagementException(),
            2 => Task.FromResult(new List<Adapter>()),
            _ => Task.FromResult(new List<Adapter> { down })
        };
        calls = 0;
        await NetworkAdapters.SwitchAsync([id, id], false, [first], (_, _, _) => calls++, Delayed, default);
        Check(calls == 1 && reads == 3, "confirmation tolerates a transient provider failure and re-enumeration gap without repeating a change");
        await NetworkAdapters.SwitchAsync([id], false, [first], (_, _, _) => throw new InvalidOperationException("driver warning"),
            _ => Task.FromResult(new List<Adapter> { down }), default);
        Check(true, "confirmed state takes precedence over a driver error");
        bool rejected = false;
        try
        {
            await NetworkAdapters.SwitchAsync([id], false, [first], (_, _, _) => { },
                _ => Task.FromResult(new List<Adapter> { Modern(3)! }), default, attempts: 1);
        }
        catch (InvalidOperationException ex) { rejected = ex.Message.Contains("WLAN"); }
        Check(rejected, "testing is never an OFF confirmation and failure identifies the connection");
        var second = spare with { Adapter = up with { Id = other, Name = "R&D's [Ethernet]" } };
        calls = 0;
        try
        {
            await NetworkAdapters.SwitchAsync([id, other], false, [first, second], (d, _, _) =>
            {
                calls++;
                if (d == first) throw new UnauthorizedAccessException("Access denied");
            }, _ => Task.FromResult(new List<Adapter> { up, spare.Adapter }), default, attempts: 1);
            throw new Exception("Partial failure not reported");
        }
        catch (InvalidOperationException ex)
        {
            Check(calls == 2 && ex.Message.Contains("Access denied") && ex.Message.Contains("WLAN") && !ex.Message.Contains("R&D"),
                "one failing target never prevents a second attempt, and errors name only unresolved adapters");
        }
        using var cancel = new CancellationTokenSource();
        calls = 0;
        try
        {
            await NetworkAdapters.SwitchAsync([id, other], false, [first, second], (_, _, _) => { calls++; cancel.Cancel(); },
                _ => throw new Exception("Post-cancel read"), cancel.Token);
            throw new Exception("Ignored cancellation");
        }
        catch (OperationCanceledException) { Check(calls == 1, "canceling stops the rest of the batch immediately"); }
    }
}
