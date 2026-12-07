import dnssd
import Foundation
import IVRTOPCore
import Network

/// Transport auto-detection for setup links without a transport, the Mac counterpart of SipAutoDetector.cs:
///   1. DNS: SRV (_sips._tcp, _sip._tcp, _sip._udp) through the system resolver (dns_sd), and the host name itself
///   2. Reachability per candidate: TLS handshake with full system certificate validation, TCP connect, UDP OPTIONS
///   3. A controlled REGISTER through the real engine, best transport first
/// The rules (order, at most 2 REGISTERs, stop at once on 401/403/407, TLS only when required) are in IVRTOPCore.AutoDetect.
@MainActor
final class AutoDetector {
    struct Result {
        let stage: DetectionStage
        let working: DetectionCandidate?
        let code: Int
    }

    private let engine: SipEngine
    /// Probe accounts waiting for their REGISTER result, by engine account id. AppModel passes registration events here first.
    private var waiters: [Int32: CheckedContinuation<(code: Int, active: Bool), Never>] = [:]

    init(engine: SipEngine) {
        self.engine = engine
    }

    /// True when the event belonged to a probe account (AppModel then ignores it).
    func handleRegistration(engineId: Int32, code: Int, active: Bool) -> Bool {
        guard code >= 200, let waiter = waiters.removeValue(forKey: engineId) else { return waiters[engineId] != nil }
        waiter.resume(returning: (code, active))
        return true
    }

    func detect(domainInput: String, username: String, password: String, authUsername: String?, requireTls: Bool,
                progress: @escaping (DetectionStage) -> Void) async -> Result {
        let (domain, explicitPort) = AutoDetect.splitHostPort(domainInput)
        guard !domain.isEmpty else { return Result(stage: .serverNotFound, working: nil, code: 0) }

        // 1. DNS
        progress(.locatingServer)
        var srv: [SipTransport: [SrvRecord]] = [:]
        if explicitPort == nil {
            for svc in AutoDetect.srvServices {
                let records = await DnsSrv.query(svc.prefix + domain)
                srv[svc.transport] = records
                log("SRV \(svc.prefix)\(domain): " + (records.isEmpty ? "none" : records.map { "\($0.target):\($0.port)" }.joined(separator: ", ")))
            }
        }
        let resolves = await Self.hostResolves(domain)
        log("A/AAAA \(domain): \(resolves ? "found" : "none")")
        if !resolves && srv.values.allSatisfy(\.isEmpty) { return Result(stage: .serverNotFound, working: nil, code: 0) }

        // 2. reachability
        progress(.checkingConnection)
        var reachable: [DetectionCandidate] = []
        for c in AutoDetect.candidates(domain: domain, explicitPort: explicitPort, srv: srv, requireTls: requireTls) {
            let ok: Bool
            switch c.transport {
            case .tls: ok = await Probe.stream(host: c.host, port: c.port, tls: true, timeout: 6)
            case .tcp: ok = await Probe.stream(host: c.host, port: c.port, tls: false, timeout: 4)
            default: ok = await Probe.udpOptions(host: c.host, port: c.port, timeout: 3)
            }
            log("\(c.transport.rawValue) \(c.host):\(c.port) \(ok ? "reachable" : "not reachable")")
            if ok { reachable.append(c) }
        }
        if reachable.isEmpty {
            return Result(stage: requireTls ? .tlsRequiredButUnavailable : .unreachable, working: nil, code: 0)
        }

        // 3. controlled REGISTER (at most AutoDetect.maxRegisterAttempts)
        progress(.signingIn)
        for c in AutoDetect.registerOrder(reachable) {
            let (code, ok) = await tryRegister(c, domain: domain, username: username, password: password, authUsername: authUsername)
            if ok {
                progress(.connected)
                return Result(stage: .connected, working: c, code: code)
            }
            if AutoDetect.isAuthFailure(code) { return Result(stage: .badCredentials, working: c, code: code) }
        }
        return Result(stage: .failed, working: nil, code: 0)
    }

