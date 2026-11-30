using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace IpadMonitorHost;

enum EngineState { Working, Waiting, Streaming, Error, Stopped }

/// <summary>
/// Finds the display, picks the encoder and streams to the iPad on a background
/// thread. The window only shows its state, so the UI never slows the video down.
/// </summary>
sealed class Engine
{
    const int IpadPort = 2345;

    public event Action<EngineState, string>? StateChanged;
    public event Action<string>? InfoChanged;
    /// <summary>Raised when the stream thread has ended (stopped or failed).</summary>
    public event Action? Finished;
    /// <summary>When the iPad app's signature expires (sent by the iPad after connecting).</summary>
    public event Action<DateTimeOffset>? SigningExpiryChanged;
    /// <summary>Which side of the laptop the iPad display is on (true = right).</summary>
    public event Action<bool>? SideChanged;

    readonly Config config;
    readonly string? ip;
    CancellationTokenSource? stopSource;
    Thread? thread;
    string lastStatus = "";

    /// <summary>True when this program switched Windows to "Extend" (so it can switch back on exit).</summary>
    public bool SwitchedTopology { get; private set; }
    /// <summary>True while streaming (or trying to connect) and no stop was requested.</summary>
    public bool Running => thread?.IsAlive == true && stopSource?.IsCancellationRequested == false;
    readonly object gate = new();

    public Engine(Config config, string? ip)
    {
        this.config = config;
        this.ip = ip;
    }

    public void Start()
    {
        lock (gate)
        {
            if (Running) return;
            // A previous run that is still shutting down must finish first (never two streams at once).
            thread?.Join(8000);
            stopSource = new CancellationTokenSource();
            var token = stopSource.Token;
            lastStatus = "";
            thread = new Thread(() => Run(token)) { IsBackground = true, Name = "stream" };
            thread.Start();
        }
    }

    /// <summary>Stops streaming and waits until the stream has really ended. Call off the UI thread.</summary>
    public void Stop()
    {
        Thread? t;
        lock (gate)
        {
            stopSource?.Cancel();
            t = thread;
        }
        t?.Join(8000);
        Set(EngineState.Stopped, () => L.T("Zastaveno", "Stopped"));
    }

    EngineState lastState = EngineState.Working;
    Func<string>? lastText;
    Func<string>? lastInfo;

    void Set(EngineState state, Func<string> text)
    {
        // After Stop was pressed, ignore late messages from the ending stream.
        if (state != EngineState.Stopped && stopSource?.IsCancellationRequested == true) return;
        string t = text();
        if (t == lastStatus) return;
        lastStatus = t;
        lastState = state;
        lastText = text;
        Log.Write(t);
        StateChanged?.Invoke(state, t);
    }

    void Info(Func<string> text)
    {
        lastInfo = text;
        InfoChanged?.Invoke(text());
    }

    /// <summary>Sends the current status and info again (after the language changed).</summary>
    public void Refresh()
    {
        if (lastText != null) StateChanged?.Invoke(lastState, lastText());
        if (lastInfo != null) InfoChanged?.Invoke(lastInfo());
    }

