using System.Runtime.InteropServices;

namespace IpadMonitorHost;

/// <summary>A display as DXGI (and therefore ffmpeg's ddagrab) sees it.</summary>
record MonitorInfo(int Adapter, int Output, string AdapterName, string DeviceName,
                   int Left, int Top, int Right, int Bottom, bool Primary)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public override string ToString() =>
        L.T($"GPU {Adapter} ({AdapterName}), výstup {Output}: {DeviceName} {Width}x{Height} na [{Left},{Top}]{(Primary ? " – hlavní" : "")}", $"GPU {Adapter} ({AdapterName}), output {Output}: {DeviceName} {Width}x{Height} at [{Left},{Top}]{(Primary ? " – main" : "")}");
}

/// <summary>Enumerates DXGI adapters and outputs via raw COM vtable calls (no extra packages).</summary>
static unsafe class Monitors
{
    static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(in Guid riid, out IntPtr factory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DXGI_OUTPUT_DESC
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow; public int LuidHigh;
        public uint Flags;
    }

    static IntPtr Method(IntPtr obj, int slot) => (*(IntPtr**)obj)[slot];

    static void Release(IntPtr obj)
    {
        if (obj != IntPtr.Zero)
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Method(obj, 2))(obj);
    }

    public static List<MonitorInfo> List()
    {
        var result = new List<MonitorInfo>();
        if (CreateDXGIFactory1(IID_IDXGIFactory1, out var factory) < 0) return result;
        try
        {
            for (uint a = 0; ; a++)
            {
                IntPtr adapter;
                // IDXGIFactory1::EnumAdapters1 = slot 12
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Method(factory, 12))(factory, a, &adapter);
                if (hr < 0) break;
                try
                {
                    // IDXGIAdapter1::GetDesc1 = slot 10
                    var adesc = new DXGI_ADAPTER_DESC1();
                    IntPtr abuf = Marshal.AllocHGlobal(Marshal.SizeOf<DXGI_ADAPTER_DESC1>());
                    string adapterName = "?";
                    try
                    {
                        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Method(adapter, 10))(adapter, abuf) >= 0)
                        {
                            adesc = Marshal.PtrToStructure<DXGI_ADAPTER_DESC1>(abuf);
                            adapterName = adesc.Description;
                        }
                    }
                    finally { Marshal.FreeHGlobal(abuf); }

                    for (uint o = 0; ; o++)
                    {
                        IntPtr output;
                        // IDXGIAdapter::EnumOutputs = slot 7
                        hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Method(adapter, 7))(adapter, o, &output);
                        if (hr < 0) break;
                        try
                        {
                            IntPtr obuf = Marshal.AllocHGlobal(Marshal.SizeOf<DXGI_OUTPUT_DESC>());
                            try
                            {
                                // IDXGIOutput::GetDesc = slot 7
                                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Method(output, 7))(output, obuf) >= 0)
                                {
                                    var d = Marshal.PtrToStructure<DXGI_OUTPUT_DESC>(obuf);
                                    if (d.AttachedToDesktop != 0)
                                        result.Add(new MonitorInfo((int)a, (int)o, adapterName.Trim(), d.DeviceName.Trim(),
                                            d.Left, d.Top, d.Right, d.Bottom, d.Left == 0 && d.Top == 0));
                                }
                            }
                            finally { Marshal.FreeHGlobal(obuf); }
                        }
                        finally { Release(output); }
                    }
                }
                finally { Release(adapter); }
            }
        }
        finally { Release(factory); }
        return result;
    }

    /// <summary>Picks the display to send to the iPad: the extra (virtual) one, not the laptop screen.</summary>
    public static MonitorInfo? PickDefault(List<MonitorInfo> all)
    {
        var others = all.Where(m => !m.Primary).ToList();
        if (others.Count == 0) return null;
        // Prefer a display with the iPad's aspect ratio (2360x1640 ≈ 1.44).
        var ipadLike = others.FirstOrDefault(m =>
        {
            double r = (double)Math.Max(m.Width, m.Height) / Math.Max(1, Math.Min(m.Width, m.Height));
            return Math.Abs(r - 2360.0 / 1640.0) < 0.03;
        });
        return ipadLike ?? others.Last();
    }

    // ---- Virtual screen metrics for mouse injection ----
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    public static (int X, int Y, int W, int H) VirtualScreen() =>
        (GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));
}
