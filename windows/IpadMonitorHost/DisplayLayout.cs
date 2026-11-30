using System.Runtime.InteropServices;

namespace IpadMonitorHost;

/// <summary>Moves the iPad's (virtual) display to the left or right of the laptop screen,
/// like dragging the rectangles in Settings › System › Display.</summary>
static class DisplayLayout
{
    const uint QDC_ONLY_ACTIVE_PATHS = 0x2;
    const uint SDC_USE_SUPPLIED_DISPLAY_CONFIG = 0x20, SDC_APPLY = 0x80, SDC_SAVE_TO_DATABASE = 0x200, SDC_ALLOW_CHANGES = 0x400;
    const int MODE_SOURCE = 1;
    const int GET_SOURCE_NAME = 1;

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    struct PathInfo
    {
        [FieldOffset(0)] public uint SourceAdapterLow;
        [FieldOffset(4)] public int SourceAdapterHigh;
        [FieldOffset(8)] public uint SourceId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    struct ModeInfo
    {
        [FieldOffset(0)] public int InfoType;
        [FieldOffset(4)] public uint Id;
        [FieldOffset(8)] public uint AdapterLow;
        [FieldOffset(12)] public int AdapterHigh;
        // DISPLAYCONFIG_SOURCE_MODE
        [FieldOffset(16)] public uint Width;
        [FieldOffset(20)] public uint Height;
        [FieldOffset(24)] public int PixelFormat;
        [FieldOffset(28)] public int X;
        [FieldOffset(32)] public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SourceName
    {
        public int Type;
        public int Size;
        public uint AdapterLow;
        public int AdapterHigh;
        public uint Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string GdiName;
    }

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PathInfo[] paths,
                                                                   ref uint numModes, [Out] ModeInfo[] modes, IntPtr topologyId);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint numPaths, [In] PathInfo[] paths,
                                                                 uint numModes, [In] ModeInfo[] modes, uint flags);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName request);

    static string GdiName(uint adapterLow, int adapterHigh, uint id)
    {
        var req = new SourceName { Type = GET_SOURCE_NAME, Size = Marshal.SizeOf<SourceName>(), AdapterLow = adapterLow, AdapterHigh = adapterHigh, Id = id };
        return DisplayConfigGetDeviceInfo(ref req) == 0 ? req.GdiName : "";
    }

    /// <summary>Is the given display currently to the right of the main screen?</summary>
    public static bool IsRight(MonitorInfo m) => m.Left >= 0;

    /// <summary>Places display <paramref name="ipad"/> next to the main screen, vertically centred.</summary>
    public static bool Place(MonitorInfo ipad, bool right)
    {
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != 0) return false;
        var paths = new PathInfo[np];
        var modes = new ModeInfo[nm];
        if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return false;

        int ipadIndex = -1, mainIndex = -1;
        for (int i = 0; i < nm; i++)
        {
            if (modes[i].InfoType != MODE_SOURCE) continue;
            if (modes[i].X == 0 && modes[i].Y == 0) mainIndex = i;
            string name = GdiName(modes[i].AdapterLow, modes[i].AdapterHigh, modes[i].Id);
            if (string.Equals(name, ipad.DeviceName, StringComparison.OrdinalIgnoreCase)) ipadIndex = i;
        }
        if (ipadIndex < 0 || mainIndex < 0 || ipadIndex == mainIndex) return false;

        var main = modes[mainIndex];
        ref var pad = ref modes[ipadIndex];
        pad.X = right ? (int)main.Width : -(int)pad.Width;
        pad.Y = ((int)main.Height - (int)pad.Height) / 2;

        return SetDisplayConfig(np, paths, nm, modes,
                   SDC_APPLY | SDC_USE_SUPPLIED_DISPLAY_CONFIG | SDC_SAVE_TO_DATABASE | SDC_ALLOW_CHANGES) == 0;
    }
}
