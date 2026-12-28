using Voltura.NetOn;

internal static class SwitchRecoveryChecks
{
    internal static async Task RunAsync()
    {
        var wifi = new Adapter("Wi-Fi", Guid.NewGuid(), "Wireless", "Connected", 1);
        var wired = new Adapter("Ethernet", Guid.NewGuid(), "Dock", "Disconnected", 1);
        var spare = new Adapter("Spare", Guid.NewGuid(), "Previously disabled", "Disabled", 2);
        var unknown = wired with { AdminStatus = 3, Status = "Testing" };
        var failures = new List<string>();
        await Case("a partial Win32 list cannot authorize machine-wide OFF or a blanket ON", async () =>
        {
            var service = new Adapters(wifi with { IncompleteInventory = true });
            var settings = new AppSettings();
            await Refused(Switch(service, settings).SetEnabledAsync(false, default), "incomplete");
            service.Rows[0] = spare with { IncompleteInventory = true };
            await Refused(Switch(service, settings).SetEnabledAsync(true, default), "incomplete");
            Require(service.Calls == 0 && !settings.OffRequested);
            await Switch(service, Saved(spare)).SetEnabledAsync(true, default);
            Require(service.Calls == 1 && service.Rows[0].Enabled);
        });

        await Case("a slow driver cannot clear recovery while the previous OFF is still pending", async () =>
        {
            var service = new Adapters(wifi) { ChangePending = true };
            var settings = Saved(wifi);
            await Refused(Switch(service, settings).SetEnabledAsync(true, default), "still changing");
            Require(settings.RestoreAdapterIds.SequenceEqual([wifi.Id]) && service.Calls == 0);
        });
        await Case("a second Windows session cannot erase the first session's pending OFF", async () =>
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = new Adapters(wifi) { ChangeGate = gate.Task };
            string durable = "";
            var settings = new AppSettings();
            var original = new InternetSwitch(first, settings, () => durable = System.Text.Json.JsonSerializer.Serialize(settings));
            Task off = original.SetEnabledAsync(false, default);
            try
            {
                var second = new Adapters(wifi) { SwitchScope = first.SwitchScope };
                var reloaded = AppSettings.Parse(durable);
                var other = new InternetSwitch(second, reloaded, () => durable = System.Text.Json.JsonSerializer.Serialize(reloaded));
                await Refused(other.SetEnabledAsync(true, default), "still changing");
                Require(second.Calls == 0);
            }
            finally { gate.SetResult(); await off; }
            Require(!first.Rows[0].Enabled && AppSettings.Parse(durable).RestoreAdapterIds.SequenceEqual([wifi.Id]));
        });
        await Case("an unavailable switch guard reports a failure without persisting or changing devices", async () =>
        {
            var service = new Adapters(wifi);
            var settings = new AppSettings();
            using var collision = new Mutex(false, service.SwitchScope);
            await Refused(Switch(service, settings).SetEnabledAsync(false, default), "coordinate");
            Require(service.Calls == 0 && !settings.OffRequested);
        });
        await Case("a single missed inventory on resume does not consume scheduled OFF", async () =>
        {
            var clock = new ManualClock();
            var schedule = new NetworkSchedule(clock);
            schedule.Set(false, TimeSpan.FromMinutes(10));
            clock.Advance(TimeSpan.FromMinutes(11));
            var service = new Adapters(wifi);
            service.Read = () => { if (service.Reads == 1) throw new System.ComponentModel.Win32Exception(31); };
            await Switch(service, new()).SetEnabledAsync(schedule.TakeDue()!.Value, default);
            Require(service.Calls == 1 && !service.Rows[0].Enabled && schedule.TakeDue() == null);
        });
        await Case("a transient empty inventory before ON is retried once", async () =>
        {
            var service = new Adapters();
            service.Read = () => { if (service.Reads == 2) service.Rows = [Off(wifi)]; };
            await Switch(service, new()).SetEnabledAsync(true, default);
            Require(service.Calls == 1 && service.Reads == 3 && service.Rows[0].Enabled);
        });
        await Case("ON uses saved GUIDs when every disabled adapter has disappeared", async () =>
        {
            var service = new Adapters();
            service.Change = () => service.Rows = [wifi, spare];
            var settings = Saved(wifi);
            await Switch(service, settings).SetEnabledAsync(true, default);
            Require(service.Targets.SequenceEqual([wifi.Id]) && !settings.OffRequested);
        });
        await Case("ON can recover from a failed first read and still requires confirmation", async () =>
        {
            var service = new Adapters(Off(wifi), spare);
            service.Read = () => { if (service.Reads == 1) throw new System.ComponentModel.Win32Exception(31); };
            await Switch(service, Saved(wifi)).SetEnabledAsync(true, default);
            Require(service.Reads == 2 && service.Targets.SequenceEqual([wifi.Id]) && service.Rows[0].Enabled);
        });
        await Case("ON with no saved or visible adapters gives the correct action", async () =>
        {
            var service = new Adapters();
            await Refused(Switch(service, new()).SetEnabledAsync(true, default), "ON");
            Require(service.Calls == 0);
        });
        await Case("damaged OFF history cannot enable unrelated pre-disabled adapters", async () =>
        {
            var service = new Adapters(spare);
            var settings = new AppSettings { OffRequested = true, RestoreAdapterIds = [Guid.Empty] };
            await Refused(Switch(service, settings).SetEnabledAsync(true, default), "Windows");
            Require(service.Calls == 0 && settings.OffRequested);
        });
        await Case("ON skips connections restored manually before NetOn retries", async () =>
        {
            var service = new Adapters(wifi, Off(wired), spare);
            var settings = Saved(wifi, wired);
            await Switch(service, settings).SetEnabledAsync(true, default);
            Require(service.Targets.SequenceEqual([wired.Id]) && !settings.OffRequested);
        });
        await Case("already-completed recovery clears stale history without a helper", async () =>
        {
            var service = new Adapters(wifi, spare);
            var settings = Saved(wifi);
            int saves = 0;
            await new InternetSwitch(service, settings, () => saves++).SetEnabledAsync(true, default);
            Require(service.Calls == 0 && !settings.OffRequested && saves == 1);
        });
        await Case("partial ON records only unresolved GUIDs across restarts", async () =>
        {
            var service = new Adapters(Off(wifi), spare);
            var settings = Saved(wifi, wired);
            string saved = "";
            var controller = new InternetSwitch(service, settings, () => saved = System.Text.Json.JsonSerializer.Serialize(settings));
            await controller.SetEnabledAsync(true, default);
            Require(service.Targets.SequenceEqual([wifi.Id]));
            var reloaded = AppSettings.Parse(saved);
            Require(reloaded.RestoreAdapterIds.SequenceEqual([wired.Id]));
            // The user subsequently disabled Wi-Fi themselves and plugged the dock back in.
            service.Rows = [Off(wifi), Off(wired), spare];
            await Switch(service, reloaded).SetEnabledAsync(true, default);
            Require(service.Targets.SequenceEqual([wired.Id]) && !service.Rows[0].Enabled && !service.Rows[2].Enabled);
        });
        await Case("a closed virtual switch is retired after restart without losing an unplugged dock", async () =>
        {
            var vm = wired with { Id = Guid.NewGuid(), IsVirtual = true };
            var service = new Adapters(wifi, vm, wired, spare);
            var settings = new AppSettings();
            await Switch(service, settings).SetEnabledAsync(false, default);
            settings = AppSettings.Parse(System.Text.Json.JsonSerializer.Serialize(settings));
            service.Rows = [Off(wifi), spare];
            await Switch(service, settings).SetEnabledAsync(true, default);
            Require(service.Targets.SequenceEqual([wifi.Id]) && settings.RestoreAdapterIds.SequenceEqual([wired.Id]));
            Require(settings.VirtualRestoreIds.Count == 0 && service.Rows[1].Disabled);
        });
        await Case("partial helper failure preserves the cause and pending retry", async () =>
        {
            var service = new Adapters(Off(wifi), Off(wired), spare);
            var settings = Saved(wifi, wired);
            service.Change = () =>
            {
                service.Rows[0] = wifi;
                throw new InvalidOperationException("Dock unavailable");
            };
            await Refused(Switch(service, settings).SetEnabledAsync(true, default), "Dock unavailable");
            Require(settings.RestoreAdapterIds.SequenceEqual([wired.Id]) && settings.OffRequested);
        });
        await Case("a partial first ON remains retryable after one connection succeeds", async () =>
        {
            var service = new Adapters(Off(wifi), Off(wired));
            service.Change = () => service.Rows[0] = wifi;
            var settings = new AppSettings();
            var controller = Switch(service, settings);
            await Refused(controller.SetEnabledAsync(true, default), "ON");
            Require(settings.OffRequested && settings.RestoreAdapterIds.SequenceEqual([wired.Id]));
            service.Change = null;
            await controller.SetEnabledAsync(true, default);
            Require(service.Rows.All(a => a.Enabled) && !settings.OffRequested);
        });
        await Case("a lost verification read after first ON keeps the original targets", async () =>
        {
            var service = new Adapters(Off(wifi), Off(wired));
            service.Change = () => service.Rows[0] = wifi;
            service.Read = () => { if (service.Reads is 2 or 3) throw new IOException("Adapter query unavailable"); };
            var settings = new AppSettings();
            var controller = Switch(service, settings);
            try { await controller.SetEnabledAsync(true, default); }
            catch (IOException) { }
            Require(settings.RestoreAdapterIds.SequenceEqual([wifi.Id, wired.Id]));
            service.Change = null;
            await controller.SetEnabledAsync(true, default);
            Require(service.Targets.SequenceEqual([wired.Id]) && !settings.OffRequested);
        });
        await Case("one failed verification read cannot report a confirmed ON as a failure", async () =>
        {
            var service = new Adapters(Off(wifi));
            var settings = Saved(wifi);
            service.Read = () => { if (service.Reads == 2) throw new IOException("Re-enumerating"); };
            await Switch(service, settings).SetEnabledAsync(true, default);
            Require(service.Calls == 1 && !settings.OffRequested && service.Reads == 3);
        });
        await Case("a timeout is never multiplied by a second full inventory timeout", async () =>
        {
            var service = new Adapters(wifi) { Read = () => throw new TimeoutException() };
            try { await Switch(service, new()).SetEnabledAsync(false, default); }
            catch (TimeoutException) { }
            Require(service.Reads == 1 && service.Calls == 0);
        });
        await Case("a partial ON with a failed save keeps the exact retry in memory", async () =>
        {
            var service = new Adapters(Off(wifi), Off(wired), spare);
            var settings = Saved(wifi, wired);
            bool readOnly = true;
            var controller = new InternetSwitch(service, settings, () => { if (readOnly) throw new IOException("Read only"); });
            service.Change = () => service.Rows[0] = wifi;
            try { await controller.SetEnabledAsync(true, default); }
            catch (IOException) { }
            Require(settings.RestoreAdapterIds.SequenceEqual([wired.Id]) && settings.OffRequested);
            // A manual change to the already restored Wi-Fi must survive a retry.
            service.Rows[0] = Off(wifi);
            service.Change = null;
            readOnly = false;
            await controller.SetEnabledAsync(true, default);
            Require(service.Targets.SequenceEqual([wired.Id]) && !service.Rows[0].Enabled && !settings.OffRequested);
        });
        await Case("a completed ON retries its failed save without undoing later manual disables", async () =>
        {
            var service = new Adapters(Off(wifi), spare);
            var settings = Saved(wifi);
            int writes = 0;
            var controller = new InternetSwitch(service, settings, () => { if (++writes < 3) throw new IOException("Read only"); });
            try { await controller.SetEnabledAsync(true, default); }
            catch (IOException) { }
            Require(settings.RecoveryClearPending && service.Calls == 1 && service.Rows[0].Enabled);
            service.Rows[0] = Off(wifi);
            try { await controller.SetEnabledAsync(true, default); }
            catch (IOException) { }
            Require(settings.RecoveryClearPending && service.Calls == 1);
            await controller.SetEnabledAsync(true, default);
            Require(writes == 3 && !settings.RecoverySavePending && service.Calls == 1 && service.Rows.All(a => a.Disabled));
        });
        await Case("OFF after a locked ON save records only the currently enabled connections", async () =>
        {
            string directory = Directory.CreateTempSubdirectory("NetOn-clearing-").FullName;
            string path = Path.Combine(directory, "preferences.json");
            try
            {
                var service = new Adapters(Off(wifi), Off(wired), spare);
                var settings = Saved(wifi, wired);
                settings.SaveToDirectory(directory);
                var controller = new InternetSwitch(service, settings, () => settings.SaveToDirectory(directory));
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    try { await controller.SetEnabledAsync(true, default); }
                    catch (IOException) { }
                    Require(settings.RecoveryClearPending && service.Calls == 1 && service.Rows[0].Enabled && service.Rows[1].Enabled);
                    service.Rows[0] = Off(wifi);
                    try { await controller.SetEnabledAsync(false, default); }
                    catch (IOException) { }
                    Require(settings.RecoveryClearPending && service.Calls == 1 && service.Rows[1].Enabled);
                }
                await controller.SetEnabledAsync(false, default);
                var reloaded = AppSettings.LoadFromDirectory(directory);
                Require(!settings.RecoverySavePending && service.Targets.SequenceEqual([wired.Id]) &&
                    reloaded.RestoreAdapterIds.SequenceEqual([wired.Id]));
                await new InternetSwitch(service, reloaded, () => reloaded.SaveToDirectory(directory)).SetEnabledAsync(true, default);
                Require(service.Rows[0].Disabled && service.Rows[1].Enabled && service.Rows[2].Disabled);
            }
            finally
            {
                File.Delete(path);
                File.Delete(path + ".bak");
                Directory.Delete(directory);
            }
        });
        await Case("volatile ON retry data cannot authorize a subsequent OFF without a durable save", async () =>
        {
            var service = new Adapters(Off(wifi), Off(wired));
            var settings = new AppSettings();
            var controller = new InternetSwitch(service, settings, () => throw new IOException("Read only"));
            service.Change = () => service.Rows[0] = wifi;
            try { await controller.SetEnabledAsync(true, default); }
            catch (IOException) { }
            Require(settings.RestoreAdapterIds.SequenceEqual([wired.Id]));
            service.Rows = [Off(wifi), wired];
            service.Change = null;
            try { await controller.SetEnabledAsync(false, default); }
            catch (IOException) { }
            Require(service.Calls == 1 && service.Rows[1].Enabled);
        });
        await Case("failed verification does not hide a Windows switching error", async () =>
        {
            var service = new Adapters(Off(wifi));
            service.Change = () => throw new InvalidOperationException("Permission denied");
            service.Read = () => { if (service.Reads == 2) throw new IOException("Adapter query unavailable"); };
            var settings = Saved(wifi);
            await Refused(Switch(service, settings).SetEnabledAsync(true, default), "Permission denied");
            Require(settings.OffRequested);
        });
        await Case("an ON without OFF history does not require an unnecessary settings write", async () =>
        {
            var service = new Adapters(Off(wifi));
            await new InternetSwitch(service, new(), () => throw new IOException("Read only")).SetEnabledAsync(true, default);
            Require(service.Rows[0].Enabled);
        });
        await Case("a late confirmed change takes precedence over a helper timeout", async () =>
        {
            var service = new Adapters(Off(wifi));
            service.Change = () => { service.Rows[0] = wifi; throw new TimeoutException(); };
            var settings = Saved(wifi);
            await Switch(service, settings).SetEnabledAsync(true, default);
            Require(!settings.OffRequested && service.Reads == 2);
        });
        await Case("ON refuses obsolete IDs if a second Windows session changes them during discovery", async () =>
        {
            string directory = Directory.CreateTempSubdirectory("NetOn-switch-").FullName;
            try
            {
                var otherSession = Saved(wifi);
                otherSession.SaveToDirectory(directory);
                var settings = AppSettings.LoadFromDirectory(directory);
                var service = new Adapters(Off(wifi), Off(wired));
                service.Read = () =>
                {
                    if (service.Reads != 1) return;
                    otherSession.RestoreAdapterIds = [wired.Id];
                    otherSession.SaveToDirectory(directory);
                };
                var controller = new InternetSwitch(service, settings, () => settings.SaveToDirectory(directory));
                try { await controller.SetEnabledAsync(true, default); }
                catch (IOException) { }
                Require(service.Calls == 0 && AppSettings.LoadFromDirectory(directory).RestoreAdapterIds.SequenceEqual([wired.Id]));
            }
            finally
            {
                File.Delete(Path.Combine(directory, "preferences.json"));
                File.Delete(Path.Combine(directory, "preferences.json.bak"));
                Directory.Delete(directory);
            }
        });
        await Case("OFF cannot be confirmed by an unrelated disabled adapter after unplug", async () =>
        {
            var service = new Adapters(wifi, spare);
            service.Change = () => service.Rows = [spare];
            var settings = new AppSettings();
            await Refused(Switch(service, settings).SetEnabledAsync(false, default), "confirm");
            Require(settings.RestoreAdapterIds.SequenceEqual([wifi.Id]));
        });
        await Case("OFF reports an adapter plugged in during switching and leaves it for explicit retry", async () =>
        {
            var service = new Adapters(wifi, spare);
            service.Change = () => service.Rows = [Off(wifi), wired, spare];
            var settings = new AppSettings();
            var controller = Switch(service, settings);
            await Refused(controller.SetEnabledAsync(false, default), wired.Name);
            Require(service.Calls == 1 && service.Targets.SequenceEqual([wifi.Id]) && settings.RestoreAdapterIds.SequenceEqual([wifi.Id]));
            service.Change = null;
            await controller.SetEnabledAsync(false, default);
            Require(service.Targets.SequenceEqual([wired.Id]) && settings.RestoreAdapterIds.SequenceEqual([wifi.Id, wired.Id]));
        });
        await Case("OFF retry can use already persisted IDs if settings became read-only", async () =>
        {
            var service = new Adapters(wifi, wired, spare);
            var settings = new AppSettings();
            int writes = 0;
            var controller = new InternetSwitch(service, settings, () => { if (++writes > 1) throw new IOException("Disk full"); });
            service.Change = () => service.Rows[0] = Off(wifi);
            await Refused(controller.SetEnabledAsync(false, default), "still enabled");
            service.Change = null;
            await controller.SetEnabledAsync(false, default);
            Require(writes == 1 && service.Rows.All(a => !a.Enabled) && settings.RestoreAdapterIds.SequenceEqual([wifi.Id, wired.Id]));
        });
        await Case("cancellation during the recovery write rolls back only the unstarted OFF", async () =>
        {
            using var cancellation = new CancellationTokenSource();
            var service = new Adapters(wifi, Off(wired), spare);
            var settings = Saved(wired);
            string durable = "";
            var controller = new InternetSwitch(service, settings, () =>
            {
                durable = System.Text.Json.JsonSerializer.Serialize(settings);
                cancellation.Cancel();
            });
            try { await controller.SetEnabledAsync(false, cancellation.Token); }
            catch (OperationCanceledException) { }
            Require(service.Calls == 0 && settings.RestoreAdapterIds.SequenceEqual([wired.Id]) &&
                AppSettings.Parse(durable).RestoreAdapterIds.SequenceEqual([wired.Id]));
        });
        await Case("testing states alone do not count as already OFF", async () =>
        {
            var service = new Adapters(unknown, spare);
            await Refused(Switch(service, new()).SetEnabledAsync(false, default), "Refresh");
            Require(service.Calls == 0);
        });
        await Case("OFF confirmation rejects an unknown state after a driver change", async () =>
        {
            var service = new Adapters(wired, spare);
            service.Change = () => service.Rows = [unknown, spare];
            var settings = new AppSettings();
            await Refused(Switch(service, settings).SetEnabledAsync(false, default), "confirm");
            Require(settings.OffRequested);
        });
        await Case("unknown state never triggers a blanket ON", async () =>
        {
            var service = new Adapters(unknown, spare);
            await Refused(Switch(service, new()).SetEnabledAsync(true, default), "Refresh");
            Require(service.Calls == 0);
        });
        await Case("ON restores known disabled devices and leaves testing drivers pending", async () =>
        {
            var service = new Adapters(unknown, Off(wifi), spare);
            var settings = Saved(wired, wifi);
            await Refused(Switch(service, settings).SetEnabledAsync(true, default), "ON");
            Require(service.Targets.SequenceEqual([wifi.Id]) && settings.RestoreAdapterIds.SequenceEqual([wired.Id]));
        });
        await Case("cancellation during the final read never clears recovery", async () =>
        {
            using var cancellation = new CancellationTokenSource();
            var service = new Adapters(Off(wifi));
            service.Read = () => { if (service.Reads == 2) cancellation.Cancel(); };
            var settings = Saved(wifi);
            try { await Switch(service, settings).SetEnabledAsync(true, cancellation.Token); }
            catch (OperationCanceledException) when (settings.OffRequested) { return; }
            throw new Exception("Recovery was finalized after cancellation.");
        });
        await Case("an OFF retry includes hotplugged adapters without losing a missing device", async () =>
        {
            var service = new Adapters(wired, spare);
            var settings = Saved(wifi);
            await Switch(service, settings).SetEnabledAsync(false, default);
            Require(service.Targets.SequenceEqual([wired.Id]) && settings.RestoreAdapterIds.SequenceEqual([wifi.Id, wired.Id]));
        });
        await Case("OFF and ON preserve adapter identities across 56 initial state and unplug combinations", async () =>
        {
            Adapter[] devices = [wifi, wired, spare with { AdminStatus = 1, Status = "Connected" }];
            var replacement = Off(wired with { Id = Guid.NewGuid() });
            IEnumerable<Adapter> Selected(int mask) => devices.Where((_, i) => (mask & 1 << i) != 0);
            for (int initial = 1; initial < 8; initial++)
            for (int present = 0; present < 8; present++)
            {
                var service = new Adapters(devices.Select((a, i) => (initial & 1 << i) == 0 ? Off(a) : a).ToArray());
                var settings = new AppSettings();
                var controller = Switch(service, settings);
                await controller.SetEnabledAsync(false, default);
                Require(service.Rows.All(a => !a.Enabled));
                service.Rows = [.. Selected(present).Select(Off), replacement];
                if ((initial & present) == 0)
                    await Refused(controller.SetEnabledAsync(true, default), "ON");
                else await controller.SetEnabledAsync(true, default);
                Require(settings.RestoreAdapterIds.ToHashSet().SetEquals(Selected(initial & ~present).Select(a => a.Id)));
                Require(service.Rows.Where(a => a.Enabled).Select(a => a.Id).ToHashSet().SetEquals(Selected(initial & present).Select(a => a.Id)));
            }
        });

        if (failures.Count != 0) throw new Exception("Switch recovery failures: " + string.Join(", ", failures));

        async Task Case(string name, Func<Task> test)
        {
            try { await test(); Console.WriteLine("PASS: " + name); }
            catch (Exception ex) { failures.Add(name); Console.WriteLine($"FAIL: {name}: {ex.Message}"); }
        }
    }

    private static AppSettings Saved(params Adapter[] rows) => new() { OffRequested = true, RestoreAdapterIds = rows.Select(a => a.Id).ToList() };
    private static Adapter Off(Adapter row) => row with { AdminStatus = 2, Status = "Disabled" };
    private static InternetSwitch Switch(Adapters service, AppSettings settings) => new(service, settings, () => { });
    private static void Require(bool value) { if (!value) throw new Exception("Unexpected adapter or recovery state."); }
    private static async Task Refused(Task request, string expected)
    {
        try { await request; }
        catch (InvalidOperationException ex) when (ex.Message.Contains(expected, StringComparison.Ordinal)) { return; }
        throw new Exception("Request incorrectly reported success.");
    }

    private sealed class Adapters(params Adapter[] initial) : IAdapterService
    {
        public bool ChangePending { get; set; }
        public string SwitchScope { get; set; } = $@"Local\NetOn.ControllerChecks.{Guid.NewGuid():N}";
        internal Task? ChangeGate;
        internal List<Adapter> Rows = [.. initial];
        internal Action? Read, Change;
        internal int Calls, Reads;
        internal List<Guid> Targets = [];
        public Task<List<Adapter>> ReadAsync(CancellationToken token)
        {
            Reads++;
            Read?.Invoke();
            return Task.FromResult(Rows.ToList());
        }
        public async Task SetEnabledAsync(IReadOnlyCollection<Guid> ids, bool enabled, CancellationToken token)
        {
            Calls++;
            Targets = [.. ids];
            if (ChangeGate != null) await ChangeGate.WaitAsync(token);
            if (Change != null) Change();
            else Rows = Rows.Select(a => !ids.Contains(a.Id) ? a : enabled ? a with { AdminStatus = 1 } : Off(a)).ToList();
        }
    }
}
