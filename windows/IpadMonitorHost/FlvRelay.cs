using System.Diagnostics;

namespace IpadMonitorHost;

/// <summary>
/// Forwards ffmpeg's FLV stream to the iPad frame by frame and keeps latency low:
/// the iPad acknowledges every frame it has shown, and when too many frames are
/// "in flight" (sent but not yet shown) the relay drops frames until the next
/// keyframe instead of letting a delay build up.
/// </summary>
sealed class FlvRelay
{
    readonly Stream source;
    readonly Stream target;
    readonly int maxInFlight;

    /// <summary>Freeze: stop sending new frames, the iPad keeps showing the last one.</summary>
    public static volatile bool Paused;
    bool wasPaused;

    long framesSent;            // video frames written to the iPad
    long framesAcked = -1;      // last frame number the iPad reported; -1 = old app without acks
    bool dropping;

    // statistics
    long bytesSent, framesDropped, statFrames;
    readonly Stopwatch statClock = Stopwatch.StartNew();

    public FlvRelay(Stream source, Stream target, int fps)
    {
        this.source = source;
        this.target = target;
        maxInFlight = Math.Max(3, fps / 10); // ≈100 ms of video
    }

    /// <summary>Called from the input thread when the iPad acknowledges a frame.</summary>
    public void Ack(uint frameNumber) => Interlocked.Exchange(ref framesAcked, frameNumber);

    public void Run(CancellationToken ct)
    {
        // FLV header (9 bytes) + PreviousTagSize0 (4 bytes)
        var header = new byte[13];
        if (!ReadInto(header, 13)) return;
        Write(header);

        var tagHeader = new byte[11];
        while (!ct.IsCancellationRequested)
        {
            if (!ReadInto(tagHeader, 11)) return;
            int size = (tagHeader[1] << 16) | (tagHeader[2] << 8) | tagHeader[3];
            byte[] tag = new byte[11 + size + 4];
            Buffer.BlockCopy(tagHeader, 0, tag, 0, 11);
            if (!ReadInto(tag, size + 4, 11)) return;

            bool isVideo = (tagHeader[0] & 0x1F) == 9 && size >= 2;
            bool isConfig = isVideo && tag[12] == 0;          // AVC sequence header
            bool isKey = isVideo && (tag[11] >> 4) == 1;

            if (!isVideo || isConfig)
            {
                Write(tag);
                continue;
            }

            if (Paused) { wasPaused = true; PrintStats(-2); continue; }
            if (wasPaused)
            {
                // Frames were skipped while frozen: continue only from a full (key) frame.
                if (!isKey) continue;
                wasPaused = false;
            }

            long acked = Interlocked.Read(ref framesAcked);
            if (acked >= 0)
            {
                long inFlight = framesSent - acked;
                if (!dropping && inFlight > maxInFlight) dropping = true;
                if (dropping)
                {
                    // Resume only at a keyframe and once the iPad has caught up.
                    if (isKey && inFlight <= maxInFlight / 2 + 1) dropping = false;
                    else { framesDropped++; continue; }
                }
            }

            Write(tag);
            framesSent++;
            statFrames++;
            PrintStats(acked);
        }
    }

    void PrintStats(long acked)
    {
        double secs = statClock.Elapsed.TotalSeconds;
        if (secs < 2) return;
        if (acked == -2)
        {
            Log.Statistics(L.T("Obraz je zmrazený (0 snímků/s)", "Picture frozen (0 fps)"));
            bytesSent = 0; statFrames = 0; framesDropped = 0;
            statClock.Restart();
            return;
        }
        double mbps = bytesSent * 8 / secs / 1e6;
        string lag = acked >= 0 ? L.T($" · ve frontě {Math.Max(0, framesSent - acked)}", $" · queued {Math.Max(0, framesSent - acked)}") : L.T(" · aplikace v iPadu je stará, aktualizujte ji", " · the iPad app is outdated, please update it");
        Log.Statistics(L.T($"{mbps:0.0} Mbit/s · {statFrames / secs:0} snímků/s · zahozeno {framesDropped}{lag}", $"{mbps:0.0} Mbit/s · {statFrames / secs:0} fps · dropped {framesDropped}{lag}"));
        bytesSent = 0; statFrames = 0; framesDropped = 0;
        statClock.Restart();
    }

    void Write(byte[] data)
    {
        target.Write(data, 0, data.Length);
        bytesSent += data.Length;
    }

    bool ReadInto(byte[] buf, int count, int offset = 0)
    {
        int got = 0;
        while (got < count)
        {
            int n = source.Read(buf, offset + got, count - got);
            if (n <= 0) return false;
            got += n;
        }
        return true;
    }
}
