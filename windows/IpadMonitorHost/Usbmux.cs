using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace IpadMonitorHost;

/// <summary>
/// Client for Apple's usbmuxd (the "Apple Mobile Device Service" that comes with
/// the Apple Devices app or iTunes). It tunnels a TCP connection over the USB cable
/// to a port on the iPad.
/// </summary>
static class Usbmux
{
    const int MuxPort = 27015;
    const uint PlistMessage = 8;

    public record Device(int Id, string ConnectionType, string Serial);

    public static bool ServiceAvailable()
    {
        try { using var s = Open(); return true; }
        catch { return false; }
    }

    public static List<Device> ListDevices()
    {
        using var s = Open();
        Send(s, Request("ListDevices"), 1);
        var reply = Receive(s);
        var list = new List<Device>();
        if (reply.TryGetValue("DeviceList", out var dl) && dl is List<object> items)
        {
            foreach (var item in items.OfType<Dictionary<string, object>>())
            {
                var props = item.TryGetValue("Properties", out var p) ? p as Dictionary<string, object> : null;
                if (props == null) continue;
                int id = Convert.ToInt32(props.GetValueOrDefault("DeviceID") ?? item.GetValueOrDefault("DeviceID") ?? 0);
                string conn = props.GetValueOrDefault("ConnectionType") as string ?? "";
                string serial = props.GetValueOrDefault("SerialNumber") as string ?? "";
                list.Add(new Device(id, conn, serial));
            }
        }
        return list;
    }

    /// <summary>Opens a tunnel to <paramref name="port"/> on the device. Returns null if refused.</summary>
    public static Socket? Connect(int deviceId, int port)
    {
        var s = Open();
        try
        {
            int swapped = ((port & 0xFF) << 8) | ((port >> 8) & 0xFF); // network byte order
            Send(s, Request("Connect",
                $"<key>DeviceID</key><integer>{deviceId}</integer>" +
                $"<key>PortNumber</key><integer>{swapped}</integer>"), 2);
            var reply = Receive(s);
            long number = Convert.ToInt64(reply.GetValueOrDefault("Number") ?? -1L);
            if (number != 0) { s.Dispose(); return null; }
            return s; // from now on the socket is a raw byte pipe to the iPad
        }
        catch
        {
            s.Dispose();
            throw;
        }
    }

    static Socket Open()
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            s.Connect(IPAddress.Loopback, MuxPort);
            return s;
        }
        catch
        {
            s.Dispose();
            throw;
        }
    }

    static string Request(string messageType, string extra = "") =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
        "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
        "<plist version=\"1.0\"><dict>" +
        $"<key>MessageType</key><string>{SecurityElement.Escape(messageType)}</string>" +
        "<key>ClientVersionString</key><string>ipad-monitor</string>" +
        "<key>ProgName</key><string>ipad-monitor</string>" +
        "<key>kLibUSBMuxVersion</key><integer>3</integer>" +
        extra +
        "</dict></plist>";

    static void Send(Socket s, string xml, uint tag)
    {
        byte[] body = Encoding.UTF8.GetBytes(xml);
        byte[] header = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), (uint)(16 + body.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), PlistMessage);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), tag);
        s.Send(header);
        s.Send(body);
    }

    static Dictionary<string, object> Receive(Socket s)
    {
        s.ReceiveTimeout = 5000;
        byte[] header = ReadExact(s, 16);
        int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length < 16 || length > 16 * 1024 * 1024) throw new IOException("usbmuxd: bad reply");
        byte[] body = ReadExact(s, length - 16);
        s.ReceiveTimeout = 0;
        return Plist.Parse(body);
    }

    static byte[] ReadExact(Socket s, int count)
    {
        byte[] buf = new byte[count];
        int got = 0;
        while (got < count)
        {
            int n = s.Receive(buf, got, count - got, SocketFlags.None);
            if (n <= 0) throw new IOException("usbmuxd: connection closed");
            got += n;
        }
        return buf;
    }
}

/// <summary>Tiny XML plist reader (dict, array, string, integer, bool, real, data).</summary>
static class Plist
{
    public static Dictionary<string, object> Parse(byte[] xml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new MemoryStream(xml), settings);
        var doc = XDocument.Load(reader);
        var root = doc.Root?.Elements().FirstOrDefault();
        return root != null && Value(root) is Dictionary<string, object> d ? d : new();
    }

    static object Value(XElement e) => e.Name.LocalName switch
    {
        "dict" => Dict(e),
        "array" => e.Elements().Select(Value).ToList(),
        "string" => e.Value,
        "integer" => long.TryParse(e.Value.Trim(), out var l) ? l : 0L,
        "real" => double.TryParse(e.Value.Trim(), System.Globalization.NumberStyles.Float,
                                  System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : 0.0,
        "true" => true,
        "false" => false,
        "data" => Convert.FromBase64String(string.Concat(e.Value.Where(c => !char.IsWhiteSpace(c)))),
        _ => e.Value,
    };

    static Dictionary<string, object> Dict(XElement e)
    {
        var d = new Dictionary<string, object>();
        string? key = null;
        foreach (var child in e.Elements())
        {
            if (child.Name.LocalName == "key") key = child.Value;
            else if (key != null) { d[key] = Value(child); key = null; }
        }
        return d;
    }
}
