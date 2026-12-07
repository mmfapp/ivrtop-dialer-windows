import Foundation

/// Progress and result stages of transport auto-detection. Raw values are the C# names (strings "Detect_<raw>").
public enum DetectionStage: String, Sendable {
    case locatingServer = "LocatingServer", checkingConnection = "CheckingConnection", signingIn = "SigningIn",
         connected = "Connected", serverNotFound = "ServerNotFound", unreachable = "Unreachable",
         badCredentials = "BadCredentials", tlsRequiredButUnavailable = "TlsRequiredButUnavailable", failed = "Failed"
}

public struct SrvRecord: Equatable, Sendable {
    public let target: String
    public let port: Int
    public let priority: Int
    public let weight: Int

    public init(target: String, port: Int, priority: Int, weight: Int) {
        self.target = target
        self.port = port
        self.priority = priority
        self.weight = weight
    }
}

public struct DetectionCandidate: Equatable, Sendable {
    public enum Source: String, Sendable { case srv, explicit, `default` }
    public let transport: SipTransport
    public let host: String
    public let port: Int
    public let source: Source

    public init(_ transport: SipTransport, _ host: String, _ port: Int, _ source: Source) {
        self.transport = transport
        self.host = host
        self.port = port
        self.source = source
    }
}

/// The rules of "domain + user + password" auto-detection, ported from windows/src/IVRTOP.Dialer.Sip/Discovery/SipAutoDetector.cs.
/// The app does the network part (DNS SRV, TCP / TLS / UDP OPTIONS probes, REGISTER through the engine); this type decides
/// what to try and in which order, so it can be tested without a network.
/// Safety (CLAUDE.md rules 5 and 6): at most maxRegisterAttempts REGISTERs per run, and a 401/403/407 stops at once (a wrong
/// password does not get better on another transport); with requireTls nothing but TLS is tried; certificates are never bypassed.
public enum AutoDetect {
    public static let maxRegisterAttempts = 2

    /// SRV services in the order Windows asks them.
    public static let srvServices: [(prefix: String, transport: SipTransport)] = [("_sips._tcp.", .tls), ("_sip._tcp.", .tcp), ("_sip._udp.", .udp)]

    /// "pbx.example.com:5080", "sip:pbx", "[2001:db8::1]:5060" → host and optional port (SplitHostPort).
    public static func splitHostPort(_ input: String) -> (host: String, port: Int?) {
        var s = input.trimmed
        for scheme in ["sips:", "sip:"] where s.hasPrefixIgnoringCase(scheme) { s = String(s.dropFirst(scheme.count)) }
        s = s.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        func port(_ p: Substring) -> Int? {
            guard let v = Int(p), (1...65535).contains(v) else { return nil }
            return v
        }
        if s.hasPrefix("[") {
            guard let end = s.firstIndex(of: "]") else { return (s, nil) }
            let host = String(s[s.index(after: s.startIndex)..<end])
            let rest = s[s.index(after: end)...]
            return rest.hasPrefix(":") ? (host, port(rest.dropFirst())) : (host, nil)
        }
        if let colon = s.lastIndex(of: ":"), s.firstIndex(of: ":") == colon, let p = port(s[s.index(after: colon)...]) {
            return (String(s[..<colon]), p)
        }
        return (s, nil)
    }

    /// What to probe, best transport first (TLS, TCP, UDP; within one transport: SRV, then explicit, then default).
    /// `srv` is per transport, already in SRV order.
    public static func candidates(domain: String, explicitPort: Int?, srv: [SipTransport: [SrvRecord]],
                                  requireTls: Bool) -> [DetectionCandidate] {
        var list: [DetectionCandidate] = []
        if explicitPort == nil {
            for svc in srvServices {
                for r in srv[svc.transport] ?? [] where isValidSrvTarget(r.target) && (1...65535).contains(r.port) {
                    list.append(DetectionCandidate(svc.transport, r.target, r.port, .srv))
                }
            }
        }
        if let p = explicitPort {
            list += [DetectionCandidate(.tls, domain, p, .explicit), DetectionCandidate(.tcp, domain, p, .explicit),
                     DetectionCandidate(.udp, domain, p, .explicit)]
        }
        for (t, p) in [(SipTransport.tls, 5061), (.tcp, 5060), (.udp, 5060)] where !list.contains(where: { $0.transport == t }) {
            list.append(DetectionCandidate(t, domain, p, .default))
        }
        if requireTls { list.removeAll { $0.transport != .tls } }
        let rank: [SipTransport: Int] = [.tls: 0, .tcp: 1, .udp: 2]
        return list.enumerated()
            .sorted { (rank[$0.element.transport] ?? 3, $0.offset) < (rank[$1.element.transport] ?? 3, $1.offset) }
            .map { $0.element }
    }

