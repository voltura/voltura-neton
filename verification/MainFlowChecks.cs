using System.Reflection;
using Voltura.NetOn;

internal static class MainFlowChecks
{
    private static readonly Adapter Wifi = new("Wi-Fi", Guid.NewGuid(), "Wireless", "Connected", 1);
    private static readonly Adapter Dock = new("R&D dock", Guid.NewGuid(), "USB & Ethernet", "Connected", 1);
    private static readonly Adapter Spare = new("Spare", Guid.NewGuid(), "Unrelated adapter", "Disabled", 2);

    internal static async Task RunAsync()
    {
        await DiscoveryAsync();
        await RecoverAsync();
        var history = Settings();
        history.RestoreAdapterIds = Enumerable.Range(0, 9).Select(_ => Guid.NewGuid()).ToList();
        var live = new Adapters { Rows = [Wifi, Spare] };
        live.Change = () =>
        {
            live.Rows[0] = live.Enabled ? Wifi : Wifi with { AdminStatus = 2 };
            return Task.CompletedTask;
        };
        using var main = new MainForm(live, history, false);
        _ = main.Handle;
        await main.RefreshAsync();
        await main.ChangeAsync(false);
        Check(Find<SwitchGlyph>(main, "MainSwitch").State == false, "OFF with nine stale saved IDs shows Internet is off");
        await main.ChangeAsync(true);
        Check(Find<SwitchGlyph>(main, "MainSwitch").State == true && live.Ids.SequenceEqual([Wifi.Id]) &&
            Find<Label>(main, "ErrorMessage").Text.Length == 0 && !Find<Button>(main, "TurnOn").Enabled,
            "restoring Wi-Fi with nine missing IDs shows ON without errors or redundant retries");
        await RefreshRaceAsync();
        await ErrorsAsync();
        await LateCloseAsync();
        await PendingScheduleAsync();
        await CompactLayoutAsync();
        await ExternalIpAsync();
        await CopyRaceAsync();
        await AutomaticLookupAsync();
        await VoiceMenuAsync();
        Startup();
        Schedule();
    }

    private static void Check(bool success, string description)
    {
        if (!success) throw new Exception(description);
        Console.WriteLine("PASS: " + description);
    }

    private static T Find<T>(MainForm form, string name) where T : Control => (T)form.Controls.Find(name, true).Single();
    private static NotifyIcon Tray(MainForm form) =>
        (NotifyIcon)typeof(MainForm).GetField("tray", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
    private static ToolStripMenuItem Menu(ToolStrip strip, string name) =>
        strip.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == name);
    private static AppSettings Settings() => new() { MuteAllSounds = true, Theme = "Light" };

