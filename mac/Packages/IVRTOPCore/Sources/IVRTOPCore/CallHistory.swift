import Foundation

/// One finished call in the history ("Recent calls"). The Mac counterpart of Domain/Calls.cs CallRecord, without the
/// CDR, contact and quality fields that the Mac app does not have yet. Phone numbers are not secrets; no passwords here.
public struct CallRecord: Codable, Identifiable, Equatable {
    public var id: UUID
    public var accountId: UUID
    public var direction: CallDirection
    public var outcome: CallOutcome
    public var remoteNumber: String
    public var remoteDisplayName: String?
    public var startedAt: Date
    public var answeredAt: Date?
    public var endedAt: Date?
    public var sipStatus: Int
    public var sipCallId: String?
    /// False for a missed call nobody has looked at yet (the Dock badge counts these).
    public var seen: Bool

    public init(id: UUID = UUID(), accountId: UUID, direction: CallDirection, outcome: CallOutcome, remoteNumber: String,
                remoteDisplayName: String? = nil, startedAt: Date, answeredAt: Date? = nil, endedAt: Date? = nil,
                sipStatus: Int = 0, sipCallId: String? = nil, seen: Bool = true) {
        self.id = id
        self.accountId = accountId
        self.direction = direction
        self.outcome = outcome
        self.remoteNumber = remoteNumber
        self.remoteDisplayName = remoteDisplayName
        self.startedAt = startedAt
        self.answeredAt = answeredAt
        self.endedAt = endedAt
        self.sipStatus = sipStatus
        self.sipCallId = sipCallId
        self.seen = seen
    }

    /// The record of an ended call.
    public init(session s: CallSession, now: Date = Date()) {
        self.init(id: s.id, accountId: s.accountId, direction: s.direction, outcome: s.outcome, remoteNumber: s.remoteNumber,
                  remoteDisplayName: s.remoteDisplayName, startedAt: s.createdAt, answeredAt: s.answeredAt,
                  endedAt: s.endedAt ?? now, sipStatus: s.lastSipStatus, sipCallId: s.sipCallId,
                  seen: !(s.direction == .incoming && s.outcome == .missed))
    }

    public var isMissed: Bool { direction == .incoming && outcome == .missed }

    /// Talk time: from answer to hang-up (0 for a call that was never answered).
    public var duration: TimeInterval {
        guard let a = answeredAt, let e = endedAt else { return 0 }
        return max(0, e.timeIntervalSince(a))
    }

    public var title: String {
        if let n = remoteDisplayName, !n.isBlank { return n }
        return remoteNumber
    }
}

public enum HistoryFilter: String, CaseIterable, Sendable {
    case all, missed, incoming, outgoing
}

/// History list rules, shared by the app and the tests. The list is newest first and capped.
public enum CallHistory {
    public static let maxRecords = 1000
    static let maxField = 256

    /// Adds (or replaces, same id) a record at the top, keeping at most maxRecords.
    public static func adding(_ record: CallRecord, to list: [CallRecord]) -> [CallRecord] {
        var out = list.filter { $0.id != record.id }
        out.insert(record, at: 0)
        if out.count > maxRecords { out.removeLast(out.count - maxRecords) }
        return out
    }

    /// Filter + search by name or number. Search ignores case. A query made only of digits and formatting (space - ( ) . + /)
    /// with 2+ digits also matches the digits of the number, so "555 12" finds +972-3-555-1234. A query with "*" or "#" is a
    /// feature code and matches only as typed ("*72" does not find +972-…).
    public static func filter(_ list: [CallRecord], _ filter: HistoryFilter, search: String) -> [CallRecord] {
        let q = search.trimmed
        let formatting: Set<Character> = [" ", "-", "(", ")", ".", "+", "/"]
        let numericQuery = q.allSatisfy { ($0.isASCII && $0.isNumber) || formatting.contains($0) }
        let qDigits = numericQuery ? String(q.filter { $0.isASCII && $0.isNumber }) : ""
        return list.filter { r in
            switch filter {
            case .all: break
            case .missed: guard r.isMissed else { return false }
            case .incoming: guard r.direction == .incoming else { return false }
            case .outgoing: guard r.direction == .outgoing else { return false }
            }
            if q.isEmpty { return true }
            if r.title.localizedCaseInsensitiveContains(q) || r.remoteNumber.localizedCaseInsensitiveContains(q) { return true }
            if qDigits.count >= 2 {
                let digits = String(r.remoteNumber.filter { $0.isASCII && $0.isNumber })
                return digits.contains(qDigits)
            }
            return false
        }
    }

    public static func unseenMissedCount(_ list: [CallRecord]) -> Int {
        list.reduce(0) { $0 + ($1.isMissed && !$1.seen ? 1 : 0) }
    }

    public static func markingMissedSeen(_ list: [CallRecord]) -> [CallRecord] {
        list.map { r in
            var r = r
            r.seen = true
            return r
        }
    }

    // MARK: - file (history.json)

    public static func encode(_ list: [CallRecord]) throws -> Data {
        let e = JSONEncoder()
        e.outputFormatting = [.sortedKeys]
        return try e.encode(list)
    }

    /// Reads the history file leniently: a record that does not decode or is not valid is dropped, not the whole file.
    /// The result is sorted newest first and capped. Throws only when the file is not a JSON array at all.
    public static func decode(_ data: Data) throws -> [CallRecord] {
        let items = try JSONDecoder().decode([Lossy].self, from: data)
        let valid = items.compactMap { $0.record.flatMap(validated) }
        return Array(valid.sorted { $0.startedAt > $1.startedAt }.prefix(maxRecords))
    }

    static func validated(_ r: CallRecord) -> CallRecord? {
        guard !r.remoteNumber.isBlank, r.remoteNumber.dotNetLength <= maxField, !hasControl(r.remoteNumber) else { return nil }
        var r = r
        if let n = r.remoteDisplayName, n.dotNetLength > maxField || hasControl(n) { r.remoteDisplayName = nil }
        if let c = r.sipCallId, c.dotNetLength > maxField || hasControl(c) { r.sipCallId = nil }
        return r
    }

    private static func hasControl(_ s: String) -> Bool {
        s.unicodeScalars.contains { CharacterSet.controlCharacters.contains($0) }
    }

    private struct Lossy: Decodable {
        let record: CallRecord?
        init(from decoder: Decoder) throws {
            record = try? CallRecord(from: decoder)
        }
    }
}
