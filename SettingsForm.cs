using System.Runtime.InteropServices;
using System.Windows.Forms.Automation;

namespace Voltura.NetOn;

internal sealed class DialogDivider : Control
{
    public DialogDivider()
    {
        SetStyle(ControlStyles.Opaque, true);
        Height = 1;
        Dock = DockStyle.Top;
        Margin = Padding.Empty;
        TabStop = false;
        AccessibleRole = AccessibleRole.Separator;
    }

    protected override void OnPaint(PaintEventArgs e) => e.Graphics.Clear(AppTheme.Border);
}

internal sealed class SettingsForm : Form
{
    private sealed class BufferedTable : TableLayoutPanel
    {
        public BufferedTable() => DoubleBuffered = true;
    }

    private sealed record Choice(string Id, string Name) { public override string ToString() => Name; }
    private sealed class ColorButton(Func<int> readColor) : ModernButton
    {
        private int SampleSize => LogicalToDeviceUnits(13);
        private int MinTextInset => LogicalToDeviceUnits(12) + SampleSize + LogicalToDeviceUnits(5);
        internal int SampleWidth => TextRenderer.MeasureText(Text, Font).Width + 2 * MinTextInset;

        internal void RefreshColor()
        {
            string description = $"Current color #{readColor() & 0xFFFFFF:X6}";
            if (description == AccessibleDescription) return;
            AccessibleDescription = description;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int textStart = (Width - TextRenderer.MeasureText(Text, Font).Width) / 2;
            // In a narrow window the label takes priority over its color sample.
            if (textStart < MinTextInset) return;
            int left = Math.Max(LogicalToDeviceUnits(12), textStart - SampleSize - LogicalToDeviceUnits(10));
            var sample = new Rectangle(left, (Height - SampleSize) / 2, SampleSize, SampleSize);
            using var fill = new SolidBrush(Color.FromArgb(readColor()));
            using var outline = new Pen(AppTheme.Muted, Math.Max(1f, DeviceDpi / 96f));
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.FillEllipse(fill, sample);
            e.Graphics.DrawEllipse(outline, sample);
        }
    }

