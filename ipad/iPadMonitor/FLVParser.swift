import Foundation

/// Minimal FLV demuxer for an H.264 video-only stream produced by ffmpeg (`-f flv`).
/// FLV gives exact frame boundaries, so every frame can be decoded the moment it arrives.
final class FLVParser {
    /// SPS and PPS (without start codes / length prefixes).
    var onConfig: (([UInt8], [UInt8]) -> Void)?
    /// One frame as AVCC data (each NAL prefixed with a 4-byte big-endian length).
    var onFrame: (([UInt8], Bool) -> Void)?

    private var buffer: [UInt8] = []
    private var headerDone = false
    private var nalLengthSize = 4
    private var lastSPS: [UInt8] = []
    private var lastPPS: [UInt8] = []

    func reset() {
        buffer.removeAll(keepingCapacity: true)
        headerDone = false
        nalLengthSize = 4
        lastSPS = []
        lastPPS = []
    }

    func feed(_ data: Data) {
        buffer.append(contentsOf: data)
        var offset = 0

        if !headerDone {
            guard buffer.count >= 9 else { return }
            guard buffer[0] == 0x46, buffer[1] == 0x4C, buffer[2] == 0x56 else { // "FLV"
                buffer.removeAll()
                return
            }
            let headerSize = Int(be32(buffer, 5))
            guard buffer.count >= headerSize + 4 else { return }
            offset = headerSize + 4 // header + PreviousTagSize0
            headerDone = true
        }

        while buffer.count - offset >= 11 {
            let tagType = buffer[offset] & 0x1F
            let size = Int(be24(buffer, offset + 1))
            let total = 11 + size + 4
            guard buffer.count - offset >= total else { break }
            if tagType == 9 && size > 0 {
                handleVideo(start: offset + 11, count: size)
            }
            offset += total
        }

        if offset > 0 {
            buffer.removeFirst(offset)
        }
    }

    private func handleVideo(start: Int, count: Int) {
        guard count >= 5 else { return }
        let b0 = buffer[start]
        if b0 & 0x80 != 0 { return }          // enhanced FLV (HEVC/AV1) - not used
        guard b0 & 0x0F == 7 else { return }  // AVC
        let keyframe = (b0 >> 4) == 1
        let packetType = buffer[start + 1]
        let body = start + 5
        let end = start + count

        if packetType == 0 {
            parseDecoderConfig(from: body, to: end)
        } else if packetType == 1 {
            parseNALUs(from: body, to: end, keyframe: keyframe)
        }
    }

    /// AVCDecoderConfigurationRecord
    private func parseDecoderConfig(from start: Int, to end: Int) {
        guard end - start >= 7 else { return }
        nalLengthSize = Int(buffer[start + 4] & 0x03) + 1
        var p = start + 5
        let numSPS = Int(buffer[p] & 0x1F); p += 1
        var sps: [UInt8] = []
        for i in 0..<numSPS {
            guard p + 2 <= end else { return }
            let len = Int(be16(buffer, p)); p += 2
            guard p + len <= end else { return }
            if i == 0 { sps = Array(buffer[p..<p + len]) }
            p += len
        }
        guard p < end else { return }
        let numPPS = Int(buffer[p]); p += 1
        var pps: [UInt8] = []
        for i in 0..<numPPS {
            guard p + 2 <= end else { return }
            let len = Int(be16(buffer, p)); p += 2
            guard p + len <= end else { return }
            if i == 0 { pps = Array(buffer[p..<p + len]) }
            p += len
        }
        updateConfig(sps: sps, pps: pps)
    }

    private func parseNALUs(from start: Int, to end: Int, keyframe: Bool) {
        var out: [UInt8] = []
        out.reserveCapacity(end - start + 16)
        var sps: [UInt8] = []
        var pps: [UInt8] = []
        var p = start
        while p + nalLengthSize <= end {
            var len = 0
            for i in 0..<nalLengthSize { len = (len << 8) | Int(buffer[p + i]) }
            p += nalLengthSize
            guard len > 0, p + len <= end else { break }
            let type = buffer[p] & 0x1F
            switch type {
            case 7: sps = Array(buffer[p..<p + len])
            case 8: pps = Array(buffer[p..<p + len])
            case 9: break // access unit delimiter: not needed
            default:
                out.append(UInt8((len >> 24) & 0xFF))
                out.append(UInt8((len >> 16) & 0xFF))
                out.append(UInt8((len >> 8) & 0xFF))
                out.append(UInt8(len & 0xFF))
                out.append(contentsOf: buffer[p..<p + len])
            }
            p += len
        }
        if !sps.isEmpty && !pps.isEmpty { updateConfig(sps: sps, pps: pps) }
        if !out.isEmpty { onFrame?(out, keyframe) }
    }

    private func updateConfig(sps: [UInt8], pps: [UInt8]) {
        guard !sps.isEmpty, !pps.isEmpty else { return }
        if sps == lastSPS && pps == lastPPS { return }
        lastSPS = sps
        lastPPS = pps
        onConfig?(sps, pps)
    }

    private func be16(_ b: [UInt8], _ i: Int) -> UInt16 { UInt16(b[i]) << 8 | UInt16(b[i + 1]) }
    private func be24(_ b: [UInt8], _ i: Int) -> UInt32 { UInt32(b[i]) << 16 | UInt32(b[i + 1]) << 8 | UInt32(b[i + 2]) }
    private func be32(_ b: [UInt8], _ i: Int) -> UInt32 { UInt32(b[i]) << 24 | UInt32(b[i + 1]) << 16 | UInt32(b[i + 2]) << 8 | UInt32(b[i + 3]) }
}
