import Foundation

/// Exponential backoff with "equal jitter" (half fixed, half random). Used for re-registration after transport failures.
/// Port of windows/src/IVRTOP.Dialer.Core/Infrastructure/ExponentialBackoff.cs.
public struct ExponentialBackoff {
    public static let maxAuthFailures = 2
    public let initial: TimeInterval
    public let max: TimeInterval
    public private(set) var attempt = 0
    private let random: () -> Double

    public init(initial: TimeInterval, max: TimeInterval, random: @escaping () -> Double = { Double.random(in: 0..<1) }) {
        self.initial = initial
        self.max = max
        self.random = random
    }

    public mutating func next() -> TimeInterval {
        let exp = initial * pow(2, Double(Swift.min(attempt, 16)))
        let capped = Swift.min(exp, max)
        attempt += 1
        return capped / 2 + random() * capped / 2
    }

    public mutating func reset() { attempt = 0 }
}

/// What to do after a REGISTER result: the Fail2Ban rules of the Windows RegistrationManager (CLAUDE.md rule 6).
/// The engine never retries by itself (it stops after every failure); this policy is the only source of retries.
///  - 401/403/407: at most ExponentialBackoff.maxAuthFailures attempts (one retry after 30 s), then stop until the user acts.
///  - 404: the account does not exist; stop.
///  - anything else (timeouts, 5xx, network): "unreachable", retry with backoff (2 s .. 5 min).
public struct RegistrationPolicy {
    public enum Action: Equatable {
        case none
        case retry(after: TimeInterval)
        case stop
    }

    public private(set) var authFailures = 0
    public private(set) var backoff = ExponentialBackoff(initial: 2, max: 300)

    public init(random: @escaping () -> Double = { Double.random(in: 0..<1) }) {
        backoff = ExponentialBackoff(initial: 2, max: 300, random: random)
    }

    /// The user pressed "connect", or saved new details: clears the auth-failure lockout.
    public mutating func userAction() {
        authFailures = 0
        backoff.reset()
    }

    /// Engine on_reg_state → new state and what to do next.
    public mutating func handle(code: Int, active: Bool, accountEnabled: Bool = true) -> (state: RegistrationState, action: Action) {
        if active {
            authFailures = 0
            backoff.reset()
            return (.registered, .none)
        }
        if code / 100 == 2 {   // successful un-REGISTER
            return (accountEnabled ? .unregistered : .disabled, .none)
        }
        switch code {
        case 401, 403, 407:
            authFailures += 1
            return (.authFailed, authFailures < ExponentialBackoff.maxAuthFailures ? .retry(after: 30) : .stop)
        case 404:
            return (.failed, .stop)
        default:
            return (.unreachable, .retry(after: backoff.next()))
        }
    }
}
