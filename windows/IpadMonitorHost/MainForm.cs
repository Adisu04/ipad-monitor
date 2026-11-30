using System.Drawing;
using System.Windows.Forms;

namespace IpadMonitorHost;

/// <summary>Small status window. All streaming work runs in <see cref="Engine"/> on background threads.</summary>
sealed class MainForm : Form
{
    readonly Config config;
    readonly Engine engine;

    readonly Label statusDot = new() { AutoSize = true, Font = new Font("Segoe UI", 16f), Text = "●", ForeColor = Color.Gray };
    readonly Label statusText = new() { AutoSize = false, Font = new Font("Segoe UI Semibold", 11f), Text = "Spouštím…" };
    readonly Label infoText = new() { AutoSize = false, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 9f) };
    readonly Label statsText = new() { AutoSize = false, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 9f) };
    readonly Label signingText = new() { AutoSize = false, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 9f), Text = "Podpis aplikace v iPadu: zjistí se po připojení" };
    readonly System.Windows.Forms.Timer signingTimer = new() { Interval = 60_000 };
    DateTimeOffset? signingExpiry;

    readonly ComboBox fpsBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    readonly TrackBar bitrateBar = new() { Minimum = 5, Maximum = 40, TickFrequency = 5, SmallChange = 1, LargeChange = 5, Width = 200 };
    readonly Label bitrateLabel = new() { AutoSize = true };
    readonly ToggleSwitch touchBox = new() { Text = "Ovládat počítač dotykem z iPadu" };
    readonly ToggleSwitch extendBox = new() { Text = "Při spuštění přepnout na „Rozšířit“ a po zavření vrátit" };
    readonly ToggleSwitch sideSwitch = new() { Neutral = true };
    bool updatingSide;

    readonly Button startStop = new() { Width = 110, Height = 30, Text = "Zastavit" };
    readonly Button showLog = new() { Width = 110, Height = 30, Text = "Podrobnosti ▾" };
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

        tray.Icon = Icon;
        tray.Visible = true;
        tray.DoubleClick += (_, _) => ShowFromTray();
        var menu = new ContextMenuStrip();
        menu.Items.Add("Otevřít", null, (_, _) => ShowFromTray());
        menu.Items.Add("Ukončit", null, (_, _) => { exiting = true; Close(); });
        tray.ContextMenuStrip = menu;

        engine.StateChanged += (state, text) => Ui(() => ShowState(state, text));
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
        statusText.MaximumSize = new Size(400, 0);
        statusText.Margin = new Padding(0, 8, 0, 0);
        statusRow.Controls.AddRange(new Control[] { statusDot, statusText });

        foreach (var l in new[] { infoText, statsText, signingText })
        {
            l.AutoSize = true;
            l.MaximumSize = new Size(430, 0);
            l.Margin = new Padding(2, 2, 0, 2);
            l.MinimumSize = new Size(0, 18);
        }

        var group = new GroupBox { Text = "Nastavení", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10, 6, 10, 8), Margin = new Padding(0, 10, 0, 10), Dock = DockStyle.Fill };
        var grid = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var fpsLabel = new Label { Text = "Snímků za sekundu:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 10, 6) };
        fpsBox.Anchor = AnchorStyles.Left;
        var brLabel = new Label { Text = "Ostrost:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 10, 6) };
        bitrateBar.AutoSize = true;
        bitrateBar.Anchor = AnchorStyles.Left;
        bitrateLabel.Anchor = AnchorStyles.Left;
        bitrateLabel.Margin = new Padding(6, 0, 0, 0);
        touchBox.Margin = new Padding(0, 6, 0, 2);
        extendBox.Margin = new Padding(0, 2, 0, 2);

        grid.Controls.Add(fpsLabel, 0, 0);
        grid.Controls.Add(fpsBox, 1, 0);
        grid.Controls.Add(brLabel, 0, 1);
        grid.Controls.Add(bitrateBar, 1, 1);
        grid.Controls.Add(bitrateLabel, 2, 1);
        var sideLabel = new Label { Text = "Poloha iPadu:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 10, 6) };
        var sideRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left, Margin = new Padding(0) };
        var leftLabel = new Label { Text = "vlevo", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
        var rightLabel = new Label { Text = "vpravo", AutoSize = true, Margin = new Padding(4, 6, 0, 0) };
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

        root.Controls.Add(statusRow);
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
        fpsBox.SelectedItem = config.Fps >= 45 ? "60" : "30";
        bitrateBar.Value = Math.Clamp(config.BitrateMbps, bitrateBar.Minimum, bitrateBar.Maximum);
        bitrateLabel.Text = $"{bitrateBar.Value} Mbit/s";
        touchBox.Checked = config.TouchInput;
        extendBox.Checked = config.AutoExtend && config.RestoreOnExit;

        // Video settings need a restart of the stream (debounced); the rest applies at once.
        fpsBox.SelectedIndexChanged += (_, _) => { config.Fps = fpsBox.SelectedItem as string == "60" ? 60 : 30; ScheduleApply(); };
        bitrateBar.ValueChanged += (_, _) => { bitrateLabel.Text = $"{bitrateBar.Value} Mbit/s"; config.BitrateMbps = bitrateBar.Value; ScheduleApply(); };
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
            Log.Write(sideSwitch.Checked ? "iPad bude vpravo od laptopu." : "iPad bude vlevo od laptopu.");
            if (engine.Running) { engine.Stop(); engine.Start(); }
        };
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
        Log.Write("Nastavení změněno, restartuji přenos…");
        engine.Stop();
        engine.Start();
    }

    void ToggleRunning()
    {
        if (engine.Running) engine.Stop();
        else engine.Start();
        startStop.Text = engine.Running ? "Zastavit" : "Spustit";
    }

    void UpdateSigningText()
    {
        if (signingExpiry is not DateTimeOffset expiry) return;
        var left = expiry - DateTimeOffset.Now;
        string when = expiry.ToLocalTime().ToString("d. M. H:mm");
        if (left <= TimeSpan.Zero)
        {
            signingText.Text = $"Podpis aplikace v iPadu vypršel {when} – obnovte ji v Sideloadly";
            signingText.ForeColor = Color.FromArgb(210, 50, 50);
            return;
        }
        string remaining = left.TotalDays >= 1
            ? $"ještě {(int)left.TotalDays} {Days((int)left.TotalDays)}"
            : $"ještě {Math.Max(1, (int)left.TotalHours)} h";
        signingText.Text = $"Podpis aplikace v iPadu platí do {when} ({remaining})";
        signingText.ForeColor = left.TotalDays < 2 ? Color.FromArgb(200, 120, 0) : Color.DimGray;
    }

    static string Days(int n) => n == 1 ? "den" : n is >= 2 and <= 4 ? "dny" : "dní";

    void ToggleLog()
    {
        logBox.Visible = !logBox.Visible;
        showLog.Text = logBox.Visible ? "Podrobnosti ▴" : "Podrobnosti ▾";
    }

    void ShowState(EngineState state, string text)
    {
        statusText.Text = text;
        statusDot.ForeColor = state switch
        {
            EngineState.Streaming => Color.FromArgb(32, 160, 72),
            EngineState.Waiting => Color.FromArgb(230, 160, 20),
            EngineState.Error => Color.FromArgb(210, 50, 50),
            _ => Color.Gray,
        };
        if (state != EngineState.Streaming) statsText.Text = "";
        startStop.Text = state == EngineState.Stopped || state == EngineState.Error ? "Spustit" : "Zastavit";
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
        tray.ShowBalloonTip(2000, "iPad Monitor", "Program běží dál. Otevřete ho dvojklikem na ikonu.", ToolTipIcon.None);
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
        if (engine.SwitchedTopology && config.RestoreOnExit) DisplayTopology.LaptopScreenOnly();
        tray.Visible = false;
        tray.Dispose();
        base.OnFormClosing(e);
    }
}
