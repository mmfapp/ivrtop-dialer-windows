import IVRTOPCore
import SwiftUI

/// Brand colours (CLAUDE.md design system): call green and hang-up red; the accent follows the system.
enum Brand {
    static let callGreen = Color(red: 0x0E / 255, green: 0x9F / 255, blue: 0x6E / 255)
    static let hangupRed = Color(red: 0xD9 / 255, green: 0x2D / 255, blue: 0x3A / 255)
    static let ocean = Color(red: 0x0A / 255, green: 0x78 / 255, blue: 0xA6 / 255)
}

extension View {
    /// Phone numbers, domains and SIP URIs are always shown left to right, also in the Hebrew (RTL) layout.
    func ltr() -> some View { environment(\.layoutDirection, .leftToRight) }
}

struct MainView: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            if let error = model.engineError {
                Label { Text("EngineProblemBar.Title") + Text(verbatim: " (\(error))") } icon: { Image(systemName: "exclamationmark.triangle.fill") }
                    .foregroundStyle(.red)
            }
            if model.accounts.isEmpty {
                SetupView()
            } else {
                AccountsView()
                DndBanner()
                Divider()
                if let call = model.call {
                    CallView(call: call)
                } else {
                    Picker(selection: $model.mainTab) {
                        Text("Nav_Dialer").tag(MainTab.dialer)
                        Text("Nav_Contacts").tag(MainTab.contacts)
                        Text("Nav_Extensions").tag(MainTab.extensions)
                        recentLabel.tag(MainTab.recent)
                    } label: {
                        Text("AppTitle")
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    switch model.mainTab {
                    case .dialer: DialerView()
                    case .contacts: ContactsView()
                    case .extensions: ExtensionsView()
                    case .recent: HistoryView()
                    }
                }
            }
            if let p = model.setupProgress {
                HStack(spacing: 8) {
                    ProgressView().controlSize(.small)
                    Text(verbatim: "\u{2066}\(p.user)\u{2069}: ") + Text(LocalizedStringKey("Detect_" + p.stage.rawValue))
                }
                .font(.callout)
            } else if model.isSettingUp {
                ProgressView().controlSize(.small)
            }
            if let notice = model.notice {
                Text(LocalizedStringKey(notice))
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 0)
        }
        .padding(20)
        .frame(minWidth: 340, minHeight: 480, alignment: .top)
        .sheet(isPresented: Binding(get: { model.pendingSetup != nil }, set: { if !$0 { model.cancelSetup() } })) {
            SetupConfirmView().environmentObject(model)
        }
        .sheet(item: $model.editingContact) { c in
            ContactEditorView(contact: c).environmentObject(model)
        }
        .sheet(item: $model.editingAccount) { a in
            AccountEditorView(account: a).environmentObject(model)
        }
        .onAppear { model.openWindowAction = openWindow }
    }

    /// "Recent calls", with the number of missed calls not seen yet.
    private var recentLabel: Text {
        let n = model.unseenMissedCount
        return n > 0 ? Text("Nav_History") + Text(verbatim: " (\(n))") : Text("Nav_History")
    }
}

// MARK: - setup

struct SetupView: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Setup_Title").font(.title2.bold())
            Text("Setup_Subtitle_Mac").foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Text("Setup_CodeBox").font(.headline)
            TextField("Setup_Placeholder_Mac", text: $model.setupText)
                .textFieldStyle(.roundedBorder)
                .ltr()
                .onSubmit { model.submitSetupText() }
            Button("Setup_Submit") { model.submitSetupText() }
                .keyboardShortcut(.defaultAction)
                .disabled(model.setupText.isEmpty || model.isSettingUp)
        }
    }
}

struct SetupConfirmView: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Setup_ConfirmTitle").font(.title3.bold())
            ForEach(Array((model.pendingSetup ?? []).enumerated()), id: \.offset) { _, d in
                VStack(alignment: .leading, spacing: 2) {
                    HStack {
                        Text(verbatim: d.displayName ?? d.username).font(.headline)
                        if model.isExistingAccount(d) {
                            Text("Setup_UpdateBadge").font(.caption).padding(.horizontal, 6).padding(.vertical, 2)
                                .background(Capsule().fill(Brand.ocean.opacity(0.15)))
                        }
                    }
                    Text(verbatim: "\(d.username)@\(d.domain)").font(.callout.monospaced()).foregroundStyle(.secondary).ltr()
                }
            }
            HStack {
                Spacer()
                Button("Common_Cancel") { model.cancelSetup() }
                    .keyboardShortcut(.cancelAction)
                Button("Setup_Confirm") { model.confirmSetup() }
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(24)
        .frame(minWidth: 360)
    }
}

