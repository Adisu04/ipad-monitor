import UIKit

/// Main screen: receives the FLV/H.264 stream from the PC and shows it full screen.
final class MonitorViewController: UIViewController {
    private let videoView = VideoView()
    private let statusLabel = UILabel()
    private let server = StreamServer(port: 2345)
    private let parser = FLVParser()
    private var hasVideo = false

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
            DispatchQueue.main.async {
                guard let self else { return }
                self.videoView.enqueue(avcc: avcc, keyframe: keyframe)
                if !self.hasVideo {
                    self.hasVideo = true
                    self.statusLabel.isHidden = true
                }
            }
        }
        server.onData = { [weak self] data in self?.parser.feed(data) }
        server.onConnectionChange = { [weak self] connected in
            self?.parser.reset()
            DispatchQueue.main.async {
                guard let self else { return }
                self.videoView.reset()
                self.hasVideo = false
                if connected {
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

    private func showWaiting() {
        var text = "Čekám na počítač…\n\nPřipojte iPad USB-C kabelem a na laptopu spusťte IpadMonitorHost.exe."
        if let ip = NetworkInfo.wifiIPv4() {
            text += "\n\n(Přes Wi-Fi: IpadMonitorHost.exe --ip \(ip))"
        }
        statusLabel.text = text
        statusLabel.isHidden = false
    }
}
