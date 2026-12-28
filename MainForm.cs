using System.Net;
using System.Runtime.InteropServices;
using System.Windows.Forms.Automation;
namespace Voltura.NetOn;

internal sealed class MainForm : Form
{
    private readonly IAdapterService service;
    private readonly AppSettings preferences;
    private readonly InternetSwitch internetSwitch;
    private List<Adapter> snapshot = [];
    private readonly bool desktopFeatures;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Speech speech;
    private readonly Font menuFont = new("Segoe UI", 10);
    private readonly Panel body = new() { Name = "MainScroll", Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
    private readonly ThemedComboBox adapters = new() { Name = "AdapterSelector", SizeToContents = true, DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.None, Anchor = AnchorStyles.Left | AnchorStyles.Top, AccessibleName = "Network adapter" };
    private readonly TableLayoutPanel connectionDetails = new() { Name = "ConnectionDetails", AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
    private readonly ModernButton detailsToggle = new() { Name = "DetailsToggle", Text = "Show connection details", Symbol = ButtonSymbol.Expand, Quiet = true, Dock = DockStyle.Fill, Size = new Size(230, 44), MinimumSize = Size.Empty, Margin = new Padding(0, 9, 0, 0) };
    private readonly InsetRow statusRow = new() { Name = "StatusPanel", ColumnCount = 3, Padding = new Padding(14, 6, 16, 6) };
    private readonly TableLayoutPanel statusText = new() { AutoSize = true, ColumnCount = 1, RowCount = 2, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
    private int collapsedHeight, expandedHeight;
    private readonly Func<CancellationToken, Task<string>> externalIpLookup;
    private readonly Action<string> copyExternalIp;
    private readonly Func<bool> adapterListOpen;
    private readonly Action persistPreferences;
    private readonly Func<IReadOnlyList<Speech.VoiceChoice>> listVoices;
    private readonly TimeProvider clock;
    private readonly Label status = new() { Name = "NetworkStatus", LiveSetting = AutomationLiveSetting.Polite, AutoSize = true, Text = "Checking…", Font = new Font("Segoe UI", 19, FontStyle.Bold), Margin = Padding.Empty };
    private readonly SwitchGlyph stateGlyph = new() { Name = "MainSwitch", Anchor = AnchorStyles.None, Margin = Padding.Empty, Size = new Size(98, 91) };
    private readonly Label stateDescription = new() { Name = "NetworkSummary", UseMnemonic = false, AutoSize = true, Font = new Font("Segoe UI", 10.5f), Margin = new Padding(0, 2, 0, 0) };
    private readonly Label detail = new() { Name = "AdapterDetails", UseMnemonic = false, AutoSize = true, MaximumSize = new Size(420, 0), Font = new Font("Segoe UI", 9), ForeColor = AppTheme.Muted, Margin = new Padding(0, 10, 0, 7) };
    private readonly Label error = new() { Name = "ErrorMessage", LiveSetting = AutomationLiveSetting.Assertive, UseMnemonic = false, AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = AppTheme.Red, Font = new Font("Segoe UI", 9) };
    private readonly ModernButton turnOn = new() { Name = "TurnOn", Text = "Turn on", Accent = AppTheme.Green, Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), Height = 50 };
    private readonly ModernButton turnOff = new() { Name = "TurnOff", Text = "Turn off", Accent = AppTheme.Red, Font = new Font("Segoe UI", 11.5f, FontStyle.Bold), Height = 50 };
    private readonly ModernButton refresh = new() { Name = "Refresh", Text = "Refresh", Quiet = true, Symbol = ButtonSymbol.Refresh };
    private readonly Label externalIpLabel = new() { Name = "ExternalIp", AutoSize = true, UseMnemonic = false, Anchor = AnchorStyles.Left, Font = new Font("Segoe UI Semibold", 10), Margin = new Padding(0, 0, 6, 0) };
    private readonly CopyButton copyIpButton = new() { Name = "CopyExternalIp", Anchor = AnchorStyles.Right, Margin = Padding.Empty, Enabled = false };
    private readonly ToolTip hints = new();
    private SettingsForm? settingsWindow;
    private bool detailsExpanded;
    private const string IpUnavailable = "External IP is unavailable.";
    private string? discoveryError, changeError, preferenceError, startupError, copyError;
    private CancellationTokenSource? activeRead, activeIpRead;
    private long? lastIpAttempt;
    private readonly NotifyIcon tray;
    private readonly ToolStripMenuItem trayToggle = new("Internet");
    private Bitmap? menuSwitchImage;
    private bool? menuSwitchState;
    private bool menuSwitchRendered;
    private readonly NetworkSchedule schedule;
    private readonly ToolStripMenuItem scheduleSummary = new("No scheduled change") { Enabled = false };
    private readonly ToolStripMenuItem cancelSchedule = new("Cancel scheduled change") { Enabled = false };
    private readonly ToolStripMenuItem copyIp = new("Copy external IP");
    private readonly ToolStripMenuItem trayRefresh = new("Refresh status");
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 2000 };
    private readonly Icon onIcon, offIcon, unknownIcon;
    private Icon? customOn, customOff;
    private bool exiting, rebinding, showRequested, hasSnapshot, explicitRefresh, resourcesDisposed;
    private bool? pendingChange;
    private bool Changing => pendingChange.HasValue;
    private bool CanRestore => preferences.RestoreAdapterIds.Count > 0;
    private bool? AdapterState => !hasSnapshot || snapshot.Count == 0 || service.ChangePending || snapshot.Any(a => a.IncompleteInventory) ? null
        : snapshot.Any(a => a.Enabled) ? true
        : snapshot.All(a => a.Disabled) ? false : null;
    private bool? announcedState;
    private FormWindowState restoreState = FormWindowState.Normal;
    private string externalIp = "";
    private Adapter? Selected => adapters.SelectedItem is Adapter item ? snapshot.FirstOrDefault(a => a.Id == item.Id) : null;
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public MainForm(IAdapterService? service = null, AppSettings? settings = null, bool desktopFeatures = true, Func<CancellationToken, Task<string>>? externalIpLookup = null, Action<string>? copyExternalIp = null, Func<bool>? adapterListOpen = null, Action? savePreferences = null, TimeProvider? timeProvider = null, Func<IReadOnlyList<Speech.VoiceChoice>>? listVoices = null)
    {
        this.service = service ?? new NetworkAdapters();
        clock = timeProvider ?? TimeProvider.System;
        schedule = new NetworkSchedule(clock);
        this.listVoices = listVoices ?? (() => desktopFeatures ? Speech.ListVoices() : []);
        this.externalIpLookup = externalIpLookup ?? LookupExternalIpAsync;
        this.copyExternalIp = copyExternalIp ?? Clipboard.SetText;
        this.adapterListOpen = adapterListOpen ?? (() => adapters.DroppedDown);
        preferences = settings ?? AppSettings.Load();
        persistPreferences = savePreferences ?? (() => { if (desktopFeatures) preferences.Save(); });
        preferences.Normalize();
        stateGlyph.Preferences = preferences;
        AppTheme.Set(preferences.Theme);
        speech = new Speech(() => preferences.VoiceId);
        this.desktopFeatures = desktopFeatures;
        internetSwitch = new InternetSwitch(this.service, preferences, persistPreferences);
        onIcon = StatusIcons.Create(true, preferences);
        offIcon = StatusIcons.Create(false, preferences);
        unknownIcon = StatusIcons.Create(null, preferences);
        SuspendLayout();
        Text = "Voltura NetOn";
        Font = new Font("Segoe UI", 10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(552, 488);
        MinimumSize = new Size(504, 454);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = AppTheme.Paper;
        ForeColor = AppTheme.Ink;
        adapters.FlatStyle = FlatStyle.Flat;
        adapters.BackColor = AppTheme.Surface;
        adapters.ForeColor = AppTheme.Ink;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22, 14, 22, 20), ColumnCount = 1, RowCount = 3 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        var heading = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 0, 0, 9) };
        heading.Controls.Add(new Label { Text = "NetOn", AutoSize = true, Font = new Font("Segoe UI", 20, FontStyle.Bold), Margin = new Padding(0, 0, 9, 0) });
        heading.Controls.Add(new Label { Text = "by Voltura", AutoSize = true, Font = new Font("Segoe UI", 10), Margin = new Padding(0, 12, 0, 0) });
        heading.Paint += (_, e) => { using var pen = new Pen(AppTheme.Border); e.Graphics.DrawLine(pen, 0, heading.Height - 1, heading.Width, heading.Height - 1); };
        root.Controls.Add(heading, 0, 0);
        var content = new TableLayoutPanel { Dock = DockStyle.Top, Padding = new Padding(0, 6, 0, 0), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 7, Margin = Padding.Empty };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < content.RowCount; row++) content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 27));
        statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        statusText.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        statusText.Controls.Add(status, 0, 0);
        statusText.Controls.Add(stateDescription, 0, 1);
        statusRow.Controls.Add(stateGlyph, 0, 0);
        // A docked divider feeds its scaled height back into an auto-sized row.
        // Draw the rule inside the gap so it can never determine panel height.
        statusRow.Paint += (_, e) =>
        {
            int x = stateGlyph.Right + LogicalToDeviceUnits(10);
            int inset = LogicalToDeviceUnits(20);
            using var pen = new Pen(AppTheme.Border, Math.Max(1, DeviceDpi / 120f));
            e.Graphics.DrawLine(pen, x, inset, x, statusRow.Height - inset);
        };
        statusRow.Controls.Add(statusText, 2, 0);
        content.Controls.Add(statusRow, 0, 0);
        var buttons = new TableLayoutPanel { Name = "ToggleButtons", AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 14, 0, 14) };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        turnOn.Dock = turnOff.Dock = DockStyle.Fill;
        turnOn.Margin = new Padding(0, 0, 5, 0); turnOff.Margin = new Padding(5, 0, 0, 0);
        buttons.Controls.Add(turnOn, 0, 0); buttons.Controls.Add(turnOff, 1, 0);
        content.Controls.Add(buttons, 0, 1);
        var ipRow = new InsetRow { Name = "AddressPanel", Outlined = true, ColumnCount = 2, Padding = new Padding(14, 8, 9, 8) };
        ipRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ipRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ipRow.Controls.Add(externalIpLabel, 0, 0);
        ipRow.Controls.Add(copyIpButton, 1, 0);
        content.Controls.Add(ipRow, 0, 2);
        content.Controls.Add(detailsToggle, 0, 3);
        connectionDetails.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        connectionDetails.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        connectionDetails.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        adapters.Margin = Padding.Empty;
        connectionDetails.Controls.Add(adapters);
        connectionDetails.Controls.Add(detail);
        connectionDetails.Visible = false;
        connectionDetails.Margin = new Padding(0, 12, 0, 0);
        detailsToggle.Text = "Show connection details";
        detailsToggle.Click += (_, _) => SetConnectionDetails(!detailsExpanded);
        content.Controls.Add(connectionDetails, 0, 4);
        hints.SetToolTip(copyIpButton, "Copy external IP address");
        error.Margin = new Padding(0, 8, 0, 0);
        error.Visible = false;
        error.TextChanged += (_, _) => error.Visible = error.Text.Length > 0;
        content.Controls.Add(error, 0, 5);
        content.Controls.Add(new Label { Text = "Switches all network connections.", AutoSize = true, Font = new Font("Segoe UI", 9.5f), Margin = new Padding(0, 9, 0, 4) }, 0, 6);
        body.Controls.Add(content);
        root.Controls.Add(body, 0, 1);
        var footer = new TableLayoutPanel { Name = "MainFooter", Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 15, 0, 0), Font = new Font("Segoe UI", 9.5f) };
        root.Paint += (_, e) => { using var pen = new Pen(AppTheme.Border); e.Graphics.DrawLine(pen, footer.Left, body.Bottom, footer.Right, body.Bottom); };
        for (int i = 0; i < 4; i++) footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var hide = new ModernButton { Name = "HideToTray", Text = "Hide to tray", Symbol = ButtonSymbol.Tray, Quiet = true };
        var exit = new ModernButton { Name = "Exit", Text = "Exit NetOn", Symbol = ButtonSymbol.Exit, Quiet = true };
        var settingsButton = new ModernButton { Name = "Settings", Text = "Settings", Symbol = ButtonSymbol.Settings, Quiet = true };
        settingsButton.Click += (_, _) => ShowSettings();
        var footerButtons = new[] { refresh, hide, settingsButton, exit };
        for (int i = 0; i < footerButtons.Length; i++)
        {
            footerButtons[i].Dock = DockStyle.Fill;
            footerButtons[i].MinimumSize = Size.Empty;
            footerButtons[i].Margin = i == 3 ? Padding.Empty : new Padding(0, 0, 8, 0);
            footer.Controls.Add(footerButtons[i], i, 0);
        }
        footer.ClientSizeChanged += (_, _) => FitFooter(root, footer, footerButtons);
        footer.FontChanged += (_, _) => FitFooter(root, footer, footerButtons);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);
        var menu = new ContextMenuStrip { ShowItemToolTips = true };
        menu.Opening += (_, _) => ApplyTheme();
        var aboutMenuItem = new ToolStripMenuItem("About NetOn", null, (_, _) =>
        {
            Say("NetOn by Voltura AB");
            using var about = new AboutForm();
            about.ShowDialog(this);
        });
        menu.Items.Add("Open NetOn", null, (_, _) => ShowWindow());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(trayToggle);
        var scheduleMenu = new ToolStripMenuItem("Schedule");
        scheduleMenu.DropDownItems.Add(scheduleSummary);
        scheduleMenu.DropDownItems.Add(new ToolStripSeparator());
        foreach (bool enable in new[] { true, false })
        {
            var action = new ToolStripMenuItem($"Turn internet {(enable ? "on" : "off")} after");
            foreach (var option in NetworkSchedule.Options)
                action.DropDownItems.Add(option.Label, null, (_, _) => ScheduleChange(enable, option.Delay));
            scheduleMenu.DropDownItems.Add(action);
        }
        cancelSchedule.Click += (_, _) => { schedule.Cancel(); Render(); };
        scheduleMenu.DropDownItems.Add(new ToolStripSeparator());
        scheduleMenu.DropDownItems.Add(cancelSchedule);
        scheduleMenu.DropDownItems.Add(new ToolStripSeparator());
        scheduleMenu.DropDownItems.Add(new ToolStripMenuItem("Runs while NetOn is open") { Enabled = false });
        menu.Items.Add(scheduleMenu);
        menu.Items.Add(new ToolStripSeparator());
        var settingsMenu = new ToolStripMenuItem("Settings");
        var startup = new ToolStripMenuItem("Start with Windows") { Tag = "startup", Checked = desktopFeatures && AppSettings.StartWithWindows };
        startup.Click += (_, _) =>
        {
            if (!desktopFeatures) return;
            try
            {
                bool enabled = !startup.Checked;
                SetStartup(enabled);
                startup.Checked = enabled;
                settingsWindow?.SyncFromPreferences(enabled);
            }
            catch (Exception ex)
            {
                startupError = ex.Message;
                RenderErrors();
                PresentFailure("Could not change Start with Windows");
            }
        };
        settingsMenu.DropDownItems.Add(startup);
        var colors = new ToolStripMenuItem("Icon colors");
        colors.DropDownItems.Add("ON foreground", null, (_, _) => ChooseColor(true, true));
        colors.DropDownItems.Add("ON background", null, (_, _) => ChooseColor(true, false));
        colors.DropDownItems.Add("OFF foreground", null, (_, _) => ChooseColor(false, true));
        colors.DropDownItems.Add("OFF background", null, (_, _) => ChooseColor(false, false));
        colors.DropDownItems.Add("Reset colors", null, (_, _) =>
        {
            var defaults = new AppSettings();
            preferences.OnBackground = defaults.OnBackground; preferences.OnForeground = defaults.OnForeground;
            preferences.OffBackground = defaults.OffBackground; preferences.OffForeground = defaults.OffForeground;
            SavePreferences(); RebuildIcons(); Say("Colors reset");
        });
        settingsMenu.DropDownItems.Insert(0, new ToolStripMenuItem("Open settings…", null, (_, _) => ShowSettings()));
        settingsMenu.DropDownItems.Add(colors);
        var mute = new ToolStripMenuItem("Mute all sounds") { Tag = "mute", Checked = preferences.MuteAllSounds };
        mute.Click += (_, _) => { preferences.MuteAllSounds = !preferences.MuteAllSounds; mute.Checked = preferences.MuteAllSounds; if (desktopFeatures) speech.SetMuted(preferences.MuteAllSounds); SavePreferences(); };
        settingsMenu.DropDownItems.Add(mute);
        var voices = new ToolStripMenuItem("Voice");
        var defaultVoice = new ToolStripMenuItem("Recorded voice - English") { Tag = "voice:" + RecordedVoice.Id, Checked = preferences.VoiceId is null or RecordedVoice.Id };
        voices.DropDownItems.Add(defaultVoice);
        defaultVoice.Click += (_, _) =>
        {
            preferences.VoiceId = null;
            foreach (ToolStripMenuItem item in voices.DropDownItems) item.Checked = item == defaultVoice;
            SavePreferences(); Say("NetOn by Voltura AB");
        };
        // SAPI can be slow or temporarily unavailable. Never block adapter discovery on it.
        voices.DropDownOpening += (_, _) => PopulateVoices(voices, defaultVoice);
        settingsMenu.DropDownItems.Add(voices);
        var themeMenu = new ToolStripMenuItem("Appearance");
        foreach (string theme in new[] { "System", "Light", "Dark" })
        {
            var choice = new ToolStripMenuItem(theme == "System" ? "Follow Windows" : theme) { Tag = "theme:" + theme, Checked = preferences.Theme == theme };
            choice.Click += (_, _) =>
            {
                preferences.Theme = theme;
                foreach (ToolStripMenuItem option in themeMenu.DropDownItems) option.Checked = option == choice;
                SavePreferences(); ApplyTheme();
            };
            themeMenu.DropDownItems.Add(choice);
        }
        settingsMenu.DropDownItems.Add(themeMenu);
        menu.Items.Add(settingsMenu);
        trayRefresh.Click += RefreshStatus;
        menu.Items.Add(trayRefresh);
        menu.Items.Add(copyIp);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(aboutMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit NetOn", null, (_, _) => ExitApp());
        tray = new NotifyIcon { Icon = unknownIcon, Text = "NetOn — reading adapters", ContextMenuStrip = menu, Visible = desktopFeatures };
        tray.BalloonTipClicked += (_, _) => ShowWindow();
        tray.MouseClick += async (_, e) => { if (e.Button == MouseButtons.Left) await ToggleAsync(); };
        trayToggle.Click += async (_, _) => await ToggleAsync();
        copyIp.Click += async (_, _) => await CopyExternalIpAsync();
        copyIpButton.Click += async (_, _) => await CopyExternalIpAsync();
        stateGlyph.Click += async (_, _) => await ToggleAsync();
        turnOn.Click += async (_, _) => await ChangeAsync(true);
        turnOff.Click += async (_, _) => await ChangeAsync(false);
        refresh.Click += RefreshStatus;
        hide.Click += (_, _) => Hide();
        exit.Click += (_, _) => ExitApp();
        adapters.SelectedIndexChanged += (_, _) =>
        {
            if (rebinding || exiting || Selected is not { } selected || preferences.AdapterId == selected.Id) return;
            preferences.AdapterId = selected.Id;
            SavePreferences();
            Render();
        };
        adapters.DropDownClosed += (_, _) =>
        {
            if (!exiting && !Changing && hasSnapshot) { BindAdapters(); Render(); }
        };
        timer.Tick += async (_, _) => await TickAsync();
        FormClosing += (_, e) =>
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
        Render();
        ApplyTheme();
        ResumeLayout(true);
    }

    private void FitFooter(TableLayoutPanel root, TableLayoutPanel footer, ModernButton[] buttons)
    {
        if (!IsHandleCreated || exiting || footer.ClientSize.Width <= 0) return;
        int gap = LogicalToDeviceUnits(8);
        int width = buttons.Max(button => TextRenderer.MeasureText(button.Text, footer.Font).Width);
        int columns = footer.ClientSize.Width < 4 * (width + gap * 2) ? 2 : 4;
        if (footer.ColumnCount == columns) return;
        footer.SuspendLayout();
        try
        {
            footer.ColumnCount = columns;
            footer.RowCount = 4 / columns;
            footer.ColumnStyles.Clear();
            footer.RowStyles.Clear();
            for (int i = 0; i < columns; i++) footer.ColumnStyles.Add(new(SizeType.Percent, 100 / columns));
            for (int i = 0; i < footer.RowCount; i++) footer.RowStyles.Add(new(SizeType.Percent, 100 / footer.RowCount));
            for (int i = 0; i < buttons.Length; i++)
            {
                int column = i % columns, row = i / columns;
                footer.SetCellPosition(buttons[i], new(column, row));
                buttons[i].Margin = new Padding(0, 0, column < columns - 1 ? gap : 0, row < footer.RowCount - 1 ? gap : 0);
            }
            root.RowStyles[2].Height = LogicalToDeviceUnits(columns == 4 ? 58 : 108);
        }
        finally { footer.ResumeLayout(true); }
    }

    internal async Task TickAsync()
    {
        if (exiting) return;
        if (preferences.Theme == "System" && AppTheme.SystemThemeChanged) ApplyTheme();
        // Keep the countdown moving while a provider read or change is pending.
        else if (schedule.Due is not null) Render();
        await RunScheduledChangeAsync();
        await RefreshAsync();
    }

    // A faithful tray startup; the optional adapter window opens from the menu or a second launch.
    protected override void SetVisibleCore(bool value) => base.SetVisibleCore(value && showRequested);

    internal void Start()
    {
        if (exiting || timer.Enabled) return;
        if (desktopFeatures) speech.SetMuted(preferences.MuteAllSounds);
        _ = RefreshAsync();
        timer.Start();
    }

    private void PopulateVoices(ToolStripMenuItem voices, ToolStripMenuItem defaultVoice)
    {
        while (voices.DropDownItems.Count > 1)
        {
            var old = voices.DropDownItems[1];
            voices.DropDownItems.RemoveAt(1);
            old.Dispose();
        }
        defaultVoice.Checked = true;
        foreach (var choice in listVoices())
        {
            var item = new ToolStripMenuItem(choice.Name.Replace("&", "&&"))
            {
                Tag = "voice:" + choice.Id, ForeColor = AppTheme.Ink, Padding = defaultVoice.Padding,
                Checked = string.Equals(preferences.VoiceId, choice.Id, StringComparison.OrdinalIgnoreCase)
            };
            if (item.Checked) defaultVoice.Checked = false;
            item.Click += (_, _) =>
            {
                preferences.VoiceId = choice.Id;
                foreach (ToolStripMenuItem option in voices.DropDownItems) option.Checked = option == item;
                SavePreferences(); Say("NetOn by Voltura AB");
            };
            voices.DropDownItems.Add(item);
        }
    }

    public void RequestShow()
    {
        if (exiting || IsDisposed) return;
        try { BeginInvoke(() => { if (!exiting) ShowWindow(); }); }
        catch (InvalidOperationException) { }
    }
    public void RequestExit()
    {
        if (exiting || IsDisposed) return;
        try { BeginInvoke(ExitApp); } catch (InvalidOperationException) { }
    }

    internal void SetConnectionDetails(bool visible)
    {
        detailsExpanded = visible;
        // Grow before showing the rows and hide them before shrinking. Otherwise
        // AutoScroll briefly creates a native scrollbar in the collapsed viewport.
        if (visible && WindowState == FormWindowState.Normal && ClientSize.Height < LogicalToDeviceUnits(604))
        {
            var screen = Screen.FromControl(this).WorkingArea;
            collapsedHeight = Height;
            int height = Math.Min(screen.Height, Height + LogicalToDeviceUnits(604) - ClientSize.Height);
            int top = Top + height > screen.Bottom ? Math.Max(screen.Top, screen.Bottom - height) : Top;
            SetBounds(Left, top, Width, height, BoundsSpecified.Y | BoundsSpecified.Height);
            expandedHeight = Height;
        }
        connectionDetails.Visible = visible;
        detailsToggle.Symbol = visible ? ButtonSymbol.Collapse : ButtonSymbol.Expand;
        detailsToggle.Text = visible ? "Hide connection details" : "Show connection details";
        detailsToggle.AccessibleDescription = visible ? "Connection details expanded" : "Connection details collapsed";
        if (!visible)
        {
            // Undo automatic growth only. Preserve any size the user chose.
            if (WindowState == FormWindowState.Normal && Height == expandedHeight && collapsedHeight > 0) Height = collapsedHeight;
            collapsedHeight = expandedHeight = 0;
        }
        if (visible) body.ScrollControlIntoView(connectionDetails.Height <= body.ClientSize.Height ? connectionDetails : adapters);
    }

    internal void ShowWindow()
    {
        if (exiting || IsDisposed) return;
        if (OwnedForms.FirstOrDefault(form => form.Modal && form.Visible) is { } dialog) { dialog.Activate(); return; }
        bool reopening = !Visible || WindowState == FormWindowState.Minimized;
        if (!Visible) SetConnectionDetails(false);
        showRequested = true;
        Show();
        RestoreIfMinimized();
        FitToScreen();
        if (reopening && error.Text.Length > 0) body.ScrollControlIntoView(error);
        Activate();
    }

    internal void FitToScreen()
    {
        if (WindowState != FormWindowState.Normal) return;
        var area = Screen.FromControl(this).WorkingArea;
        WindowFit.Constrain(this, area);
        // A monitor can be disconnected while NetOn is hidden in the tray.
        var caption = new Rectangle(Left, Top, Width, SystemInformation.CaptionHeight);
        if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(caption)))
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
    }

    internal void RestoreIfMinimized()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = restoreState;
        else restoreState = WindowState;
    }

    protected override void OnResize(EventArgs e)
    {
        if (WindowState != FormWindowState.Minimized) restoreState = WindowState;
        base.OnResize(e);
    }

    private async void RefreshStatus(object? sender, EventArgs e) => await RefreshAsync(clearErrors: true);

    internal async Task RefreshAsync(bool clearErrors = false)
    {
        if (Changing || exiting || explicitRefresh || (activeRead is not null && !clearErrors)) return;
        // A manual refresh supersedes a poll that may have started before a device change.
        var previous = activeRead;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        activeRead = request;
        explicitRefresh = clearErrors;
        if (explicitRefresh) refresh.Enabled = trayRefresh.Enabled = false;
        previous?.Cancel();
        try
        {
            var found = clearErrors ? await service.ReadAsync(request.Token) : await service.PollAsync(request.Token);
            if (request.IsCancellationRequested || exiting) return;
            if (clearErrors)
            {
                // A network refresh does not retry pending preference or startup writes.
                changeError = null;
                InvalidateExternalIp();
            }
            ApplySnapshot(found);
            Render();
            if (desktopFeatures && (lastIpAttempt is null || clock.GetElapsedTime(lastIpAttempt.Value) >= TimeSpan.FromMinutes(1)))
                _ = ReadExternalIpAsync();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested || exiting) return;
            DiscoveryFailed(ex);
            Render();
        }
        finally
        {
            if (activeRead == request)
            {
                activeRead = null;
                explicitRefresh = false;
                if (!exiting) refresh.Enabled = trayRefresh.Enabled = !Changing;
            }
        }
    }

    private void DiscoveryFailed(Exception ex)
    {
        hasSnapshot = false;
        discoveryError = ex.Message;
        InvalidateExternalIp();
    }

    private void ApplySnapshot(List<Adapter> found)
    {
        // Link state can change without an administrative change, for example after Wi-Fi reconnects.
        static IEnumerable<(Guid Id, string Status)> Links(List<Adapter> rows) =>
            rows.Where(a => a.Enabled).Select(a => (a.Id, a.Status)).OrderBy(link => link.Id);
        if (found.Any(a => a.IncompleteInventory) || !Links(snapshot).SequenceEqual(Links(found))) InvalidateExternalIp();
        snapshot = found;
        hasSnapshot = true;
        discoveryError = null;
        if (!adapterListOpen()) BindAdapters();
    }

    private void BindAdapters()
    {
        // A temporary fallback (such as an unplugged dock) must not overwrite the user's choice.
        if (adapters.Items.Cast<Adapter>().SequenceEqual(snapshot)) return;
        var desired = snapshot.FirstOrDefault(a => a.Id == preferences.AdapterId)
            ?? snapshot.FirstOrDefault(a => a.Enabled && a.Status == "Connected")
            ?? snapshot.FirstOrDefault(a => a.Enabled) ?? Selected ?? snapshot.FirstOrDefault();
        rebinding = true;
        adapters.BeginUpdate();
        try
        {
            adapters.Items.Clear();
            adapters.Items.AddRange(snapshot.Cast<object>().ToArray());
            adapters.SelectedItem = desired;
        }
        finally { adapters.EndUpdate(); rebinding = false; }
        adapters.Parent?.PerformLayout();
    }

    private async Task ToggleAsync()
    {
        if (Changing || exiting || service.ChangePending) return;
        if (!AdapterState.HasValue && !CanRestore) { ShowWindow(); return; }
        await ChangeAsync(AdapterState != true);
    }

    private bool CanChange(bool enable) => !Changing && !exiting && !service.ChangePending && (AdapterState.HasValue || (enable && CanRestore));

    internal async Task ChangeAsync(bool enable)
    {
        if (!CanChange(enable)) return;
        pendingChange = enable;
        var previous = activeRead;
        activeRead = null;
        explicitRefresh = false;
        previous?.Cancel();
        InvalidateExternalIp();
        changeError = null;
        Render();
        try
        {
            var found = await internetSwitch.SetEnabledAsync(enable, lifetime.Token);
            if (!exiting) ApplySnapshot(found);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (exiting) return;
            bool retrySave = enable && preferences.RecoveryClearPending;
            changeError = retrySave ? $"Windows restored the connections. NetOn could not save the update. Choose Retry save to try again.\n{ex.Message}" : ex.Message;
            RenderErrors();
            PresentFailure(retrySave ? "Could not save the restored connections" : enable ? "Could not turn internet on" : "Could not turn internet off");
            try
            {
                var current = await service.ReadAsync(lifetime.Token);
                if (!exiting) ApplySnapshot(current);
            }
            catch (Exception readError) { if (!exiting) DiscoveryFailed(readError); }
        }
        finally
        {
            pendingChange = null;
            if (!exiting)
            {
                Render();
                if (desktopFeatures) _ = ReadExternalIpAsync();
            }
        }
    }

    internal void ScheduleChange(bool enable, TimeSpan delay)
    {
        if (exiting) return;
        schedule.Set(enable, delay);
        Render();
    }

    internal async Task RunScheduledChangeAsync()
    {
        if (CanChange(schedule.Enabled) && schedule.TakeDue() is bool enable) await ChangeAsync(enable);
    }

    private void Render()
    {
        if (exiting) return;
        RenderErrors();
        scheduleSummary.Text = schedule.Describe();
        cancelSchedule.Enabled = schedule.Due is not null;
        bool? state = AdapterState;
        Color backdrop = AppTheme.StatusBackground(Changing ? null : state);
        statusRow.BackColor = statusText.BackColor = stateGlyph.BackColor = status.BackColor = stateDescription.BackColor = backdrop;
        stateDescription.ForeColor = AppTheme.Ink;
        bool busy = service.ChangePending;
        bool canToggle = !Changing && !busy && (state.HasValue || CanRestore);
        stateGlyph.Enabled = trayToggle.Enabled = canToggle;
        adapters.Enabled = !Changing && adapters.Items.Count > 0;
        adapters.EmptyText = !hasSnapshot ? "Status unavailable" : "No adapters found";
        refresh.Enabled = trayRefresh.Enabled = !Changing && !explicitRefresh;
        externalIpLabel.Text = "External IP: " + (Changing || state is null ? "unavailable" : state == false ? "unavailable while off" :
            externalIp.Length > 0 ? externalIp : activeIpRead is not null ? "checking…" : "unavailable");
        copyIpButton.Enabled = !Changing && state == true && externalIp.Length > 0;
        copyIp.Enabled = !Changing && state == true && activeIpRead is null;
        bool retrySave = state == true && preferences.RecoveryClearPending;
        // A saved identity may belong to a closed VM or an unplugged dock.
        // Offer recovery when the adapter is back, not while it is absent.
        bool restoring = state == true && snapshot.Any(a => preferences.RestoreAdapterIds.Contains(a.Id));
        bool hasDisabledTarget = restoring && snapshot.Any(a => a.Disabled && preferences.RestoreAdapterIds.Contains(a.Id));
        bool unavailable = restoring && snapshot.Any(a => !a.Known && preferences.RestoreAdapterIds.Contains(a.Id));
        turnOn.Enabled = !Changing && !busy && (state == false || restoring || (state is null && CanRestore) || retrySave);
        string action = retrySave ? "Retry save" : !restoring ? "Turn on" :
            hasDisabledTarget ? "Restore adapters" : unavailable ? "Retry restore" : "Finish restore";
        if (!Equals(turnOn.Tag, action))
        {
            turnOn.Tag = action;
            turnOn.Quiet = restoring || retrySave;
            turnOn.Text = action;
            hints.SetToolTip(turnOn, retrySave ? "Save the restored connections again" :
                !restoring ? "Turn internet access on" : hasDisabledTarget ? "Restore previously enabled adapters" :
                unavailable ? "Check for the missing adapters and retry recovery" : "Clear the completed recovery record");
        }
        turnOff.Enabled = !Changing && state == true;
        UpdateMenuSwitch(Changing ? null : state);
        string scheduled = schedule.Due is null ? "" : "\nScheduled: " + scheduleSummary.Text;
        var icon = (Changing ? null : state) switch { true => customOn ?? onIcon, false => customOff ?? offIcon, null => unknownIcon };
        if (tray.Icon != icon) tray.Icon = icon;
        if (Icon != icon) Icon = icon;
        if (pendingChange is bool enabling)
        {
            status.Text = enabling ? "Turning on…" : "Turning off…";
            status.ForeColor = AppTheme.Muted;
            stateGlyph.State = null;
            stateDescription.Text = (enabling ? "Enabling network adapters…" : "Disabling network adapters…") + scheduled;
            stateGlyph.AccessibleName = trayToggle.AccessibleName = status.Text;
            stateGlyph.AccessibleDescription = trayToggle.AccessibleDescription = trayToggle.ToolTipText = stateDescription.Text;
            tray.Text = enabling ? "NetOn — turning internet ON" : "NetOn — turning internet OFF";
            return;
        }

        stateGlyph.State = state;
        trayToggle.ToolTipText = state switch
        {
            true => "Turn Internet connection Off", false => "Turn Internet connection On",
            null when busy => "Waiting for Windows", null when CanRestore => "Restore previous connections", _ => "Network status unavailable"
        };
        trayToggle.AccessibleName = state switch { true => "Internet on", false => "Internet off", _ => trayToggle.ToolTipText };
        trayToggle.AccessibleDescription = trayToggle.ToolTipText;
        string tip;
        if (state is null)
        {
            bool initialRead = !hasSnapshot && discoveryError is null;
            bool empty = hasSnapshot && snapshot.Count == 0;
            status.Text = busy ? "Waiting for Windows" : initialRead ? "Checking…" : empty ? "No adapters found" : "Status unavailable";
            status.ForeColor = AppTheme.Muted;
            stateDescription.Text = (busy ? "Windows is still changing network connections."
                : CanRestore ? "Choose Turn on to restore your previous connections."
                : snapshot.Any(a => a.IncompleteInventory) ? "Windows returned only part of the adapter list. Select Refresh to try again."
                : initialRead ? "Reading network adapters…"
                : empty ? "Check your adapters in Windows Settings, then select Refresh."
                : "Windows could not confirm the adapter status. Select Refresh to try again.") + scheduled;
            if (CanRestore || busy)
            {
                stateGlyph.AccessibleName = trayToggle.ToolTipText;
                stateGlyph.AccessibleDescription = stateDescription.Text;
            }
            tip = $"NetOn — {status.Text}" + (canToggle ? "\nClick to restore connections" : "");
        }
        else
        {
            bool enabled = state.Value;
            status.Text = enabled ? "Internet is on" : "Internet is off";
            stateDescription.Text = (!enabled ? "All detected network adapters are disabled." :
                hasDisabledTarget ? "Some saved adapters are still off." :
                unavailable ? "Windows is checking an adapter." :
                restoring ? "Available adapters are restored." : "Network access is allowed.") + scheduled;
            status.ForeColor = enabled ? AppTheme.Positive : AppTheme.Negative;
            tip = $"NetOn: Internet {(enabled ? "ON" : "OFF")}\nClick to turn internet {(enabled ? "OFF" : "ON")}";
            if (announcedState != enabled)
            {
                Say(enabled ? "Internet enabled" : "Internet disabled");
                announcedState = enabled;
            }
        }
        string counts = $"Enabled adapters: {snapshot.Count(a => a.Enabled)} of {snapshot.Count}";
        if (snapshot.Any(a => !a.Known)) counts += $" ({snapshot.Count(a => !a.Known)} unknown)";
        detail.Text = !hasSnapshot ? "Refresh to read the adapter status." : snapshot.Count == 0 ? "No network adapters are available."
            : Selected is { } adapter ? $"{adapter.Description}\n{adapter.Name}: {adapter.Status}\n{counts}" : counts;
        if (changeError is not null) tip += "\nChange failed. Open NetOn for details.";
        if (schedule.Due is not null)
        {
            tip += "\n" + scheduleSummary.Text;
        }
        // Never show a truncated address in a length-limited Windows tooltip.
        if (state == true && externalIp.Length > 0 && tip.Length + 1 + externalIp.Length <= 127) tip += "\n" + externalIp;
        tray.Text = tip.Length > 127 ? tip[..126] + "…" : tip;
    }

    private void UpdateMenuSwitch(bool? state)
    {
        if (menuSwitchRendered && menuSwitchState == state) return;
        using var square = StatusIcons.Draw(state, preferences, 128);
        var image = square.Clone(new Rectangle(0, 24, 128, 80), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var previous = menuSwitchImage;
        menuSwitchImage = image; menuSwitchState = state; menuSwitchRendered = true;
        trayToggle.Image = image;
        previous?.Dispose();
    }

    private void Say(string text) { if (desktopFeatures && !preferences.MuteAllSounds && !exiting) speech.Say(text); }
    internal void ApplyTheme()
    {
        AppTheme.Set(preferences.Theme);
        void PaintControls(Control control)
        {
            control.BackColor = control is ComboBox ? AppTheme.Surface : AppTheme.Paper;
            control.ForeColor = control is Label label && label.Font.Size <= 11 ? AppTheme.Muted : AppTheme.Ink;
            foreach (Control child in control.Controls) PaintControls(child);
            control.Invalidate();
        }
        PaintControls(this);
        error.ForeColor = AppTheme.Negative;
        externalIpLabel.ForeColor = AppTheme.Ink;
        void ThemeMenu(ToolStrip strip)
        {
            strip.Renderer = new ThemedMenuRenderer(); strip.BackColor = AppTheme.Surface; strip.ForeColor = AppTheme.Ink;
            strip.Font = menuFont;
            if (strip == tray.ContextMenuStrip) strip.ImageScalingSize = new Size((int)Math.Ceiling(32 * strip.DeviceDpi / 96f), (int)Math.Ceiling(20 * strip.DeviceDpi / 96f));
            foreach (ToolStripItem item in strip.Items)
            {
                item.ForeColor = AppTheme.Ink;
                if (item is ToolStripMenuItem entry)
                {
                    if (entry.Tag is string key)
                    {
                        if (key == "startup") entry.Checked = desktopFeatures && AppSettings.StartWithWindows;
                        else if (key == "mute") entry.Checked = preferences.MuteAllSounds;
                        else if (key.StartsWith("voice:")) entry.Checked = string.Equals(key[6..], preferences.VoiceId ?? RecordedVoice.Id, StringComparison.OrdinalIgnoreCase);
                        else if (key.StartsWith("theme:")) entry.Checked = key[6..] == preferences.Theme;
                    }
                    entry.Padding = new Padding(8, 6, 8, 6);
                    if (entry.HasDropDownItems) ThemeMenu(entry.DropDown);
                }
            }
        }
        if (tray.ContextMenuStrip is { } menu) ThemeMenu(menu);
        if (IsHandleCreated) { int dark = AppTheme.Dark ? 1 : 0; DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); }
        settingsWindow?.ApplyTheme();
        foreach (var about in OwnedForms.OfType<AboutForm>()) about.ApplyTheme();
        Render();
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); UpdateDetailSpacing(); int dark = AppTheme.Dark ? 1 : 0; DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); }
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateDetailSpacing();
        WindowFit.Constrain(this, Screen.FromControl(this).WorkingArea);
    }
    private void UpdateDetailSpacing() => detail.Margin = new Padding(0, (int)Math.Ceiling(18 * DeviceDpi / 96f), 0, (int)Math.Ceiling(7 * DeviceDpi / 96f));
    private void RenderErrors() => error.Text = string.Join(Environment.NewLine,
        new[] { changeError, discoveryError, preferenceError, startupError, copyError }.Where(e => !string.IsNullOrWhiteSpace(e)).Distinct());

    private void PresentFailure(string title)
    {
        if (exiting) return;
        if (Visible && WindowState != FormWindowState.Minimized)
        {
            body.ScrollControlIntoView(error);
            return;
        }
        if (!desktopFeatures) return;
        try { tray.ShowBalloonTip(5000, title, "Open NetOn for details.", ToolTipIcon.Warning); }
        catch (System.ComponentModel.Win32Exception) { } // The error remains available in the main window.
    }

    private void ReportPreferenceFailure(Exception ex)
    {
        preferenceError = ex.Message;
        RenderErrors();
        PresentFailure("Could not save your settings");
    }

    private void SavePreferences()
    {
        try { persistPreferences(); preferenceError = null; RenderErrors(); settingsWindow?.ReportSaveSuccess(); }
        catch (Exception ex) { ReportPreferenceFailure(ex); settingsWindow?.ReportSaveFailure(); }
        finally { settingsWindow?.SyncFromPreferences(); }
    }

    private void ShowSettings()
    {
        if (settingsWindow is { IsDisposed: false }) { settingsWindow.Activate(); return; }
        using var settings = CreateSettingsForm();
        settingsWindow = settings;
        try { settings.ShowDialog(this); }
        finally { settingsWindow = null; }
        if (!exiting) ApplyTheme();
    }

    private void SetStartup(bool enabled)
    {
        if (!desktopFeatures) return;
        UpdateStartup(enabled, value => AppSettings.StartWithWindows = value, () => AppSettings.StartWithWindows);
        startupError = null;
        RenderErrors();
        Say(enabled ? "NetOn set to start with Windows" : "NetOn will not start with Windows");
    }

    internal static void UpdateStartup(bool enabled, Action<bool> write, Func<bool> read)
    {
        write(enabled);
        if (read() != enabled) throw new IOException("Windows could not confirm the Start with Windows setting. Try again.");
    }

    internal SettingsForm CreateSettingsForm()
    {
        string theme = preferences.Theme;
        return new SettingsForm(preferences, listVoices(),
            desktopFeatures && AppSettings.StartWithWindows, SetStartup,
            () =>
            {
                if (desktopFeatures) speech.SetMuted(preferences.MuteAllSounds);
                if (theme != preferences.Theme)
                {
                    theme = preferences.Theme;
                    ApplyTheme();
                }
                persistPreferences();
                preferenceError = null;
                RenderErrors();
            },
            ChooseColor,
            () =>
            {
                var defaults = new AppSettings();
                preferences.OnBackground = defaults.OnBackground; preferences.OnForeground = defaults.OnForeground;
                preferences.OffBackground = defaults.OffBackground; preferences.OffForeground = defaults.OffForeground;
                SavePreferences(); RebuildIcons(); Say("Colors reset");
            });
    }

    private void ChooseColor(bool enabled, bool foreground)
    {
        Say(foreground ? "Please select foreground color" : "Please select background color");
        int argb = enabled ? (foreground ? preferences.OnForeground : preferences.OnBackground) : (foreground ? preferences.OffForeground : preferences.OffBackground);
        using var dialog = new ColorDialog { Color = Color.FromArgb(argb), FullOpen = false, SolidColorOnly = true };
        if (dialog.ShowDialog(Form.ActiveForm ?? this) != DialogResult.OK) return;
        if (enabled) { if (foreground) preferences.OnForeground = dialog.Color.ToArgb(); else preferences.OnBackground = dialog.Color.ToArgb(); }
        else { if (foreground) preferences.OffForeground = dialog.Color.ToArgb(); else preferences.OffBackground = dialog.Color.ToArgb(); }
        SavePreferences(); RebuildIcons();
    }

    private void RebuildIcons()
    {
        menuSwitchRendered = false;
        Icon? previousOn = customOn, previousOff = customOff;
        customOn = StatusIcons.Create(true, preferences); customOff = StatusIcons.Create(false, preferences);
        stateGlyph.Invalidate();
        Render(); previousOn?.Dispose(); previousOff?.Dispose();
    }

    // A canceled lookup returns null. A current but unavailable address returns an empty string.
    internal async Task<string?> ReadExternalIpAsync()
    {
        if (activeIpRead is not null || Changing || exiting || AdapterState != true) return null;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        activeIpRead = request;
        externalIp = "";
        hints.SetToolTip(copyIpButton, "Copy external IP address");
        lastIpAttempt = clock.GetTimestamp();
        Render();
        try
        {
            string value = (await externalIpLookup(request.Token)).Trim();
            if (!request.IsCancellationRequested && !exiting && AdapterState == true && IsIpAddress(value))
            {
                externalIp = value;
                if (copyError == IpUnavailable) copyError = null;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        {
            // An unavailable or malformed response must leave the switch usable.
        }
        finally
        {
            if (activeIpRead == request)
            {
                activeIpRead = null;
                if (!exiting) Render();
            }
        }
        return request.IsCancellationRequested ? null : externalIp;
    }

    private static bool IsIpAddress(string value)
    {
        // IPAddress.TryParse also accepts numbers, hex and shortened IPv4 addresses.
        if (value.Length > 45 || value.Contains('%') || !IPAddress.TryParse(value, out var address)) return false;
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return false;
        return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? !address.IsIPv6LinkLocal && !address.IsIPv6Multicast && value[0] != '['
            : address.ToString() == value && !address.Equals(IPAddress.Broadcast);
    }

    private void InvalidateExternalIp()
    {
        var request = activeIpRead;
        activeIpRead = null;
        request?.Cancel();
        externalIp = "";
        lastIpAttempt = null;
        copyError = null;
        hints.SetToolTip(copyIpButton, "Copy external IP address");
    }

    private static Task<string> LookupExternalIpAsync(CancellationToken token) => LookupExternalIpAsync(new HttpClientHandler(), token);

    internal static async Task<string> LookupExternalIpAsync(HttpMessageHandler handler, CancellationToken token)
    {
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 1024 };
        try { return await client.GetStringAsync("https://api.ipify.org", token); }
        catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError)
        {
            // Keep returning IPv4 where possible, but support IPv6-only networks.
            token.ThrowIfCancellationRequested();
            return await client.GetStringAsync("https://api64.ipify.org", token);
        }
    }

    internal async Task CopyExternalIpAsync()
    {
        if (Changing || exiting || AdapterState != true || activeIpRead is not null) return;
        copyIp.Enabled = false;
        bool failed = false;
        try
        {
            string? address = externalIp.Length > 0 ? externalIp : await ReadExternalIpAsync();
            if (exiting || Changing || AdapterState != true || address is null || address != externalIp) return;
            if (address.Length == 0) { copyError = IpUnavailable; failed = true; }
            else
            {
                copyExternalIp(address);
                hints.SetToolTip(copyIpButton, "Copied");
                copyError = null;
            }
        }
        catch (Exception ex) { copyError = ex.Message; failed = true; }
        finally
        {
            if (!exiting)
            {
                Render();
                if (failed) PresentFailure("Could not copy the external IP");
            }
        }
    }

    internal void ExitApp()
    {
        if (exiting) return;
        exiting = true;
        schedule.Cancel();
        timer.Stop();
        lifetime.Cancel();
        tray.Visible = false;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !resourcesDisposed)
        {
            resourcesDisposed = true;
            exiting = true;
            schedule.Cancel();
            lifetime.Cancel(); lifetime.Dispose(); timer.Dispose();
            tray.Visible = false; tray.ContextMenuStrip?.Dispose(); tray.Dispose();
            speech.Dispose(); onIcon.Dispose(); offIcon.Dispose(); unknownIcon.Dispose(); customOn?.Dispose(); customOff?.Dispose();
            menuFont.Dispose(); hints.Dispose(); menuSwitchImage?.Dispose();
        }
        base.Dispose(disposing);
    }
}
