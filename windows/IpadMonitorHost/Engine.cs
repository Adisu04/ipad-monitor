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
    public bool Running => thread?.IsAlive == true;

    public Engine(Config config, string? ip)
    {
        this.config = config;
        this.ip = ip;
    }

    public void Start()
    {
        if (Running) return;
        stopSource = new CancellationTokenSource();
        var token = stopSource.Token;
        lastStatus = "";
        thread = new Thread(() => Run(token)) { IsBackground = true, Name = "stream" };
        thread.Start();
    }

    public void Stop()
    {
        stopSource?.Cancel();
        thread?.Join(5000);
        thread = null;
        Set(EngineState.Stopped, "Zastaveno");
    }

    void Set(EngineState state, string text)
    {
        if (text == lastStatus) return;
        lastStatus = text;
        Log.Write(text);
        StateChanged?.Invoke(state, text);
    }

    void Run(CancellationToken stop)
    {
        try { RunInner(stop); }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            Set(EngineState.Error, $"Chyba: {e.Message}");
        }
        catch { /* stopping */ }
    }

    void RunInner(CancellationToken stop)
    {
        Set(EngineState.Working, "Připravuji…");

        // 1) Find the display. If Windows shows only the laptop screen, switch to "Extend".
        var monitors = Monitors.List();
        if (config.AutoExtend && Monitors.PickDefault(monitors) == null)
        {
            Log.Write("Přepínám Windows na „Rozšířit tyto displeje“…");
            if (DisplayTopology.Extend())
            {
                for (int i = 0; i < 20 && Monitors.PickDefault(monitors) == null; i++)
                {
                    if (stop.WaitHandle.WaitOne(250)) return;
                    monitors = Monitors.List();
                }
                if (Monitors.PickDefault(monitors) != null) SwitchedTopology = true;
            }
            else Log.Write("Přepnutí se nepovedlo, stiskněte Win + P › Rozšířit.");
        }
        foreach (var m in monitors) Log.Write("Monitor: " + m);

        MonitorInfo? target = monitors.FirstOrDefault(m => m.Adapter == config.Adapter && m.Output == config.Output)
                              ?? Monitors.PickDefault(monitors);
        if (target == null)
        {
            Set(EngineState.Error, "Nenašel jsem druhý monitor. Zkontrolujte Virtual Display Driver a Win + P › Rozšířit.");
            return;
        }

        // Put the iPad display on the chosen side of the laptop screen.
        if (config.IpadOnRight is bool wantRight && DisplayLayout.IsRight(target) != wantRight)
        {
            Log.Write(wantRight ? "Přesouvám iPad vpravo od laptopu…" : "Přesouvám iPad vlevo od laptopu…");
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
            else Log.Write("Přesunutí se nepovedlo, přetáhněte monitor v Nastavení › Systém › Obrazovka.");
        }
        SideChanged?.Invoke(DisplayLayout.IsRight(target));

        // 2) Pick the encoder.
        Encoder.Profile? profile = Encoder.All.FirstOrDefault(p => p.Name == config.Encoder);
        if (profile == null)
        {
            Set(EngineState.Working, "Vybírám nejrychlejší kodér pro tento počítač…");
            profile = Encoder.Detect(target, config);
            if (profile == null)
            {
                Set(EngineState.Error, "Žádný kodér nefunguje. Je vedle programu soubor ffmpeg.exe?");
                return;
            }
            config.Encoder = profile.Name;
            config.Save();
        }
        InfoChanged?.Invoke($"Monitor {target.Width} × {target.Height} · kodér {profile.Description} · {config.Fps} fps · {config.BitrateMbps} Mbit/s");

        if (ip == null && !Usbmux.ServiceAvailable())
        {
            Set(EngineState.Error, "Chybí služba Apple Mobile Device. Nainstalujte iTunes z webu Applu a restartujte PC.");
            return;
        }

        // 3) Connect and stream until stopped.
        while (!stop.IsCancellationRequested)
        {
            Socket? socket = null;
            try { socket = ip != null ? ConnectTcp(ip) : ConnectUsb(); }
            catch (Exception e) { Set(EngineState.Waiting, $"Chyba připojení: {e.Message}"); }

            if (socket == null)
            {
                if (stop.WaitHandle.WaitOne(1000)) return;
                continue;
            }

            Set(EngineState.Streaming, "Připojeno – iPad zobrazuje obraz");
            try { RunSession(socket, target, profile, stop); }
            catch (Exception e) { Log.Write($"Spojení skončilo: {e.Message}"); }
            finally { socket.Dispose(); }
            Log.Statistics("");
            if (stop.IsCancellationRequested) return;
            Set(EngineState.Waiting, "iPad odpojen, čekám na nové připojení…");
            if (stop.WaitHandle.WaitOne(500)) return;
        }
    }

    Socket? ConnectUsb()
    {
        var devices = Usbmux.ListDevices().Where(d => d.ConnectionType == "USB").ToList();
        if (devices.Count == 0)
        {
            Set(EngineState.Waiting, "Připojte iPad kabelem a odemkněte ho");
            return null;
        }
        foreach (var d in devices)
        {
            var s = Usbmux.Connect(d.Id, IpadPort);
            if (s != null) return s;
        }
        Set(EngineState.Waiting, "iPad je připojený – otevřete na něm aplikaci Monitor");
        return null;
    }

    Socket? ConnectTcp(string address)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            var task = s.ConnectAsync(IPAddress.Parse(address), IpadPort);
            if (!task.Wait(2000)) { s.Dispose(); Set(EngineState.Waiting, $"Čekám na iPad ({address}) – otevřete aplikaci Monitor"); return null; }
            return s;
        }
        catch
        {
            s.Dispose();
            Set(EngineState.Waiting, $"Čekám na iPad ({address}) – otevřete aplikaci Monitor");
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
        inputTask.Wait(3000);
        videoThread.Join(3000);
        if (ffmpeg.HasExited && ffmpeg.ExitCode != 0 && ffmpeg.ExitCode != -1 && !stop.IsCancellationRequested)
            Log.Write($"ffmpeg skončil s kódem {ffmpeg.ExitCode}");
    }
}
