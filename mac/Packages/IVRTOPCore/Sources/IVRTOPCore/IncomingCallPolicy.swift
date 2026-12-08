import Foundation

// Incoming-call policy (block list, Do Not Disturb, busy), ported from windows/src/IVRTOP.Dialer.Core/Policies/IncomingCallPolicy.cs
// and windows/src/IVRTOP.Dialer.Domain/Policies.cs. Both run contracts/test-vectors/incoming-policy.json.
// Raw values are the C# enum names. Nothing here touches the network or the engine: the app acts on the decision.

public enum DndAction: String, Codable, CaseIterable, Sendable {
    /// Let it ring without a sound, a window or a notification; it is logged as missed.
    case silenceRinger = "SilenceRinger"
    /// 603 Decline.
    case reject = "Reject"
    /// Redirect to the account voicemail (Windows only for now).
    case voicemail = "Voicemail"
    /// Redirect to a fixed number (Windows only for now).
    case forward = "Forward"
}

public enum BlockRuleKind: String, Codable, CaseIterable, Sendable {
    case exactNumber = "ExactNumber", prefix = "Prefix", anonymous = "Anonymous"
}

public enum BlockListMode: String, Codable, CaseIterable, Sendable {
    case blockList = "BlockList", allowListOnly = "AllowListOnly"
}

/// .NET DayOfWeek: Sunday = 0 … Saturday = 6.
public enum Weekday: String, Codable, CaseIterable, Sendable {
    case sunday = "Sunday", monday = "Monday", tuesday = "Tuesday", wednesday = "Wednesday", thursday = "Thursday",
         friday = "Friday", saturday = "Saturday"

    public var index: Int { Self.allCases.firstIndex(of: self)! }
    public static func at(_ index: Int) -> Weekday { allCases[((index % 7) + 7) % 7] }
}

/// A weekly window in local time during which DND is on. `to` earlier than `from` = overnight (Fri 22:00 → Sat 07:00).
/// Times are minutes after midnight; in JSON they are "HH:mm", like the shared vectors.
public struct DndWindow: Codable, Equatable, Hashable, Sendable {
    public var day: Weekday
    public var from: Int
    public var to: Int

    public init(day: Weekday, from: Int, to: Int) {
        self.day = day
        self.from = min(max(from, 0), 24 * 60 - 1)
        self.to = min(max(to, 0), 24 * 60 - 1)
    }

    private enum CodingKeys: String, CodingKey { case day, from, to }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        guard let day = Weekday(rawValue: try c.decode(String.self, forKey: .day)),
              let f = Self.parseTime(try c.decode(String.self, forKey: .from)),
              let t = Self.parseTime(try c.decode(String.self, forKey: .to))
        else { throw DecodingError.dataCorruptedError(forKey: .day, in: c, debugDescription: "bad DND window") }
        self.init(day: day, from: f, to: t)
    }

    public func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(day.rawValue, forKey: .day)
        try c.encode(Self.formatTime(from), forKey: .from)
        try c.encode(Self.formatTime(to), forKey: .to)
    }

    /// "H:mm" or "HH:mm" (00:00–23:59) → minutes after midnight.
    public static func parseTime(_ s: String) -> Int? {
        let parts = s.trimmed.split(separator: ":", omittingEmptySubsequences: false)
        guard parts.count == 2, (1...2).contains(parts[0].count), parts[1].count == 2,
              parts.allSatisfy({ $0.allSatisfy { $0.isASCII && $0.isNumber } }),
              let h = Int(parts[0]), let m = Int(parts[1]), (0...23).contains(h), (0...59).contains(m) else { return nil }
        return h * 60 + m
    }

    public static func formatTime(_ minutes: Int) -> String {
        String(format: "%02d:%02d", minutes / 60, minutes % 60)
    }
}

public struct DndSchedule: Codable, Equatable, Sendable {
    public var enabled = false
    public var windows: [DndWindow] = []
    static let maxWindows = 50

    public init(enabled: Bool = false, windows: [DndWindow] = []) {
        self.enabled = enabled
        self.windows = windows
    }