// MARK: - accounts

struct AccountsView: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach(model.accounts) { a in
                let state = model.states[a.id] ?? .unregistered
                HStack(alignment: .top, spacing: 10) {
                    Circle().fill(color(state)).frame(width: 10, height: 10).padding(.top, 5)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(verbatim: a.displayName).font(.headline)
                        Text(verbatim: "\(a.username)@\(a.domain)").font(.caption.monospaced()).foregroundStyle(.secondary).ltr()
                        Text(LocalizedStringKey("Reg_" + state.rawValue)).font(.caption)
                        VoicemailLine(account: a)
                        if model.isAuthStopped(a.id) {
                            Text("Accounts_AuthStopped").font(.caption).foregroundStyle(.orange).fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    Spacer()
                    Button { model.editingAccount = a } label: { Image(systemName: "pencil") }
                        .buttonStyle(.borderless)
                        .help(Text("Accounts_Edit"))
                        .accessibilityLabel(Text("Accounts_Edit"))
                    if state == .registered || state == .registering {
                        Button("Accounts_Disconnect") { model.disconnect(a.id) }.controlSize(.small)
                    } else {
                        Button("Accounts_Connect") { model.connect(a.id) }.controlSize(.small)
                    }
                }
            }
        }
    }

    private func color(_ s: RegistrationState) -> Color {
        switch s {
        case .registered: return Brand.callGreen
        case .registering: return .yellow
        case .authFailed, .failed: return Brand.hangupRed
        case .unreachable: return .orange
        case .unregistered, .disabled: return .gray
        }
    }
}

/// New voicemail of an account (MWI) and, when the account has a voicemail number, a button that calls it.
struct VoicemailLine: View {
    @EnvironmentObject private var model: AppModel
    let account: SipAccount

    var body: some View {
        let count = model.voicemail[account.id]?.newMessages ?? 0
        if count > 0 || account.voicemailNumber != nil {
            HStack(spacing: 8) {
                if count > 0 {
                    Label {
                        Text(verbatim: "\(count) ") + Text("Voicemail_NewMessages")
                    } icon: {
                        Image(systemName: "recordingtape")
                    }
                    .foregroundStyle(Brand.ocean)
                    .help(Text("Voicemail_Title"))
                    .accessibilityElement(children: .combine)
                }
                if account.voicemailNumber != nil {
                    Button("Voicemail_Call") { model.callVoicemail(account.id) }
                        .buttonStyle(.link)
                        .disabled(model.call != nil)
                }
            }
            .font(.caption)
        }
    }
}

// MARK: - dialer

struct DialerView: View {
    @EnvironmentObject private var model: AppModel
    private let keys: [[Character]] = [["1", "2", "3"], ["4", "5", "6"], ["7", "8", "9"], ["*", "0", "#"]]

    var body: some View {
        VStack(spacing: 12) {
            HStack {
                TextField("Dialer_Placeholder", text: $model.dialText)
                    .textFieldStyle(.roundedBorder)
                    .font(.title3.monospacedDigit())
                    .accessibilityLabel(Text("Dialer_Number"))
                    .onSubmit { model.dial() }
                Button {
                    if !model.dialText.isEmpty { model.dialText.removeLast() }
                } label: { Image(systemName: "delete.left") }
                    .buttonStyle(.borderless)
                    .accessibilityLabel(Text("Dialer_Backspace"))
            }
            .ltr()
            if !model.dialSuggestions.isEmpty {
                ScrollView {
                    VStack(spacing: 2) {
                        ForEach(model.dialSuggestions) { s in SuggestionRow(suggestion: s) }
                    }
                }
                .frame(maxHeight: 150)
                .fixedSize(horizontal: false, vertical: true)
            }
            if let a = model.dialAccount, !CallerIdRules.allowed(a).isEmpty {
                CallerIdPicker(account: a)
            }
            Keypad(keys: keys, showLetters: true) { model.pressKey($0) }
            Button { model.dial() } label: {
                Label("Dialer_Call", systemImage: "phone.fill").frame(maxWidth: .infinity)
            }
            .buttonStyle(.borderedProminent)
            .tint(Brand.callGreen)
            .controlSize(.large)
            .keyboardShortcut(.defaultAction)
            Text("Dialer_EmergencyNote").font(.caption2).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        }
    }
}