    private func tryRegister(_ c: DetectionCandidate, domain: String, username: String, password: String,
                             authUsername: String?) async -> (Int, Bool) {
        let probe = AutoDetect.probeAccount(c, domain: domain, username: username, authUsername: authUsername)
        let (err, engineId) = await withCheckedContinuation { (cont: CheckedContinuation<(Int32, Int32), Never>) in
            engine.addAccount(SipUri.engineConfig(probe, regExpires: 120), password: password, register: false) { err, id in
                cont.resume(returning: (err, id))
            }
        }
        guard err == 0, engineId >= 0 else {
            log("probe account not added: \(SipEngine.errorText(err))")
            return (0, false)
        }
        let result = await withCheckedContinuation { (cont: CheckedContinuation<(code: Int, active: Bool), Never>) in
            waiters[engineId] = cont
            engine.setRegistration(engineId, renew: true)
            Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: 15_000_000_000)
                self?.waiters.removeValue(forKey: engineId)?.resume(returning: (408, false))
            }
        }
        log("REGISTER via \(c.transport.rawValue) \(c.host):\(c.port) -> \(result.code)")
        // Removing the account un-REGISTERs it (ivr_account_remove: the destructor does it, without an event for the slot).
        engine.removeAccount(engineId)
        return (result.code, result.active)
    }

    private func log(_ line: String) {
        AppLog.info("[autodetect] \(line)")
    }

    private static func hostResolves(_ host: String) async -> Bool {
        await withCheckedContinuation { cont in
            DispatchQueue.global(qos: .userInitiated).async {
                var hints = addrinfo()
                hints.ai_socktype = SOCK_STREAM
                var res: UnsafeMutablePointer<addrinfo>?
                let rc = getaddrinfo(host, nil, &hints, &res)
                if let res { freeaddrinfo(res) }
                cont.resume(returning: rc == 0)
            }
        }
    }
}

/// DNS SRV through the system resolver (mDNSResponder: honours VPN split DNS and the cache), the Mac counterpart of
/// DnsSrvResolver.cs. Runs on a background queue; gives up after `timeout`.
enum DnsSrv {
    private final class Box {
        var records: [SrvRecord] = []
        var done = false
    }

    static func query(_ name: String, timeout: TimeInterval = 3) async -> [SrvRecord] {
        await withCheckedContinuation { cont in
            DispatchQueue.global(qos: .userInitiated).async {
                cont.resume(returning: querySync(name, timeout: timeout))
            }
        }
    }

    private static func querySync(_ name: String, timeout: TimeInterval) -> [SrvRecord] {
        let box = Box()
        var ref: DNSServiceRef?
        let flags = DNSServiceFlags(kDNSServiceFlagsReturnIntermediates)   // also report "no such record" at once
        let err = DNSServiceQueryRecord(&ref, flags, 0, name, UInt16(kDNSServiceType_SRV), UInt16(kDNSServiceClass_IN),
            { _, flags, _, error, _, _, _, rdlen, rdata, _, context in
                guard let context else { return }
                let box = Unmanaged<Box>.fromOpaque(context).takeUnretainedValue()
                if error == DNSServiceErrorType(kDNSServiceErr_NoError), let rdata, rdlen > 0 {
                    let bytes = Array(UnsafeRawBufferPointer(start: rdata, count: Int(rdlen)))
                    if let r = AutoDetect.parseSrvRdata(bytes) { box.records.append(r) }
                }
                if error != DNSServiceErrorType(kDNSServiceErr_NoError) || flags & DNSServiceFlags(kDNSServiceFlagsMoreComing) == 0 {
                    box.done = true
                }
            }, Unmanaged.passUnretained(box).toOpaque())
        guard err == DNSServiceErrorType(kDNSServiceErr_NoError), let ref else { return [] }
        defer { DNSServiceRefDeallocate(ref) }
        let fd = DNSServiceRefSockFD(ref)
        let deadline = Date().addingTimeInterval(timeout)
        while !box.done {
            let remaining = deadline.timeIntervalSinceNow
            guard remaining > 0, fd >= 0 else { break }
            var pfd = pollfd(fd: fd, events: Int16(POLLIN), revents: 0)
            guard poll(&pfd, 1, Int32(remaining * 1000)) > 0 else { break }
            guard DNSServiceProcessResult(ref) == DNSServiceErrorType(kDNSServiceErr_NoError) else { break }
        }
        withExtendedLifetime(box) {}
        return AutoDetect.sortSrv(box.records)
    }
}

