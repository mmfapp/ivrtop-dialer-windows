import AppKit
import SwiftUI

/// Settings > About: name, version, licence and source code, the website, and the third-party notices
/// (as Windows' Settings > About). THIRD-PARTY-NOTICES.txt is assembled by mac/scripts/build-engine.sh from the licence
/// files of the sources it builds, and bundled by project.yml; build-app.sh fails if it is missing.
struct AboutSettingsView: View {
    @State private var showLicenses = false

    static let website = URL(string: "https://ivr.top")!
    static let sourceCode = URL(string: "https://github.com/mmfapp/ivrtop-dialer-windows")!

    private var version: String {
        let info = Bundle.main.infoDictionary
        let short = info?["CFBundleShortVersionString"] as? String ?? "?"
        let build = info?["CFBundleVersion"] as? String ?? "?"
        return String(format: NSLocalizedString("Settings_Version_Mac", comment: ""), short, build)
    }

    var body: some View {
        Form {
            Section {
                HStack(spacing: 12) {
                    Image(nsImage: NSApp.applicationIconImage)
                        .resizable().frame(width: 56, height: 56)
                        .accessibilityHidden(true)
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Settings_AboutTitle").font(.headline)
                        Text(verbatim: version).font(.caption).foregroundStyle(.secondary)
                            .textSelection(.enabled)
                    }
                }
                Text("Settings_FreeSoftware_Mac").font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                LabeledContent("Settings_SourceCode_Mac") {
                    Link(destination: Self.sourceCode) { Text(verbatim: "github.com/mmfapp").ltr() }
                }
            }
            Section {
                LabeledContent {
                    Link(destination: Self.website) { Text(verbatim: "ivr.top").ltr() }
                } label: {
                    Text("Settings_Website")
                    Text("Settings_WebsiteHint")
                }
                VStack(alignment: .leading, spacing: 4) {
                    Button("Settings_Licenses") { showLicenses = true }
                    Text("Settings_LicensesHint_Mac").font(.caption).foregroundStyle(.secondary)
                }
            }
        }
        .formStyle(.grouped)
        .sheet(isPresented: $showLicenses) { LicensesSheet() }
    }
}

/// The notices in English, as the licences are written; selectable, left to right in both languages.
private struct LicensesSheet: View {
    @Environment(\.dismiss) private var dismiss

    static func notices() -> String {
        guard let url = Bundle.main.url(forResource: "THIRD-PARTY-NOTICES", withExtension: "txt"),
              let text = try? String(contentsOf: url, encoding: .utf8) else { return "THIRD-PARTY-NOTICES.txt" }
        return text
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Settings_Licenses").font(.headline)
            NoticesTextView(text: Self.notices())
                .ltr()
                .clipShape(RoundedRectangle(cornerRadius: 8))
            HStack {
                Spacer()
                Button("Common_Close") { dismiss() }.keyboardShortcut(.defaultAction)
            }
        }
        .padding(16)
        .frame(width: 620, height: 520)
    }
}

/// Read-only, selectable, left-to-right text in a scroll view (about a thousand lines: an NSTextView, not a SwiftUI Text).
private struct NoticesTextView: NSViewRepresentable {
    let text: String

    func makeNSView(context: Context) -> NSScrollView {
        let scroll = NSTextView.scrollableTextView()
        guard let view = scroll.documentView as? NSTextView else { return scroll }
        view.isEditable = false
        view.isSelectable = true
        view.isRichText = false
        view.usesFindBar = true
        view.font = .monospacedSystemFont(ofSize: NSFont.smallSystemFontSize, weight: .regular)
        view.textContainerInset = NSSize(width: 6, height: 6)
        view.string = text
        // after the text: these apply to what is in the view (the app's Hebrew layout would mirror it otherwise)
        scroll.userInterfaceLayoutDirection = .leftToRight
        view.userInterfaceLayoutDirection = .leftToRight
        view.baseWritingDirection = .leftToRight
        view.alignment = .left
        return scroll
    }

    func updateNSView(_ nsView: NSScrollView, context: Context) {}
}
