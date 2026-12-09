import Contacts
import Foundation
import IVRTOPCore

/// Caller names from macOS Contacts (opt-in in Settings, off by default). Read-only: names and numbers are kept in memory
/// for caller ID, never written to the dialer's files, logs or anywhere else, and nothing is sent. Contacts are read on
/// a background queue; `onChange` is always called on the main queue, again whenever Contacts change.
final class MacContacts {
    enum Access { case granted, denied, notAsked }

    /// Called with the contacts read (an empty list after stop or without access).
    var onChange: (([Contact]) -> Void)?

    private let queue = DispatchQueue(label: "top.ivr.dialer.mac-contacts", qos: .utility)
    private var observer: NSObjectProtocol?
    private var generation = 0   // main queue only: a read that finishes after stop() or a newer read is dropped

    static var access: Access {
        switch CNContactStore.authorizationStatus(for: .contacts) {
        case .authorized: return .granted
        case .notDetermined: return .notAsked
        default: return .denied   // denied or restricted
        }
    }

    /// Shows the system prompt (only when not asked yet). completion on the main queue: access granted.
    func requestAccess(completion: @escaping (Bool) -> Void) {
        CNContactStore().requestAccess(for: .contacts) { granted, error in
            if let error { AppLog.info("contacts access: \(error.localizedDescription)") }
            DispatchQueue.main.async { completion(granted) }
        }
    }

    /// Reads Contacts now and again whenever they change.
    func start() {
        if observer == nil {
            observer = NotificationCenter.default.addObserver(forName: .CNContactStoreDidChange, object: nil, queue: .main) {
                [weak self] _ in self?.reload()
            }
        }
        reload()
    }

    func stop() {
        if let observer { NotificationCenter.default.removeObserver(observer) }
        observer = nil
        generation += 1
        onChange?([])
    }

    private func reload() {
        generation += 1
        let current = generation
        queue.async { [weak self] in
            let list = Self.read()
            DispatchQueue.main.async {
                guard let self, current == self.generation else { return }
                self.onChange?(list)
            }
        }
    }

    private static func read() -> [Contact] {
        guard access == .granted else { return [] }
        let keys = [CNContactGivenNameKey, CNContactFamilyNameKey, CNContactOrganizationNameKey,
                    CNContactPhoneNumbersKey] as [CNKeyDescriptor]
        let request = CNContactFetchRequest(keysToFetch: keys)
        var out: [Contact] = []
        do {
            try CNContactStore().enumerateContacts(with: request) { c, stop in
                let numbers = c.phoneNumbers.map { $0.value.stringValue }
                if let contact = ContactBook.fromSystem(givenName: c.givenName, familyName: c.familyName,
                                                        organization: c.organizationName, numbers: numbers) {
                    out.append(contact)
                }
                if out.count >= ContactBook.maxSystemContacts { stop.pointee = true }
            }
        } catch {
            AppLog.warning("contacts not read: \(error.localizedDescription)")
        }
        return out
    }
}