    private readonly AppSettings preferences;
    private readonly Label savedNotice = new()
    {
        Name = "SettingsSavedNotice", Text = "Changes are saved automatically.", UseMnemonic = false,
        AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Segoe UI", 9), Margin = new Padding(0, 0, 12, 0), LiveSetting = AutomationLiveSetting.Polite
    };
    private readonly List<ColorButton> colorButtons = [];
    private bool saveFailed;
    private bool startupFailed;
    private string saveFailureMessage = "Changes could not be saved. Try again.";
    private bool syncing;
    private bool startupState;
    private ThemedCheckBox? startupSetting, muteSetting;
    private ThemedComboBox? voiceSetting, themeSetting;
    private Choice? unavailableVoice;
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    internal SettingsForm(AppSettings preferences, IReadOnlyList<Speech.VoiceChoice> voices, bool startup,
        Action<bool> setStartup, Action changed, Action<bool, bool> chooseColor, Action resetColors)
    {
        DoubleBuffered = true;
        this.preferences = preferences;
        SuspendLayout();
        Text = "NetOn settings";
        Font = new Font("Segoe UI", 10);
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(440, 488); MinimumSize = new Size(365, 384);
        Icon = StatusIcons.Create(true, new AppSettings());
        ShowInTaskbar = false; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        var root = new BufferedTable { Dock = DockStyle.Fill, Padding = new Padding(20, 14, 20, 18), ColumnCount = 1, RowCount = 2 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var scroll = new Panel { Name = "SettingsScroll", Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        var layout = new BufferedTable { Name = "SettingsContent", Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, ColumnCount = 1, RowCount = 10 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < layout.RowCount; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var bold = new Font(Font, FontStyle.Bold);
        Label Section(string text) => new() { Text = text, AutoSize = true, Font = bold, Margin = new Padding(0, 0, 0, 5) };
        var heading = new BufferedTable { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 8) };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Controls.Add(new Label { Text = "Settings", AutoSize = true, Font = new Font("Segoe UI", 19, FontStyle.Bold), Margin = Padding.Empty }, 0, 0);
        var about = new ModernButton
        {
            Name = "SettingsAbout", Text = "About NetOn", Quiet = true, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Right,
            Padding = new Padding(10, 4, 10, 4), MinimumSize = new Size(104, 32), Margin = Padding.Empty
        };
        about.Click += (_, _) =>
        {
            using var dialog = new AboutForm();
            dialog.ShowDialog(this);
        };
        heading.Controls.Add(about, 1, 0);
        layout.Controls.Add(heading);
        layout.Controls.Add(new DialogDivider { Name = "SettingsHeadingRule", Margin = new Padding(0, 0, 0, 14) });
        var start = startupSetting = new ThemedCheckBox { Name = "StartupSetting", Text = "Start with Windows", Checked = startup, AutoSize = true, Margin = new Padding(0, 0, 0, 9) };
        startupState = startup;
        bool restoringStartup = false;
        start.CheckedChanged += (_, _) =>
        {
            if (restoringStartup || syncing) return;
            try { setStartup(start.Checked); startupState = start.Checked; startupFailed = false; UpdateSavedNotice(); }
            catch (Exception)
            {
                restoringStartup = true; start.Checked = startupState; restoringStartup = false;
                startupFailed = true;
                UpdateSavedNotice();
            }
        };
        void Persist()
        {
            try
            {
                changed();
                ReportSaveSuccess();
            }
            catch (Exception) { ReportSaveFailure(); }
        }
        layout.Controls.Add(start);
        var mute = muteSetting = new ThemedCheckBox { Name = "MuteSetting", Text = "Mute all sounds", Checked = preferences.MuteAllSounds, AutoSize = true, Margin = new Padding(0, 0, 0, 14) };
        mute.CheckedChanged += (_, _) => { if (syncing) return; preferences.MuteAllSounds = mute.Checked; Persist(); };
        layout.Controls.Add(mute);
        layout.Controls.Add(Section("Voice"));
        var voice = voiceSetting = new ThemedComboBox { Name = "VoiceSetting", AccessibleName = "Voice", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 13) };
        voice.Items.Add(new Choice(RecordedVoice.Id, "Recorded voice - English"));
        foreach (var item in voices) voice.Items.Add(new Choice(item.Id, item.Name));
        voice.SelectedIndexChanged += (_, _) =>
        {
            if (syncing) return;
            if (voice.SelectedItem is not Choice choice) { SyncFromPreferences(); return; }
            preferences.VoiceId = choice.Id;
            Persist();
            if (unavailableVoice is not null) SyncFromPreferences();
        };
        layout.Controls.Add(voice);
        layout.Controls.Add(Section("Appearance"));
        var theme = themeSetting = new ThemedComboBox { Name = "ThemeSetting", AccessibleName = "Appearance", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 10) };
        theme.Items.AddRange([new Choice("System", "Follow Windows"), new Choice("Light", "Light"), new Choice("Dark", "Dark")]);
        theme.SelectedIndexChanged += (_, _) =>
        {
            if (syncing) return;
            if (theme.SelectedItem is not Choice choice) { SyncFromPreferences(); return; }
            preferences.Theme = choice.Id;
            Persist();
            ApplyTheme();
        };
        layout.Controls.Add(theme);
        void ChangeColor(Action action)
        {
            try { action(); }
            catch (Exception) { ReportSaveFailure("Could not change icon colors. Try again."); }
            finally { RefreshColors(); }
        }
        var colorHeading = new BufferedTable { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        colorHeading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        colorHeading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var colorLabel = Section("Icon colors");
        colorLabel.Anchor = AnchorStyles.Left;
        colorLabel.Margin = Padding.Empty;
        var reset = new ModernButton
        {
            Name = "ResetColors", Text = "Reset colors", Quiet = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(7, 3, 7, 3), MinimumSize = new Size(104, 30), Margin = Padding.Empty, Font = savedNotice.Font
        };
        reset.Click += (_, _) => ChangeColor(resetColors);
        colorHeading.Controls.Add(colorLabel, 0, 0);
        colorHeading.Controls.Add(reset, 1, 0);
        layout.Controls.Add(colorHeading);
        var colors = new FlowLayoutPanel { Name = "IconColors", AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty, WrapContents = true };
        void AddColorButton(string title, bool enabled, bool foreground, Func<int> readColor)
        {
            var button = new ColorButton(readColor)
            {
                Text = title, Quiet = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(8, 4, 8, 4), MinimumSize = new Size(150, 36), Margin = Padding.Empty
            };
            button.Click += (_, _) => ChangeColor(() => chooseColor(enabled, foreground));
            colorButtons.Add(button);
            colors.Controls.Add(button);
        }
        AddColorButton("ON background", true, false, () => preferences.OnBackground);
        AddColorButton("ON foreground", true, true, () => preferences.OnForeground);
        AddColorButton("OFF background", false, false, () => preferences.OffBackground);
        AddColorButton("OFF foreground", false, true, () => preferences.OffForeground);
        colors.ClientSizeChanged += (_, _) => FitColors(colors);
        colors.FontChanged += (_, _) => FitColors(colors);
        colors.HandleCreated += (_, _) => FitColors(colors);
        colors.DpiChangedAfterParent += (_, _) => FitColors(colors);
        layout.Controls.Add(colors);
        var footer = new BufferedTable { Name = "SettingsFooter", AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 12, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var rule = new DialogDivider { Name = "SettingsFooterRule", Margin = new Padding(0, 0, 0, 12) };
        footer.Controls.Add(rule, 0, 0);
        footer.SetColumnSpan(rule, 2);
        footer.Controls.Add(savedNotice, 0, 1);
        var close = new ModernButton
        {
            Name = "SettingsDone", Text = "Done", DialogResult = DialogResult.OK, Font = bold, Anchor = AnchorStyles.Right,
            MinimumSize = Size.Empty, Size = new Size(104, 39), Margin = Padding.Empty
        };
        footer.Controls.Add(close, 1, 1);
        AcceptButton = CancelButton = close;
        scroll.Controls.Add(layout);
        root.Controls.Add(scroll, 0, 0); root.Controls.Add(footer, 0, 1);
        Controls.Add(root); ApplyTheme(); ResumeLayout(true);
    }

    private void FitColors(FlowLayoutPanel colors)
    {
        if (!colors.IsHandleCreated || colors.ClientSize.Width <= 0) return;
        int gap = colors.LogicalToDeviceUnits(8);
        int room = colors.ClientSize.Width;
        int required = colorButtons.Max(b => b.SampleWidth);
        int columns = room >= 2 * required + gap ? 2 : 1;
        int width = (room - (columns - 1) * gap) / columns;
        colors.SuspendLayout();
        try
        {
            for (int i = 0; i < colorButtons.Count; i++)
            {
                var button = colorButtons[i];
                button.Margin = new Padding(i % columns == 0 ? 0 : gap, i < columns ? 0 : gap, 0, 0);
                button.MinimumSize = new Size(width, colors.LogicalToDeviceUnits(36));
                button.MaximumSize = new Size(width, 0);
            }
        }
        finally { colors.ResumeLayout(true); }
    }

    private void RefreshColors()
    {
        foreach (var button in colorButtons) button.RefreshColor();
    }

    internal void ApplyTheme()
    {
        SyncFromPreferences();
        AppTheme.Set(preferences.Theme);
        void Paint(Control control)
        {
            control.BackColor = control is ComboBox ? AppTheme.Surface : AppTheme.Paper;
            control.ForeColor = AppTheme.Ink;
            foreach (Control child in control.Controls) Paint(child);
            control.Invalidate();
        }
        Paint(this);
        foreach (var dialog in OwnedForms.OfType<AboutForm>()) dialog.ApplyTheme();
        savedNotice.ForeColor = saveFailed || startupFailed ? AppTheme.Negative : AppTheme.Muted;
        if (IsHandleCreated) { int dark = AppTheme.Dark ? 1 : 0; DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); }
    }
    internal void SyncFromPreferences(bool? startup = null)
    {
        if (IsDisposed || syncing) return;
        syncing = true;
        try
        {
            if (startup.HasValue && startupSetting is not null)
            {
                startupState = startup.Value;
                startupSetting.Checked = startup.Value;
                startupFailed = false;
                UpdateSavedNotice();
            }
            if (muteSetting is not null) muteSetting.Checked = preferences.MuteAllSounds;
            RefreshColors();
            if (voiceSetting is not null)
            {
                string id = preferences.VoiceId ?? RecordedVoice.Id;
                if (unavailableVoice is not null && !string.Equals(unavailableVoice.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    voiceSetting.Items.Remove(unavailableVoice);
                    unavailableVoice = null;
                }
                var match = voiceSetting.Items.Cast<Choice>().FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    // A missing SAPI voice falls back at playback. Leave the recorded option
                    // selectable so the user can explicitly switch to it even during an outage.
                    match = unavailableVoice = new Choice(id, "Unavailable voice (using recorded voice)");
                    voiceSetting.Items.Add(match);
                }
                voiceSetting.SelectedItem = match;
            }
            if (themeSetting is not null) themeSetting.SelectedItem = themeSetting.Items.Cast<Choice>().FirstOrDefault(t => t.Id == preferences.Theme) ?? themeSetting.Items[0];
        }
        finally { syncing = false; }
    }
    internal void ReportSaveFailure(string message = "Changes could not be saved. Try again.")
    {
        saveFailed = true;
        saveFailureMessage = message;
        UpdateSavedNotice();
    }
    internal void ReportSaveSuccess()
    {
        saveFailed = false;
        UpdateSavedNotice();
    }
    private void UpdateSavedNotice()
    {
        const string startupError = "Could not change Start with Windows.";
        savedNotice.Text = saveFailed && startupFailed ? saveFailureMessage + Environment.NewLine + startupError
            : saveFailed ? saveFailureMessage : startupFailed ? startupError : "Changes are saved automatically.";
        savedNotice.ForeColor = saveFailed || startupFailed ? AppTheme.Negative : AppTheme.Muted;
    }
    protected override void OnLoad(EventArgs e) { base.OnLoad(e); WindowFit.Constrain(this, Screen.FromControl(this).WorkingArea); }
    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); WindowFit.Constrain(this, Screen.FromControl(this).WorkingArea); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplyTheme(); }
    protected override void Dispose(bool disposing) { if (disposing) Icon?.Dispose(); base.Dispose(disposing); }
}
