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

    readonly ComboBox fpsBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    readonly TrackBar bitrateBar = new() { Minimum = 5, Maximum = 40, TickFrequency = 5, SmallChange = 1, LargeChange = 5, Width = 200 };
    readonly Label bitrateLabel = new() { AutoSize = true };
    readonly CheckBox touchBox = new() { AutoSize = true, Text = "Ovládat počítač dotykem z iPadu" };
    readonly CheckBox extendBox = new() { AutoSize = true, Text = "Při spuštění přepnout na „Rozšířit“ a po zavření vrátit" };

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
        ClientSize = new Size(460, 300);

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
        int x = 16, w = ClientSize.Width - 32;
        statusDot.Location = new Point(x - 2, 10);
        statusText.SetBounds(x + 28, 16, w - 28, 24);
        infoText.SetBounds(x, 48, w, 18);
        statsText.SetBounds(x, 68, w, 18);

        var group = new GroupBox { Text = "Nastavení", Bounds = new Rectangle(x, 94, w, 148) };
        var fpsLabel = new Label { Text = "Snímků za sekundu:", AutoSize = true, Location = new Point(12, 26) };
        fpsBox.Location = new Point(150, 22);
        fpsBox.Items.AddRange(new object[] { "30", "60" });
        var brLabel = new Label { Text = "Ostrost (Mbit/s):", AutoSize = true, Location = new Point(12, 58) };
        bitrateBar.Location = new Point(144, 52);
        bitrateLabel.Location = new Point(350, 58);
        touchBox.Location = new Point(12, 92);
        extendBox.Location = new Point(12, 116);
        group.Controls.AddRange(new Control[] { fpsLabel, fpsBox, brLabel, bitrateBar, bitrateLabel, touchBox, extendBox });

        startStop.Location = new Point(x, 254);
        showLog.Location = new Point(x + w - showLog.Width, 254);
        logBox.SetBounds(x, 296, w, 150);

        Controls.AddRange(new Control[] { statusDot, statusText, infoText, statsText, group, startStop, showLog, logBox });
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

    void ToggleLog()
    {
        logBox.Visible = !logBox.Visible;
        showLog.Text = logBox.Visible ? "Podrobnosti ▴" : "Podrobnosti ▾";
        ClientSize = new Size(ClientSize.Width, logBox.Visible ? 460 : 300);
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
        engine.Stop();
        if (engine.SwitchedTopology && config.RestoreOnExit) DisplayTopology.LaptopScreenOnly();
        tray.Visible = false;
        tray.Dispose();
        base.OnFormClosing(e);
    }
}
