import Foundation

/// One call leg. State fields change only through CallStateMachine; the app sets the metadata (engine handle, Call-ID, mute).
public final class CallSession: Identifiable {
    public let id = UUID()
    public let createdAt = Date()
    public let accountId: UUID
    public let direction: CallDirection
    public let remoteUri: String
    public let remoteNumber: String
    public let remoteDisplayName: String?

    public internal(set) var engineCallHandle = -1
    public internal(set) var state: CallState = .idle
    public internal(set) var previousState: CallState = .idle
    public internal(set) var answeredAt: Date?
    public internal(set) var endedAt: Date?
    public internal(set) var lastSipStatus = 0
    public internal(set) var endReason: String?
    public internal(set) var outcome: CallOutcome = .unknown

    public var sipCallId: String?
    public var isMuted = false
    public var isRecording = false
    /// Set while the call is merged with others (a conference); the same value on every member, as Windows.
    public var conferenceGroup: UUID?
    public var hangupRequestedLocally = false

    init(accountId: UUID, direction: CallDirection, remoteUri: String, remoteNumber: String, remoteDisplayName: String?) {
        self.accountId = accountId
        self.direction = direction
        self.remoteUri = remoteUri
        self.remoteNumber = remoteNumber
        self.remoteDisplayName = remoteDisplayName
    }

    public var isTerminal: Bool { state == .ended }
    public var isLive: Bool { [.active, .localHold, .remoteHold, .transferring].contains(state) }
    public var title: String {
        if let n = remoteDisplayName, !n.isBlank { return n }
        return remoteNumber
    }
}

public struct CallStateChange {
    public let session: CallSession
    public let from: CallState
    public let to: CallState
    public let trigger: CallTrigger
}

/// The single source of truth for call state. Engine events and user commands become CallTriggers; invalid
/// transitions are ignored instead of corrupting state. Port of windows/src/IVRTOP.Dialer.Core/Calls/CallStateMachine.cs.
/// Thread-safe: transitions happen under a lock, onStateChanged runs after the lock is released.
public final class CallStateMachine {
    private struct Key: Hashable { let state: CallState; let trigger: CallTrigger }
    private static let transitions: [Key: CallState] = buildTable()

    private let lock = NSLock()
    private var sessions: [CallSession] = []

    /// Called on the thread that fired the trigger, after the state changed (never for an ignored trigger).
    public var onStateChanged: ((CallStateChange) -> Void)?

    public init() {}

    public var activeCalls: [CallSession] {
        lock.lock(); defer { lock.unlock() }
        return sessions.filter { !$0.isTerminal }
    }

    public func create(direction: CallDirection, accountId: UUID, remoteUri: String, remoteNumber: String,
                       displayName: String?) -> CallSession {
        let s = CallSession(accountId: accountId, direction: direction, remoteUri: remoteUri, remoteNumber: remoteNumber,
                            remoteDisplayName: displayName)
        lock.lock(); defer { lock.unlock() }
        sessions.append(s)
        // Prune ended sessions older than a minute to keep the list small during long uptimes.
        let cutoff = Date().addingTimeInterval(-60)
        sessions.removeAll { $0.isTerminal && ($0.endedAt ?? .distantFuture) < cutoff }
        return s
    }

    public func find(_ id: UUID) -> CallSession? {
        lock.lock(); defer { lock.unlock() }
        return sessions.first { $0.id == id }
    }

    public func find(engineHandle: Int) -> CallSession? {
        lock.lock(); defer { lock.unlock() }
        return sessions.last { $0.engineCallHandle == engineHandle && !$0.isTerminal }
    }

    public func bindEngineHandle(_ s: CallSession, _ handle: Int) {
        lock.lock(); defer { lock.unlock() }
        s.engineCallHandle = handle
    }

    /// A blind transfer of this call was accepted (final 2xx NOTIFY): the call is recorded as transferred when it ends
    /// (Windows sets Outcome = Transferred in the same case). Only while the call is being transferred.
    @discardableResult
    public func markTransferred(_ id: UUID) -> Bool {
        lock.lock(); defer { lock.unlock() }
        guard let s = sessions.first(where: { $0.id == id }), s.state == .transferring else { return false }
        s.outcome = .transferred
        return true
    }