    private static async Task DiscoveryAsync()
    {
        bool open = false;
        int saves = 0;
        var service = new Adapters();
        var settings = Settings();
        settings.AdapterId = Dock.Id;
        using var form = new MainForm(service, settings, false, adapterListOpen: () => open, savePreferences: () => saves++);
        _ = form.Handle;
        var selector = Find<ComboBox>(form, "AdapterSelector");
        var status = Find<Label>(form, "NetworkStatus");
        var summary = Find<Label>(form, "NetworkSummary");
        var toggle = Find<SwitchGlyph>(form, "MainSwitch");
        await form.RefreshAsync();
        Check(status.Text == "No adapters found" && summary.Text.Contains("Windows Settings") && !toggle.Enabled,
            "an empty scan gives a concrete next step and never shows OFF or perpetual checking");
        Check(!selector.Enabled, "the empty adapter list cannot open or take keyboard focus");
        Check(status.LiveSetting == System.Windows.Forms.Automation.AutomationLiveSetting.Polite &&
            Find<Label>(form, "ErrorMessage").LiveSetting == System.Windows.Forms.Automation.AutomationLiveSetting.Assertive,
            "asynchronous status and error labels expose live regions to assistive technology");
        service.Rows = [Spare];
        await form.RefreshAsync();
        service.Rows.Add(Wifi);
        await form.RefreshAsync();
        Check(selector.SelectedItem as Adapter == Wifi, "a newly connected adapter supersedes an automatic disabled fallback");
        service.Rows = [];
        await form.RefreshAsync();
        service.Rows = [Spare, Wifi with { Status = "Disconnected" }];
        await form.RefreshAsync();
        Check(selector.SelectedItem is Adapter selected && selected.Id == Wifi.Id && settings.AdapterId == Dock.Id && saves == 0,
            "temporary fallback favors an enabled adapter without overwriting the user's saved choice");
        service.Rows.Add(Dock);
        await form.RefreshAsync();
        var details = Find<Label>(form, "AdapterDetails");
        Check(selector.SelectedItem as Adapter == Dock && !details.UseMnemonic && details.Text.Contains("R&D dock"),
            "reconnecting a dock restores its selection and shows literal ampersands");

        open = true;
        service.ReadError = new IOException("Unable to read R&D");
        await form.RefreshAsync();
        open = false;
        typeof(ComboBox).GetMethod("OnDropDownClosed", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(selector, [EventArgs.Empty]);
        Check(!toggle.Enabled && toggle.State is null && status.Text.Contains("unavailable") && !Find<Label>(form, "ErrorMessage").UseMnemonic,
            "closing the adapter dropdown after discovery fails cannot reauthorize a stale switch");
        service.ReadError = null;
        service.Rows = [Spare, Wifi with { AdminStatus = 0, Status = "Unknown" }];
        await form.RefreshAsync();
        Check(!toggle.Enabled && toggle.State is null && details.Text.Contains("1 unknown"),
            "an unknown administrative state counts as neither disabled nor safely switchable");
        service.Rows.Add(Dock);
        await form.RefreshAsync();
        Check(toggle.State == true && Find<Button>(form, "TurnOff").Enabled,
            "one positively enabled adapter still establishes ON alongside an unknown adapter");
        service.Rows = [Spare with { IncompleteInventory = true }];
        await form.RefreshAsync();
        Check(toggle.State == null && !toggle.Enabled && summary.Text.Contains("part of the adapter list") &&
            !Find<Button>(form, "TurnOff").Enabled, "a partial fallback cannot show OFF or offer a blanket change");
    }

    private static async Task RecoverAsync()
    {
        var settings = Settings();
        settings.RestoreAdapterIds = [Wifi.Id];
        var service = new Adapters();
        var clock = new ManualClock();
        service.Change = () =>
        {
            service.ReadError = null;
            service.Rows = [Wifi, Spare];
            return Task.CompletedTask;
        };
        using var form = new MainForm(service, settings, false, timeProvider: clock);
        _ = form.Handle;
        var toggle = Find<SwitchGlyph>(form, "MainSwitch");
        var internet = Menu(Tray(form).ContextMenuStrip!, "Internet");
        await form.RefreshAsync();
        Check(Find<Button>(form, "TurnOn").Enabled && !Find<Button>(form, "TurnOff").Enabled && toggle.Enabled
            && toggle.AccessibleName!.Contains("Restore") && internet.Enabled, "saved recovery stays available even when Windows hides every disabled adapter");
        service.Rows = [Spare];
        await form.RefreshAsync();
        Check(toggle.State == false, "missing historical IDs do not override the complete disabled inventory");
        service.Rows.Add(Dock);
        await form.RefreshAsync();
        Check(toggle.State == true && !Find<Button>(form, "TurnOn").Enabled &&
            !Find<Label>(form, "NetworkSummary").Text.Contains("unavailable"),
            "dormant recovery entries do not prompt a retry for an absent adapter");
        service.Rows = [];
        await form.RefreshAsync();
        internet.PerformClick();
        Check(service.Enabled && service.Ids.SequenceEqual([Wifi.Id]) && toggle.State == true && !settings.OffRequested,
            "tray recovery enables only the saved adapter and waits for confirmation");

        settings.RestoreAdapterIds = [Wifi.Id];
        settings.OffRequested = true;
        service.ReadError = new IOException("Driver unavailable");
        await form.RefreshAsync();
        form.ScheduleChange(true, TimeSpan.FromMinutes(10));
        Check(Find<Label>(form, "NetworkSummary").Text.Contains("Scheduled"), "a pending schedule is visible during a discovery outage");
        int calls = service.Changes;
        clock.Advance(TimeSpan.FromMinutes(10));
        await form.RunScheduledChangeAsync();
        await form.RunScheduledChangeAsync();
        Check(service.Changes == calls + 1 && service.Enabled && toggle.State == true,
            "scheduled ON can restore saved adapters through a failed read and executes only once");
    }

    private static async Task RefreshRaceAsync()
    {
        var service = new Adapters { Rows = [Wifi] };
        using var form = new MainForm(service, Settings(), false);
        _ = form.Handle;
        await form.RefreshAsync();
        var pending = new TaskCompletionSource<List<Adapter>>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken poll = default;
        service.Poll = token => { poll = token; return pending.Task; };
        var slow = form.RefreshAsync();
        service.Rows = [Spare];
        await form.RefreshAsync(clearErrors: true);
        Check(poll.IsCancellationRequested && service.ReadCount == 1 && Find<Button>(form, "TurnOn").Enabled,
            "manual refresh supersedes a pending automatic poll with a fresh provider scan");
        pending.SetResult([Wifi]);
        await slow;
        Check(!Find<Button>(form, "TurnOff").Enabled, "a late superseded poll cannot overwrite the manual scan");
        var manual = new TaskCompletionSource<List<Adapter>>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Read = _ => manual.Task;
        var refreshing = form.RefreshAsync(clearErrors: true);
        var refresh = Menu(Tray(form).ContextMenuStrip!, "Refresh status");
        Check(!refresh.Enabled && !Find<Button>(form, "Refresh").Enabled, "both refresh controls reflect a pending manual scan");
        await form.RefreshAsync(clearErrors: true);
        manual.SetResult([Spare]);
        await refreshing;
        service.Read = null;
        Check(service.ReadCount == 2 && refresh.Enabled && Find<Button>(form, "Refresh").Enabled,
            "multiple refresh clicks coalesce without stranding either control");

        pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        slow = form.RefreshAsync();
        service.Poll = null;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Change = () => gate.Task;
        Task change = form.ChangeAsync(true);
        var menu = Tray(form).ContextMenuStrip!;
        Check(!Menu(menu, "Refresh status").Enabled && Menu(menu, "Internet").AccessibleName!.Contains("Turning on")
            && Find<SwitchGlyph>(form, "MainSwitch").AccessibleName!.Contains("Turning on"),
            "pending switches disable tray refresh and report their current action to screen readers");
        service.Rows = [Spare with { AdminStatus = 1, Status = "Connected" }];
        gate.SetResult();
        await change;
        service.Rows = [Wifi];
        await form.RefreshAsync();
        Check(poll.IsCancellationRequested && Find<ComboBox>(form, "AdapterSelector").SelectedItem as Adapter == Wifi,
            "a stale pre-switch poll cannot block discovery after the switch");
        pending.SetException(new IOException("Old scan failed"));
        await slow;
        Check(Find<Label>(form, "ErrorMessage").Text.Length == 0, "a late failed poll does not poison current discovery");
    }

    private static async Task ErrorsAsync()
    {
        var service = new Adapters { Rows = [Wifi, Dock], Change = () => throw new IOException("Permission denied") };
        using var form = new MainForm(service, Settings(), false);
        _ = form.Handle;
        await form.RefreshAsync();
        await form.ChangeAsync(false);
        var error = Find<Label>(form, "ErrorMessage");
        string failed = error.Text;
        Check(failed.Contains("Permission denied") && Tray(form).Text.Contains("Change failed"), "tray reports a failed hidden switch and retains the underlying message");
        Find<ComboBox>(form, "AdapterSelector").SelectedIndex = 1;
        Check(error.Text == failed, "inspecting another adapter does not dismiss a switch error");
        service.ReadError = new IOException("Temporary outage");
        await form.RefreshAsync();
        Check(error.Text.Contains("Temporary outage") && error.Text.Contains(failed), "a discovery failure and a switch failure can coexist");
        service.ReadError = null;
        await form.RefreshAsync();
        Check(error.Text == failed, "recovery clears only the discovery error");
        await form.RefreshAsync(clearErrors: true);
        Check(error.Text.Length == 0 && !Tray(form).Text.Contains("Change failed"), "manual refresh dismisses the prior switch failure in both views");

        bool locked = true;
        using var saving = new MainForm(service, Settings(), false, savePreferences: () =>
        {
            if (locked) throw new IOException("Cannot save preferences");
        });
        _ = saving.Handle;
        await saving.RefreshAsync();
        var choices = Find<ComboBox>(saving, "AdapterSelector");
        var warning = Find<Label>(saving, "ErrorMessage");
        choices.SelectedIndex = 1;
        await saving.RefreshAsync(clearErrors: true);
        Check(warning.Text.Contains("Cannot save preferences"), "a network refresh cannot dismiss an unresolved settings write failure");
        locked = false;
        choices.SelectedIndex = 0;
        Check(warning.Text.Length == 0, "a successful preferences retry clears its own warning");
    }

    private static async Task LateCloseAsync()
    {
        var settings = Settings();
        var service = new Adapters { Rows = [Wifi] };
        var late = new TaskCompletionSource<List<Adapter>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int saves = 0;
        using var form = new MainForm(service, settings, false, savePreferences: () => saves++);
        _ = form.Handle;
        await form.RefreshAsync();
        service.Change = () =>
        {
            service.Read = _ => service.ReadCount == 2 ? Task.FromResult(service.Rows) : late.Task;
            throw new IOException("Adapter busy");
        };
        Task failed = form.ChangeAsync(false);
        Check(!failed.IsCompleted && Find<Label>(form, "ErrorMessage").Text.Contains("Adapter busy"),
            "a switch failure is visible before a slow follow-up read completes");
        int atExit = saves;
        form.ExitApp();
        late.SetResult([Dock]);
        await failed;
        Check(form.IsDisposed && atExit == saves && settings.AdapterId != Dock.Id,
            "a late post-failure read cannot touch controls or save a new adapter preference after Exit");
    }

    private static async Task PendingScheduleAsync()
    {
        var clock = new ManualClock();
        var service = new Adapters { Rows = [Wifi] };
        using var form = new MainForm(service, Settings(), false, timeProvider: clock);
        _ = form.Handle;
        await form.RefreshAsync();
        var poll = new TaskCompletionSource<List<Adapter>>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Poll = _ => poll.Task;
        Task waiting = form.RefreshAsync();
        form.ScheduleChange(false, TimeSpan.FromMinutes(10));
        clock.Advance(TimeSpan.FromMinutes(3));
        await form.TickAsync();
        var summary = Find<Label>(form, "NetworkSummary");
        Check(summary.Text.Contains("in 7 minutes") && Tray(form).Text.Contains("in 7 minutes"),
            "a pending provider read cannot freeze the main and tray countdowns");
        poll.SetResult([Wifi]);
        await waiting;
        service.Poll = null;
        service.ChangePending = true;
        clock.Advance(TimeSpan.FromMinutes(7));
        await form.TickAsync();
        Check(!Find<Button>(form, "TurnOff").Enabled && service.Changes == 0 && summary.Text.Contains("due now"),
            "a lingering driver write blocks new commands without consuming an overdue schedule");
        service.ChangePending = false;
        service.Change = () => { service.Rows = [Wifi with { AdminStatus = 2, Status = "Disabled" }]; return Task.CompletedTask; };
        await form.TickAsync();
        Check(service.Changes == 1 && !summary.Text.Contains("Scheduled"), "the schedule runs once the previous driver write finishes");

        var set = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Change = () => set.Task;
        form.ScheduleChange(false, TimeSpan.FromMinutes(10));
        var change = form.ChangeAsync(true);
        clock.Advance(TimeSpan.FromMinutes(1));
        await form.TickAsync();
        Check(!change.IsCompleted && summary.Text.Contains("in 9 minutes"), "a manual switch leaves the existing schedule visible and counting down");
        service.Rows = [Wifi];
        set.SetResult();
        await change;
    }

    private static async Task CompactLayoutAsync()
    {
        static void Prepare(Control control)
        {
            _ = control.Handle;
            control.PerformLayout();
            foreach (Control child in control.Controls) Prepare(child);
        }
        var service = new Adapters { Rows = [Wifi] };
        using var form = new MainForm(service, Settings(), false, _ => Task.FromResult("2001:abcd:ef12:abcd:ef12:abcd:ef12:1234"));
        _ = form.Handle;
        await form.RefreshAsync();
        await form.ReadExternalIpAsync();
        Prepare(form);
        var original = form.Size;
        var footer = Find<TableLayoutPanel>(form, "MainFooter");
        var area = new Rectangle(0, 0, form.DeviceDpi * 360 / 96, form.DeviceDpi * 420 / 96);
        WindowFit.Constrain(form, area);
        Prepare(form);
        var buttons = footer.Controls.Cast<Control>().ToArray();
        Check(area.Contains(form.Bounds) && buttons.All(c => footer.ClientRectangle.Contains(c.Bounds)
            && c.Width >= TextRenderer.MeasureText(c.Text, c.Font).Width && !buttons.Any(b => c != b && b.Bounds.IntersectsWith(c.Bounds))),
            "on a narrow desktop all four footer actions remain readable, distinct and inside the window");
        var label = Find<Label>(form, "NetworkStatus");
        Check(label.Parent!.ClientRectangle.Contains(label.Bounds) && label.Height >= label.GetPreferredSize(label.Size).Height,
            "the main status wraps instead of losing ON or OFF beyond a narrow window");
        var copy = Find<Button>(form, "CopyExternalIp");
        Check(copy.Parent!.ClientRectangle.Contains(copy.Bounds), "a long IPv6 address does not push Copy off a narrow screen");
        form.Size = original;
        Prepare(form);
        Check(footer.ColumnCount == 4 && footer.RowCount == 1 && buttons.All(c => c.Top == 0),
            "normal desktop width restores a compact single footer row");
        form.Location = new Point(SystemInformation.VirtualScreen.Right + 300, SystemInformation.VirtualScreen.Bottom + 300);
        form.FitToScreen();
        Check(Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(form.Location, new Size(form.Width, SystemInformation.CaptionHeight)))),
            "a window hidden on a disconnected monitor returns with its title bar reachable");
    }

    private static async Task ExternalIpAsync()
    {
        var service = new Adapters { Rows = [Wifi] };
        string value = "203.0.113.4";
        string copied = "";
        bool locked = true;
        TaskCompletionSource<string>? late = null;
        using var form = new MainForm(service, Settings(), false, _ => late?.Task ?? Task.FromResult(value),
            ip => { if (locked) throw new IOException("Clipboard busy"); copied = ip; });
        _ = form.Handle;
        var button = Find<Button>(form, "CopyExternalIp");
        var label = Find<Label>(form, "ExternalIp");
        var error = Find<Label>(form, "ErrorMessage");
        await form.RefreshAsync();
        await form.ReadExternalIpAsync();
        await form.CopyExternalIpAsync();
        Check(error.Text == "Clipboard busy", "clipboard errors are reported without crashing");
        locked = false;
        await form.CopyExternalIpAsync();
        Check(copied == value && error.Text.Length == 0, "successful clipboard retry clears the previous failure");
        service.Rows = [Wifi with { Status = "Disconnected" }];
        await form.RefreshAsync();
        Check(!button.Enabled && !label.Text.Contains(value), "a link change invalidates the displayed IP even when the adapter stays enabled");
        await form.ReadExternalIpAsync();
        service.ReadError = new IOException("Offline");
        await form.RefreshAsync();
        service.ReadError = null;
        await form.RefreshAsync();
        Check(!button.Enabled && !label.Text.Contains(value), "an earlier IP cannot reappear after failed discovery");

        late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = form.ReadExternalIpAsync();
        service.Rows = [Wifi];
        await form.RefreshAsync();
        var stale = late;
        late = null;
        value = "2001:db8:1234:5678:1234:5678:1234:5678";
        await form.ReadExternalIpAsync();
        stale.SetException(new IOException("Previous network unavailable"));
        await old;
        Check(label.Text.Contains(value) && button.Enabled, "an old lookup failure cannot block or erase a fresh address");
        form.ScheduleChange(false, TimeSpan.FromSeconds(20));
        Check(Tray(form).Text.Contains("less than a minute") && !Tray(form).Text.Contains("2001:db8"), "tray tooltips omit addresses that would be truncated");
        foreach (var malformed in new[] { "42", "0x01020304", "127.1", "0.0.0.0", "127.0.0.1", "::", "[2001:db8::1]:443" })
        {
            value = malformed;
            await form.ReadExternalIpAsync();
            if (button.Enabled) throw new Exception("Invalid external IP: " + value);
        }
        Check(true, "numeric shorthand, loopback and non-address responses are not offered for copying");
        var hosts = new List<string>();
        string ip = await MainForm.LookupExternalIpAsync(new Reply(request =>
        {
            hosts.Add(request.RequestUri!.Host);
            return hosts.Count == 1 ? throw new HttpRequestException(HttpRequestError.NameResolutionError) : "2001:db8::1";
        }), CancellationToken.None);
        Check(ip == "2001:db8::1" && hosts.SequenceEqual(["api.ipify.org", "api64.ipify.org"]),
            "IPv4-only lookup failure falls back to the same provider's dual-stack endpoint");
        bool rejected = false;
        try { await MainForm.LookupExternalIpAsync(new Reply(_ => new string(' ', 2048) + "203.0.113.8"), CancellationToken.None); }
        catch (HttpRequestException) { rejected = true; }
        Check(rejected, "oversized IP responses are rejected even if they end in an address");
    }

    private static async Task CopyRaceAsync()
    {
        var service = new Adapters { Rows = [Wifi] };
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0, copies = 0;
        using var form = new MainForm(service, Settings(), false,
            _ => ++reads == 1 ? pending.Task : Task.FromResult(reads == 3 ? "" : "203.0.113.8"), _ => copies++);
        _ = form.Handle;
        await form.RefreshAsync();
        var request = form.CopyExternalIpAsync();
        service.Rows = [Dock];
        await form.RefreshAsync();
        await form.ReadExternalIpAsync();
        pending.SetResult("203.0.113.1");
        await request;
        var error = Find<Label>(form, "ErrorMessage");
        Check(copies == 0 && error.Text.Length == 0, "a pending Copy from a prior connection cannot copy a replacement address or report an obsolete failure");
        await form.RefreshAsync(clearErrors: true);
        await form.CopyExternalIpAsync();
        Check(error.Text.Contains("unavailable"), "an unavailable address still reports the failed copy");
        await form.ReadExternalIpAsync();
        Check(Find<Button>(form, "CopyExternalIp").Enabled && error.Text.Length == 0, "a recovered lookup dismisses the previous address unavailable warning");
    }

    private static async Task AutomaticLookupAsync()
    {
        var clock = new ManualClock();
        int reads = 0;
        var service = new Adapters { Rows = [Wifi] };
        using var form = new MainForm(service, Settings(), true, _ => Task.FromResult("203.0.113." + ++reads),
            savePreferences: () => { }, timeProvider: clock, listVoices: () => []);
        _ = form.Handle;
        form.Start();
        Check(reads == 1, "synchronous startup discovery issues just one external IP lookup");
        clock.JumpClock(TimeSpan.FromDays(-1));
        clock.Advance(TimeSpan.FromMinutes(1));
        await form.RefreshAsync();
        Check(reads == 2, "moving the wall clock back cannot stall IP refresh");
        clock.Advance(TimeSpan.FromMinutes(1));
        Menu(Tray(form).ContextMenuStrip!, "Refresh status").PerformClick();
        Check(reads == 3, "a manual refresh coinciding with the timed IP refresh issues a single request");
    }

    private static async Task VoiceMenuAsync()
    {
        var settings = Settings();
        settings.VoiceId = "VOICE-X";
        int enumerations = 0;
        using var form = new MainForm(new Adapters { Rows = [Wifi] }, settings, false,
            listVoices: () => ++enumerations == 1 ? [] : [new Speech.VoiceChoice("voice-x", "T & K")]);
        _ = form.Handle;
        await form.RefreshAsync();
        Check(enumerations == 0 && Find<Button>(form, "TurnOff").Enabled, "adapter discovery does not wait on Windows speech enumeration");
        var menu = Menu(Menu(Tray(form).ContextMenuStrip!, "Settings").DropDown, "Voice");
        void Open() => typeof(MainForm).GetMethod("PopulateVoices", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, [menu, menu.DropDownItems[0]]);
        Open();
        Check(settings.VoiceId == "VOICE-X" && ((ToolStripMenuItem)menu.DropDownItems[0]).Checked, "temporary speech outages retain the preferred voice with a recorded fallback");
        Open();
        Open();
        Check(menu.DropDownItems.Count == 2 && ((ToolStripMenuItem)menu.DropDownItems[1]).Checked
            && !((ToolStripMenuItem)menu.DropDownItems[0]).Checked, "the tray picks up returning Windows voices without duplicate entries or case mismatch");
    }

    private static void Startup()
    {
        bool wrote = false, mismatch = false;
        try { MainForm.UpdateStartup(true, enabled => wrote = enabled, () => false); }
        catch (IOException) { mismatch = true; }
        Check(wrote && mismatch, "a rejected startup value cannot be announced as successfully applied");
    }

    private static void Schedule()
    {
        var clock = new ManualClock();
        var schedule = new NetworkSchedule(clock);
        schedule.Set(false, TimeSpan.FromMinutes(1));
        Check(schedule.Describe().Contains("in 1 minute (", StringComparison.Ordinal), "countdown uses singular for exactly one minute");
        schedule.Set(true, TimeSpan.FromHours(2));
        clock.Advance(TimeSpan.FromSeconds(1));
        Check(schedule.Describe().Contains("in 2h 0m"), "hour countdown does not drop an entire minute after one second");
    }

    private sealed class Reply(Func<HttpRequestMessage, string> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(reply(request)) });
    }

    private sealed class Adapters : IAdapterService
    {
        public List<Adapter> Rows = [];
        public Func<CancellationToken, Task<List<Adapter>>>? Poll;
        public Func<CancellationToken, Task<List<Adapter>>>? Read;
        public bool ChangePending { get; set; }
        public Func<Task>? Change;
        public IOException? ReadError;
        public int ReadCount, Changes;
        public bool Enabled;
        public List<Guid> Ids = [];
        private Task<List<Adapter>> Current() => ReadError is null ? Task.FromResult(Rows.ToList()) : throw ReadError;
        public Task<List<Adapter>> PollAsync(CancellationToken token) => Poll?.Invoke(token) ?? Current();
        public Task<List<Adapter>> ReadAsync(CancellationToken token) { ReadCount++; return Read?.Invoke(token) ?? Current(); }
        public Task SetEnabledAsync(IReadOnlyCollection<Guid> ids, bool enabled, CancellationToken token)
        {
            Enabled = enabled;
            Ids = ids.ToList();
            Changes++;
            return Change?.Invoke() ?? throw new Exception("Unexpected adapter change");
        }
    }
}
