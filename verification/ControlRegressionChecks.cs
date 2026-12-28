using System.Reflection;
using Voltura.NetOn;

internal static class ControlRegressionChecks
{
    internal static void Run()
    {
        string previous = AppTheme.HighContrast ? "System" : AppTheme.Dark ? "Dark" : "Light";
        try
        {
            CheckAdapterLabels();
            CheckSwitch();
            CheckSettings();
            CheckColorControls();
            CheckLargeText();
            CheckMenu();
            CheckContrast();
        }
        finally { AppTheme.Set(previous); }
    }

    private static void CheckAdapterLabels()
    {
        using var parent = new Panel { ClientSize = Size.Empty };
        using var font = new Font("Segoe UI", 10);
        using var combo = new ThemedComboBox { SizeToContents = true, Font = font, DropDownStyle = ComboBoxStyle.DropDownList };
        parent.Controls.Add(combo);
        Prepare(parent);
        foreach (string prompt in new[] { "No adapters found", "Status unavailable" })
        {
            combo.EmptyText = prompt;
            int width = combo.GetPreferredSize(Size.Empty).Width - (int)Math.Ceiling(42 * combo.DeviceDpi / 96f);
            Check(combo.FitLabel(prompt, width) == prompt && combo.AccessibilityObject.Description == prompt,
                $"adapter selector fits and announces '{prompt}' before its hidden parent is sized");
        }
        const string shortName = "R&D Wi-Fi";
        int room = TextRenderer.MeasureText("Bluetooth Network Connection", font).Width;
        string longName = "Ethernet " + string.Concat(Enumerable.Repeat("Å🖧e\u0301", 50)) + " VPN #17";
        string shown = combo.FitLabel(longName, room);
        Check(shown.Contains('…') && shown.EndsWith("#17") && TextRenderer.MeasureText(shown, font).Width <= room &&
            !shown.Contains("…\u0301") &&
            System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(shown)) == shown,
            "long adapter names retain their distinguishing suffix without splitting Unicode characters");
        combo.Items.Add(shortName);
        combo.SelectedIndex = 0;
        combo.EmptyText = "No adapters found";
        Check(combo.FitLabel(shortName, room) == shortName && string.IsNullOrEmpty(combo.AccessibilityObject.Description),
            "discovery clears the empty announcement and preserves literal ampersands in adapter names");
    }

    private static void CheckSwitch()
    {
        var colors = new AppSettings { OnBackground = Color.Blue.ToArgb(), OnForeground = Color.Black.ToArgb() };
        using var glyph = new SwitchGlyph { Preferences = colors, State = null, Size = new Size(80, 100) };
        Check(glyph.AccessibleName == "Internet status unavailable", "unknown state does not announce a Turn on action");
        glyph.State = true;
        using var image = Paint(glyph);
        Color body = image.GetPixel(15, 50);
        Check(body.B > body.R && body.B > body.G && image.GetPixel(0, 50).ToArgb() == glyph.BackColor.ToArgb(),
            "narrow main switch shows the configured color without cropping its left edge");
        using var unknown = StatusIcons.Draw(null, colors, 16);
        Check(unknown.GetPixel(8, 8).R > 160, "unavailable icon stays neutral when the ON foreground is changed");
        colors.OnBackground = colors.OnForeground;
        using var black = StatusIcons.Draw(true, colors, 16);
        Check(Enumerable.Range(8, 8).Any(x => black.GetPixel(x, 8).R > 100), "matching icon colors leave a visible switch position at 16 pixels");
        using var tiny = new CopyButton { Size = new Size(2, 2) };
        using var tinyImage = Paint(tiny);
        Check(tinyImage.Width == 2, "an undersized button does not draw an invalid rounded path during layout");
    }

    private static void CheckSettings()
    {
        var preferences = new AppSettings { Theme = "Light", VoiceId = "SAPI\\MixedCase" };
        int changes = 0;
        string longName = "Microsoft " + new string('W', 60) + " (English)";
        using var settings = new SettingsForm(preferences, [new Speech.VoiceChoice("sapi\\mixedcase", longName)], false,
            _ => throw new UnauthorizedAccessException(), () => changes++, (_, _) => throw new IOException(), () => { });
        Prepare(settings);
        var voice = Find<ThemedComboBox>(settings, "VoiceSetting");
        var theme = Find<ThemedComboBox>(settings, "ThemeSetting");
        var notice = Find<Label>(settings, "SettingsSavedNotice");
        Check(voice.SelectedIndex == 1 && changes == 0, "SAPI registry token matching ignores case without rewriting settings");
        int available = Screen.FromControl(voice).WorkingArea.Width - 20;
        Check(voice.DropDownWidth >= Math.Min(available, TextRenderer.MeasureText(longName, voice.Font).Width) &&
            voice.DropDownHeight == voice.ItemHeight * voice.Items.Count + 2, "voice list fits long names and reserves only populated rows");
        voice.SelectedIndex = -1;
        theme.SelectedIndex = -1;
        Check(voice.SelectedIndex == 1 && theme.SelectedIndex == 1 && changes == 0,
            "transient selection loss restores voice and appearance without a crash or a settings write");
        preferences.VoiceId = "missing";
        settings.SyncFromPreferences();
        Check(voice.Text.Contains("Unavailable") && preferences.VoiceId == "missing" && changes == 0,
            "unavailable voice remains distinguishable from explicitly chosen recorded audio");
        voice.SelectedIndex = 0;
        Check(preferences.VoiceId == RecordedVoice.Id && voice.Items.Count == 2 && changes == 1,
            "recorded voice can replace a missing Windows voice");

        Find<CheckBox>(settings, "StartupSetting").Checked = true;
        settings.ReportSaveFailure();
        Check(notice.Text.Contains("Start with Windows") && notice.Text.Contains("could not be saved"),
            "startup and preferences failures remain visible together");
        settings.SyncFromPreferences(startup: true);
        Check(!notice.Text.Contains("Start with Windows") && notice.Text.Contains("could not be saved"),
            "a successful tray startup retry clears just its own error");
        settings.ReportSaveSuccess();
        Check(notice.Text == "Changes are saved automatically.", "a successful preferences retry clears its stale error");
        var colorButton = Find<Control>(settings, "SettingsContent").Controls.OfType<FlowLayoutPanel>().Single().Controls[0];
        typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(colorButton, [EventArgs.Empty]);
        Check(notice.Text.Contains("Could not change icon colors"), "a failed color action does not escape the settings event");
        var area = new Rectangle(-settings.Width - 200, 80, settings.Width + 120, settings.MinimumSize.Height - 60);
        WindowFit.Constrain(settings, area);
        Prepare(settings);
        var done = Find<Button>(settings, "SettingsDone");
        Check(area.Contains(settings.Bounds) && area.Contains(done.RectangleToScreen(done.ClientRectangle)) &&
            Find<Panel>(settings, "SettingsScroll").VerticalScroll.Visible,
            "a short secondary screen accommodates the dialog, scrolling body and Done button");
        foreach (var target in new ButtonBase[] { done, Find<CheckBox>(settings, "StartupSetting") })
        {
            using var before = Paint(target);
            typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, [new KeyEventArgs(Keys.Space)]);
            using var down = Paint(target);
            Check(AppTheme.IsPressed(target) && !Pixels(before).SequenceEqual(Pixels(down)),
                $"{target.Name} visibly reflects the native Space press before release");
            typeof(Control).GetMethod("OnLostFocus", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, [EventArgs.Empty]);
            Check(!AppTheme.IsPressed(target), $"{target.Name} clears the pressed state on focus loss");
        }
    }

    private static void CheckColorControls()
    {
        var preferences = new AppSettings { Theme = "Dark" };
        var requests = new List<(bool Enabled, bool Foreground)>();
        int resets = 0;
        using var settings = new SettingsForm(preferences, [], false, _ => { }, () => { },
            (enabled, foreground) =>
            {
                requests.Add((enabled, foreground));
                if (enabled && !foreground) preferences.OnBackground = Color.Blue.ToArgb();
            },
            () => { resets++; preferences.OnBackground = Color.Red.ToArgb(); });
        Prepare(settings);
        var grid = Find<FlowLayoutPanel>(settings, "IconColors");
        var buttons = grid.Controls.OfType<Button>().ToArray();
        Check(buttons.Length == 4 && buttons.All(b => grid.ClientRectangle.Contains(b.Bounds)) &&
            buttons[0].Top == buttons[1].Top && buttons[2].Top == buttons[3].Top &&
            buttons[0].Right < buttons[1].Left && buttons[0].Bottom < buttons[2].Top &&
            !Find<Panel>(settings, "SettingsScroll").VerticalScroll.Visible,
            "default Settings fits both rows of icon colors without scrolling");

        static void Click(Button button) =>
            typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, [EventArgs.Empty]);
        bool Shows(Color color)
        {
            using var image = Paint(buttons[0]);
            return buttons[0].AccessibleDescription == $"Current color #{color.ToArgb() & 0xFFFFFF:X6}" &&
                Pixels(image).Contains(color.ToArgb());
        }
        foreach (var button in buttons) Click(button);
        Check(requests.SequenceEqual([(true, false), (true, true), (false, false), (false, true)]) && Shows(Color.Blue),
            "each icon color opens its own picker and updates the visible and accessible sample");
        Click(Find<Button>(settings, "ResetColors"));
        Check(resets == 1 && Shows(Color.Red), "reset updates the icon color sample immediately");
        preferences.OnBackground = Color.Magenta.ToArgb();
        settings.SyncFromPreferences();
        Check(Shows(Color.Magenta) && requests.Count == 4, "tray color changes refresh samples without opening a picker");
    }

    private static void CheckLargeText()
    {
        using var font = new Font("Segoe UI", 20);
        using var settings = new SettingsForm(new AppSettings { Theme = "Dark" }, [], false, _ => { }, () => { }, (_, _) => { }, () => { });
        Prepare(settings);
        settings.Font = font;
        Prepare(settings);
        var colors = Find<Control>(settings, "SettingsContent").Controls.OfType<FlowLayoutPanel>().Single();
        Check(colors.Controls.Cast<Control>().All(button => button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width),
            "all icon color buttons accommodate enlarged labels");
        WindowFit.Constrain(settings, new Rectangle(0, 0, 265 * settings.DeviceDpi / 96, 440 * settings.DeviceDpi / 96));
        Prepare(settings);
        var startup = Find<CheckBox>(settings, "StartupSetting");
        Check(startup.Height >= 2 * startup.Font.Height && colors.Controls.Cast<Control>().All(button =>
            colors.ClientRectangle.Contains(button.Bounds) && button.Height >= TextRenderer.MeasureText(button.Text, button.Font,
                new Size(button.Width - 3, int.MaxValue), TextFormatFlags.WordBreak).Height),
            "narrow Settings wraps enlarged checkbox and button text in the scrolling area");
        using var about = new AboutForm();
        Prepare(about);
        about.Font = font;
        Prepare(about);
        var close = Find<Button>(about, "AboutClose");
        var free = close.Parent!.Controls.OfType<Label>().Single(label => label.Text == "Free for all.");
        Check(free.Height >= TextRenderer.MeasureText(free.Text, font).Height && free.Bottom <= close.Top &&
            close.Parent.ClientRectangle.Contains(close.Bounds), "About retains its final line and close button with enlarged labels");
    }

    private static void CheckMenu()
    {
        AppTheme.Set("Dark");
        using var font = new Font("Segoe UI", 13, FontStyle.Bold);
        var renderer = new ThemedMenuRenderer();
        using var menu = new ContextMenuStrip { Renderer = renderer, Font = font, BackColor = AppTheme.Surface };
        var summary = new ToolStripMenuItem("Turn internet on in 10 minutes") { Enabled = false, Padding = new Padding(8, 6, 8, 6) };
        var action = new ToolStripMenuItem("Refresh status") { Padding = summary.Padding };
        menu.Items.Add(summary);
        menu.Items.Add(action);
        _ = menu.Handle;
        menu.PerformLayout();
        menu.Size = menu.PreferredSize;
        action.Select();
        Rectangle label = default;
        renderer.RenderItemText += (_, e) => { if (e.Item == action) label = e.TextRectangle; };
        using var image = new Bitmap(menu.Width, menu.Height);
        menu.DrawToBitmap(image, menu.ClientRectangle);
        using var text = image.Clone(Rectangle.Intersect(summary.Bounds, menu.ClientRectangle), image.PixelFormat);
        Check(Pixels(text).Contains(AppTheme.Muted.ToArgb()), "read-only dark schedule text uses the legible theme color");
        Check(label.Height > 0 && Math.Abs(label.Top * 2 + label.Height - action.Height) <= 1,
            "padded tray labels are vertically centered with their icons and arrows");
        int center = action.Bounds.Top + action.Height / 2;
        Check(image.GetPixel(menu.Width - 2, center).ToArgb() == AppTheme.Surface.ToArgb() &&
            image.GetPixel(7, center).ToArgb() == AppTheme.Hover.ToArgb(),
            "selection highlight stays within both edges of a padded menu");
        Check(Enumerable.Range(1, 6).Any(x => image.GetPixel(x, center).G > AppTheme.Hover.G + 40),
            "keyboard-selected menu row has a contrasting outline");
    }

    private static void CheckContrast()
    {
        foreach (string theme in new[] { "Dark", "Light" })
        {
            AppTheme.Set(theme, highContrast: true);
            Check(!AppTheme.HighContrast, $"explicit {theme} appearance remains independent of the Windows contrast setting");
            using var box = new ThemedCheckBox { BackColor = AppTheme.Paper, ForeColor = AppTheme.Ink, Size = new Size(160, 54) };
            using var uncheckedBox = Paint(box);
            Check(Pixels(uncheckedBox).Any(argb => Math.Abs(Color.FromArgb(argb).G - AppTheme.Paper.G) >= 70),
                $"the unchecked box has a distinct boundary in {theme} appearance");
        }
        AppTheme.Set("System", highContrast: true);
        Check(AppTheme.Paper == SystemColors.Window && AppTheme.Ink == SystemColors.WindowText &&
            AppTheme.Link == SystemColors.HotTrack && AppTheme.DisabledText == SystemColors.GrayText,
            "Follow Windows honors contrast-theme text, surfaces, links and inactive controls");
        using var combo = new ThemedComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        combo.Items.Add("Wireless");
        using var row = new Bitmap(400, 90);
        using (var graphics = Graphics.FromImage(row))
        {
            var args = new DrawItemEventArgs(graphics, combo.Font, new Rectangle(Point.Empty, row.Size), 0, DrawItemState.Selected);
            typeof(ThemedComboBox).GetMethod("OnDrawItem", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(combo, [args]);
        }
        Check(row.GetPixel(0, 0).ToArgb() == SystemColors.Highlight.ToArgb() && AppTheme.SelectionText == SystemColors.HighlightText,
            "selected adapter row uses the Windows contrast-theme highlight pair");
    }

    private static IEnumerable<int> Pixels(Bitmap image)
    {
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
            yield return image.GetPixel(x, y).ToArgb();
    }

    private static Bitmap Paint(Control control)
    {
        var image = new Bitmap(control.Width, control.Height);
        using var graphics = Graphics.FromImage(image);
        using var paint = new PaintEventArgs(graphics, control.ClientRectangle);
        control.GetType().GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, [paint]);
        return image;
    }

    private static void Prepare(Control control)
    {
        _ = control.Handle;
        control.PerformLayout();
        foreach (Control child in control.Controls) Prepare(child);
    }

    private static T Find<T>(Control parent, string name) where T : Control => (T)parent.Controls.Find(name, true).Single();

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}
