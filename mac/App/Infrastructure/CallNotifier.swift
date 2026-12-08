import AppKit
import UserNotifications

/// Incoming and missed call notifications in Notification Center, the Mac counterpart of AppNotificationService on Windows:
/// "Answer" / "Decline" on an incoming call, "Call back" on a missed call. "Call back" only fills in the number, and the
/// user still presses Call, as on Windows (CLAUDE.md rule 4).
/// The app plays its own ringtone, so the notifications have no sound. Numbers are wrapped in LTR isolates (rule 8).
/// Delegate callbacks arrive on a system queue; `onAction` is always called on the main queue.
final class CallNotifier: NSObject, UNUserNotificationCenterDelegate {
    enum Action {
        case answer(UUID)
        case decline(UUID)
        case callBack(String)
        /// Show the window: a click on the incoming-call notification, or notifications are off (fallback).
        case open
    }

    static let incomingCategory = "incoming-call"
    static let missedCategory = "missed-call"
    static let voicemailCategory = "voicemail"

    var onAction: ((Action) -> Void)?

    private var center: UNUserNotificationCenter { .current() }

    /// Call once at launch, before any notification is shown (sets the delegate and the action buttons).
    func setUp() {
        center.delegate = self
        let answer = UNNotificationAction(identifier: "answer", title: String(localized: "Call_Answer"), options: [.foreground])
        let decline = UNNotificationAction(identifier: "decline", title: String(localized: "Call_Decline"), options: [.destructive])
        let callBack = UNNotificationAction(identifier: "callback", title: String(localized: "Call_CallBack"), options: [.foreground])
        center.setNotificationCategories([
            UNNotificationCategory(identifier: Self.incomingCategory, actions: [answer, decline], intentIdentifiers: [], options: []),
            UNNotificationCategory(identifier: Self.missedCategory, actions: [callBack], intentIdentifiers: [], options: []),
        ])
    }

    /// Shows the system prompt the first time (once an account exists); later calls change nothing.
    func requestPermission() {
        center.requestAuthorization(options: [.alert, .badge]) { granted, error in
            if let error { AppLog.warning("notifications: \(error.localizedDescription)") }
            else if !granted { AppLog.info("notifications are off for this app") }
        }
    }

    func showIncoming(call id: UUID, title: String, number: String, account: String?) {
        let c = UNMutableNotificationContent()
        c.title = String(localized: "Call_Incoming")
        c.body = Self.callerLine(title: title, number: number)
        if let account { c.subtitle = account }
        c.categoryIdentifier = Self.incomingCategory
        c.userInfo = ["call": id.uuidString]
        c.sound = nil
        post(UNNotificationRequest(identifier: id.uuidString, content: c, trigger: nil), fallbackToWindow: true)
    }

    func removeIncoming(call id: UUID) {
        center.removeDeliveredNotifications(withIdentifiers: [id.uuidString])
        center.removePendingNotificationRequests(withIdentifiers: [id.uuidString])
    }

    func showMissed(title: String, number: String) {
        let c = UNMutableNotificationContent()
        c.title = String(localized: "Notify_MissedCall")
        c.body = Self.callerLine(title: title, number: number)
        c.categoryIdentifier = Self.missedCategory
        c.userInfo = ["number": number]
        c.sound = nil
        post(UNNotificationRequest(identifier: "missed-" + UUID().uuidString, content: c, trigger: nil), fallbackToWindow: false)
    }

    /// New voicemail (MWI): one notification per account, replaced when the count changes. A click opens the app.
    func showVoicemail(account id: UUID, count: Int, accountName: String?) {
        let c = UNMutableNotificationContent()
        c.title = String(localized: "Notify_Voicemail")
        c.body = localized("Notify_VoicemailBody", String(count))
        if let accountName { c.subtitle = accountName }
        c.categoryIdentifier = Self.voicemailCategory
        c.sound = nil
        post(UNNotificationRequest(identifier: "vm-" + id.uuidString, content: c, trigger: nil), fallbackToWindow: false)
    }

    /// "Name ⁦number⁩", or just the number; the number always reads left to right inside Hebrew text.
    static func callerLine(title: String, number: String) -> String {
        let ltrNumber = "\u{2066}\(number)\u{2069}"
        if title.isEmpty || title == number { return ltrNumber }
        return number.isEmpty ? title : "\(title) \(ltrNumber)"
    }

    private func post(_ request: UNNotificationRequest, fallbackToWindow: Bool) {
        center.getNotificationSettings { settings in
            let allowed = settings.authorizationStatus == .authorized || settings.authorizationStatus == .provisional
            guard allowed, settings.alertSetting == .enabled else {
                if fallbackToWindow { DispatchQueue.main.async { self.onAction?(.open) } }
                return
            }
            self.center.add(request) { error in
                guard let error else { return }
                AppLog.warning("notification not shown: \(error.localizedDescription)")
                if fallbackToWindow { DispatchQueue.main.async { self.onAction?(.open) } }
            }
        }
    }

    // MARK: - UNUserNotificationCenterDelegate

    /// The app is in front: an incoming call is already on screen; a missed call or new voicemail still gets a banner.
    func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification,
                                withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
        let category = notification.request.content.categoryIdentifier
        completionHandler(category == Self.missedCategory || category == Self.voicemailCategory ? [.banner, .list] : [])
    }

    func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse,
                                withCompletionHandler completionHandler: @escaping () -> Void) {
        let info = response.notification.request.content.userInfo
        let callId = (info["call"] as? String).flatMap { UUID(uuidString: $0) }
        let number = info["number"] as? String
        let action: Action
        switch response.actionIdentifier {
        case "answer": action = callId.map { Action.answer($0) } ?? .open
        case "decline": action = callId.map { Action.decline($0) } ?? .open
        default: action = number.map { Action.callBack($0) } ?? .open   // "Call back", or a click on the notification itself
        }
        DispatchQueue.main.async {
            self.onAction?(action)
            completionHandler()
        }
    }
}
