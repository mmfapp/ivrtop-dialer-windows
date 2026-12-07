import AppKit
import UniformTypeIdentifiers

/// Open / save panels for contact import / export and the history export. The sandbox lets the app read or write only the
/// file the user picks here (com.apple.security.files.user-selected.read-write). File names match the Windows app.
@MainActor
enum FilePanels {
    static func open(_ types: [UTType]) -> URL? {
        let p = NSOpenPanel()
        p.allowedContentTypes = types
        p.allowsMultipleSelection = false
        p.canChooseDirectories = false
        return p.runModal() == .OK ? p.url : nil
    }

    static func save(name: String, type: UTType) -> URL? {
        let p = NSSavePanel()
        p.allowedContentTypes = [type]
        p.nameFieldStringValue = name
        p.canCreateDirectories = true
        return p.runModal() == .OK ? p.url : nil
    }

    /// "call-history-20261207", as Windows names it.
    static var historyFileName: String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.calendar = Calendar(identifier: .gregorian)
        f.dateFormat = "yyyyMMdd"
        return "call-history-\(f.string(from: Date()))"
    }
}
