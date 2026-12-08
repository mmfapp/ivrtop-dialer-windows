import Foundation

/// Voicemail counts of one account, from MWI (RFC 3842 "message-summary" NOTIFYs) as the engine reports them.
public struct VoicemailStatus: Equatable, Sendable {
    public var newMessages: Int
    public var oldMessages: Int

    public init(newMessages: Int, oldMessages: Int) {
        self.newMessages = max(0, newMessages)
        self.oldMessages = max(0, oldMessages)
    }

    /// Notify only when the number of new messages went up, as Windows does (IncomingCallCoordinator): not when
    /// messages were heard or deleted, and not when the PBX repeats the same count (on every subscription refresh).
    public static func shouldNotify(previous: VoicemailStatus?, current: VoicemailStatus) -> Bool {
        current.newMessages > (previous?.newMessages ?? 0)
    }
}
