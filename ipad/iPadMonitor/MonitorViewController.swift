import UIKit

/// Main screen: receives the FLV/H.264 stream from the PC and shows it full screen.
final class MonitorViewController: UIViewController {
    private let videoView = VideoView()
    private let statusLabel = UILabel()
    private let server = StreamServer(port: 2345)
    private let parser = FLVParser()
    private var hasVideo = false

    // Latency control (frameNumber: network queue only; the rest under pendingLock).
    private var frameNumber: UInt32 = 0
    private let pendingLock = NSLock()
    private var pendingFrames = 0
    private var dropUntilKeyframe = false

    override var prefersStatusBarHidden: Bool { true }
    override var prefersHomeIndicatorAutoHidden: Bool { true }
    override var preferredScreenEdgesDeferringSystemGestures: UIRectEdge { .all }

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = .black

        videoView.frame = view.bounds
        videoView.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        view.addSubview(videoView)

        statusLabel.textColor = UIColor(white: 0.75, alpha: 1)
        statusLabel.font = .systemFont(ofSize: 22, weight: .medium)
        statusLabel.numberOfLines = 0
        statusLabel.textAlignment = .center
        statusLabel.frame = view.bounds.insetBy(dx: 40, dy: 40)
        statusLabel.autoresizingMask = [.flexibleWidth, .flexibleHeight]
        view.addSubview(statusLabel)
        showWaiting()

        // Parser runs on the network queue, rendering hops to main.
        parser.onConfig = { [weak self] sps, pps in
            DispatchQueue.main.async { self?.videoView.setParameterSets(sps: sps, pps: pps) }
        }
        parser.onFrame = { [weak self] avcc, keyframe in
            // Runs on the network queue.
            guard let self else { return }
            self.frameNumber &+= 1
            let number = self.frameNumber

            // If the screen falls behind, skip frames until the next keyframe
            // instead of showing an ever older picture.
            self.pendingLock.lock()
            if self.pendingFrames > 3 { self.dropUntilKeyframe = true }
            let drop = self.dropUntilKeyframe && !keyframe
            if !drop {
                self.dropUntilKeyframe = false
                self.pendingFrames += 1
            }
            self.pendingLock.unlock()

            if drop {
                self.ack(number)
                return
            }
            DispatchQueue.main.async {
                self.videoView.enqueue(avcc: avcc, keyframe: keyframe)
                self.pendingLock.lock()
                self.pendingFrames -= 1
                self.pendingLock.unlock()
                self.ack(number)
                if !self.hasVideo {
                    self.hasVideo = true
                    self.statusLabel.isHidden = true
                }
            }
        }
        server.onData = { [weak self] data in self?.parser.feed(data) }
        server.onConnectionChange = { [weak self] connected in
            self?.parser.reset()
            self?.frameNumber = 0
            self?.pendingLock.lock()
            self?.pendingFrames = 0
            self?.dropUntilKeyframe = false
            self?.pendingLock.unlock()
            DispatchQueue.main.async {
                guard let self else { return }
                self.videoView.reset()
                self.hasVideo = false
                if connected {
                    self.sendSigningExpiry()
                    self.statusLabel.text = "Připojeno, čekám na obraz…"
                    self.statusLabel.isHidden = false
                } else {
                    self.showWaiting()
                }
            }
        }
        videoView.onInput = { [weak self] message in self?.server.send(message) }

        server.start()

        let nc = NotificationCenter.default
        nc.addObserver(forName: UIApplication.didBecomeActiveNotification, object: nil, queue: .main) { [weak self] _ in
            UIApplication.shared.isIdleTimerDisabled = true
            self?.server.start()
        }
        nc.addObserver(forName: UIApplication.didEnterBackgroundNotification, object: nil, queue: .main) { [weak self] _ in
            self?.server.stop()
        }
    }

    /// Tells the PC that frame `number` has been handled, so it can keep the delay low.
    private func ack(_ number: UInt32) {
        var data = Data([6])
        var n = number.littleEndian
        withUnsafeBytes(of: &n) { data.append(contentsOf: $0) }
        data.append(contentsOf: [0, 0, 0, 0])
        server.send(data)
    }

    /// Tells the PC when this app's signature expires (message type 7, Int64 unix seconds).
    private func sendSigningExpiry() {
        guard let date = SigningInfo.expirationDate else { return }
        var data = Data([7])
        var seconds = Int64(date.timeIntervalSince1970).littleEndian
        withUnsafeBytes(of: &seconds) { data.append(contentsOf: $0) }
        server.send(data)
    }

    private func showWaiting() {
        var text = "Čekám na počítač…\n\nPřipojte iPad USB-C kabelem a na laptopu spusťte IpadMonitorHost.exe."
        if let ip = NetworkInfo.wifiIPv4() {
            text += "\n\n(Přes Wi-Fi: IpadMonitorHost.exe --ip \(ip))"
        }
        statusLabel.text = text
        statusLabel.isHidden = false
    }
}
