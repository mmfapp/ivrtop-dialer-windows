import IVRTOPCore
import SwiftUI

extension BlfState {
    /// The dot colour of a monitored extension.
    var color: Color {
        switch self {
        case .available: return Brand.callGreen
        case .busy: return Brand.hangupRed
        case .ringing: return .orange
        case .onHold: return .yellow
        case .offline, .unknown: return .secondary
        }
    }

    var key: LocalizedStringKey { LocalizedStringKey("Blf_" + rawValue) }
}

/// The Extensions page: extensions monitored with BLF (SUBSCRIBE presence), their state, and a call button.
/// As on Windows, the list is typed by the user ("101, 102, 103"); the PBX must support BLF (Asterisk hints).
struct ExtensionsView: View {
    @EnvironmentObject private var model: AppModel
    @State private var text = ""
    @State private var skipped = 0

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Extensions_Manual").font(.callout.weight(.semibold))
            HStack {
                TextField("Extensions_Placeholder", text: $text)
                    .textFieldStyle(.roundedBorder)
                    .ltr()
                    .onSubmit(save)
                Button("Extensions_Subscribe", action: save)
            }
            if skipped > 0 {
                Text("Extensions_Skipped").font(.caption).foregroundStyle(Brand.hangupRed)
            }
            if model.settings.blfExtensions.isEmpty {
                Text("Extensions_Empty")
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: .infinity, minHeight: 120)
            } else {
                List(model.settings.blfExtensions, id: \.self) { ext in
                    ExtensionRow(ext: ext, state: model.blfStates[ext] ?? .unknown)
                }
                .listStyle(.inset)
            }
        }
        .onAppear { text = model.settings.blfExtensions.joined(separator: ", ") }
    }

    private func save() {
        skipped = model.setBlfExtensions(text)
        text = model.settings.blfExtensions.joined(separator: ", ")
    }
}

struct ExtensionRow: View {
    @EnvironmentObject private var model: AppModel
    let ext: String
    let state: BlfState

    var body: some View {
        HStack(spacing: 10) {
            Circle().fill(state.color).frame(width: 10, height: 10).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(verbatim: "\u{2066}\(ext)\u{2069}").font(.body.monospacedDigit())
                    if let name = model.contact(for: ext)?.displayName {
                        Text(verbatim: name).foregroundStyle(.secondary).lineLimit(1)
                    }
                }
                Text(state.key).font(.caption).foregroundStyle(.secondary)
            }
            Spacer(minLength: 4)
            Button { model.callNumber(ext, name: nil) } label: { Image(systemName: "phone.fill") }
                .buttonStyle(.borderless)
                .foregroundStyle(Brand.callGreen)
                .help(Text("Extensions_Call"))
                .accessibilityLabel(Text("Extensions_Call") + Text(verbatim: " \(ext)"))
                .disabled(model.call != nil)
        }
        .padding(.vertical, 2)
    }
}

/// Monitored extensions as quick targets in a call's transfer panel: a click transfers the call there.
struct TransferTargets: View {
    @EnvironmentObject private var model: AppModel
    let transfer: (String) -> Void

    var body: some View {
        if !model.settings.blfExtensions.isEmpty {
            ScrollView {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 84), spacing: 6)], spacing: 6) {
                    ForEach(model.settings.blfExtensions, id: \.self) { ext in
                        let state = model.blfStates[ext] ?? .unknown
                        Button { transfer(ext) } label: {
                            HStack(spacing: 4) {
                                Circle().fill(state.color).frame(width: 8, height: 8)
                                Text(verbatim: ext).font(.callout.monospacedDigit()).lineLimit(1)
                            }
                            .frame(maxWidth: .infinity)
                        }
                        .buttonStyle(.bordered)
                        .help(Text("Extensions_Transfer") + Text(verbatim: " \u{2066}\(ext)\u{2069} · ") + Text(state.key))
                        .accessibilityLabel(Text("Extensions_Transfer") + Text(verbatim: " \(ext), ") + Text(state.key))
                    }
                }
            }
            .frame(maxHeight: 110)
            .ltr()
        }
    }
}