    private enum CodingKeys: String, CodingKey { case enabled, windows }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        self.init()
        if let v = try? c.decodeIfPresent(Bool.self, forKey: .enabled) { enabled = v }
        if let list = try? c.decodeIfPresent([LossyItem<DndWindow>].self, forKey: .windows) {
            windows = Array(list.compactMap(\.value).prefix(Self.maxWindows))
        }
    }
}

public struct DndSettings: Codable, Equatable, Sendable {
    /// The manual switch (all accounts).
    public var manualOn = false
    /// When set, the manual switch turns itself off at this moment.
    public var until: Date?
    public var action: DndAction = .silenceRinger
    public var forwardTo: String?
    /// Favourites still ring.
    public var allowFavorites = true
    /// The same number calling again within this many minutes rings (0 = off).
    public var repeatCallerMinutes = 0
    public var schedule = DndSchedule()

    public init() {}

    private enum CodingKeys: String, CodingKey {
        case manualOn, until, action, forwardTo, allowFavorites, repeatCallerMinutes, schedule
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        func value<T: Decodable>(_ type: T.Type, _ key: CodingKeys) -> T? {
            (try? c.decodeIfPresent(type, forKey: key)) ?? nil
        }
        self.init()
        if let v = value(Bool.self, .manualOn) { manualOn = v }
        until = value(Date.self, .until)
        if let v = value(String.self, .action), let a = DndAction(rawValue: v) { action = a }
        if let v = value(String.self, .forwardTo), !v.isBlank, v.dotNetLength <= 64,
           !v.unicodeScalars.contains(where: \.isControl) { forwardTo = v }
        if let v = value(Bool.self, .allowFavorites) { allowFavorites = v }
        if let v = value(Int.self, .repeatCallerMinutes) { repeatCallerMinutes = min(max(v, 0), 24 * 60) }
        if let v = value(DndSchedule.self, .schedule) { schedule = v }
    }

    /// The DND forward target as typed, trimmed: a phone number, extension, feature code or SIP URI without a post-dial
    /// part, at most 64 characters (what the decoder keeps). nil when it is not one.
    public static func validForwardTarget(_ raw: String) -> String? {
        let s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !s.isEmpty, s.dotNetLength <= 64, !s.unicodeScalars.contains(where: \.isControl) else { return nil }
        let t = PhoneNumberNormalizer.parse(s)
        guard t.kind != .empty, t.kind != .invalid, !t.value.contains(",") else { return nil }
        return s
    }

    /// True while the manual switch is on and has not expired.
    public func isManualActive(at now: Date) -> Bool {
        manualOn && (until.map { $0 > now } ?? true)
    }
}

/// One block or allow rule. `pattern` is a number or a prefix in any format (it is compared by match key).
public struct BlockRule: Codable, Equatable, Identifiable, Sendable {
    public var id: UUID
    public var kind: BlockRuleKind
    public var pattern: String
    public var note: String?
    /// True = allow-list entry (wins over block rules; the only way in when the mode is AllowListOnly).
    public var isAllow: Bool
    public var createdAt: Date

    static let maxPattern = 64

    public init(id: UUID = UUID(), kind: BlockRuleKind, pattern: String = "", note: String? = nil, isAllow: Bool = false,
                createdAt: Date = Date()) {
        self.id = id
        self.kind = kind
        self.pattern = pattern
        self.note = note
        self.isAllow = isAllow
        self.createdAt = createdAt
    }

