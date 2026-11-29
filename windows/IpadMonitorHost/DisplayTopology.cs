using System.Runtime.InteropServices;

namespace IpadMonitorHost;

/// <summary>Switches Windows between "Extend" and "Show only on 1" (same as Win+P).</summary>
static class DisplayTopology
{
    const uint SDC_TOPOLOGY_INTERNAL = 0x00000001;
    const uint SDC_TOPOLOGY_EXTEND = 0x00000004;
    const uint SDC_APPLY = 0x00000080;

    [DllImport("user32.dll")]
    static extern int SetDisplayConfig(uint numPathArrayElements, IntPtr pathArray,
                                       uint numModeInfoArrayElements, IntPtr modeInfoArray, uint flags);

    public static bool Extend() =>
        SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SDC_TOPOLOGY_EXTEND | SDC_APPLY) == 0;

    public static bool LaptopScreenOnly() =>
        SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SDC_TOPOLOGY_INTERNAL | SDC_APPLY) == 0;

    // ---- run code when the console window is closed / Ctrl+C ----
    delegate bool ConsoleCtrlHandler(int ctrlType);
    [DllImport("kernel32.dll")]
    static extern bool SetConsoleCtrlHandler(ConsoleCtrlHandler handler, bool add);
    static ConsoleCtrlHandler? handler; // keep alive
    static int ran;

    public static void OnExit(Action action)
    {
        void RunOnce() { if (Interlocked.Exchange(ref ran, 1) == 0) { try { action(); } catch { } } }
        handler = _ => { RunOnce(); return false; };
        SetConsoleCtrlHandler(handler, true);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RunOnce();
    }
}