    /// The reachable candidates to REGISTER through: one per transport, at most maxRegisterAttempts.
    public static func registerOrder(_ reachable: [DetectionCandidate]) -> [DetectionCandidate] {
        var seen = Set<SipTransport>()
        return Array(reachable.filter { seen.insert($0.transport).inserted }.prefix(maxRegisterAttempts))
    }

    public static func isAuthFailure(_ code: Int) -> Bool { code == 401 || code == 403 || code == 407 }

    /// The temporary account used for one test REGISTER (120 s, SRTP optional on TLS), like TryRegisterAsync.
    public static func probeAccount(_ c: DetectionCandidate, domain: String, username: String, authUsername: String?) -> SipAccount {
        SipAccount(displayName: username, username: username, authUsername: authUsername, domain: domain, transport: c.transport,
                   srtp: c.transport == .tls ? .optional : .disabled,
                   registrar: c.source == .srv || (c.port != 5060 && c.port != 5061) ? hostPort(c) : nil)
    }

    /// Puts the working transport into the account to save (ConfirmAsync in the Windows SetupViewModel).
    public static func apply(_ c: DetectionCandidate, to account: inout SipAccount) {
        account.transport = c.transport
        account.srtp = c.transport == .tls ? .optional : .disabled
        if c.source == .srv || c.host.caseInsensitiveCompare(account.domain) != .orderedSame { account.registrar = hostPort(c) }
    }

    static func hostPort(_ c: DetectionCandidate) -> String {
        c.host.contains(":") ? "[\(c.host)]:\(c.port)" : "\(c.host):\(c.port)"
    }

    /// SRV targets come from DNS: only plain host names (letters, digits, "-", "."), so they are safe in a SIP header.
    public static func isValidSrvTarget(_ s: String) -> Bool {
        guard !s.isEmpty, s.utf8.count <= 253, s != "." else { return false }
        let labels = s.split(separator: ".", omittingEmptySubsequences: false)
        return labels.allSatisfy { l in
            !l.isEmpty && l.utf8.count <= 63 && !l.hasPrefix("-") && !l.hasSuffix("-")
                && l.unicodeScalars.allSatisfy { $0.isASCII && (CharacterSet.alphanumerics.contains($0) || $0 == "-") }
        }
    }

    /// One SRV record's RDATA as dns_sd delivers it: priority, weight, port (big-endian 16-bit), then the target in DNS wire
    /// format (length-prefixed labels, ending with a zero byte; no compression). Nil when malformed or not a valid host name.
    public static func parseSrvRdata(_ data: [UInt8]) -> SrvRecord? {
        guard data.count >= 7 else { return nil }
        func u16(_ i: Int) -> Int { Int(data[i]) << 8 | Int(data[i + 1]) }
        var labels: [String] = []
        var i = 6
        while i < data.count {
            let len = Int(data[i])
            if len == 0 { break }
            guard len <= 63, i + 1 + len <= data.count else { return nil }
            labels.append(String(decoding: data[(i + 1)...(i + len)], as: UTF8.self))
            i += 1 + len
        }
        guard i < data.count, data[i] == 0 else { return nil }   // must end with the root label
        let target = labels.joined(separator: ".")
        guard isValidSrvTarget(target) else { return nil }        // "." (no service) is rejected here too
        return SrvRecord(target: target, port: u16(4), priority: u16(0), weight: u16(2))
    }

    /// SRV order: lowest priority first, then highest weight (DnsSrvResolver).
    public static func sortSrv(_ records: [SrvRecord]) -> [SrvRecord] {
        records.sorted { ($0.priority, -$0.weight) < ($1.priority, -$1.weight) }
    }
}
