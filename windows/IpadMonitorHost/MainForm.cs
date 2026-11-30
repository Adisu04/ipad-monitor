using System.Drawing;
using System.Windows.Forms;

namespace IpadMonitorHost;

/// <summary>Small status window. All streaming work runs in <see cref="Engine"/> on background threads.</summary>
sealed class MainForm : Form
{
    readonly Config config;
    readonly Engine engine;

    readonly Label statusDot = new() { AutoSize = true, Font = new Font("Segoe UI", 16f), Text = "●", ForeColor = Color.Gray };
    readonly Label statusText = new() { AutoSize = false, Font = new Font("Segoe UI Semibold", 11f), Text = "" };
    readonly Label infoText = new() { AutoSize = false, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 9f) };
    readonly Label statsText = new() { AutoSize = false, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 9f) };
    readonly Label signingText = new() { AutoSize = false, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 9f) };
    readonly System.Windows.Forms.Timer signingTimer = new() { Interval = 60_000 };
    DateTimeOffset? signingExpiry;

    // Colours taken from the app icon.
    static readonly Color Bg = Color.FromArgb(24, 32, 56);
    static readonly Color Beige = Color.FromArgb(232, 228, 215);
    static readonly Color Dim = Color.FromArgb(150, 160, 185);
    static readonly Color Track = Color.FromArgb(62, 76, 112);
    static readonly Color ButtonBg = Color.FromArgb(46, 64, 104);
    static readonly Color Green = Color.FromArgb(52, 199, 89);

    readonly StepSlider fpsSlider = new() { Values = new[] { 0, 30, 60 }, TickText = v => v == 0 ? L.T("zmrazit", "freeze") : v.ToString() };
    readonly StepSlider bitrateSlider = new() { Values = new[] { 5, 10, 15, 20, 25, 30, 35, 40 } };
    readonly Label fpsValue = new() { AutoSize = false };
    readonly Label bitrateLabel = new() { AutoSize = false };
    readonly ToggleSwitch touchBox = new();
    readonly ToggleSwitch extendBox = new();
    readonly LangButton langButton = new();
    readonly Label fpsLabel = new(), brLabel = new(), sideLabel = new(), leftLabel = new(), rightLabel = new();
    readonly GroupBox group = new();
    ToolStripItem? menuOpen, menuExit;
    readonly ToggleSwitch sideSwitch = new() { Neutral = true };
    bool updatingSide;

    readonly Button startStop = new() { Width = 110, Height = 30 };
    readonly Button showLog = new() { Width = 110, Height = 30 };
    readonly TextBox logBox = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true,
        Font = new Font("Consolas", 8.5f), Visible = false, BackColor = SystemColors.Window,
    };

    readonly NotifyIcon tray = new() { Text = "iPad Monitor" };
    readonly System.Windows.Forms.Timer applyTimer = new() { Interval = 700 };
    bool exiting;

    public MainForm(Config config, Engine engine)
    {
        this.config = config;
        this.engine = engine;

        Text = "iPad Monitor";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }

        BuildLayout();
        LoadSettings();
        ApplyTexts();
        ApplyTheme(this);
        HandleCreated += (_, _) => UseDarkTitleBar();

        tray.Icon = Icon;
        tray.Visible = true;
        tray.DoubleClick += (_, _) => ShowFromTray();
        var menu = new ContextMenuStrip();
        menuOpen = menu.Items.Add("", null, (_, _) => ShowFromTray());
        menuExit = menu.Items.Add("", null, (_, _) => { exiting = true; Close(); });
        tray.ContextMenuStrip = menu;

        engine.StateChanged += (state, text) => Ui(() => ShowState(state, text));
        engine.Finished += () => Ui(UpdateStartStopText);
        engine.InfoChanged += text => Ui(() => infoText.Text = text);
        engine.SideChanged += right => Ui(() => { updatingSide = true; sideSwitch.Checked = right; updatingSide = false; });
        engine.SigningExpiryChanged += date => Ui(() =>
        {
            signingExpiry = date;
            UpdateSigningText();
            if (config.SigningExpiryUnix != date.ToUnixTimeSeconds()) { config.SigningExpiryUnix = date.ToUnixTimeSeconds(); config.Save(); }
        });
        if (config.SigningExpiryUnix > 0)
        {
            signingExpiry = DateTimeOffset.FromUnixTimeSeconds(config.SigningExpiryUnix);
            UpdateSigningText();
        }
        signingTimer.Tick += (_, _) => UpdateSigningText();
        signingTimer.Start();
        Log.Line += line => Ui(() => AppendLog(line));
        Log.Stats += text => Ui(() => statsText.Text = text);

        startStop.Click += (_, _) => ToggleRunning();
        showLog.Click += (_, _) => ToggleLog();
        applyTimer.Tick += (_, _) => { applyTimer.Stop(); RestartWithNewSettings(); };
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) HideToTray(); };
        Shown += (_, _) => engine.Start();
        langButton.Click += (_, _) =>
        {
            L.Set(!L.En);
            config.Language = L.En ? "en" : "cs";
            config.Save();
            ApplyTexts();
            engine.Refresh();
        };
    }

    void BuildLayout()
    {
        // Everything is stacked by layout panels, so nothing overlaps at any display scaling.
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };

        var statusRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
        statusDot.Margin = new Padding(0, 0, 4, 0);
        statusText.AutoSize = true;
        statusText.MaximumSize = new Size(370, 0);
        statusText.Margin = new Padding(0, 8, 0, 0);
        statusRow.Controls.AddRange(new Control[] { statusDot, statusText });
        var topRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        langButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        langButton.Margin = new Padding(8, 2, 0, 0);
        topRow.Controls.Add(statusRow, 0, 0);
        topRow.Controls.Add(langButton, 1, 0);

        foreach (var l in new[] { infoText, statsText, signingText })
        {
            l.AutoSize = true;
            l.MaximumSize = new Size(430, 0);
            l.Margin = new Padding(2, 2, 0, 2);
            l.MinimumSize = new Size(0, 18);
        }

        group.AutoSize = true; group.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        group.Padding = new Padding(10, 6, 10, 8); group.Margin = new Padding(0, 10, 0, 10); group.Dock = DockStyle.Fill;
        var grid = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        foreach (var l in new[] { fpsLabel, brLabel })
        {
            l.AutoSize = true; l.Anchor = AnchorStyles.Left | AnchorStyles.Top; l.Margin = new Padding(0, 4, 10, 6);
        }
        foreach (var slider in new[] { fpsSlider, bitrateSlider })
        {
            slider.Size = new Size(230, slider.GetPreferredSize(Size.Empty).Height);
            slider.Anchor = AnchorStyles.Left;
            slider.Margin = new Padding(0, 2, 0, 6);
        }
        // Fixed width, so the window never changes size while you drag.
        foreach (var value in new[] { fpsValue, bitrateLabel })
        {
            value.Size = new Size(Math.Max(TextRenderer.MeasureText("zmrazeno ", Font).Width,
                                           TextRenderer.MeasureText("40 Mbit/s ", Font).Width) + 4, Font.Height + 4);
            value.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            value.Margin = new Padding(8, 4, 0, 0);
        }
        touchBox.Margin = new Padding(0, 6, 0, 2);
        extendBox.Margin = new Padding(0, 2, 0, 2);

        grid.Controls.Add(fpsLabel, 0, 0);
        grid.Controls.Add(fpsSlider, 1, 0);
        grid.Controls.Add(fpsValue, 2, 0);
        grid.Controls.Add(brLabel, 0, 1);
        grid.Controls.Add(bitrateSlider, 1, 1);
        grid.Controls.Add(bitrateLabel, 2, 1);
        sideLabel.AutoSize = true; sideLabel.Anchor = AnchorStyles.Left; sideLabel.Margin = new Padding(0, 6, 10, 6);
        var sideRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        leftLabel.AutoSize = true; leftLabel.Margin = new Padding(0, 6, 4, 0);
        rightLabel.AutoSize = true; rightLabel.Margin = new Padding(4, 6, 0, 0);
        sideSwitch.Margin = new Padding(0, 2, 0, 0);
        sideRow.Controls.AddRange(new Control[] { leftLabel, sideSwitch, rightLabel });
        grid.Controls.Add(sideLabel, 0, 2);
        grid.Controls.Add(sideRow, 1, 2);
        grid.SetColumnSpan(sideRow, 2);

        grid.Controls.Add(touchBox, 0, 3);
        grid.SetColumnSpan(touchBox, 3);
        grid.Controls.Add(extendBox, 0, 4);
        grid.SetColumnSpan(extendBox, 3);
        group.Controls.Add(grid);

        var buttons = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        startStop.AutoSize = true;
        showLog.AutoSize = true;
        startStop.Anchor = AnchorStyles.Left;
        showLog.Anchor = AnchorStyles.Right;
        buttons.Controls.Add(startStop, 0, 0);
        buttons.Controls.Add(showLog, 1, 0);

        logBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        logBox.Size = new Size(440, 160);
        logBox.Margin = new Padding(0, 8, 0, 0);

        root.Controls.Add(topRow);
        root.Controls.Add(infoText);
        root.Controls.Add(statsText);
        root.Controls.Add(signingText);
        root.Controls.Add(group);
        root.Controls.Add(buttons);
        root.Controls.Add(logBox);
        Controls.Add(root);

        // Keep a sensible minimum width even when labels are short.
        root.MinimumSize = new Size(440, 0);
    }

    void LoadSettings()
    {
        config.Fps = config.Fps >= 45 ? 60 : 30;
        fpsSlider.Value = config.Fps;
        fpsValue.Text = $"{config.Fps} fps";
        bitrateSlider.Value = config.BitrateMbps;
        if (config.BitrateMbps != bitrateSlider.Value) { config.BitrateMbps = bitrateSlider.Value; config.Save(); }
        bitrateLabel.Text = $"{bitrateSlider.Value} Mbit/s";
        touchBox.Checked = config.TouchInput;
        extendBox.Checked = config.AutoExtend && config.RestoreOnExit;

        // Video settings need a restart of the stream (debounced); the rest applies at once.
        fpsSlider.ValueChanged += (_, _) =>
        {
            int fps = fpsSlider.Value;
            if (fps == 0)
            {
                // Freeze: keep the stream open, just stop sending new pictures.
                FlvRelay.Paused = true;
                fpsValue.Text = L.T("zmrazeno", "frozen");
                Log.Write(L.T("Obraz zmrazen.", "Picture frozen."));
                return;
            }
            fpsValue.Text = $"{fps} fps";
            bool wasFrozen = FlvRelay.Paused;
            FlvRelay.Paused = false;
            if (wasFrozen) Log.Write(L.T("Obraz znovu běží.", "Picture running again."));
            if (fps != config.Fps) { config.Fps = fps; ScheduleApply(); }
        };
        bitrateSlider.ValueChanged += (_, _) => { bitrateLabel.Text = $"{bitrateSlider.Value} Mbit/s"; config.BitrateMbps = bitrateSlider.Value; ScheduleApply(); };
        touchBox.CheckedChanged += (_, _) => { config.TouchInput = touchBox.Checked; config.Save(); };
        extendBox.CheckedChanged += (_, _) => { config.AutoExtend = config.RestoreOnExit = extendBox.Checked; config.Save(); };
        updatingSide = true;
        sideSwitch.Checked = config.IpadOnRight ?? true;
        updatingSide = false;
        sideSwitch.CheckedChanged += (_, _) =>
        {
            if (updatingSide) return;
            config.IpadOnRight = sideSwitch.Checked;
            config.Save();
            Log.Write(sideSwitch.Checked ? L.T("iPad bude vpravo od laptopu.", "iPad will be to the right of the laptop.")
                                         : L.T("iPad bude vlevo od laptopu.", "iPad will be to the left of the laptop."));
            RestartStream();
        };
    }

    void ApplyTheme(Control parent)
    {
        BackColor = Bg;
        ForeColor = Beige;
        foreach (Control c in parent.Controls)
        {
            switch (c)
            {
                case StepSlider sl:
                    sl.TrackColor = Track; sl.FillColor = Beige; sl.KnobColor = Color.White; sl.TickTextColor = Dim;
                    break;
                case LangButton lb:
                    lb.ForeColor = Beige; lb.BorderColor = Beige; lb.HoverColor = ButtonBg;
                    break;
                case ToggleSwitch t:
                    t.OnColor = Green; t.OffColor = Track; t.NeutralColor = ButtonBg; t.ForeColor = Beige;
                    break;
                case Button b:
                    b.FlatStyle = FlatStyle.Flat;
                    b.BackColor = ButtonBg;
                    b.ForeColor = Beige;
                    b.FlatAppearance.BorderColor = Track;
                    b.FlatAppearance.MouseOverBackColor = Color.FromArgb(60, 82, 130);
                    b.Padding = new Padding(8, 2, 8, 2);
                    break;
                case TextBox tb:
                    tb.BackColor = Color.FromArgb(14, 20, 36);
                    tb.ForeColor = Color.FromArgb(200, 205, 215);
                    tb.BorderStyle = BorderStyle.FixedSingle;
                    break;
                case GroupBox g:
                    g.ForeColor = Beige;
                    g.BackColor = Bg;
                    break;
                case Label l when l == infoText || l == statsText || l == signingText:
                    l.ForeColor = Dim;
                    break;
                case Label l when l != statusDot:
                    l.ForeColor = Beige;
                    break;
            }
            if (c is not StepSlider && c is not ToggleSwitch && c.HasChildren) ApplyTheme(c);
        }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    void UseDarkTitleBar()
    {
        int on = 1;
        try { DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)); } catch { }
    }


    void UpdateStartStopText() =>
        startStop.Text = engine.Running ? L.T("Zastavit", "Stop") : L.T("Spustit", "Start");

    void UpdateLogButtonText() =>
        showLog.Text = logBox.Visible ? L.T("Podrobnosti ▴", "Details ▴") : L.T("Podrobnosti ▾", "Details ▾");

    /// <summary>Sets every fixed text in the current language.</summary>
    void ApplyTexts()
    {
        langButton.Text = L.En ? "EN" : "CZ";
        if (string.IsNullOrEmpty(statusText.Text)) statusText.Text = L.T("Spouštím…", "Starting…");
        group.Text = L.T("Nastavení", "Settings");
        fpsLabel.Text = L.T("Snímků za sekundu:", "Frames per second:");
        brLabel.Text = L.T("Ostrost:", "Sharpness:");
        sideLabel.Text = L.T("Poloha iPadu:", "iPad position:");
        leftLabel.Text = L.T("vlevo", "left");
        rightLabel.Text = L.T("vpravo", "right");
        touchBox.Text = L.T("Ovládat počítač dotykem z iPadu", "Control the PC by touching the iPad");
        extendBox.Text = L.T("Při spuštění přepnout na „Rozšířit“ a po zavření vrátit", "Switch to “Extend” on start and back on exit");
        if (menuOpen != null) menuOpen.Text = L.T("Otevřít", "Open");
        if (menuExit != null) menuExit.Text = L.T("Ukončit", "Exit");
        if (FlvRelay.Paused) fpsValue.Text = L.T("zmrazeno", "frozen");
        fpsSlider.Invalidate();
        UpdateStartStopText();
        UpdateLogButtonText();
        if (signingExpiry == null) signingText.Text = L.T("Podpis aplikace v iPadu: zjistí se po připojení", "iPad app signature: shown after the iPad connects");
        else UpdateSigningText();
    }

    void ScheduleApply()
    {
        applyTimer.Stop();
        applyTimer.Start();
    }

    void RestartWithNewSettings()
    {
        config.Save();
        if (!engine.Running) return;
        Log.Write(L.T("Nastavení změněno, restartuji přenos…", "Settings changed, restarting the stream…"));
        RestartStream();
    }

    async void ToggleRunning()
    {
        startStop.Enabled = false;
        try
        {
            if (engine.Running)
            {
                statusText.Text = L.T("Zastavuji…", "Stopping…");
                await Task.Run(engine.Stop);   // keep the window responsive while the stream ends
                // Like closing with X: turn the second screen off. "Start" switches it on again.
                if (config.RestoreOnExit) DisplayTopology.LaptopScreenOnly();
            }
            else engine.Start();
        }
        finally
        {
            startStop.Enabled = true;
            UpdateStartStopText();
        }
    }

    async void RestartStream()
    {
        if (!engine.Running) return;
        await Task.Run(engine.Stop);
        engine.Start();
        UpdateStartStopText();
    }

    void UpdateSigningText()
    {
        if (signingExpiry is not DateTimeOffset expiry) return;
        var left = expiry - DateTimeOffset.Now;
        string when = expiry.ToLocalTime().ToString("d. M. H:mm");
        if (left <= TimeSpan.Zero)
        {
            signingText.Text = L.T($"Podpis aplikace v iPadu vypršel {when} – obnovte ji v Sideloadly",
                                   $"The iPad app's signature expired {when} – refresh it in Sideloadly");
            signingText.ForeColor = Color.FromArgb(210, 50, 50);
            return;
        }
        string remaining = left.TotalDays >= 1
            ? L.T($"ještě {(int)left.TotalDays} {Days((int)left.TotalDays)}", $"{(int)left.TotalDays} day{((int)left.TotalDays == 1 ? "" : "s")} left")
            : L.T($"ještě {Math.Max(1, (int)left.TotalHours)} h", $"{Math.Max(1, (int)left.TotalHours)} h left");
        signingText.Text = L.T($"Podpis aplikace v iPadu platí do {when} ({remaining})",
                               $"The iPad app's signature is valid until {when} ({remaining})");
        signingText.ForeColor = left.TotalDays < 2 ? Color.FromArgb(240, 160, 40) : Dim;
    }

    static string Days(int n) => n == 1 ? "den" : n is >= 2 and <= 4 ? "dny" : "dní";

    void ToggleLog()
    {
        logBox.Visible = !logBox.Visible;
        UpdateLogButtonText();
    }

    void ShowState(EngineState state, string text)
    {
        statusText.Text = text;
        statusDot.ForeColor = state switch
        {
            EngineState.Streaming => Green,
            EngineState.Waiting => Color.FromArgb(230, 160, 20),
            EngineState.Error => Color.FromArgb(210, 50, 50),
            _ => Dim,
        };
        if (state != EngineState.Streaming) statsText.Text = "";
        UpdateStartStopText();
        tray.Text = ("iPad Monitor – " + text).Length > 63 ? ("iPad Monitor – " + text)[..63] : "iPad Monitor – " + text;
    }

    void AppendLog(string line)
    {
        if (logBox.Lines.Length > 300) logBox.Lines = logBox.Lines[^200..];
        logBox.AppendText(line + Environment.NewLine);
    }

    void HideToTray()
    {
        Hide();
        tray.ShowBalloonTip(2000, "iPad Monitor", L.T("Program běží dál. Otevřete ho dvojklikem na ikonu.",
                                                     "Still running. Double-click the icon to open it."), ToolTipIcon.None);
    }

    void ShowFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    void Ui(Action action)
    {
        if (IsDisposed) return;
        if (!IsHandleCreated) { action(); return; }
        try { BeginInvoke(action); } catch (ObjectDisposedException) { } catch (InvalidOperationException) { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        applyTimer.Stop();
        signingTimer.Stop();
        engine.Stop();
        // Turn the second (virtual) screen off whenever the program closes – by the X button,
        // the tray menu or Windows shutdown – even if Windows was already in "Extend" at start.
        if (config.RestoreOnExit) DisplayTopology.LaptopScreenOnly();
        tray.Visible = false;
        tray.Dispose();
        base.OnFormClosing(e);
    }
}
