import Foundation

/// Which call the window shows in front ("focused") and the second one: a call waiting (ringing during a call) or a
/// call on hold. At most two calls are in play; a third gets 486 Busy. The call machine itself (CallStateMachine)
/// stays the single source of truth for each call's state; this only orders them.
public struct CallFocus: Equatable, Sendable {
    public static let maxCalls = 2

    public private(set) var focused: UUID?
    public private(set) var other: UUID?

    public init() {}

    public var count: Int { (focused == nil ? 0 : 1) + (other == nil ? 0 : 1) }
    public var isFull: Bool { count >= Self.maxCalls }

    public func contains(_ id: UUID) -> Bool { focused == id || other == id }

    /// A new call: in front when there is none, else the second one. False when two calls are already in play.
    @discardableResult
    public mutating func add(_ id: UUID) -> Bool {
        guard !contains(id) else { return true }
        if focused == nil { focused = id; return true }
        if other == nil { other = id; return true }
        return false
    }

    /// The call ended. When it was in front, the other call (held or ringing) takes its place.
    public mutating func remove(_ id: UUID) {
        if other == id {
            other = nil
        } else if focused == id {
            focused = other
            other = nil
        }
    }

    /// Brings the second call to the front (answering a call waiting, switching calls); the front call becomes the
    /// second one. Nothing happens for a call that is not the second one.
    public mutating func bringToFront(_ id: UUID) {
        guard other == id, let f = focused else { return }
        other = f
        focused = id
    }
}
