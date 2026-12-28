using Voltura.NetOn;

internal static class StartupRecoveryChecks
{
    internal static void Run()
    {
        CheckStorage();
        CheckImportedSettings();
        CheckStartup();
        CheckInstances();
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }

    private static void CheckStorage()
    {
        Guid wifi = Guid.NewGuid(), wired = Guid.NewGuid();
        var damaged = AppSettings.Parse($$"""
            {"Theme":42,"VoiceId":{},"AdapterId":"broken","OnBackground":"green","MuteAllSounds":true,
             "RestoreAdapterIds":["{{wifi}}",null,"missing","{{wired}}","{{wifi}}"]}
            """);
        Check(damaged.MuteAllSounds && damaged.AdapterId is null && damaged.Theme == "System" &&
            damaged.OffRequested && damaged.RestoreAdapterIds.SequenceEqual([wifi, wired]),
            "malformed individual preferences and restore IDs leave valid adapter IDs available");
        Check(AppSettings.Parse("""{"RestoreAdapterIds":["broken"]}""").OffRequested &&
            AppSettings.Parse($$"""{"RestoreAdapterIds":["{{Guid.Empty}}"]}""").OffRequested &&
            AppSettings.Parse("""{"RestoreAdapterIds":null,"OffRequested":true}""").OffRequested,
            "a damaged pending restore is distinguishable from a new install");
        var unicode = AppSettings.Parse($$"""{"\ud800":"ignored","VoiceId":"\ud800","RestoreAdapterIds":["\ud800","{{wifi}}"]}""");
        Check(unicode.VoiceId is null && unicode.RestoreAdapterIds.SequenceEqual([wifi]),
            "an unpaired Unicode escape cannot crash startup or erase intact IDs");
        Check(Throws<DirectoryNotFoundException>(() => AppSettings.SettingsDirectory("")),
            "missing local application data never redirects elevated writes into the current directory");

        string directory = Directory.CreateTempSubdirectory("NetOn-startup-").FullName;
        string path = Path.Combine(directory, "preferences.json");
        string backup = path + ".bak";
        try
        {
            var settings = AppSettings.LoadFromDirectory(directory);
            Check(!settings.OffRequested, "an empty settings directory remains a new install");
            settings.SaveToDirectory(directory);
            Check(File.ReadAllText(backup) == File.ReadAllText(path), "first save creates a usable backup");
            var secondSession = AppSettings.LoadFromDirectory(directory);
            string initial = File.ReadAllText(path);
            using (var reading = AppSettings.OpenSettingsReader(path))
            {
                settings.RestoreAdapterIds = [wifi];
                settings.SaveToDirectory(directory);
                Check(reading.ReadToEnd() == initial && File.ReadAllText(path) != initial,
                    "a concurrent reader retains its complete snapshot without blocking OFF persistence");
            }
            Check(Throws<IOException>(() => secondSession.EnsureRecoveryCurrent()) &&
                Throws<IOException>(() => secondSession.SaveToDirectory(directory)),
                "a stale logon session cannot switch from or overwrite obsolete recovery data");

            AppSettings locked;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                locked = AppSettings.LoadFromDirectory(directory);
                settings.EnsureRecoveryCurrent();
            }
            locked.EnsureRecoveryCurrent();
            Check(locked.RestoreAdapterIds.SequenceEqual([wifi]), "a matching mirror survives a temporary startup lock");
            string original = File.ReadAllText(path);
            File.WriteAllText(backup, "{}");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                locked = AppSettings.LoadFromDirectory(directory);
            Check(Throws<IOException>(() => locked.SaveToDirectory(directory)),
                "a startup read failure cannot overwrite the original file after it unlocks");
            File.WriteAllText(backup, original);
            settings.RestoreAdapterIds = [wired];
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(Throws<IOException>(() => settings.SaveToDirectory(directory)),
                    "a primary file lock aborts the backup and primary transaction");
            Check(File.ReadAllText(backup) == original && File.ReadAllText(path) == original &&
                Directory.GetFiles(directory).Length == 2, "failed save retains both copies and removes temporary files");

            File.WriteAllText(path, "{}");
            Check(AppSettings.LoadFromDirectory(directory).RestoreAdapterIds.SequenceEqual([wifi]),
                "an empty JSON object cannot hide a valid recovery backup");
            File.WriteAllText(path, $$"""{"RestoreAdapterIds":["{{wifi}}"],"RestoreAdapterIds":["{{wired}}"]}""");
            Check(AppSettings.LoadFromDirectory(directory).RestoreAdapterIds.SequenceEqual([wifi]),
                "conflicting duplicate restore lists fall back instead of silently switching a different device");
            var truncated = System.Text.Json.Nodes.JsonNode.Parse(original)!.AsObject();
            truncated.Remove("RestoreAdapterIds");
            truncated.Remove("OffRequested");
            File.WriteAllText(path, truncated.ToJsonString());
            Check(AppSettings.LoadFromDirectory(directory).RestoreAdapterIds.SequenceEqual([wifi]),
                "missing recovery fields are reconstructed from the same save");
            truncated["RestoreAdapterIds"] = null;
            File.WriteAllText(path, truncated.ToJsonString());
            Check(AppSettings.LoadFromDirectory(directory).RestoreAdapterIds.SequenceEqual([wifi]),
                "a null versioned list with no pending marker recovers the matching mirror");
            truncated["OffRequested"] = false;
            File.WriteAllText(path, truncated.ToJsonString());
            var nullList = AppSettings.LoadFromDirectory(directory);
            Check(nullList.OffRequested && nullList.RestoreAdapterIds.SequenceEqual([wifi]),
                "a false flag cannot override a null versioned list and its exact mirror");
            File.WriteAllText(backup, initial);
            var mismatched = AppSettings.LoadFromDirectory(directory);
            Check(mismatched.OffRequested && mismatched.RestoreAdapterIds.Count == 0,
                "a null versioned list with an older mirror cannot authorize a blanket ON");
            File.WriteAllText(backup, original);
            File.WriteAllText(path, original.Replace(wifi.ToString(), "broken"));
            Check(AppSettings.LoadFromDirectory(directory).RestoreAdapterIds.SequenceEqual([wifi]),
                "a damaged restore list is repaired from a mirror of the same save");
            File.WriteAllText(backup, $$"""{"RestoreAdapterIds":["{{wired}}"]}""");
            var stale = AppSettings.LoadFromDirectory(directory);
            Check(stale.OffRequested && stale.RestoreAdapterIds.Count == 0,
                "an unrelated backup cannot expand the set of connections to restore");
            File.WriteAllText(backup, original);
            File.WriteAllText(path, "{");
            var recovery = AppSettings.LoadFromDirectory(directory);
            Check(recovery.OffRequested && recovery.RestoreAdapterIds.SequenceEqual([wifi]),
                "backup after OFF remembers the newly disabled adapters");
            recovery.SaveToDirectory(directory);
            File.WriteAllText(path, "{");
            recovery = AppSettings.LoadFromDirectory(directory);
            Check(recovery.RestoreAdapterIds.SequenceEqual([wifi]), "repair does not replace the only good backup with corrupt data");
            recovery.SaveToDirectory(directory);
            var staleOff = AppSettings.LoadFromDirectory(directory);
            recovery.RestoreAdapterIds.Clear();
            recovery.OffRequested = false;
            recovery.RecoverySavePending = true;
            recovery.MuteAllSounds = true;
            recovery.SaveToDirectory(directory);
            Check(!recovery.RecoveryClearPending && AppSettings.LoadFromDirectory(directory) is
                { MuteAllSounds: true, OffRequested: false, RecoverySavePending: false },
                "a later ordinary preference save also completes pending ON cleanup");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Check(Throws<IOException>(() => staleOff.EnsureRecoveryCurrent()),
                    "a primary lock cannot make cached OFF targets valid after another session finished ON");
            File.WriteAllText(path, "{");
            var restored = AppSettings.LoadFromDirectory(directory);
            Check(!restored.OffRequested && restored.RestoreAdapterIds.Count == 0,
                "backup after ON never resurrects an already completed restore");
            File.WriteAllText(backup, "{");
            var lost = AppSettings.LoadFromDirectory(directory);
            Check(lost.OffRequested && lost.RestoreAdapterIds.Count == 0,
                "two unreadable recovery files never turn into permission to enable every adapter");
        }
        finally
        {
            File.Delete(path);
            File.Delete(backup);
            Directory.Delete(directory);
        }
    }

    private static void CheckImportedSettings()
    {
        Guid wifi = Guid.NewGuid(), wired = Guid.NewGuid();
        var casing = AppSettings.Parse($$"""{"adapterId":"{{wired}}","restoreAdapterIds":["{{wifi}}"],"theme":" dark "}""");
        Check(casing.AdapterId == wired && casing.RestoreAdapterIds.SequenceEqual([wifi]) && casing.Theme == "Dark",
            "changed JSON key casing preserves recovery IDs and the selected theme");
        var formatted = AppSettings.Parse($$"""{"AdapterId":"{{wifi:B}}","RestoreAdapterIds":["{{wifi:B}}","{{wired:N}}","{{wifi:D}}"]}""");
        Check(formatted.AdapterId == wifi && formatted.RestoreAdapterIds.SequenceEqual([wifi, wired]),
            "valid Windows GUID spellings survive repairs and normalize to distinct typed IDs");
        var annotated = AppSettings.Parse($$"""{"RestoreAdapterIds": [/* Ethernet */ "{{wired}}",],}""");
        Check(annotated.RestoreAdapterIds.SequenceEqual([wired]), "a repaired list with comments or a trailing comma remains usable");
        var flags = AppSettings.Parse("""{"MuteAllSounds":"true","OffRequested":1}""");
        Check(flags.OffRequested && flags.MuteAllSounds && AppSettings.Parse("""{"OffRequested":"damaged"}""").OffRequested &&
            !AppSettings.Parse("""{"OffRequested":"false"}""").OffRequested,
            "a damaged pending-state marker cannot become permission for an unrestricted ON");
        string directory = Directory.CreateTempSubdirectory("NetOn-legacy-").FullName;
        string path = Path.Combine(directory, "settings.json");
        try
        {
            File.WriteAllText(path, $"\"{wifi:B}\"");
            Check(AppSettings.LoadFromDirectory(directory).AdapterId == wifi, "legacy adapter selection accepts the Windows braced GUID format");
        }
        finally { File.Delete(path); Directory.Delete(directory); }
    }

    private static void CheckStartup()
    {
        const string app = @"C:\NetOn\Voltura.NetOn.exe";
        const string host = @"C:\Program Files\dotnet\dotnet.exe";
        const string dll = @"C:\NetOn\Voltura.NetOn.dll";
        Check(!AppSettings.ReadStartWithWindows(() => "", app, dll) &&
            !AppSettings.ReadStartWithWindows(() => @"""C:\Old\Voltura.NetOn.exe""", app, dll) &&
            !AppSettings.ReadStartWithWindows(() => $"\"{host}\"", host, dll) &&
            AppSettings.ReadStartWithWindows(() => $"\"{app.ToLowerInvariant()}\"", app, dll) &&
            AppSettings.ReadStartWithWindows(() => app, app, dll) &&
            AppSettings.ReadStartWithWindows(() => $"\"{host}\" \"{dll}\"", host, dll),
            "Start with Windows recognizes the running copy and its required framework arguments");
        int writes = 0;
        Check(!AppSettings.ReadStartWithWindows(() => $"\"{app}\"", app, dll, blocked: () => true) &&
            Throws<InvalidOperationException>(() => AppSettings.UpdateStartup(true, () => null, _ => writes++, () => true)) && writes == 0,
            "a Windows policy disabling the per-user Run list cannot be mistaken for successful startup registration");
        Check(Throws<InvalidOperationException>(() => AppSettings.UpdateStartup(false, () => "another copy", _ => writes++, () => false)) && writes == 0,
            "disabling startup preserves a different entry that replaced ours while Settings was open");
        string? command = null;
        AppSettings.UpdateStartup(true, () => command, value => command = value, () => false);
        Check(AppSettings.ReadStartWithWindows(() => command), "fresh startup registration recognizes its own command");
        AppSettings.UpdateStartup(false, () => command, value => command = value, () => false);
        Check(command is null, "startup removal clears its own value");
        Check(Throws<InvalidOperationException>(() => AppLaunch.StartupCommand(null!, dll)) &&
            Throws<InvalidOperationException>(() => AppLaunch.Elevated(host, "")),
            "missing launch paths produce actionable errors instead of a broken command");
        Check(AppLaunch.Elevated(host, dll).WorkingDirectory == Path.GetDirectoryName(host),
            "elevation does not depend on the launching process's current working directory");
        Check(AppLaunch.StartupCommand(new string('a', 258), dll).Length == 260 &&
            Throws<InvalidOperationException>(() => AppLaunch.StartupCommand(new string('a', 259), dll)) &&
            Throws<InvalidOperationException>(() => AppLaunch.StartupCommand(host, new string('b', 235))),
            "the Windows Run limit counts quotes, spaces and framework arguments");
        Exception? error = null;
        Check(AppLaunch.Elevate(_ => null, ex => error = ex) != 0 && error is InvalidOperationException,
            "an elevation request that starts no process reports a failure");
        Check(AppLaunch.Elevate(_ => throw new System.Security.SecurityException(), ex => error = ex) != 0 &&
            error is System.Security.SecurityException, "a policy-denied launch returns a clear error");

        using var font = new Font("Segoe UI", 10);
        using var dialog = AppLaunch.CreateFailureForm(new IOException(@"C:\Hardware & Tools\A&B"), "Launch failure", font);
        _ = dialog.Handle;
        WindowFit.Constrain(dialog, new Rectangle(0, 0, 370, 220));
        var root = dialog.Controls.OfType<TableLayoutPanel>().Single();
        var body = root.Controls.OfType<Panel>().Single();
        var detail = body.Controls.OfType<Label>().Single();
        _ = body.Handle;
        _ = detail.Handle;
        dialog.PerformLayout();
        Check(!detail.UseMnemonic && detail.Text.EndsWith(@"Hardware & Tools\A&B", StringComparison.Ordinal),
            "launch diagnostics display literal ampersands in Windows paths");
        Check(dialog.Width <= 370 && dialog.Height <= 220 && detail.MaximumSize.Width > 0 &&
            detail.MaximumSize.Width <= body.ClientSize.Width, "startup error text reflows inside a constrained work area");
    }

    private static void CheckInstances()
    {
        string key = @"Local\NetOn.StartupChecks." + Guid.NewGuid().ToString("N");
        string exitName = key + ".Exit." + Environment.ProcessId;
        using (var collision = new Mutex(false, exitName))
        {
            Exception? error = null;
            int result = Voltura.NetOn.Program.RunSession(() =>
            {
                using var failed = new SingleInstance(key);
                return 0;
            }, ex => error = ex);
            Check(result != 0 && error is WaitHandleCannotBeOpenedException, "named-object startup failure is reported without a crash");
            Check(!Mutex.TryOpenExisting(key, out var mutex) && !EventWaitHandle.TryOpenExisting(key + ".Activate", out _),
                "failed single-instance initialization releases ownership and event handles");
            mutex?.Dispose();
        }
        using var primary = new SingleInstance(key);
        using var activated = new ManualResetEventSlim();
        using var closing = new ManualResetEventSlim();
        var other = new Thread(() =>
        {
            using var secondary = new SingleInstance(key);
            secondary.RequestActivation();
        });
        other.Start();
        other.Join();
        primary.Listen(activated.Set);
        primary.ListenForExit(closing.Set);
        using var exit = EventWaitHandle.OpenExisting(exitName);
        exit.Set();
        Check(primary.IsPrimary && activated.Wait(2000) && closing.Wait(2000),
            "early activation survives a short-lived second process and the installer can signal exit");

        string handoff = key + ".Handoff";
        using var ready = new ManualResetEventSlim();
        using var stop = new ManualResetEventSlim();
        using var reopened = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            using var departing = new SingleInstance(handoff);
            ready.Set();
            stop.Wait(5000);
        });
        owner.Start();
        Check(ready.Wait(5000), "the previous tray owns the test instance");
        using var replacement = new SingleInstance(handoff);
        stop.Set();
        owner.Join();
        replacement.RequestActivation();
        replacement.Listen(reopened.Set);
        Check(replacement.IsPrimary && reopened.Wait(2000),
            "a second launch takes over if the previous tray exits before activation");
    }
}
