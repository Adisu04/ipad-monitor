using System.Diagnostics;

namespace IpadMonitorHost;

/// <summary>Builds ffmpeg command lines: Desktop Duplication capture (ddagrab) → low-latency H.264 → FLV on stdout.</summary>
static class Encoder
{
    public record Profile(string Name, string Description, string Filter, string Codec);

    /// <summary>Hardware encoders first (fast, low CPU), software x264 last (works everywhere).</summary>
    public static readonly Profile[] All =
    {
        new("nvenc", "NVIDIA (NVENC)", "",
            "-c:v h264_nvenc -preset p1 -tune ull -zerolatency 1 -rc cbr -b:v {br} -maxrate {br} -bufsize {buf} -g {gop} -bf 0 -profile:v high"),
        new("amf", "AMD (AMF)", "",
            "-c:v h264_amf -usage ultralowlatency -quality speed -rc cbr -b:v {br} -maxrate {br} -bufsize {buf} -g {gop} -bf 0 -profile:v high"),
        new("qsv", "Intel (Quick Sync)", ",hwmap=derive_device=qsv,format=qsv,vpp_qsv=format=nv12",
            "-c:v h264_qsv -preset veryfast -async_depth 1 -look_ahead 0 -b:v {br} -maxrate {br} -bufsize {buf} -g {gop} -bf 0 -profile:v high"),
        new("mf", "Windows Media Foundation", ",hwdownload,format=bgra,format=nv12",
            "-c:v h264_mf -hw_encoding 1 -scenario display_remoting -rate_control cbr -b:v {br} -g {gop}"),
        new("x264", "Software (x264)", ",hwdownload,format=bgra,format=yuv420p",
            "-c:v libx264 -preset ultrafast -tune zerolatency -b:v {br} -maxrate {br} -bufsize {buf} -g {gop} -bf 0 -profile:v high"),
    };

    public static string FfmpegPath()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        return File.Exists(local) ? local : "ffmpeg";
    }

    public static string Arguments(Profile p, MonitorInfo m, Config c, bool test)
    {
        int br = c.BitrateMbps * 1_000_000;
        string codec = p.Codec
            .Replace("{br}", br.ToString())
            .Replace("{buf}", (br / Math.Max(1, c.Fps) * 2).ToString())
            .Replace("{gop}", c.Fps.ToString()); // keyframe every second: quick recovery after dropped frames
        string output = test ? "-frames:v 30 -f null -" : "-flush_packets 1 -muxdelay 0 -flvflags no_duration_filesize -f flv pipe:1";
        return "-hide_banner -loglevel error -nostdin " +
               $"-init_hw_device d3d11va=dda:{m.Adapter} -filter_hw_device dda " +
               $"-filter_complex \"ddagrab=output_idx={m.Output}:framerate={c.Fps}:draw_mouse=1{p.Filter}[v]\" " +
               $"-map \"[v]\" -an {codec} {output}";
    }

    /// <summary>Tries each encoder for a moment and returns the first one that works on this PC.</summary>
    public static Profile? Detect(MonitorInfo m, Config c)
    {
        foreach (var p in All)
        {
            string what = L.T($"Zkouším kodér {p.Description}: ", $"Testing encoder {p.Description}: ");
            try
            {
                var psi = new ProcessStartInfo(FfmpegPath(), Arguments(p, m, c, test: true))
                {
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                };
                using var proc = Process.Start(psi)!;
                var errTask = proc.StandardError.ReadToEndAsync();
                _ = proc.StandardOutput.ReadToEndAsync();
                if (!proc.WaitForExit(15000)) { proc.Kill(true); Log.Write(what + L.T("nereaguje", "not responding")); continue; }
                if (proc.ExitCode == 0) { Log.Write(what + "OK"); return p; }
                string err = errTask.Result.Trim();
                Log.Write(what + L.T("nefunguje", "not working") + (err.Length > 0 ? $" ({FirstLine(err)})" : ""));
            }
            catch (Exception e)
            {
                Log.Write(what + L.T($"chyba: {e.Message}", $"error: {e.Message}"));
                if (e is System.ComponentModel.Win32Exception) return null; // ffmpeg missing
            }
        }
        return null;
    }

    static string FirstLine(string s)
    {
        var line = s.Split('\n')[0].Trim();
        return line.Length > 120 ? line[..120] + "…" : line;
    }
}