    void Run(CancellationToken stop)
    {
        try
        {
            RunInner(stop);
        }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            Set(EngineState.Error, () => L.T($"Chyba: {e.Message}", $"Error: {e.Message}"));
        }
        catch { /* stopping */ }
        finally
        {
            Finished?.Invoke();
        }
    }

    void RunInner(CancellationToken stop)
    {
        Set(EngineState.Working, () => L.T("Připravuji…", "Preparing…"));

        // 1) Find the display. If Windows shows only the laptop screen, switch to "Extend".
        var monitors = Monitors.List();
        if (config.AutoExtend && Monitors.PickDefault(monitors) == null)
        {
            Log.Write(L.T("Přepínám Windows na „Rozšířit tyto displeje“…", "Switching Windows to “Extend these displays”…"));
            if (DisplayTopology.Extend())
            {
                for (int i = 0; i < 20 && Monitors.PickDefault(monitors) == null; i++)
                {
                    if (stop.WaitHandle.WaitOne(250)) return;
                    monitors = Monitors.List();
                }
                if (Monitors.PickDefault(monitors) != null) SwitchedTopology = true;
            }
            else Log.Write(L.T("Přepnutí se nepovedlo, stiskněte Win + P › Rozšířit.", "Switching failed, press Win + P › Extend."));
        }
        foreach (var m in monitors) Log.Write("Monitor: " + m);

        MonitorInfo? target = monitors.FirstOrDefault(m => m.Adapter == config.Adapter && m.Output == config.Output)
                              ?? Monitors.PickDefault(monitors);
        if (target == null)
        {
            Set(EngineState.Error, () => L.T("Nenašel jsem druhý monitor. Zkontrolujte Virtual Display Driver a Win + P › Rozšířit.", "No second display found. Check Virtual Display Driver and Win + P › Extend."));
            return;
        }

        // Put the iPad display on the chosen side of the laptop screen.
        if (config.IpadOnRight is bool wantRight && DisplayLayout.IsRight(target) != wantRight)
        {
            Log.Write(wantRight ? L.T("Přesouvám iPad vpravo od laptopu…", "Moving the iPad to the right of the laptop…") : L.T("Přesouvám iPad vlevo od laptopu…", "Moving the iPad to the left of the laptop…"));
            if (DisplayLayout.Place(target, wantRight))
            {
                for (int i = 0; i < 10; i++)
                {
                    if (stop.WaitHandle.WaitOne(200)) return;
                    var again = Monitors.List();
                    var moved = again.FirstOrDefault(m => m.DeviceName == target.DeviceName);
                    if (moved != null && DisplayLayout.IsRight(moved) == wantRight) { target = moved; break; }
                }
            }
            else Log.Write(L.T("Přesunutí se nepovedlo, přetáhněte monitor v Nastavení › Systém › Obrazovka.", "Moving failed, drag the display in Settings › System › Display."));
        }
        SideChanged?.Invoke(DisplayLayout.IsRight(target));

        // 2) Pick the encoder.
        Encoder.Profile? profile = Encoder.All.FirstOrDefault(p => p.Name == config.Encoder);
        if (profile == null)
        {
            Set(EngineState.Working, () => L.T("Vybírám nejrychlejší kodér pro tento počítač…", "Choosing the fastest encoder for this PC…"));
            profile = Encoder.Detect(target, config);
            if (profile == null)
            {
                Set(EngineState.Error, () => L.T("Žádný kodér nefunguje. Je vedle programu soubor ffmpeg.exe?", "No encoder works. Is ffmpeg.exe next to the program?"));
                return;
            }
            config.Encoder = profile.Name;
            config.Save();
        }
        Info(() => L.T($"Monitor {target.Width} × {target.Height} · kodér {profile.Description} · {config.Fps} fps · {config.BitrateMbps} Mbit/s", $"Display {target.Width} × {target.Height} · encoder {profile.Description} · {config.Fps} fps · {config.BitrateMbps} Mbit/s"));

        if (ip == null && !Usbmux.ServiceAvailable())
        {
            Set(EngineState.Error, () => L.T("Chybí služba Apple Mobile Device. Nainstalujte iTunes z webu Applu a restartujte PC.", "Apple Mobile Device service is missing. Install iTunes from Apple's website and restart the PC."));
            return;
        }

        // 3) Connect and stream until stopped.
        while (!stop.IsCancellationRequested)
        {
            Socket? socket = null;
            try { socket = ip != null ? ConnectTcp(ip) : ConnectUsb(); }
            catch (Exception e) { Set(EngineState.Waiting, () => L.T($"Chyba připojení: {e.Message}", $"Connection error: {e.Message}")); }

            if (socket == null)
            {
                if (stop.WaitHandle.WaitOne(1000)) return;
                continue;
            }

            Set(EngineState.Streaming, () => L.T("Připojeno – iPad zobrazuje obraz", "Connected – the iPad is showing the picture"));
            try { RunSession(socket, target, profile, stop); }
            catch (Exception e) { Log.Write(L.T($"Spojení skončilo: {e.Message}", $"Connection ended: {e.Message}")); }
            finally { socket.Dispose(); }
            Log.Statistics("");
            if (stop.IsCancellationRequested) return;
            Set(EngineState.Waiting, () => L.T("iPad odpojen, čekám na nové připojení…", "iPad disconnected, waiting for it to reconnect…"));
            if (stop.WaitHandle.WaitOne(500)) return;
        }
    }

    Socket? ConnectUsb()
    {
        var devices = Usbmux.ListDevices().Where(d => d.ConnectionType == "USB").ToList();
        if (devices.Count == 0)
        {
            Set(EngineState.Waiting, () => L.T("Připojte iPad kabelem a odemkněte ho", "Connect the iPad with a cable and unlock it"));
            return null;
        }
        foreach (var d in devices)
        {
            var s = Usbmux.Connect(d.Id, IpadPort);
            if (s != null) return s;
        }
        Set(EngineState.Waiting, () => L.T("iPad je připojený – otevřete na něm aplikaci Monitor", "iPad connected – open the Monitor app on it"));
        return null;
    }

    Socket? ConnectTcp(string address)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            var task = s.ConnectAsync(IPAddress.Parse(address), IpadPort);
            if (!task.Wait(2000)) { s.Dispose(); Set(EngineState.Waiting, () => L.T($"Čekám na iPad ({address}) – otevřete aplikaci Monitor", $"Waiting for the iPad ({address}) – open the Monitor app")); return null; }
            return s;
        }
        catch
        {
            s.Dispose();
            Set(EngineState.Waiting, () => L.T($"Čekám na iPad ({address}) – otevřete aplikaci Monitor", $"Waiting for the iPad ({address}) – open the Monitor app"));
            return null;
        }
    }

    void RunSession(Socket socket, MonitorInfo target, Encoder.Profile profile, CancellationToken stop)
    {
        socket.NoDelay = true;
        socket.SendBufferSize = 64 * 1024; // small buffer = less hidden delay
        using var net = new NetworkStream(socket, ownsSocket: false);

        var psi = new ProcessStartInfo(Encoder.FfmpegPath(), Encoder.Arguments(profile, target, config, test: false))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var ffmpeg = Process.Start(psi)!;
        try { ffmpeg.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
        ffmpeg.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Log.Write("ffmpeg: " + e.Data); };
        ffmpeg.BeginErrorReadLine();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var relay = new FlvRelay(ffmpeg.StandardOutput.BaseStream, net, config.Fps);

        // iPad → PC: frame acks and touch input.
        var inputTask = Task.Run(() =>
        {
            var mouse = new MouseInput(target);
            var buf = new byte[4096];
            int have = 0;
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    int n = net.Read(buf, have, buf.Length - have);
                    if (n <= 0) break;
                    have += n;
                    int off = 0;
                    while (have - off >= 9)
                    {
                        if (buf[off] == 6) relay.Ack(BitConverter.ToUInt32(buf, off + 1));
                        else if (buf[off] == 7) SigningExpiryChanged?.Invoke(DateTimeOffset.FromUnixTimeSeconds(BitConverter.ToInt64(buf, off + 1)));
                        else if (config.TouchInput) mouse.Handle(buf.AsSpan(off, 9));
                        off += 9;
                    }
                    Buffer.BlockCopy(buf, off, buf, 0, have - off);
                    have -= off;
                }
            }
            catch { /* connection closed */ }
            cts.Cancel();
        });

        // PC → iPad: video.
        var videoThread = new Thread(() =>
        {
            try { relay.Run(cts.Token); }
            catch { /* iPad gone */ }
            cts.Cancel();
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "video" };
        videoThread.Start();

        cts.Token.WaitHandle.WaitOne();
        try { if (!ffmpeg.HasExited) ffmpeg.Kill(entireProcessTree: true); } catch { }
        try { socket.Shutdown(SocketShutdown.Both); } catch { }
        inputTask.Wait(1500);
        videoThread.Join(1500);
        if (ffmpeg.HasExited && ffmpeg.ExitCode != 0 && ffmpeg.ExitCode != -1 && !stop.IsCancellationRequested)
            Log.Write(L.T($"ffmpeg skončil s kódem {ffmpeg.ExitCode}", $"ffmpeg exited with code {ffmpeg.ExitCode}"));
    }
}