/// "Caller ID shown": the PBX's own or one of the account's allowed numbers (Windows: the dialer's caller ID box).
struct CallerIdPicker: View {
    @EnvironmentObject private var model: AppModel
    let account: SipAccount

    var body: some View {
        let allowed = CallerIdRules.allowed(account)
        let chosen = CallerIdRules.normalize(account.outgoingCallerId).flatMap { allowed.contains($0) ? $0 : nil }
        Picker("Dialer_CallerIdPicker", selection: Binding<String>(
            get: { chosen ?? "" },
            set: { model.setOutgoingCallerId(account.id, $0.isEmpty ? nil : $0) })) {
            Text("Dialer_CallerIdDefault").tag("")
            ForEach(allowed, id: \.self) { n in Text(verbatim: n).ltr().tag(n) }
        }
    }
}

/// One suggestion under the dialer's number field: a click dials it.
struct SuggestionRow: View {
    @EnvironmentObject private var model: AppModel
    let suggestion: DialSuggestion

    var body: some View {
        Button { model.callSuggestion(suggestion) } label: {
            HStack(spacing: 8) {
                Image(systemName: suggestion.isFromHistory ? "clock" : "person.crop.circle")
                    .foregroundStyle(Brand.ocean)
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 1) {
                    Text(verbatim: suggestion.name).lineLimit(1)
                    if let detail = suggestion.detail {
                        Text(verbatim: "\u{2066}\(detail)\u{2069}").font(.caption).foregroundStyle(.secondary)
                    } else {
                        Text("Dialer_FromHistory").font(.caption).foregroundStyle(.secondary)
                    }
                }
                Spacer(minLength: 4)
                Image(systemName: "phone.fill").foregroundStyle(Brand.callGreen).accessibilityHidden(true)
            }
            .padding(.vertical, 3)
            .padding(.horizontal, 6)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .disabled(model.call != nil)
        .help(Text("Dialer_Call") + Text(verbatim: " \u{2066}\(suggestion.number)\u{2069}"))
        .accessibilityLabel(Text("Dialer_Call") + Text(verbatim: " \(suggestion.name), \u{2066}\(suggestion.number)\u{2069}"))
    }
}

struct Keypad: View {
    let keys: [[Character]]
    /// The T9 letters (Latin and Hebrew) under the digits, on the dialer; not on the in-call keypad.
    var showLetters = false
    let press: (Character) -> Void

    var body: some View {
        VStack(spacing: 8) {
            ForEach(keys, id: \.self) { row in
                HStack(spacing: 8) {
                    ForEach(row, id: \.self) { k in
                        Button { press(k) } label: {
                            VStack(spacing: 0) {
                                Text(String(k)).font(.title2.monospacedDigit())
                                if showLetters {
                                    Text(verbatim: letters(k)).font(.caption2).foregroundStyle(.secondary).lineLimit(1)
                                }
                            }
                            .frame(maxWidth: .infinity, minHeight: 36)
                        }
                        .buttonStyle(.bordered)
                        .accessibilityLabel(Text(verbatim: String(k)))
                    }
                }
            }
        }
        .ltr()
    }

    /// "ABC דהו": both alphabets on one line; a space for 1, * and # keeps the rows even.
    private func letters(_ k: Character) -> String {
        guard let l = T9.keyLetters[k] else { return " " }
        let text = [l.latin, l.hebrew].filter { !$0.isEmpty }.joined(separator: " ")
        return text.isEmpty ? " " : text
    }
}

// MARK: - call