/// Network reachability probes (Network.framework). TLS uses the system's certificate validation and is never bypassed.
enum Probe {
    /// TCP connect, or a full TLS handshake with certificate validation for `host`.
    static func stream(host: String, port: Int, tls: Bool, timeout: TimeInterval) async -> Bool {
        guard let nwPort = NWEndpoint.Port(rawValue: UInt16(clamping: port)) else { return false }
        let params: NWParameters = tls ? NWParameters(tls: NWProtocolTLS.Options(), tcp: NWProtocolTCP.Options()) : .tcp
        let conn = NWConnection(host: NWEndpoint.Host(host), port: nwPort, using: params)
        return await withCheckedContinuation { cont in
            let once = Once(cont)
            conn.stateUpdateHandler = { state in
                switch state {
                case .ready: once.finish(true); conn.cancel()
                case .failed, .waiting: once.finish(false); conn.cancel()   // waiting = refused / no route / bad certificate
                default: break
                }
            }
            conn.start(queue: .global(qos: .userInitiated))
            DispatchQueue.global().asyncAfter(deadline: .now() + timeout) { once.finish(false); conn.cancel() }
        }
    }

    /// Sends a SIP OPTIONS over UDP (IPv4, like Windows) and waits for any SIP response.
    static func udpOptions(host: String, port: Int, timeout: TimeInterval) async -> Bool {
        guard let nwPort = NWEndpoint.Port(rawValue: UInt16(clamping: port)) else { return false }
        let params = NWParameters.udp
        (params.defaultProtocolStack.internetProtocol as? NWProtocolIP.Options)?.version = .v4
        let conn = NWConnection(host: NWEndpoint.Host(host), port: nwPort, using: params)
        return await withCheckedContinuation { cont in
            let once = Once(cont)
            conn.stateUpdateHandler = { state in
                switch state {
                case .ready:
                    var localHost = "0.0.0.0", localPort = 5060
                    if case let .hostPort(h, p)? = conn.currentPath?.localEndpoint {
                        localHost = "\(h)".components(separatedBy: "%")[0]
                        localPort = Int(p.rawValue)
                    }
                    let branch = "z9hG4bK" + UUID().uuidString.replacingOccurrences(of: "-", with: "").prefix(16)
                    let callId = UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
                    let msg = "OPTIONS sip:\(host) SIP/2.0\r\nVia: SIP/2.0/UDP \(localHost):\(localPort);branch=\(branch);rport\r\n"
                        + "Max-Forwards: 70\r\nFrom: <sip:probe@\(host)>;tag=\(callId.prefix(8))\r\nTo: <sip:\(host)>\r\n"
                        + "Call-ID: \(callId)\r\nCSeq: 1 OPTIONS\r\nUser-Agent: IVRTOP-Dialer\r\nContent-Length: 0\r\n\r\n"
                    conn.send(content: Data(msg.utf8), completion: .contentProcessed { _ in })
                    conn.receiveMessage { data, _, _, _ in
                        let ok = data.map { String(decoding: $0.prefix(7), as: UTF8.self) == "SIP/2.0" } ?? false
                        once.finish(ok)
                        conn.cancel()
                    }
                case .failed:
                    once.finish(false)
                    conn.cancel()
                default: break
                }
            }
            conn.start(queue: .global(qos: .userInitiated))
            DispatchQueue.global().asyncAfter(deadline: .now() + timeout) { once.finish(false); conn.cancel() }
        }
    }

    /// Resumes a continuation exactly once, from whichever callback comes first.
    private final class Once: @unchecked Sendable {
        private let lock = NSLock()
        private var cont: CheckedContinuation<Bool, Never>?
        init(_ cont: CheckedContinuation<Bool, Never>) { self.cont = cont }
        func finish(_ value: Bool) {
            lock.lock()
            let c = cont
            cont = nil
            lock.unlock()
            c?.resume(returning: value)
        }
    }
}
