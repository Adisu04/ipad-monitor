using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace IpadMonitorHost;

static class Program
{
    const int IpadPort = 2345;

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.Title = "iPad Monitor";
        Console.WriteLine("iPad Monitor – iPad jako druhý monitor přes USB-C");
        Console.WriteLine("Ukončíte zavřením okna nebo Ctrl+C.\n");

        var config = Config.Load();
        string? ip = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--ip" when i + 1 < args.Length: ip = args[++i]; break;
                case "--fps" when i + 1 < args.Length: config.Fps = int.Parse(args[++i]); break;
                case "--bitrate" when i + 1 < args.Length: config.BitrateMbps = int.Parse(args[++i]); break;
                case "--encoder" when i + 1 < args.Length: config.Encoder = args[++i]; break;
                case "--redetect": config.Encoder = ""; break;
                case "--help":
                case "-h":
                    Console.WriteLine("Volby: --ip <adresa iPadu> (spojení přes Wi-Fi místo USB), --fps 30|60, --bitrate <Mbit/s>,");
                    Console.WriteLine("       --encoder nvenc|amf|qsv|mf|x264, --redetect (znovu vybrat kodér)");
                    return 0;
            }
        }

        // 1) Find the display to send. If Windows shows only the laptop screen, switch to "Extend".
        var monitors = Monitors.List();
        if (config.AutoExtend && Monitors.PickDefault(monitors) == null)
        {
            Console.WriteLine("Přepínám Windows na „Rozšířit tyto displeje“…");
            if (DisplayTopology.Extend())
            {
                for (int i = 0; i < 20 && Monitors.PickDefault(monitors) == null; i++)
                {
                    Thread.Sleep(250);
                    monitors = Monitors.List();
                }
                if (Monitors.PickDefault(monitors) != null && config.RestoreOnExit)
                {
                    DisplayTopology.OnExit(() => DisplayTopology.LaptopScreenOnly());
                    Console.WriteLine("Po zavření programu se vrátí „Zobrazit pouze na 1“.");
                }
            }
            else Console.WriteLine("Přepnutí se nepovedlo, stiskněte Win + P › Rozšířit.");
            Console.WriteLine();
        }
        Console.WriteLine("Nalezené monitory:");
        foreach (var m in monitors) Console.WriteLine("  " + m);
        MonitorInfo? target = monitors.FirstOrDefault(m => m.Adapter == config.Adapter && m.Output == config.Output)
                              ?? Monitors.PickDefault(monitors);
        if (target == null)
        {
            Console.WriteLine("\nNenašel jsem žádný druhý monitor.");
            Console.WriteLine("Nainstalujte Virtual Display Driver (viz návod) a nastavte ve Windows „Rozšířit tyto displeje“.");
            Pause();
            return 1;
        }
        Console.WriteLine($"\nNa iPad posílám: {target}\n");

        // 2) Pick the encoder.
        Encoder.Profile? profile = Encoder.All.FirstOrDefault(p => p.Name == config.Encoder);
        if (profile == null)
        {
            Console.WriteLine("Vybírám nejrychlejší kodér pro tento počítač:");
            profile = Encoder.Detect(target, config);
            if (profile == null)
            {
                Console.WriteLine("\nŽádný kodér nefunguje. Je vedle programu soubor ffmpeg.exe?");
                Pause();
                return 1;
            }
            config.Encoder = profile.Name;
            config.Save();
        }
        Console.WriteLine($"Kodér: {profile.Description}, {config.Fps} fps, {config.BitrateMbps} Mbit/s\n");

        if (ip == null && !Usbmux.ServiceAvailable())
        {
            Console.WriteLine("Nevidím službu Apple Mobile Device Service.");
            Console.WriteLine("Nainstalujte iTunes z webu Applu (apple.com/itunes/download/win64), ne z Microsoft Storu, restartujte PC a program spusťte znovu.");
            Pause();
            return 1;
        }

        // 3) Connect and stream, reconnecting forever.
        string lastStatus = "";
        void Status(string s) { if (s != lastStatus) { Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {s}"); lastStatus = s; } }

        while (true)
        {
            Socket? socket = null;
            try
            {
                socket = ip != null ? ConnectTcp(ip) : ConnectUsb(Status);
            }
            catch (Exception e)
            {
                Status($"Chyba připojení: {e.Message}");
            }

            if (socket == null)
            {
                Thread.Sleep(1000);
                continue;
            }

            Status("iPad připojen, posílám obraz.");
            try { RunSession(socket, target, profile, config); }
            catch (Exception e) { Status($"Spojení skončilo: {e.Message}"); }
            finally { socket.Dispose(); }
            Status("iPad odpojen. Čekám na nové připojení…");
            Thread.Sleep(500);
        }
    }

    static Socket? ConnectUsb(Action<string> status)
    {
        var devices = Usbmux.ListDevices().Where(d => d.ConnectionType == "USB").ToList();
        if (devices.Count == 0)
        {
            status("Čekám na iPad na USB kabelu… (odemkněte iPad a potvrďte „Důvěřovat tomuto počítači“)");
            return null;
        }
        foreach (var d in devices)
        {
            var s = Usbmux.Connect(d.Id, IpadPort);
            if (s != null) return s;
        }
        status("iPad je připojený kabelem. Otevřete na něm aplikaci Monitor.");
        return null;
    }

    static Socket? ConnectTcp(string ip)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            var task = s.ConnectAsync(IPAddress.Parse(ip), IpadPort);
            if (!task.Wait(2000)) { s.Dispose(); return null; }
            return s;
        }
        catch
        {
            s.Dispose();
            return null;
        }
    }

    static void RunSession(Socket socket, MonitorInfo target, Encoder.Profile profile, Config config)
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
        ffmpeg.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Console.WriteLine("  ffmpeg: " + e.Data); };
        ffmpeg.BeginErrorReadLine();

        using var cts = new CancellationTokenSource();
        var relay = new FlvRelay(ffmpeg.StandardOutput.BaseStream, net, config.Fps);

        // iPad → PC: touch messages.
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
                        if (buf[off] == 6) relay.Ack(BitConverter.ToUInt32(buf, off + 1)); // frame shown on iPad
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
        var videoTask = Task.Run(() =>
        {
            try
            {
                relay.Run(cts.Token);
            }
            catch { /* iPad gone */ }
            cts.Cancel();
        });

        cts.Token.WaitHandle.WaitOne();
        try { if (!ffmpeg.HasExited) ffmpeg.Kill(entireProcessTree: true); } catch { }
        try { socket.Shutdown(SocketShutdown.Both); } catch { }
        Task.WaitAll(new[] { inputTask, videoTask }, 3000);
        if (ffmpeg.HasExited && ffmpeg.ExitCode != 0 && ffmpeg.ExitCode != -1)
            Console.WriteLine($"  ffmpeg skončil s kódem {ffmpeg.ExitCode}");
    }

    static void Pause()
    {
        Console.WriteLine("\nStiskněte Enter pro ukončení.");
        try { Console.ReadLine(); } catch { }
    }
}
