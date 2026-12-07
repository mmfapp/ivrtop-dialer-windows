import Foundation
import IVRTOPCore
import os
import Security

/// SIP passwords live only here (the Mac counterpart of the Windows DpapiCredentialStore, CLAUDE.md rule 3).
/// Never in the accounts file, logs, URLs or command lines.
enum KeychainStore {
    private static let service = "top.ivr.dialer.sip"

    private static func query(_ account: UUID) -> [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: service,
         kSecAttrAccount as String: account.uuidString]
    }

    static func setPassword(_ password: String, for account: UUID) throws {
        let data = Data(password.utf8)
        let status = SecItemUpdate(query(account) as CFDictionary, [kSecValueData as String: data] as CFDictionary)
        if status == errSecItemNotFound {
            var add = query(account)
            add[kSecValueData as String] = data
            add[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
            let addStatus = SecItemAdd(add as CFDictionary, nil)
            guard addStatus == errSecSuccess else { throw KeychainError(status: addStatus) }
        } else if status != errSecSuccess {
            throw KeychainError(status: status)
        }
    }

    static func password(for account: UUID) -> String? {
        var q = query(account)
        q[kSecReturnData as String] = true
        q[kSecMatchLimit as String] = kSecMatchLimitOne
        var out: CFTypeRef?
        guard SecItemCopyMatching(q as CFDictionary, &out) == errSecSuccess, let data = out as? Data else { return nil }
        return String(data: data, encoding: .utf8)
    }

    static func delete(account: UUID) {
        SecItemDelete(query(account) as CFDictionary)
    }

    struct KeychainError: Error {
        let status: OSStatus
    }
}

/// Accounts (without passwords) as JSON in the app's Application Support folder (inside the sandbox container).
enum AccountStore {
    private static var fileURL: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return base.appendingPathComponent("IVRTOP Dialer", isDirectory: true).appendingPathComponent("accounts.json")
    }

    static func load() -> [SipAccount] {
        guard let data = try? Data(contentsOf: fileURL) else { return [] }
        do {
            return try JSONDecoder().decode([SipAccount].self, from: data)
        } catch {
            AppLog.warning("accounts file unreadable: \(error.localizedDescription)")
            return []
        }
    }

    static func save(_ accounts: [SipAccount]) {
        do {
            try FileManager.default.createDirectory(at: fileURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
            try encoder.encode(accounts).write(to: fileURL, options: [.atomic])
        } catch {
            AppLog.warning("accounts file not saved: \(error.localizedDescription)")
        }
    }
}

/// App settings (AppSettings: no secrets) as JSON next to the accounts file. A damaged file gives the defaults.
enum SettingsStore {
    private static var fileURL: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return base.appendingPathComponent("IVRTOP Dialer", isDirectory: true).appendingPathComponent("settings.json")
    }

    static func load() -> AppSettings {
        guard let data = try? Data(contentsOf: fileURL) else { return AppSettings() }
        do {
            return try JSONDecoder().decode(AppSettings.self, from: data)
        } catch {
            AppLog.warning("settings file unreadable, using defaults: \(error.localizedDescription)")
            return AppSettings()
        }
    }

    static func save(_ settings: AppSettings) {
        do {
            try FileManager.default.createDirectory(at: fileURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
            try encoder.encode(settings).write(to: fileURL, options: [.atomic])
        } catch {
            AppLog.warning("settings file not saved: \(error.localizedDescription)")
        }
    }
}

/// Call history (CallRecord: numbers and times, no secrets) as JSON next to the accounts file. Damaged records are dropped
/// one by one (CallHistory.decode); a file that cannot be read at all gives an empty history.
enum HistoryStore {
    private static var fileURL: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return base.appendingPathComponent("IVRTOP Dialer", isDirectory: true).appendingPathComponent("history.json")
    }

    static func load() -> [CallRecord] {
        guard let data = try? Data(contentsOf: fileURL) else { return [] }
        do {
            return try CallHistory.decode(data)
        } catch {
            AppLog.warning("history file unreadable, starting empty: \(error.localizedDescription)")
            return []
        }
    }

    static func save(_ list: [CallRecord]) {
        do {
            try FileManager.default.createDirectory(at: fileURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            try CallHistory.encode(list).write(to: fileURL, options: [.atomic])
        } catch {
            AppLog.warning("history file not saved: \(error.localizedDescription)")
        }
    }
}

/// Local contacts (contacts.json). No secrets. A file that cannot be read at all is moved aside (contacts.unreadable.json)
/// instead of being overwritten by the next save, so the user's contacts are not lost.
enum ContactStore {
    private static var fileURL: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return base.appendingPathComponent("IVRTOP Dialer", isDirectory: true).appendingPathComponent("contacts.json")
    }

    static func load() -> [Contact] {
        guard let data = try? Data(contentsOf: fileURL) else { return [] }
        do {
            return try ContactBook.decode(data)
        } catch {
            AppLog.warning("contacts file unreadable, kept aside: \(error.localizedDescription)")
            let aside = fileURL.deletingLastPathComponent().appendingPathComponent("contacts.unreadable.json")
            try? FileManager.default.removeItem(at: aside)
            try? FileManager.default.moveItem(at: fileURL, to: aside)
            return []
        }
    }

    static func save(_ list: [Contact]) {
        do {
            try FileManager.default.createDirectory(at: fileURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            try ContactBook.encode(list).write(to: fileURL, options: [.atomic])
        } catch {
            AppLog.warning("contacts file not saved: \(error.localizedDescription)")
        }
    }
}

/// Unified logging. Every line goes through LogRedactor first (CLAUDE.md rule 3), so it can be public in the log.
enum AppLog {
    private static let app = Logger(subsystem: "top.ivr.dialer", category: "app")
    private static let sip = Logger(subsystem: "top.ivr.dialer", category: "engine")

    static func info(_ message: String) {
        let m = LogRedactor.redact(message)
        app.info("\(m, privacy: .public)")
    }

    static func warning(_ message: String) {
        let m = LogRedactor.redact(message)
        app.warning("\(m, privacy: .public)")
    }

    /// Engine log lines (levels as in ivrtop_sip.h: 1 error .. 5 debug). Called on the engine thread.
    static func engine(level: Int, _ message: String) {
        guard level <= 3 else { return }
        let m = LogRedactor.redact(message.trimmingCharacters(in: .whitespacesAndNewlines))
        if level <= 1 { sip.error("\(m, privacy: .public)") } else { sip.notice("\(m, privacy: .public)") }
    }
}