/// The second call above the call in front: a call waiting (hold and answer / end and answer / decline) or a call on
/// hold (switch to it).
struct SecondCallBar: View {
    @EnvironmentObject private var model: AppModel
    let other: CallSnapshot
    let frontIsLive: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                Image(systemName: other.state == .incomingRinging ? "phone.arrow.down.left.fill"
                      : other.inConference ? "person.3.fill" : "pause.circle.fill")
                    .foregroundStyle(other.state == .incomingRinging ? Brand.callGreen : Brand.ocean)
                VStack(alignment: .leading, spacing: 2) {
                    Text(verbatim: other.title).font(.callout.weight(.semibold)).ltr()
                    Text(LocalizedStringKey(other.state == .incomingRinging ? "Settings_CallWaiting"
                                            : other.inConference ? "Call_Conference_Mac" : "Call_OnHold"))
                        .font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                if other.state != .incomingRinging && !other.inConference {
                    let canPair = frontIsLive && [.active, .localHold, .remoteHold].contains(other.state)
                    Button("Call_Switch") { model.swapCalls() }
                        .disabled(!canPair)
                    Button("Call_Merge_Mac") { model.mergeCalls() }
                        .help(Text("Call_Merge"))
                        .disabled(!canPair || model.consultation != nil)
                }
            }
            if other.state == .incomingRinging {
                HStack(spacing: 8) {
                    Button { model.answer(other.id) } label: { Text("Call_HoldAndAnswer").frame(maxWidth: .infinity) }
                        .tint(Brand.callGreen)
                    Button { model.endAndAnswer() } label: { Text("Call_EndAndAnswer").frame(maxWidth: .infinity) }
                    Button { model.hangup(other.id) } label: { Text("Call_Decline").frame(maxWidth: .infinity) }
                        .tint(Brand.hangupRed)
                }
                .buttonStyle(.bordered)
            }
        }
        .padding(10)
        .background(RoundedRectangle(cornerRadius: 12).fill(Color.secondary.opacity(0.12)))
    }
}

/// During an attended transfer: complete it (REFER with Replaces) or cancel (end the consultation call).
struct ConsultationBar: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: "arrow.triangle.swap").foregroundStyle(Brand.ocean)
            Text("Call_Consult").font(.callout.weight(.semibold))
            Spacer()
            Button("Common_Cancel") { model.cancelConsultation() }
            Button("Call_CompleteTransfer") { model.completeTransfer() }
                .buttonStyle(.borderedProminent)
                .tint(Brand.callGreen)
                .disabled(!model.canCompleteTransfer)
        }
        .padding(10)
        .background(RoundedRectangle(cornerRadius: 12).fill(Color.secondary.opacity(0.12)))
    }
}

/// A received transfer (REFER): the PBX or the other side asks to move this call. Nothing is dialed until "Transfer".
struct TransferRequestBar: View {
    @EnvironmentObject private var model: AppModel
    let request: AppModel.TransferRequest

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                Image(systemName: "arrowshape.turn.up.right.fill").foregroundStyle(Brand.ocean)
                Text(verbatim: localized("Call_TransferRequest_Mac", "\u{2066}\(request.label)\u{2069}"))
                    .font(.callout.weight(.semibold))
            }
            HStack(spacing: 8) {
                Button { model.acceptTransferRequest() } label: { Text("Call_TransferAccept_Mac").frame(maxWidth: .infinity) }
                    .buttonStyle(.borderedProminent)
                    .tint(Brand.callGreen)
                Button { model.declineTransferRequest() } label: { Text("Call_TransferDecline_Mac").frame(maxWidth: .infinity) }
                    .buttonStyle(.bordered)
            }
        }
        .padding(10)
        .background(RoundedRectangle(cornerRadius: 12).fill(Color.secondary.opacity(0.12)))
    }
}

struct CallView: View {
    @EnvironmentObject private var model: AppModel
    let call: CallSnapshot
    @State private var showKeypad = false
    @State private var showTransfer = false
    @State private var transferTarget = ""
    @State private var transferInvalid = false

