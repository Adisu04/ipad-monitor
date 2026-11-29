namespace IpadMonitorHost;

/// <summary>Messages for the window (and the console when run from one).</summary>
static class Log
{
    public static event Action<string>? Line;
    public static event Action<string>? Stats;

    public static void Write(string text)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {text}";
        Line?.Invoke(line);
    }

    public static void Statistics(string text) => Stats?.Invoke(text);
}
