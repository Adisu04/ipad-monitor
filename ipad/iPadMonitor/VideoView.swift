import UIKit
import AVFoundation
import CoreMedia

/// Shows decoded H.264 frames immediately (no buffering) and turns touches into mouse input.
///
/// Input messages sent to the PC (9 bytes each, little endian):
///   type: UInt8  (1 = down, 2 = move, 3 = up, 4 = scroll, 5 = right click)
///   a, b: Float32 (down/move/up/right click: x, y normalised 0...1 within the picture;
///                  scroll: dx, dy in points)
final class VideoView: UIView {
    override class var layerClass: AnyClass { AVSampleBufferDisplayLayer.self }
    private var displayLayer: AVSampleBufferDisplayLayer { layer as! AVSampleBufferDisplayLayer }
    private var renderer: AVSampleBufferVideoRenderer { displayLayer.sampleBufferRenderer }

    private var format: CMVideoFormatDescription?
    private var videoSize = CGSize(width: 16, height: 10)
    private var waitingForKeyframe = true

    var onInput: ((Data) -> Void)?

    override init(frame: CGRect) {
        super.init(frame: frame)
        backgroundColor = .black
        displayLayer.videoGravity = .resizeAspect
        isMultipleTouchEnabled = true

        let longPress = UILongPressGestureRecognizer(target: self, action: #selector(handleLongPress(_:)))
        longPress.minimumPressDuration = 0.6
        longPress.cancelsTouchesInView = false
        addGestureRecognizer(longPress)
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    // MARK: - Video

    func reset() {
        renderer.flush(removingDisplayedImage: true, completionHandler: nil)
        format = nil
        waitingForKeyframe = true
    }

    func setParameterSets(sps: [UInt8], pps: [UInt8]) {
        var newFormat: CMVideoFormatDescription?
        let status: OSStatus = sps.withUnsafeBufferPointer { s in
            pps.withUnsafeBufferPointer { p in
                let pointers: [UnsafePointer<UInt8>] = [s.baseAddress!, p.baseAddress!]
                let sizes: [Int] = [s.count, p.count]
                return CMVideoFormatDescriptionCreateFromH264ParameterSets(
                    allocator: kCFAllocatorDefault,
                    parameterSetCount: 2,
                    parameterSetPointers: pointers,
                    parameterSetSizes: sizes,
                    nalUnitHeaderLength: 4,
                    formatDescriptionOut: &newFormat)
            }
        }
        guard status == noErr, let newFormat else { return }
        format = newFormat
        let dims = CMVideoFormatDescriptionGetDimensions(newFormat)
        if dims.width > 0 && dims.height > 0 {
            videoSize = CGSize(width: CGFloat(dims.width), height: CGFloat(dims.height))
        }
        renderer.flush()
        waitingForKeyframe = true
    }

    func enqueue(avcc: [UInt8], keyframe: Bool) {
        guard let format else { return }

        if renderer.status == .failed || renderer.requiresFlushToResumeDecoding {
            renderer.flush()
            waitingForKeyframe = true
        }
        if waitingForKeyframe {
            guard keyframe else { return }
            waitingForKeyframe = false
        }

        let length = avcc.count
        var block: CMBlockBuffer?
        var status = CMBlockBufferCreateWithMemoryBlock(
            allocator: kCFAllocatorDefault, memoryBlock: nil, blockLength: length,
            blockAllocator: kCFAllocatorDefault, customBlockSource: nil,
            offsetToData: 0, dataLength: length, flags: 0, blockBufferOut: &block)
        guard status == kCMBlockBufferNoErr, let block else { return }
        status = avcc.withUnsafeBytes { raw in
            CMBlockBufferReplaceDataBytes(with: raw.baseAddress!, blockBuffer: block,
                                          offsetIntoDestination: 0, dataLength: length)
        }
        guard status == kCMBlockBufferNoErr else { return }

        var sample: CMSampleBuffer?
        var sampleSize = length
        status = CMSampleBufferCreateReady(
            allocator: kCFAllocatorDefault, dataBuffer: block, formatDescription: format,
            sampleCount: 1, sampleTimingEntryCount: 0, sampleTimingArray: nil,
            sampleSizeEntryCount: 1, sampleSizeArray: &sampleSize, sampleBufferOut: &sample)
        guard status == noErr, let sample else { return }

        if let attachments = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: true),
           CFArrayGetCount(attachments) > 0 {
            let dict = unsafeBitCast(CFArrayGetValueAtIndex(attachments, 0), to: CFMutableDictionary.self)
            CFDictionarySetValue(dict,
                                 Unmanaged.passUnretained(kCMSampleAttachmentKey_DisplayImmediately).toOpaque(),
                                 Unmanaged.passUnretained(kCFBooleanTrue).toOpaque())
        }
        renderer.enqueue(sample)
    }

    // MARK: - Touch → mouse

    private var primaryTouch: UITouch?
    private var pendingDown: CGPoint?        // finger down but not yet sent (could become a scroll)
    private var pendingTimer: Timer?
    private var buttonDown = false
    private var scrolling = false
    private var lastScrollCentroid: CGPoint?

    /// The rectangle where the picture is drawn (aspect fit).
    private var pictureRect: CGRect {
        AVMakeRect(aspectRatio: videoSize, insideRect: bounds)
    }

    private func normalised(_ p: CGPoint) -> CGPoint {
        let r = pictureRect
        guard r.width > 0, r.height > 0 else { return .zero }
        return CGPoint(x: min(max((p.x - r.minX) / r.width, 0), 1),
                       y: min(max((p.y - r.minY) / r.height, 0), 1))
    }

    private func send(_ type: UInt8, _ a: CGFloat, _ b: CGFloat) {
        var data = Data([type])
        var fa = Float32(a).bitPattern.littleEndian
        var fb = Float32(b).bitPattern.littleEndian
        withUnsafeBytes(of: &fa) { data.append(contentsOf: $0) }
        withUnsafeBytes(of: &fb) { data.append(contentsOf: $0) }
        onInput?(data)
    }

    private func sendPoint(_ type: UInt8, _ p: CGPoint) {
        let n = normalised(p)
        send(type, n.x, n.y)
    }

    private func flushPendingDown() {
        pendingTimer?.invalidate()
        pendingTimer = nil
        if let p = pendingDown {
            pendingDown = nil
            sendPoint(2, p)
            sendPoint(1, p)
            buttonDown = true
        }
    }

    private func activeTouches(_ event: UIEvent?) -> [UITouch] {
        (event?.touches(for: self) ?? []).filter { $0.phase != .ended && $0.phase != .cancelled }
    }

    private func centroid(_ touches: [UITouch]) -> CGPoint {
        let pts = touches.map { $0.location(in: self) }
        let sx = pts.reduce(0) { $0 + $1.x }, sy = pts.reduce(0) { $0 + $1.y }
        return CGPoint(x: sx / CGFloat(max(pts.count, 1)), y: sy / CGFloat(max(pts.count, 1)))
    }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        let active = activeTouches(event)
        if active.count >= 2 {
            // Second finger: switch to scrolling, cancel the pending click.
            pendingTimer?.invalidate(); pendingTimer = nil
            pendingDown = nil
            if buttonDown, let t = primaryTouch { sendPoint(3, t.location(in: self)); buttonDown = false }
            scrolling = true
            lastScrollCentroid = centroid(active)
            return
        }
        guard primaryTouch == nil, let t = touches.first else { return }
        primaryTouch = t
        scrolling = false
        let p = t.location(in: self)
        pendingDown = p
        sendPoint(2, p) // move the cursor there right away
        pendingTimer = Timer.scheduledTimer(withTimeInterval: 0.12, repeats: false) { [weak self] _ in
            self?.flushPendingDown()
        }
    }

    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        if scrolling {
            let active = activeTouches(event)
            guard active.count >= 2 else { return }
            let c = centroid(active)
            if let last = lastScrollCentroid {
                send(4, c.x - last.x, c.y - last.y)
            }
            lastScrollCentroid = c
            return
        }
        guard let t = primaryTouch, touches.contains(t) else { return }
        let p = t.location(in: self)
        if let start = pendingDown, hypot(p.x - start.x, p.y - start.y) > 6 {
            flushPendingDown()
        }
        if buttonDown { sendPoint(2, p) }
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        finish(touches, event)
    }

    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) {
        finish(touches, event)
    }

    private func finish(_ touches: Set<UITouch>, _ event: UIEvent?) {
        if scrolling {
            if activeTouches(event).isEmpty {
                scrolling = false
                lastScrollCentroid = nil
                primaryTouch = nil
            } else {
                lastScrollCentroid = centroid(activeTouches(event))
            }
            return
        }
        guard let t = primaryTouch, touches.contains(t) else { return }
        let p = t.location(in: self)
        flushPendingDown()             // a quick tap becomes down + up
        if buttonDown { sendPoint(3, p) }
        buttonDown = false
        primaryTouch = nil
    }

    @objc private func handleLongPress(_ g: UILongPressGestureRecognizer) {
        // Long press without moving = right click.
        guard g.state == .began, !scrolling, let t = primaryTouch else { return }
        let p = t.location(in: self)
        if let start = pendingDown ?? Optional(p), hypot(p.x - start.x, p.y - start.y) < 10 {
            if buttonDown { sendPoint(3, p); buttonDown = false }
            pendingTimer?.invalidate(); pendingTimer = nil
            pendingDown = nil
            sendPoint(5, p)
            primaryTouch = nil // ignore the rest of this touch
        }
    }
}
