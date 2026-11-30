using System.Windows.Forms;

namespace IpadMonitorHost;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var config = Config.Load();
        L.Set(config.Language == "en");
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
            }
        }

        // Only one copy at a time (two would fight over the iPad).
        using var mutex = new Mutex(true, "IpadMonitorHost.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show(L.T("iPad Monitor už běží (podívejte se na ikonu vedle hodin).", "iPad Monitor is already running (look for its icon next to the clock)."), "iPad Monitor",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var engine = new Engine(config, ip);
        Application.Run(new MainForm(config, engine));
        return 0;
    }
}
