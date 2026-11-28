using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace IpadMonitorHost;

/// <summary>Turns touch messages from the iPad into Windows mouse events on the iPad's display.</summary>
sealed class MouseInput
{
    const uint INPUT_MOUSE = 0;
    const uint MOVE = 0x0001, LEFTDOWN = 0x0002, LEFTUP = 0x0004, RIGHTDOWN = 0x0008, RIGHTUP = 0x0010,
               WHEEL = 0x0800, HWHEEL = 0x1000, ABSOLUTE = 0x8000, VIRTUALDESK = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public int mouseData; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public MOUSEINPUT mi; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, INPUT[] inputs, int size);

    readonly MonitorInfo monitor;
    double scrollX, scrollY;

    public MouseInput(MonitorInfo monitor) => this.monitor = monitor;

    /// <summary>Handles one 9-byte message: type, float a, float b.</summary>
    public void Handle(ReadOnlySpan<byte> msg)
    {
        byte type = msg[0];
        float a = BinaryPrimitives.ReadSingleLittleEndian(msg.Slice(1, 4));
        float b = BinaryPrimitives.ReadSingleLittleEndian(msg.Slice(5, 4));
        switch (type)
        {
            case 1: Send(Abs(a, b, LEFTDOWN)); break;
            case 2: Send(Abs(a, b, 0)); break;
            case 3: Send(Abs(a, b, LEFTUP)); break;
            case 5: Send(Abs(a, b, RIGHTDOWN)); Send(Abs(a, b, RIGHTUP)); break;
            case 4: Scroll(a, b); break;
        }
    }

    INPUT Abs(float nx, float ny, uint button)
    {
        var (vx, vy, vw, vh) = Monitors.VirtualScreen();
        double px = monitor.Left + Math.Clamp(nx, 0f, 1f) * (monitor.Width - 1);
        double py = monitor.Top + Math.Clamp(ny, 0f, 1f) * (monitor.Height - 1);
        int ax = (int)Math.Round((px - vx) * 65535.0 / Math.Max(1, vw - 1));
        int ay = (int)Math.Round((py - vy) * 65535.0 / Math.Max(1, vh - 1));
        return new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dx = ax, dy = ay, dwFlags = MOVE | ABSOLUTE | VIRTUALDESK | button } };
    }

    void Scroll(float dx, float dy)
    {
        // Natural scrolling like on the iPad: fingers up = content moves up.
        scrollY += dy * 4;
        scrollX += -dx * 4;
        int wy = (int)scrollY, wx = (int)scrollX;
        if (wy != 0) { Send(new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { mouseData = wy, dwFlags = WHEEL } }); scrollY -= wy; }
        if (wx != 0) { Send(new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { mouseData = wx, dwFlags = HWHEEL } }); scrollX -= wx; }
    }

    static void Send(INPUT input) => SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
}