    var body: some View {
        VStack(spacing: 14) {
            if let other = model.otherCall, other.state != .ended {
                SecondCallBar(other: other, frontIsLive: isLive)
            }
            if model.consultation != nil {
                ConsultationBar()
            }
            if let request = model.transferRequest, request.callId == call.id {
                TransferRequestBar(request: request)
            }
            if let photo = model.contact(for: call.number)?.photo, ContactPhotos.image(photo) != nil {
                ContactAvatar(photo: photo, size: 72)
            }
            Text(verbatim: call.title).font(.title.bold()).ltr()
            if call.title != call.number && !call.number.isEmpty {
                Text(verbatim: PhoneNumberNormalizer.formatForDisplay(call.number)).foregroundStyle(.secondary).ltr()
            }
            Text(LocalizedStringKey(stateKey)).font(.headline)
            if let answered = call.answeredAt, call.state != .ended {
                TimelineView(.periodic(from: answered, by: 1)) { ctx in
                    Text(verbatim: duration(from: answered, to: ctx.date)).font(.title3.monospacedDigit()).ltr()
                }
            }
            if call.isRecording && call.state != .ended {
                Label("Call_Recording_Mac", systemImage: "record.circle.fill")
                    .font(.callout.weight(.semibold))
                    .foregroundStyle(Brand.hangupRed)
            }
            if call.state == .incomingRinging {
                HStack(spacing: 16) {
                    Button { model.hangup() } label: { Label("Call_Decline", systemImage: "phone.down.fill").frame(maxWidth: .infinity) }
                        .tint(Brand.hangupRed)
                    Button { model.answer() } label: { Label("Call_Answer", systemImage: "phone.fill").frame(maxWidth: .infinity) }
                        .tint(Brand.callGreen)
                        .keyboardShortcut(.defaultAction)
                }
                .buttonStyle(.borderedProminent)
                .controlSize(.large)
                if model.canSendToVoicemail {
                    Button { model.sendToVoicemail() } label: { Label("Incoming_Voicemail", systemImage: "recordingtape") }
                        .buttonStyle(.link)
                }
            } else if call.state != .ended {
                VStack(spacing: 8) {
                    HStack(spacing: 8) {
                        Button { model.toggleMute() } label: {
                            Label(LocalizedStringKey(call.isMuted ? "Call_Unmute" : "Call_Mute"), systemImage: call.isMuted ? "mic.slash.fill" : "mic.fill")
                                .frame(maxWidth: .infinity)
                        }
                        Button { model.toggleHold() } label: {
                            Label(LocalizedStringKey(call.state == .localHold ? "Call_Resume" : "Call_Hold"), systemImage: call.state == .localHold ? "play.fill" : "pause.fill")
                                .frame(maxWidth: .infinity)
                        }
                        Button { model.toggleRecording() } label: {
                            Label(LocalizedStringKey(call.isRecording ? "Call_StopRecording_Mac" : "Call_Record"),
                                  systemImage: call.isRecording ? "stop.circle" : "record.circle")
                                .frame(maxWidth: .infinity)
                        }
                    }
                    HStack(spacing: 8) {
                        Button { showKeypad.toggle(); showTransfer = false } label: {
                            Label("Call_Keypad", systemImage: "circle.grid.3x3.fill").frame(maxWidth: .infinity)
                        }
                        Button { showTransfer.toggle(); showKeypad = false; transferInvalid = false } label: {
                            Label("Call_Transfer", systemImage: "arrow.turn.up.right").frame(maxWidth: .infinity)
                        }
                        .disabled(!canTransfer)
                    }
                }
                .buttonStyle(.bordered)
                .disabled(!isLive)
                if showKeypad && isLive {
                    Keypad(keys: [["1", "2", "3"], ["4", "5", "6"], ["7", "8", "9"], ["*", "0", "#"]]) { model.sendDTMF($0) }
                }
                if showTransfer && canTransfer {
                    VStack(alignment: .leading, spacing: 6) {
                        Text("Call_TransferTarget").font(.callout.weight(.semibold))
                        HStack {
                            TextField("Call_TransferPlaceholder", text: $transferTarget)
                                .textFieldStyle(.roundedBorder)
                                .ltr()
                                .onSubmit(transferTyped)
                                .onChange(of: transferTarget) { _ in transferInvalid = false }
                            Button("Call_BlindTransfer", action: transferTyped)
                                .disabled(transferTarget.trimmingCharacters(in: .whitespaces).isEmpty)
                            Button("Call_Consult", action: consultTyped)
                                .disabled(transferTarget.trimmingCharacters(in: .whitespaces).isEmpty || model.otherCall != nil)
                        }
                        if transferInvalid {
                            Text("Call_TransferInvalid").font(.caption).foregroundStyle(Brand.hangupRed)
                        }
                        TransferTargets { ext in transfer(to: ext) }
                    }
                }
                Button { model.hangup() } label: { Label("Call_Hangup", systemImage: "phone.down.fill").frame(maxWidth: .infinity) }
                    .buttonStyle(.borderedProminent)
                    .tint(Brand.hangupRed)
                    .controlSize(.large)
            }
        }
        .frame(maxWidth: .infinity)
    }