    private enum CodingKeys: String, CodingKey { case id, kind, pattern, note, isAllow, createdAt }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        func value<T: Decodable>(_ type: T.Type, _ key: CodingKeys) -> T? {
            (try? c.decodeIfPresent(type, forKey: key)) ?? nil
        }
        guard let k = value(String.self, .kind).flatMap(BlockRuleKind.init(rawValue:)) else {
            throw DecodingError.dataCorruptedError(forKey: .kind, in: c, debugDescription: "bad rule kind")
        }
        let p = value(String.self, .pattern) ?? ""
        guard Self.isValidPattern(p, kind: k) else {
            throw DecodingError.dataCorruptedError(forKey: .pattern, in: c, debugDescription: "bad rule pattern")
        }
        var note = value(String.self, .note)
        if let n = note, n.dotNetLength > 256 || n.unicodeScalars.contains(where: \.isControl) { note = nil }
        self.init(id: value(UUID.self, .id) ?? UUID(), kind: k, pattern: k == .anonymous ? "" : p, note: note,
                  isAllow: value(Bool.self, .isAllow) ?? false, createdAt: value(Date.self, .createdAt) ?? Date())
    }

    /// A number or prefix rule needs a pattern that has digits (an empty prefix would match every number).
    public static func isValidPattern(_ p: String, kind: BlockRuleKind, defaultCountryCode: String = "972") -> Bool {
        if kind == .anonymous { return true }
        guard p.dotNetLength <= maxPattern, !p.unicodeScalars.contains(where: \.isControl) else { return false }
        return !PhoneNumberNormalizer.toMatchKey(p, defaultCountryCode: defaultCountryCode).isEmpty
    }
}

public enum IncomingDecisionKind: String, Sendable {
    case ring = "Ring", ringSilently = "RingSilently", reject = "Reject", redirectVoicemail = "RedirectVoicemail",
         forward = "Forward", block = "Block"
}

public struct IncomingDecision: Equatable, Sendable {
    public let kind: IncomingDecisionKind
    public let target: String?
    public let reason: String?

    public init(_ kind: IncomingDecisionKind, target: String? = nil, reason: String? = nil) {
        self.kind = kind
        self.target = target
        self.reason = reason
    }
}

/// What the policy needs to know about one incoming call.
public struct IncomingContext: Sendable {
    public var acceptIncoming: Bool
    /// The account's own DND (the Mac app has none yet; Windows has it per account).
    public var accountDnd: Bool
    public var voicemailNumber: String?
    public var callerNumber: String
    public var callerIsAnonymous: Bool
    public var callerIsFavorite: Bool
    public var activeCallCount: Int
    public var callWaitingEnabled: Bool
    public var now: Date
    public var timeZone: TimeZone
    /// Times of earlier incoming calls from the same number (for "repeat caller").
    public var recentCallsFromSameNumber: [Date]

    public init(acceptIncoming: Bool = true, accountDnd: Bool = false, voicemailNumber: String? = nil, callerNumber: String,
                callerIsAnonymous: Bool = false, callerIsFavorite: Bool = false, activeCallCount: Int = 0,
                callWaitingEnabled: Bool = true, now: Date = Date(), timeZone: TimeZone = .current,
                recentCallsFromSameNumber: [Date] = []) {
        self.acceptIncoming = acceptIncoming
        self.accountDnd = accountDnd
        self.voicemailNumber = voicemailNumber
        self.callerNumber = callerNumber
        self.callerIsAnonymous = callerIsAnonymous
        self.callerIsFavorite = callerIsFavorite
        self.activeCallCount = activeCallCount
        self.callWaitingEnabled = callWaitingEnabled
        self.now = now
        self.timeZone = timeZone
        self.recentCallsFromSameNumber = recentCallsFromSameNumber
    }
}

/// The incoming-call decision: account availability → block list → DND → busy. The same order as Windows.
public enum IncomingCallPolicy {
    public static func decide(_ ctx: IncomingContext, dnd: DndSettings, blockMode: BlockListMode, blockAnonymous: Bool,
                              rules: [BlockRule], defaultCountryCode: String = "972") -> IncomingDecision {
        if !ctx.acceptIncoming { return IncomingDecision(.reject, reason: "account-incoming-disabled") }

        if BlockListEvaluator.isBlocked(ctx.callerNumber, anonymous: ctx.callerIsAnonymous, mode: blockMode,
                                        blockAnonymous: blockAnonymous, rules: rules, defaultCountryCode: defaultCountryCode) {
            return IncomingDecision(.block, reason: "blocked")
        }

        if DndEvaluator.isActive(dnd, accountDnd: ctx.accountDnd, now: ctx.now, timeZone: ctx.timeZone) {
            let window = TimeInterval(dnd.repeatCallerMinutes * 60)
            let breakThrough = (dnd.allowFavorites && ctx.callerIsFavorite)
                || (dnd.repeatCallerMinutes > 0 && ctx.recentCallsFromSameNumber.contains { ctx.now.timeIntervalSince($0) <= window })
            if !breakThrough {
                switch dnd.action {
                case .reject:
                    return IncomingDecision(.reject, reason: "dnd")
                case .voicemail where !(ctx.voicemailNumber ?? "").isBlank:
                    return IncomingDecision(.redirectVoicemail, target: ctx.voicemailNumber, reason: "dnd")
                case .forward where !(dnd.forwardTo ?? "").isBlank:
                    return IncomingDecision(.forward, target: dnd.forwardTo, reason: "dnd")
                default:
                    return IncomingDecision(.ringSilently, reason: "dnd")
                }
            }
        }

        if ctx.activeCallCount > 0 && !ctx.callWaitingEnabled { return IncomingDecision(.reject, reason: "busy") }
        return IncomingDecision(.ring)
    }
}

