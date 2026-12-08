import IVRTOPCore
import SwiftUI

/// A string with a "{0}" placeholder ("%1$@" in Localizable.xcstrings).
func localized(_ key: String, _ arg: String) -> String {
    String(format: NSLocalizedString(key, comment: ""), arg)
}

extension AppModel {
    /// "until 18:30" for a manual DND with an end time, else nil.
    var dndUntilText: String? {
        guard settings.dnd.isManualActive(at: Date()), let until = settings.dnd.until else { return nil }
        let today = Calendar.current.isDateInToday(until)
        return localized("Dnd_Until", until.formatted(date: today ? .omitted : .abbreviated, time: .shortened))
    }
}

/// Settings > Do not disturb: the manual switch, what happens to calls, repeat callers and the weekly schedule.
/// The actions are those of Windows: silence, reject, send to voicemail (the account's voicemail number) and forward
/// (302 Moved Temporarily to the number typed here).
struct DndSettingsView: View {
    @EnvironmentObject private var model: AppModel
    @State private var forwardText = ""
    @State private var forwardInvalid = false

    var body: some View {
        Form {
            Section {
                Toggle("Dnd_Now", isOn: Binding(get: { model.settings.dnd.isManualActive(at: Date()) },
                                                set: { $0 ? model.setDnd(minutes: nil) : model.turnOffDnd() }))
                if let until = model.dndUntilText {
                    Text(verbatim: until).font(.caption).foregroundStyle(.secondary)
                }
                Text("Settings_DndHint_Mac").font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Section {
                Picker("Settings_DndAction", selection: $model.settings.dnd.action) {
                    Text("Dnd_Silence").tag(DndAction.silenceRinger)
                    Text("Dnd_Reject").tag(DndAction.reject)
                    Text("Dnd_Voicemail").tag(DndAction.voicemail)
                    Text("Dnd_Forward").tag(DndAction.forward)
                }
                switch model.settings.dnd.action {
                case .silenceRinger:
                    hint("Dnd_SilenceHint_Mac")
                case .voicemail:
                    hint("Dnd_VoicemailHint_Mac")
                case .forward:
                    TextField("Dnd_ForwardTo", text: $forwardText, prompt: Text(verbatim: "0501234567"))
                        .ltr()
                        .onSubmit(saveForward)
                        .onChange(of: forwardText) { _ in saveForward() }
                    if forwardInvalid {
                        Text("Dnd_ForwardInvalid").font(.caption).foregroundStyle(Brand.hangupRed)
                    }
                    hint("Dnd_ForwardHint_Mac")
                default:
                    EmptyView()
                }
                Toggle("Settings_DndFavorites", isOn: $model.settings.dnd.allowFavorites)
                Picker("Dnd_RepeatCaller", selection: $model.settings.dnd.repeatCallerMinutes) {
                    ForEach(repeatOptions, id: \.self) { m in
                        if m == 0 { Text("Dnd_RepeatOff").tag(0) } else { Text(verbatim: localized("Dnd_Minutes", String(m))).tag(m) }
                    }
                }
            }
            Section("Settings_DndSchedule") {
                Toggle("Dnd_ScheduleOn", isOn: $model.settings.dnd.schedule.enabled)
                if model.isScheduledDndActive {
                    Label("Dnd_ScheduledNow", systemImage: "moon.fill").font(.caption).foregroundStyle(Brand.ocean)
                }
                ForEach(Array(model.settings.dnd.schedule.windows.enumerated()), id: \.offset) { i, _ in
                    WindowRow(window: window(i)) {
                        guard i < model.settings.dnd.schedule.windows.count else { return }
                        model.settings.dnd.schedule.windows.remove(at: i)
                    }
                }
                HStack {
                    Button("Dnd_AddWindow") {
                        // Sunday–Thursday evenings are the common case; the user picks the day.
                        model.settings.dnd.schedule.windows.append(DndWindow(day: .sunday, from: 22 * 60, to: 7 * 60))
                    }
                    .disabled(model.settings.dnd.schedule.windows.count >= 50)
                    Spacer()
                }
                Text("Dnd_OvernightHint").font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .formStyle(.grouped)
        .onAppear { forwardText = model.settings.dnd.forwardTo ?? "" }
    }

    private func hint(_ key: LocalizedStringKey) -> some View {
        Text(key).font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
    }

    /// Saves the forward target while it is valid; an empty field clears it (the call is then only silenced).
    private func saveForward() {
        if forwardText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            forwardInvalid = false
            model.settings.dnd.forwardTo = nil
        } else if let t = DndSettings.validForwardTarget(forwardText) {
            forwardInvalid = false
            if model.settings.dnd.forwardTo != t { model.settings.dnd.forwardTo = t }
        } else {
            forwardInvalid = true
        }
    }

    private var repeatOptions: [Int] {
        Array(Set([0, 3, 5, 10, 15, model.settings.dnd.repeatCallerMinutes])).sorted()
    }

    /// A binding to one window that survives the row being removed while SwiftUI still holds it.
    private func window(_ i: Int) -> Binding<DndWindow> {
        Binding(get: {
            let w = model.settings.dnd.schedule.windows
            return i < w.count ? w[i] : DndWindow(day: .sunday, from: 0, to: 0)
        }, set: { v in
            guard i < model.settings.dnd.schedule.windows.count else { return }
            model.settings.dnd.schedule.windows[i] = v
        })
    }

    private struct WindowRow: View {
        @Binding var window: DndWindow
        let remove: () -> Void

        var body: some View {
            HStack {
                Picker("", selection: $window.day) {
                    ForEach(Weekday.allCases, id: \.self) { d in
                        Text(LocalizedStringKey("Day_" + d.rawValue)).tag(d)
                    }
                }
                .labelsHidden()
                .fixedSize()
                DatePicker("Dnd_From", selection: time($window.from), displayedComponents: .hourAndMinute)
                DatePicker("Dnd_To", selection: time($window.to), displayedComponents: .hourAndMinute)
                Spacer(minLength: 0)
                Button(role: .destructive, action: remove) { Image(systemName: "trash") }
                    .buttonStyle(.borderless)
                    .help(Text("Common_Delete"))
                    .accessibilityLabel(Text("Common_Delete"))
            }
        }

        /// Minutes after midnight <-> a time of day for DatePicker.
        private func time(_ minutes: Binding<Int>) -> Binding<Date> {
            Binding(get: {
                Calendar.current.date(bySettingHour: minutes.wrappedValue / 60, minute: minutes.wrappedValue % 60, second: 0,
                                      of: Date()) ?? Date()
            }, set: { d in
                let c = Calendar.current.dateComponents([.hour, .minute], from: d)
                minutes.wrappedValue = min(max((c.hour ?? 0) * 60 + (c.minute ?? 0), 0), 24 * 60 - 1)
            })
        }
    }
}

/// Settings > Number blocking: anonymous callers, allow-list mode and the rule list.
struct BlockingSettingsView: View {
    @EnvironmentObject private var model: AppModel
    @State private var pattern = ""
    @State private var kind: BlockRuleKind = .exactNumber
    @State private var isAllow = false
    @State private var invalid = false

    var body: some View {
        Form {
            Section {
                Toggle("Settings_BlockAnonymous", isOn: $model.settings.blockAnonymous)
                Toggle("Settings_AllowListOnly", isOn: Binding(get: { model.settings.blockMode == .allowListOnly },
                                                               set: { model.settings.blockMode = $0 ? .allowListOnly : .blockList }))
                if model.settings.blockMode == .allowListOnly {
                    Text("Block_AllowListHint").font(.caption).foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            Section {
                HStack {
                    TextField("Settings_BlockNumber", text: $pattern)
                        .textFieldStyle(.roundedBorder)
                        .ltr()
                        .onSubmit(add)
                        .onChange(of: pattern) { _ in invalid = false }
                    Picker("", selection: $kind) {
                        Text("Block_Exact").tag(BlockRuleKind.exactNumber)
                        Text("Settings_BlockPrefix").tag(BlockRuleKind.prefix)
                    }
                    .labelsHidden()
                    .fixedSize()
                }
                Toggle("Block_IsAllow", isOn: $isAllow)
                HStack {
                    if invalid { Text("Block_Invalid").font(.caption).foregroundStyle(Brand.hangupRed) }
                    Spacer()
                    Button("Settings_BlockAdd", action: add)
                        .disabled(pattern.trimmingCharacters(in: .whitespaces).isEmpty)
                }
            }
            Section {
                if model.settings.blockRules.isEmpty {
                    Text("Block_Empty").foregroundStyle(.secondary)
                }
                ForEach(model.settings.blockRules) { r in
                    HStack {
                        Image(systemName: r.isAllow ? "checkmark.shield.fill" : "hand.raised.fill")
                            .foregroundStyle(r.isAllow ? Brand.callGreen : Brand.hangupRed)
                        VStack(alignment: .leading, spacing: 2) {
                            if r.kind == .anonymous {
                                Text("Block_Anonymous")
                            } else {
                                Text(verbatim: "\u{2066}\(r.pattern)\u{2069}").font(.body.monospacedDigit())
                            }
                            (kindLabel(r.kind) + Text(verbatim: " · ") + Text(LocalizedStringKey(r.isAllow ? "Block_Allowed" : "Block_Blocked")))
                                .font(.caption).foregroundStyle(.secondary)
                        }
                        Spacer()
                        Button(role: .destructive) { model.removeRule(r.id) } label: { Image(systemName: "trash") }
                            .buttonStyle(.borderless)
                            .help(Text("Common_Delete"))
                            .accessibilityLabel(Text("Common_Delete"))
                    }
                }
            }
        }
        .formStyle(.grouped)
    }

    private func kindLabel(_ k: BlockRuleKind) -> Text {
        switch k {
        case .exactNumber: return Text("Block_Exact")
        case .prefix: return Text("Settings_BlockPrefix")
        case .anonymous: return Text("Block_Anonymous")
        }
    }

    private func add() {
        if model.addRule(kind: kind, pattern: pattern, isAllow: isAllow) {
            pattern = ""
            invalid = false
        } else {
            invalid = true
        }
    }
}

/// "Do not disturb" in the menu bar menu: a submenu with quick durations.
struct DndMenu: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        Menu {
            if model.settings.dnd.isManualActive(at: Date()) {
                if let until = model.dndUntilText { Text(verbatim: until) }
                Button("Dnd_TurnOff") { model.turnOffDnd() }
                Divider()
            } else if model.isScheduledDndActive {
                Text("Dnd_ScheduledNow")
                Divider()
            }
            Button("Dnd_For1Hour") { model.setDnd(minutes: 60) }
            Button("Dnd_For3Hours") { model.setDnd(minutes: 180) }
            Button("Dnd_UntilOff") { model.setDnd(minutes: nil) }
        } label: {
            Label("Dnd_Label", systemImage: model.isDndActive ? "moon.fill" : "moon")
        }
    }
}

/// A line in the main window while DND is on, with a quick way out.
struct DndBanner: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        if model.isDndActive {
            HStack(spacing: 8) {
                Image(systemName: "moon.fill").foregroundStyle(Brand.ocean)
                Text("Dnd_Label").font(.callout.weight(.semibold))
                if let until = model.dndUntilText {
                    Text(verbatim: until).font(.callout).foregroundStyle(.secondary)
                } else if !model.settings.dnd.isManualActive(at: Date()) {
                    Text("Dnd_ScheduledNow").font(.callout).foregroundStyle(.secondary)
                }
                Spacer()
                if model.settings.dnd.isManualActive(at: Date()) {
                    Button("Dnd_TurnOff") { model.turnOffDnd() }.controlSize(.small)
                }
            }
            .padding(8)
            .background(RoundedRectangle(cornerRadius: 8).fill(Brand.ocean.opacity(0.1)))
        }
    }
}