    @discardableResult
    public func fire(_ id: UUID, _ trigger: CallTrigger, sipStatus: Int = 0, reason: String? = nil) -> Bool {
        var change: CallStateChange?
        lock.lock()
        guard let s = sessions.first(where: { $0.id == id }), let next = Self.next(from: s.state, trigger: trigger) else {
            lock.unlock()
            return false
        }
        let from = s.state
        s.previousState = from
        s.state = next
        if sipStatus != 0 { s.lastSipStatus = sipStatus }
        if let reason, next == .ended { s.endReason = reason }
        if next == .active && s.answeredAt == nil { s.answeredAt = Date() }
        if next == .ended {
            s.endedAt = Date()
            s.outcome = Self.resolveOutcome(s, sipStatus: sipStatus)
        }
        if from != next { change = CallStateChange(session: s, from: from, to: next, trigger: trigger) }
        lock.unlock()

        if let change { onStateChanged?(change) }
        return true
    }

    public static func next(from current: CallState, trigger: CallTrigger) -> CallState? {
        // Disconnect is always accepted from any non-terminal state.
        if trigger == .disconnected && current != .ended { return .ended }
        return transitions[Key(state: current, trigger: trigger)]
    }

    /// Engine call-state event → trigger (same mapping as the Windows CallManager). Engine states are pjsip_inv_state
    /// numbers, which the baresip engine reports too: 3 EARLY, 5 CONFIRMED, 6 DISCONNECTED.
    public static func trigger(engineState: Int, lastStatus: Int, hasEarlyMedia: Bool, direction: CallDirection) -> CallTrigger? {
        switch engineState {
        case 3 where direction == .outgoing: return hasEarlyMedia || lastStatus == 183 ? .provisional183 : .provisional180
        case 5: return .confirmed
        case 6: return .disconnected
        default: return nil
        }
    }

    static func resolveOutcome(_ s: CallSession, sipStatus: Int) -> CallOutcome {
        if s.outcome == .blocked || s.outcome == .transferred { return s.outcome }
        if s.answeredAt != nil { return .answered }

        if s.direction == .incoming {
            if s.hangupRequestedLocally { return .rejected }
            // Asterisk sends CANCEL with Reason: SIP;cause=200;text="Call completed elsewhere" when another device answers.
            let reason = s.endReason?.lowercased() ?? ""
            if reason.contains("completed elsewhere") || reason.contains("cause=200") { return .answeredElsewhere }
            return .missed
        }

        if s.hangupRequestedLocally { return .cancelled }
        switch sipStatus {
        case 486, 600: return .busy
        case 408, 480: return .noAnswer
        case 603: return .rejected
        case 487: return .cancelled
        default: return .failed
        }
    }

    private static func buildTable() -> [Key: CallState] {
        var t: [Key: CallState] = [
            // Outgoing
            Key(state: .idle, trigger: .dial): .calling,
            Key(state: .calling, trigger: .provisional180): .remoteRinging,
            Key(state: .calling, trigger: .provisional183): .earlyMedia,
            Key(state: .remoteRinging, trigger: .provisional183): .earlyMedia,
            Key(state: .earlyMedia, trigger: .provisional180): .earlyMedia,
            Key(state: .remoteRinging, trigger: .provisional180): .remoteRinging,
            Key(state: .calling, trigger: .confirmed): .active,
            Key(state: .remoteRinging, trigger: .confirmed): .active,
            Key(state: .earlyMedia, trigger: .confirmed): .active,
            // Incoming
            Key(state: .idle, trigger: .incoming): .incomingRinging,
            Key(state: .incomingRinging, trigger: .answer): .connecting,
            Key(state: .connecting, trigger: .confirmed): .active,
            Key(state: .incomingRinging, trigger: .confirmed): .active,
            // In call
            Key(state: .active, trigger: .holdLocal): .localHold,
            Key(state: .remoteHold, trigger: .holdLocal): .localHold,
            Key(state: .localHold, trigger: .resumeLocal): .active,
            Key(state: .active, trigger: .remoteHoldOn): .remoteHold,
            Key(state: .remoteHold, trigger: .remoteHoldOff): .active,
            Key(state: .active, trigger: .confirmed): .active,           // re-INVITE confirmations
            Key(state: .localHold, trigger: .confirmed): .localHold,
            Key(state: .remoteHold, trigger: .confirmed): .remoteHold,
            Key(state: .active, trigger: .transferStarted): .transferring,
            Key(state: .localHold, trigger: .transferStarted): .transferring,
            Key(state: .transferring, trigger: .transferFailed): .localHold,
        ]
        // Hang-up from any live / pre-answer state
        for s: CallState in [.calling, .remoteRinging, .earlyMedia, .incomingRinging, .connecting, .active, .localHold, .remoteHold, .transferring] {
            t[Key(state: s, trigger: .hangup)] = .ending
        }
        return t
    }
}