public enum DndEvaluator {
    public static func isActive(_ dnd: DndSettings, accountDnd: Bool, now: Date, timeZone: TimeZone) -> Bool {
        if accountDnd { return true }
        if dnd.isManualActive(at: now) { return true }
        return dnd.schedule.enabled && isInSchedule(dnd.schedule, now: now, timeZone: timeZone)
    }

    public static func isInSchedule(_ schedule: DndSchedule, now: Date, timeZone: TimeZone) -> Bool {
        var cal = Calendar(identifier: .gregorian)
        cal.timeZone = timeZone
        let p = cal.dateComponents([.weekday, .hour, .minute, .second], from: now)
        let day = Weekday.at((p.weekday ?? 1) - 1)
        let prevDay = Weekday.at(day.index - 1)
        let t = (p.hour ?? 0) * 3600 + (p.minute ?? 0) * 60 + (p.second ?? 0)   // seconds, like TimeOnly
        for w in schedule.windows {
            let from = w.from * 60, to = w.to * 60
            if from <= to {
                if w.day == day && t >= from && t < to { return true }
            } else {
                // Overnight window, e.g. Fri 22:00 → 07:00
                if w.day == day && t >= from { return true }
                if w.day == prevDay && t < to { return true }
            }
        }
        return false
    }
}

public enum BlockListEvaluator {
    public static func isBlocked(_ callerNumber: String, anonymous: Bool, mode: BlockListMode, blockAnonymous: Bool,
                                 rules: [BlockRule], defaultCountryCode: String = "972") -> Bool {
        if anonymous {
            return blockAnonymous || rules.contains { $0.kind == .anonymous && !$0.isAllow } || mode == .allowListOnly
        }
        let key = PhoneNumberNormalizer.toMatchKey(callerNumber, defaultCountryCode: defaultCountryCode)
        if key.isEmpty { return false }

        func match(_ r: BlockRule) -> Bool {
            switch r.kind {
            case .exactNumber: return key == PhoneNumberNormalizer.toMatchKey(r.pattern, defaultCountryCode: defaultCountryCode)
            case .prefix: return key.hasPrefix(PhoneNumberNormalizer.toMatchKey(r.pattern, defaultCountryCode: defaultCountryCode))
            case .anonymous: return false
            }
        }

        if rules.contains(where: { $0.isAllow && match($0) }) { return false }
        if mode == .allowListOnly { return true }
        return rules.contains { !$0.isAllow && match($0) }
    }

    /// A caller that hides its number: no user part, or a placeholder user / display name.
    public static func isAnonymousCaller(uriUser: String?, displayName: String?) -> Bool {
        let u = (uriUser ?? "").trimmed.lowercased()
        let d = (displayName ?? "").trimmed.lowercased()
        return ["", "anonymous", "restricted", "unknown", "unavailable", "private"].contains(u)
            || ["anonymous", "restricted", "private"].contains(d)
    }
}

/// Decodes one list item, or nil instead of failing the whole list.
struct LossyItem<T: Decodable>: Decodable {
    let value: T?
    init(from decoder: Decoder) throws {
        value = try? T(from: decoder)
    }
}
