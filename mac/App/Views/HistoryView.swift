import AppKit
import IVRTOPCore
import SwiftUI
import UniformTypeIdentifiers

/// Recent calls: filter, search, call back (dials at once, like Windows), copy, delete.
struct HistoryView: View {
    @EnvironmentObject private var model: AppModel
    @State private var filter: HistoryFilter = .all
    @State private var search = ""

    var body: some View {
        VStack(spacing: 8) {
            Picker(selection: $filter) {
                Text("History_All").tag(HistoryFilter.all)
                Text("History_Missed").tag(HistoryFilter.missed)
                Text("History_Incoming").tag(HistoryFilter.incoming)
                Text("History_Outgoing").tag(HistoryFilter.outgoing)
            } label: {
                Text("Nav_History")
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            HStack {
                TextField("History_Search", text: $search)
                    .textFieldStyle(.roundedBorder)
                Button {
                    if let url = FilePanels.save(name: FilePanels.historyFileName, type: .commaSeparatedText) {
                        model.exportHistory(to: url)
                    }
                } label: { Image(systemName: "square.and.arrow.up") }
                    .help(Text("History_Export"))
                    .accessibilityLabel(Text("History_Export"))
                    .disabled(model.history.isEmpty)
            }
            let items = CallHistory.filter(model.history, filter, search: search)
            if items.isEmpty {
                Text("History_Empty")
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, minHeight: 160)
            } else {
                List(items) { r in
                    HistoryRow(record: r)
                }
                .listStyle(.plain)
                .frame(minHeight: 220)
            }
        }
        .onAppear {
            // Not during the view update itself: changing published state there is not allowed.
            DispatchQueue.main.async { model.markMissedSeen() }
        }
    }
}

struct HistoryRow: View {
    @EnvironmentObject private var model: AppModel
    let record: CallRecord

    /// The saved contact's name now (it follows renames), else the name the call had.
    private var name: String? {
        if let name = model.callerName(for: record.remoteNumber) { return name }
        guard let n = record.remoteDisplayName, !n.trimmingCharacters(in: .whitespaces).isEmpty else { return nil }
        return n
    }

    var body: some View {
        HStack(spacing: 10) {
            // The contact's photo (or initials) with the call direction as a badge, as the Windows history rows.
            ZStack(alignment: .bottomTrailing) {
                ContactAvatar(photo: model.contact(for: record.remoteNumber)?.photo,
                              initials: model.contact(for: record.remoteNumber)?.initials, size: 30)
                Image(systemName: record.direction == .incoming ? "arrow.down.left" : "arrow.up.right")
                    .font(.system(size: 8, weight: .bold))
                    .foregroundStyle(record.isMissed ? Brand.hangupRed : Color.secondary)
                    .frame(width: 14, height: 14)
                    .background(Circle().fill(Color(nsColor: .windowBackgroundColor)))
                    .offset(x: 3, y: 3)
                    .accessibilityLabel(Text(LocalizedStringKey("Direction_" + record.direction.rawValue)))
            }
            VStack(alignment: .leading, spacing: 2) {
                if let name {
                    Text(verbatim: name).lineLimit(1)
                    Text(verbatim: ltr(record.remoteNumber)).font(.caption).foregroundStyle(.secondary)
                } else {
                    Text(verbatim: ltr(record.remoteNumber))
                        .foregroundStyle(record.isMissed ? Brand.hangupRed : Color.primary)
                }
                HStack(spacing: 6) {
                    Text(LocalizedStringKey("Outcome_" + record.outcome.rawValue))
                    Text(record.startedAt, format: .dateTime.day().month().hour().minute())
                    if record.duration >= 1 {
                        Text(verbatim: ltr(Self.durationText(record.duration)))
                    }
                }
                .font(.caption)
                .foregroundStyle(.secondary)
            }
            Spacer(minLength: 4)
            Button { model.callBack(record) } label: { Image(systemName: "phone.fill") }
                .buttonStyle(.borderless)
                .foregroundStyle(Brand.callGreen)
                .help(Text("History_Redial"))
                .accessibilityLabel(Text("History_Redial"))
                .disabled(model.call != nil)
        }
        .padding(.vertical, 2)
        .contextMenu {
            Button("History_Redial") { model.callBack(record) }.disabled(model.call != nil)
            Button("History_Copy") {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(record.remoteNumber, forType: .string)
            }
            if model.contact(for: record.remoteNumber) == nil,
               BlockRule.isValidPattern(record.remoteNumber, kind: .exactNumber) {
                Button("History_CreateContact") {
                    model.newContact(number: record.remoteNumber, name: record.remoteDisplayName)
                }
            }
            if BlockRule.isValidPattern(record.remoteNumber, kind: .exactNumber) {
                if model.isBlocked(record.remoteNumber) {
                    Button("History_Unblock") { model.unblockNumber(record.remoteNumber) }
                } else {
                    Button("History_Block") {
                        model.blockNumber(record.remoteNumber)
                        model.notice = "Block_Added"
                    }
                }
            }
            Divider()
            Button("History_Delete", role: .destructive) { model.deleteHistory(record.id) }
        }
    }

    /// Numbers read left to right inside Hebrew text (CLAUDE.md rule 8).
    private func ltr(_ s: String) -> String { "\u{2066}\(s)\u{2069}" }

    static func durationText(_ t: TimeInterval) -> String {
        let s = Int(t.rounded())
        return s >= 3600 ? String(format: "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60) : String(format: "%d:%02d", s / 60, s % 60)
    }
}
