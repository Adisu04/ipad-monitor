using System.Text.Json;

namespace IpadMonitorHost;

/// <summary>Settings saved next to the exe in config.json. Edit by hand if needed.</summary>
sealed class Config
{
    /// <summary>Frames per second (30 or 60).</summary>
    public int Fps { get; set; } = 60;
    /// <summary>Video bitrate in Mbit/s. Higher = sharper, USB handles 20–40 easily.</summary>
    public int BitrateMbps { get; set; } = 15;
    /// <summary>Encoder name (nvenc, amf, qsv, mf, x264). Empty = detect automatically.</summary>
    public string Encoder { get; set; } = "";
    /// <summary>Which display to send. -1 = automatic (the non-primary one).</summary>
    public int Adapter { get; set; } = -1;
    public int Output { get; set; } = -1;
    /// <summary>When Windows shows only the laptop screen, switch to "Extend" on start.</summary>
    public bool AutoExtend { get; set; } = true;
    /// <summary>After an automatic switch, go back to "Show only on 1" when the program closes.</summary>
    public bool RestoreOnExit { get; set; } = true;
    /// <summary>Where the iPad display sits: true = right of the laptop, false = left, null = leave as Windows has it.</summary>
    public bool? IpadOnRight { get; set; }
    /// <summary>Window language: "cs" or "en".</summary>
    public string Language { get; set; } = "cs";
    /// <summary>Allow controlling the PC by touching the iPad.</summary>
    public bool TouchInput { get; set; } = true;

    /// <summary>Last known expiry of the iPad app's signature (unix seconds), shown before the iPad connects.</summary>
    public long SigningExpiryUnix { get; set; }

    static string FilePath => Path.Combine(AppContext.BaseDirectory, "config.json");
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static Config Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config();
        }
        catch (Exception e)
        {
            Log.Write(L.T($"config.json nejde načíst ({e.Message}), používám výchozí nastavení.", $"config.json could not be read ({e.Message}), using defaults."));
        }
        return new Config();
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options)); }
        catch { /* read-only folder: ignore */ }
    }
}
