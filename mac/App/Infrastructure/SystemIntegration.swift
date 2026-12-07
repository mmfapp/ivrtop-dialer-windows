import AppKit
import ServiceManagement

/// "Open at login" through SMAppService (macOS 13+; works in the sandbox and from the App Store). The system keeps the
/// state, so it is not in settings.json; the user can also turn it off in System Settings > General > Login Items.
enum LoginItem {
    static var isEnabled: Bool { SMAppService.mainApp.status == .enabled }
    static var needsApproval: Bool { SMAppService.mainApp.status == .requiresApproval }

    static func set(_ on: Bool) {
        do {
            if on { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
        } catch {
            AppLog.warning("login item not changed: \(error.localizedDescription)")
        }
    }

    static func openSystemSettings() {
        SMAppService.openSystemSettingsLoginItems()
    }
}

/// Click to call: makes the dialer the app that opens tel:, callto:, sip: and sips: links (the Windows "default apps"
/// card). A link only fills in the number; the user still presses Call (CLAUDE.md rule 4).
enum CallLinkHandler {
    static let schemes = ["tel", "callto", "sip", "sips"]

    static var isDefault: Bool {
        guard let url = URL(string: "tel:100"), let app = NSWorkspace.shared.urlForApplication(toOpen: url) else { return false }
        return Bundle(url: app)?.bundleIdentifier == Bundle.main.bundleIdentifier
    }

    /// macOS may ask the user to confirm. `completion` runs on the main queue when every scheme has an answer.
    static func makeDefault(completion: @escaping () -> Void) {
        let group = DispatchGroup()
        for scheme in schemes {
            group.enter()
            NSWorkspace.shared.setDefaultApplication(at: Bundle.main.bundleURL, toOpenURLsWithScheme: scheme) { error in
                if let error { AppLog.warning("default app for \(scheme): not set: \(error.localizedDescription)") }
                group.leave()
            }
        }
        group.notify(queue: .main, execute: completion)
    }
}
