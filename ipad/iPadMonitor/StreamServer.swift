import Foundation
import Network

/// TCP server on the iPad. The PC reaches it through the USB cable
/// (Apple's usbmuxd tunnels the connection to this port) or over Wi-Fi.
final class StreamServer {
    private let port: NWEndpoint.Port
    private let queue = DispatchQueue(label: "stream.server", qos: .userInteractive)
    private var listener: NWListener?
    private var connection: NWConnection?

    /// Called on the server queue with raw bytes from the PC.
    var onData: ((Data) -> Void)?
    /// Called on the server queue when a PC connects (true) or disconnects (false).
    var onConnectionChange: ((Bool) -> Void)?

    init(port: UInt16) {
        self.port = NWEndpoint.Port(rawValue: port)!
    }

    func start() {
        queue.async { self.startListener() }
    }

    func stop() {
        queue.async {
            self.listener?.cancel()
            self.listener = nil
            self.dropConnection()
        }
    }

    func send(_ data: Data) {
        queue.async {
            self.connection?.send(content: data, completion: .idempotent)
        }
    }

    private func startListener() {
        guard listener == nil else { return }
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        let params = NWParameters(tls: nil, tcp: tcp)
        params.allowLocalEndpointReuse = true
        do {
            let l = try NWListener(using: params, on: port)
            l.newConnectionHandler = { [weak self] c in self?.accept(c) }
            l.stateUpdateHandler = { [weak self, weak l] state in
                guard let self else { return }
                if case .failed = state {
                    l?.cancel()
                    if self.listener === l { self.listener = nil }
                    self.queue.asyncAfter(deadline: .now() + 1) { self.startListener() }
                }
            }
            listener = l
            l.start(queue: queue)
        } catch {
            queue.asyncAfter(deadline: .now() + 1) { self.startListener() }
        }
    }

    private func accept(_ c: NWConnection) {
        // Only one PC at a time: a new connection replaces the old one.
        dropConnection()
        connection = c
        c.stateUpdateHandler = { [weak self, weak c] state in
            guard let self, let c else { return }
            switch state {
            case .ready:
                self.onConnectionChange?(true)
            case .failed, .cancelled:
                if self.connection === c {
                    self.connection = nil
                    self.onConnectionChange?(false)
                }
            default:
                break
            }
        }
        c.start(queue: queue)
        receive(on: c)
    }

    private func receive(on c: NWConnection) {
        c.receive(minimumIncompleteLength: 1, maximumLength: 1 << 20) { [weak self] data, _, isComplete, error in
            guard let self else { return }
            if let data, !data.isEmpty, self.connection === c {
                self.onData?(data)
            }
            if isComplete || error != nil {
                c.cancel()
                return
            }
            self.receive(on: c)
        }
    }

    private func dropConnection() {
        if let c = connection {
            connection = nil
            c.cancel()
            onConnectionChange?(false)
        }
    }
}

enum NetworkInfo {
    /// IPv4 address of the Wi-Fi interface (en0), if any.
    static func wifiIPv4() -> String? {
        var ifaddr: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&ifaddr) == 0, let first = ifaddr else { return nil }
        defer { freeifaddrs(ifaddr) }
        var result: String?
        var ptr: UnsafeMutablePointer<ifaddrs>? = first
        while let p = ptr {
            let iface = p.pointee
            if let addr = iface.ifa_addr, addr.pointee.sa_family == UInt8(AF_INET),
               String(cString: iface.ifa_name) == "en0" {
                var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
                if getnameinfo(addr, socklen_t(addr.pointee.sa_len), &host, socklen_t(host.count),
                               nil, 0, NI_NUMERICHOST) == 0 {
                    result = String(cString: host)
                }
            }
            ptr = iface.ifa_next
        }
        return result
    }
}