    private var isLive: Bool { [.active, .localHold, .remoteHold].contains(call.state) }

    /// The states a blind transfer can start from (CallStateMachine: active or held by us).
    /// Not during an attended transfer: the consultation bar completes or cancels it.
    private var canTransfer: Bool { [.active, .localHold].contains(call.state) && model.consultation == nil }

    private func transferTyped() { transfer(to: transferTarget) }

    /// Attended transfer: holds this call and dials the target; the consultation bar then completes the transfer.
    private func consultTyped() {
        if model.startConsultation(to: transferTarget) {
            showTransfer = false
            transferTarget = ""
        } else {
            transferInvalid = true
        }
    }

    /// Blind transfer to a number or extension: the call leaves this Mac once the PBX reports success.
    private func transfer(to target: String) {
        if model.blindTransfer(to: target) {
            showTransfer = false
            transferTarget = ""
        } else {
            transferInvalid = true
        }
    }

    private var stateKey: String {
        switch call.state {
        case .idle, .calling: return "Call_Calling"
        case .remoteRinging: return "Call_Ringing"
        case .earlyMedia: return "Call_Progress"
        case .incomingRinging: return "Call_Incoming"
        case .connecting: return "Call_Connecting"
        case .active: return call.isMuted ? "Call_Muted" : call.inConference ? "Call_Conference_Mac" : "Call_Active"
        case .localHold: return "Call_OnHold"
        case .remoteHold: return "Call_RemoteHold"
        case .transferring: return "Call_Transferring"
        case .ending: return "Call_Ending"
        case .ended: return "Call_Ended"
        }
    }

    private func duration(from: Date, to: Date) -> String {
        let s = max(0, Int(to.timeIntervalSince(from)))
        return s >= 3600 ? String(format: "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60) : String(format: "%02d:%02d", s / 60, s % 60)
    }
}

// MARK: - menu bar

struct MenuBarIcon: View {
    @EnvironmentObject private var model: AppModel

    var body: some View {
        Image(systemName: model.call != nil ? "phone.connection.fill" : model.isAnyRegistered ? "phone.fill" : "phone")
    }
}

struct MenuBarView: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        if let c = model.call, c.state == .incomingRinging {
            // Also here, for when notifications are turned off.
            Text(verbatim: c.title)
            Button("Call_Answer") { model.answer() }
            Button("Call_Decline") { model.hangup() }
            if model.canSendToVoicemail { Button("Incoming_Voicemail") { model.sendToVoicemail() } }
            Divider()
        }
        if let w = model.otherCall, w.state == .incomingRinging {
            Text(verbatim: w.title)
            Button("Call_HoldAndAnswer") { model.answer(w.id) }
            Button("Call_EndAndAnswer") { model.endAndAnswer() }
            Button("Call_Decline") { model.hangup(w.id) }
            Divider()
        }
        Button("Menu_OpenDialer") {
            model.openWindowAction = openWindow
            model.showMainWindow()
        }
        DndMenu()
        Divider()
        ForEach(model.accounts) { a in
            Text(verbatim: "\(a.displayName): ") + Text(LocalizedStringKey("Reg_" + (model.states[a.id] ?? .unregistered).rawValue))
        }
        if !model.accounts.isEmpty {
            Button("Menu_Reconnect") { model.reconnectAll() }
        }
        SettingsMenuButton()
        Divider()
        Button("Menu_Exit") { NSApp.terminate(nil) }
            .keyboardShortcut("q")
    }
}
