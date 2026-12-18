import AppKit
import AVFoundation
import CoreAudio
import IVRTOPCore
import SwiftUI

/// What the call screen shows; a copy of the CallSession taken on the main thread after each change.
struct CallSnapshot: Equatable {
    let id: UUID
    let title: String
    let number: String
    let state: CallState
    let direction: CallDirection
    let isMuted: Bool
    let isRecording: Bool
    let inConference: Bool
    let answeredAt: Date?

    init(_ s: CallSession) {
        id = s.id
        title = s.title
        number = s.remoteNumber
        state = s.state
        direction = s.direction
        isMuted = s.isMuted
        isRecording = s.isRecording
        inConference = s.conferenceGroup != nil
        answeredAt = s.answeredAt
    }
}

/// Setup progress while a setup link is checked (auto-detection), shown under the dialer.
struct SetupProgress: Equatable {
    let user: String
    let stage: DetectionStage
}

/// The two pages of the main window when there is no call.
enum MainTab: Hashable {
    case dialer, contacts, extensions, recent
}

/// Per-account runtime state (engine handle, Fail2Ban policy, pending retry).
private struct AccountRuntime {
    var engineId: Int32 = -1
    var policy = RegistrationPolicy()
    var retry: Task<Void, Never>?
}

/// The app's state and actions. Everything here runs on the main thread; engine work goes through SipEngine's queue.
@MainActor
final class AppModel: ObservableObject {
    @Published private(set) var accounts: [SipAccount] = [] {
        didSet { if accounts != oldValue { syncBuddies() } }
    }
    @Published private(set) var states: [UUID: RegistrationState] = [:]
    @Published private(set) var call: CallSnapshot?
    /// The second call: a call waiting (ringing during a call) or the call on hold while another one is in front.
    @Published private(set) var otherCall: CallSnapshot?
    @Published private(set) var engineError: String?
    /// Accounts from a setup link, waiting for the user's confirmation (nothing is saved before that).
    @Published private(set) var pendingSetup: [SetupLinkData]?
    /// A message key from Localizable.xcstrings, shown under the dialer.
    @Published var notice: String?
    @Published var dialText = "" {
        didSet { if dialText != oldValue { scheduleDialSuggestions() } }
    }
    /// Contacts (T9 / number) and recent calls for the digits in the dialer, as on Windows.
    @Published private(set) var dialSuggestions: [DialSuggestion] = []
    private var suggestTask: Task<Void, Never>?
    /// MWI: the voicemail counts of each account, as the PBX reports them.
    @Published private(set) var voicemail: [UUID: VoicemailStatus] = [:]
    /// Echo test (Settings > Audio): the microphone plays back on the call speaker for a few seconds.
    @Published private(set) var echoTestRunning = false
    @Published private(set) var echoTestFailed = false
    /// The user refused the microphone (System Settings > Privacy & Security > Microphone).
    @Published private(set) var microphoneDenied = false
    private var echoTestEnd: Task<Void, Never>?
    /// BLF: the state of each monitored extension (settings.blfExtensions).
    @Published private(set) var blfStates: [String: BlfState] = [:]
    private var buddies: [Int32: String] = [:]             // engine buddy id -> extension
    private var buddyIds: [String: Int32] = [:]            // presence URI -> engine buddy id
    private var buddyWanted: [String: String] = [:]        // presence URI -> extension, for the current list
    private var buddyAdding = Set<String>()                // URIs whose addBuddy has not answered yet
    private var pendingBuddyStates: [Int32: BlfState] = [:] // a state that arrived before addBuddy's answer
    /// Calls being transferred that were talking (not on hold) when the transfer started.
    private var transferFromActive = Set<UUID>()
    /// A REFER received on a call, waiting for the user: nothing is dialed before they accept (rule 4).
    struct TransferRequest: Equatable {
        let callId: UUID
        let uri: String
        let number: String
        let name: String?
        var label: String { name ?? number }
    }
    @Published private(set) var transferRequest: TransferRequest?
    /// Calls made to follow a received transfer: new call -> the call that was transferred.
    private var followedTransfers: [UUID: UUID] = [:]
    @Published var setupText = ""
    /// Saved on every change; changing the call devices applies them at once (also to the active call).
    @Published var settings = SettingsStore.load() {
        didSet {
            guard settings != oldValue else { return }
            SettingsStore.save(settings)
            if settings.inputDeviceUID != oldValue.inputDeviceUID || settings.outputDeviceUID != oldValue.outputDeviceUID {
                applyAudioDevices(refresh: false)
            }
            if settings.dnd != oldValue.dnd { scheduleDndExpiry() }
            if settings.blfExtensions != oldValue.blfExtensions { syncBuddies() }
            if settings.macContacts != oldValue.macContacts { macContactsSettingChanged() }
            if settings.echoCancellation != oldValue.echoCancellation, engineReady {
                engine.setAudioProcessing(settings.engineAudioFlags)
            }
        }
    }
    @Published private(set) var audioDevices: [AudioDevice] = []
    /// Recent calls, newest first (history.json).
    @Published private(set) var history: [CallRecord] = []
    @Published var mainTab: MainTab = .dialer
    /// Local contacts (contacts.json), in the order they were added.
    @Published private(set) var contacts: [Contact] = [] {
        didSet { contactIndex = ContactIndex(contacts) }
    }
    private var contactIndex = ContactIndex()
    /// macOS Contacts (Settings, off by default), for caller names only: in memory, never saved.
    private let macContacts = MacContacts()
    private var macContactIndex = ContactIndex()
    @Published private(set) var macContactCount = 0
    /// Turning the setting on was refused by macOS (Settings shows how to allow it).
    @Published private(set) var macContactsDenied = false
    /// The contact in the editor sheet (new or existing); nil = no editor open.
    @Published var editingContact: Contact?
    /// The account in the editor sheet; nil = no editor open.
    @Published var editingAccount: SipAccount?
    /// Not nil while confirmed setup-link accounts are checked (transport auto-detection).
    @Published private(set) var setupProgress: SetupProgress?
    @Published private(set) var isSettingUp = false

    var openWindowAction: OpenWindowAction?

    private var runtime: [UUID: AccountRuntime] = [:]
    private let fsm = CallStateMachine()
    private let engine = SipEngine.shared
    private var engineReady = false
    private var started = false
    private let ringer = Ringer()
    private let notifier = CallNotifier()
    private var deviceListener: AudioObjectPropertyListenerBlock?
    /// DTMF to send once an outgoing call is answered ("100,,5"), by call id.
    private var pendingPostDial: [UUID: String] = [:]
    private lazy var detector = AutoDetector(engine: engine)
    /// Incoming calls that ring without a sound, a window or a notification (Do Not Disturb).
    private var silentCalls = Set<UUID>()
    /// The call in front and the second one (call waiting / on hold); at most two.
    private var focus = CallFocus()
    /// An attended transfer in progress: the original call (on hold) and the consultation call.
    struct Consultation: Equatable {
        let original: UUID
        let call: UUID
    }
    @Published private(set) var consultation: Consultation?
    /// What the ringer plays for the calls now (updateRinging); nil = silent.
    private var ringingTone: String?
    /// Calls being redirected by DND (302): not shown, no ringing.
    private var redirectingCalls = Set<UUID>()
    /// Turns the manual DND switch off when its time is up (so the menu shows it off).
    private var dndExpiry: Task<Void, Never>?
    /// Re-evaluates the DND schedule every minute while a schedule is on (for the menu bar).
    private var dndClock: Task<Void, Never>?
    /// The scheduled DND state as last computed (published so the menu follows the clock).
    @Published private(set) var isScheduledDndActive = false

    init() {
        fsm.onStateChanged = { [weak self] change in self?.callChanged(change) }
        notifier.onAction = { [weak self] action in self?.notificationAction(action) }
    }

    // MARK: - lifecycle

    func start() {
        guard !started else { return }
        started = true
        accounts = AccountStore.load()
        for a in accounts {
            runtime[a.id] = AccountRuntime()
            states[a.id] = a.isEnabled ? .unregistered : .disabled
        }
        notifier.setUp()
        if !accounts.isEmpty { notifier.requestPermission() }
        audioDevices = AudioDevices.all()
        history = HistoryStore.load()
        contacts = ContactStore.load()
        macContacts.onChange = { [weak self] list in
            guard let self else { return }
            self.objectWillChange.send()   // names in Recent calls and in the call screen
            self.macContactIndex = ContactIndex(self.settings.macContacts ? list : [])
            self.macContactCount = self.settings.macContacts ? list.count : 0
        }
        if settings.macContacts {
            if MacContacts.access == .granted { macContacts.start() } else { macContactsDenied = true }
        }
        updateDockBadge()
        deviceListener = AudioDevices.observe { [weak self] in self?.audioDevicesChanged() }
        scheduleDndExpiry()
        engine.onEvent = { [weak self] event in self?.handle(event) }
        engine.start(audioFlags: settings.engineAudioFlags) { [weak self] err in
            guard let self else { return }
            if err != 0 {
                self.engineError = SipEngine.errorText(err)
                AppLog.warning("engine did not start: \(SipEngine.errorText(err))")
                return
            }
            self.engineReady = true
            if self.settings.inputDeviceUID != nil || self.settings.outputDeviceUID != nil { self.applyAudioDevices(refresh: false) }
            for a in self.accounts where a.isEnabled { self.attach(a, register: true) }
            self.syncBuddies()
        }
    }

    func shutdown() {
        ringer.stop()
        for (_, rt) in runtime { rt.retry?.cancel() }
        engine.shutdownAndWait()
    }

    var isAnyRegistered: Bool { states.values.contains(.registered) }

    func showMainWindow() {
        openWindowAction?(id: "main")
        NSApp.activate(ignoringOtherApps: true)
    }

    // MARK: - links (ivrtop-dialer://, https://ivr.top/dialer/mac, tel:, sip:, callto:)

    func open(_ raw: String) {
        let r = ActivationParser.fromURI(raw)
        AppLog.info("activation: \(r)")
        switch r.kind {
        case .setup:
            switch SetupLink.parse(r.parameters) {
            case .success(let list): pendingSetup = list
            case .failure: notice = "Setup_InvalidLink"
            }
            showMainWindow()
        case .dial:
            // Pre-fill only: the user still presses Call (CLAUDE.md rule 4).
            dialText = r.get("number") ?? ""
            showMainWindow()
        case .openMain, .showContact:
            showMainWindow()
        case .invalid:
            notice = "Setup_InvalidLink"
            showMainWindow()
        case .none, .background:
            break
        }
    }

    /// The paste box on the setup screen.
    func submitSetupText() {
        guard !isSettingUp else { return }
        let text = setupText
        setupText = ""
        switch SetupLink.parseText(text) {
        case .success(let list): pendingSetup = list; notice = nil
        case .failure: notice = "Setup_InvalidLink"
        }
    }

    func isExistingAccount(_ d: SetupLinkData) -> Bool {
        let key = "\(d.username)@\(d.domain)".lowercased()
        return accounts.contains { $0.key == key }
    }

    func cancelSetup() { pendingSetup = nil }

    /// The user confirmed the accounts of a setup link: for an account without a transport, find the one that works
    /// (AutoDetector: at most 2 test REGISTERs, stops at once on a wrong password), then save (password to the Keychain) and
    /// connect. An account whose password the PBX rejected is not saved, like Windows.
    func confirmSetup() {
        guard let list = pendingSetup, !isSettingUp else { return }
        pendingSetup = nil
        isSettingUp = true
        notice = nil
        Task { @MainActor in
            var saved = 0
            var rejected = false
            for d in list {
                var acc = SetupLink.toAccount(d)
                if acc.transport == .auto && engineReady {
                    let host = d.domain.contains(":") ? "[\(d.domain)]" : d.domain
                    let input = d.port.map { "\(host):\($0)" } ?? d.domain
                    let user = d.username
                    let r = await detector.detect(domainInput: input, username: d.username, password: d.password,
                                                  authUsername: d.authUsername, requireTls: false) { stage in
                        self.setupProgress = SetupProgress(user: user, stage: stage)   // the Task holds self anyway
                    }
                    AppLog.info("autodetect \(acc.key): \(r.stage.rawValue) \(r.code)")
                    if r.stage == .badCredentials {
                        rejected = true
                        continue
                    }
                    if let w = r.working { AutoDetect.apply(w, to: &acc) }
                }
                if save(acc, password: d.password, linkHasName: d.displayName != nil) { saved += 1 }
            }
            AccountStore.save(accounts)
            setupProgress = nil
            isSettingUp = false
            if saved > 0 { notifier.requestPermission() }   // asked once there is an account that can receive calls
            notice = rejected ? "Detect_BadCredentials" : saved > 0 ? "Setup_SuccessBar.Message" : "Setup_InvalidLink"
        }
    }

    /// Adds or updates (same user@domain) one account, stores its password and connects it. False if the Keychain failed.
    /// An update keeps what the link does not carry (voicemail number, dial format, the user's name if the link has none).
    private func save(_ account: SipAccount, password: String, linkHasName: Bool) -> Bool {
        var acc = account
        if let i = accounts.firstIndex(where: { $0.key == acc.key }) {
            acc = AccountEdit.keepingLocalFields(acc, existing: accounts[i], linkHasName: linkHasName)
            acc.id = accounts[i].id               // a link updates an existing user@domain
            accounts[i] = acc
        } else {
            accounts.append(acc)
        }
        do {
            try KeychainStore.setPassword(password, for: acc.id)
        } catch {
            AppLog.warning("keychain: password not saved for \(acc.key): \(error)")
            states[acc.id] = .authFailed
            return false
        }
        var rt = runtime[acc.id] ?? AccountRuntime()
        rt.retry?.cancel()
        rt.retry = nil
        rt.policy.userAction()
        let oldEngineId = rt.engineId
        rt.engineId = -1
        runtime[acc.id] = rt
        if oldEngineId >= 0 { engine.removeAccount(oldEngineId) }
        states[acc.id] = .unregistered
        if engineReady { attach(acc, register: true) }
        return true
    }

    // MARK: - registration

    private func attach(_ a: SipAccount, register: Bool) {
        guard let password = KeychainStore.password(for: a.id) else {
            states[a.id] = .authFailed
            notice = "Reg_MissingPassword"
            return
        }
        states[a.id] = register ? .registering : .unregistered
        engine.addAccount(SipUri.engineConfig(a), password: password, register: register) { [weak self] err, engineId in
            guard let self else { return }
            if err != 0 {
                AppLog.warning("account \(a.key) not added: \(SipEngine.errorText(err))")
                self.states[a.id] = .failed
                return
            }
            self.runtime[a.id, default: AccountRuntime()].engineId = engineId
        }
    }

    /// "Connect": an explicit user action, which also clears the Fail2Ban lockout after 2 password errors.
    func connect(_ id: UUID) {
        guard let a = accounts.first(where: { $0.id == id }) else { return }
        var rt = runtime[id] ?? AccountRuntime()
        rt.retry?.cancel()
        rt.retry = nil
        rt.policy.userAction()
        runtime[id] = rt
        if rt.engineId >= 0 {
            states[id] = .registering
            engine.setRegistration(rt.engineId, renew: true)
        } else if engineReady {
            attach(a, register: true)
        }
    }

    func disconnect(_ id: UUID) {
        guard var rt = runtime[id] else { return }
        rt.retry?.cancel()
        rt.retry = nil
        runtime[id] = rt
        if rt.engineId >= 0 { engine.setRegistration(rt.engineId, renew: false) }
    }

    func reconnectAll() {
        for a in accounts where a.isEnabled { connect(a.id) }
    }

    /// Saves the account editor (name, phone number, voicemail number, dial format). Returns the problem to show, or nil.
    /// Nothing changes in the engine: the SIP display name follows on the next connection (app start, setup link).
    func updateAccount(_ id: UUID, with edit: AccountEdit) -> AccountEdit.Problem? {
        guard let i = accounts.firstIndex(where: { $0.id == id }) else { return nil }
        switch edit.applied(to: accounts[i]) {
        case .failure(let problem):
            return problem
        case .success(let updated):
            if updated != accounts[i] {
                accounts[i] = updated
                AccountStore.save(accounts)
            }
            return nil
        }
    }

    /// The account the Call button uses (startCall without a preferred account): the first connected one.
    var dialAccount: SipAccount? { accounts.first { states[$0.id] == .registered } }

    /// The caller ID picked in the dialer (nil = the PBX's own). Saved on the account; nothing changes in the engine.
    func setOutgoingCallerId(_ id: UUID, _ number: String?) {
        guard let i = accounts.firstIndex(where: { $0.id == id }), accounts[i].outgoingCallerId != number else { return }
        accounts[i].outgoingCallerId = number
        AccountStore.save(accounts)
    }

    /// "Call voicemail": dials the account's voicemail number on that account (a user click).
    func callVoicemail(_ id: UUID) {
        guard let number = accounts.first(where: { $0.id == id })?.voicemailNumber else { return }
        startCall(number, preferredAccount: id, displayName: String(localized: "Voicemail_Title"))
    }

    func removeAccount(_ id: UUID) {
        if let rt = runtime[id] {
            rt.retry?.cancel()
            if rt.engineId >= 0 { engine.removeAccount(rt.engineId) }
        }
        runtime[id] = nil
        states[id] = nil
        voicemail[id] = nil
        accounts.removeAll { $0.id == id }
        KeychainStore.delete(account: id)
        AccountStore.save(accounts)
    }

    /// Accounts that stopped after 2 password errors and wait for the user (Fail2Ban).
    func isAuthStopped(_ id: UUID) -> Bool {
        states[id] == .authFailed && runtime[id]?.retry == nil
    }

    private func accountId(forEngine engineId: Int32) -> UUID? {
        runtime.first { $0.value.engineId == engineId }?.key
    }

    private func handleRegistration(account engineId: Int32, code: Int, reason: String, active: Bool) {
        guard let id = accountId(forEngine: engineId), var rt = runtime[id],
              let a = accounts.first(where: { $0.id == id }) else { return }
        let result = rt.policy.handle(code: code, active: active, accountEnabled: a.isEnabled)
        rt.retry?.cancel()
        rt.retry = nil
        states[id] = result.state
        AppLog.info("registration \(a.key): \(code) \(reason) -> \(result.state.rawValue)")
        if case .retry(let delay) = result.action {
            rt.retry = Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: UInt64(delay * 1_000_000_000))
                guard !Task.isCancelled, let self, var current = self.runtime[id], current.engineId == engineId else { return }
                current.retry = nil
                self.runtime[id] = current
                self.states[id] = .registering
                self.engine.setRegistration(engineId, renew: true)
            }
        }
        runtime[id] = rt
    }

    // MARK: - calls

    /// The Call button: dials what is in the number box.
    func dial() {
        startCall(dialText, preferredAccount: nil, displayName: nil)
    }

    /// "Call back" in Recent calls: dials at once (the user pressed the button), on the call's account when it is
    /// connected, as on Windows.
    func callBack(_ record: CallRecord) {
        startCall(record.remoteNumber, preferredAccount: record.accountId, displayName: record.remoteDisplayName)
    }

    /// Dials `text`. With `consultationOf` (attended transfer) it is the second call, on the original call's account
    /// only; otherwise only when no call is in progress.
    @discardableResult
    private func startCall(_ text: String, preferredAccount: UUID?, displayName: String?,
                           consultationOf: UUID? = nil) -> CallSession? {
        let target = PhoneNumberNormalizer.parse(text)
        guard target.kind != .empty, target.kind != .invalid else {
            notice = "Dialer_InvalidPaste"
            return nil
        }
        guard consultationOf != nil ? focus.count == 1 : focus.count == 0 else { return nil }
        let registered = accounts.filter { states[$0.id] == .registered }
        let chosen = consultationOf != nil ? registered.first(where: { $0.id == preferredAccount })
            : registered.first(where: { $0.id == preferredAccount }) ?? registered.first
        guard let a = chosen, let engineId = runtime[a.id]?.engineId, engineId >= 0 else {
            notice = "Dialer_NoRegisteredAccount"
            return nil
        }
        notice = nil
        stopEchoTest()   // the engine ends it too: a call takes the audio devices
        let uri = SipUri.destination(target, account: a)
        // The number without the post-dial part: "100,,5" is shown and kept in the history as 100.
        let number = target.kind == .sipUri ? target.value : String(target.value.prefix { $0 != "," })
        let name = displayName ?? (target.kind == .sipUri ? nil : callerName(for: number))
        let s = fsm.create(direction: .outgoing, accountId: a.id, remoteUri: uri, remoteNumber: number, displayName: name)
        focus.add(s.id)
        if let original = consultationOf {
            consultation = Consultation(original: original, call: s.id)
            bringToFront(s.id)   // the held original call becomes the second call
        }
        let postDial = SipUri.postDialDigits(target)
        if !postDial.isEmpty { pendingPostDial[s.id] = postDial }
        fsm.fire(s.id, .dial)
        requestMicrophone { [weak self] in
            guard let self else { return }
            let headers = CallerIdRules.preferredIdentity(a).map { "\(CallerIdRules.headerName): \($0)" }
            self.engine.makeCall(account: engineId, uri: uri, headers: headers) { [weak self] err, callId in
                guard let self else { return }
                if err != 0 {
                    AppLog.warning("call failed: \(SipEngine.errorText(err))")
                    self.fsm.fire(s.id, .disconnected, sipStatus: 500, reason: SipEngine.errorText(err))
                } else {
                    self.fsm.bindEngineHandle(s, Int(callId))
                }
            }
        }
        return s
    }

    // MARK: - attended transfer

    /// Attended transfer, step 1 (Windows StartConsultationAsync): the call in front goes on hold and `text` is dialled
    /// on the same account. False when the target is not a number or a consultation cannot start now.
    @discardableResult
    func startConsultation(to text: String) -> Bool {
        guard consultation == nil, focus.count == 1, let s = currentSession(), s.engineCallHandle >= 0,
              [.active, .localHold, .remoteHold].contains(s.state) else { return false }
        let target = PhoneNumberNormalizer.parse(text)
        guard target.kind != .empty, target.kind != .invalid else { return false }
        if transferRequest?.callId == s.id { declineTransferRequest() }   // the user transfers it their own way
        if s.state != .localHold { engine.setHold(Int32(s.engineCallHandle), true) }
        return startCall(text, preferredAccount: s.accountId, displayName: nil, consultationOf: s.id) != nil
    }

    /// The consultation call answered: the transfer can be completed.
    var canCompleteTransfer: Bool {
        guard let c = consultation, let a = fsm.find(c.original), let b = fsm.find(c.call) else { return false }
        return a.engineCallHandle >= 0 && b.engineCallHandle >= 0
            && [.active, .localHold].contains(a.state) && [.active, .localHold, .remoteHold].contains(b.state)
    }

    /// Attended transfer, step 2: REFER on the original call with Replaces of the consultation call. The PBX joins the
    /// two other parties and ends both of our calls; the original call is recorded as transferred.
    func completeTransfer() {
        guard canCompleteTransfer, let c = consultation, let a = fsm.find(c.original), let b = fsm.find(c.call) else { return }
        let wasHeld = a.state == .localHold
        guard fsm.fire(a.id, .transferStarted) else { return }
        if !wasHeld { transferFromActive.insert(a.id) }
        engine.transferReplaces(Int32(a.engineCallHandle), consultation: Int32(b.engineCallHandle)) { [weak self] err in
            guard err != 0, let self else { return }
            AppLog.warning("attended transfer not sent: \(SipEngine.errorText(err))")
            self.transferFailed(a.id, code: 0)
        }
    }

    // MARK: - received transfer (REFER)

    /// The PBX or the other side asks to move a call to another number. Shown in the call screen. Declined at once when
    /// it cannot be followed: another call in progress (a third call would be needed), or a call that is not talking or
    /// held by us (the state machine transfers only those).
    private func handleTransferRequest(call callId: Int32, target: String) {
        guard let s = fsm.find(engineHandle: Int(callId)) else { return }
        if target.isEmpty {   // withdrawn before the user chose
            if transferRequest?.callId == s.id { transferRequest = nil }
            return
        }
        guard [.active, .localHold].contains(s.state), focus.count == 1, consultation == nil,
              let number = SipUri.transferTargetLabel(target) else {
            AppLog.info("transfer request on \(s.id) declined: it cannot be followed now (\(s.state.rawValue))")
            engine.answerTransfer(callId, accept: false) { _, _ in }
            return
        }
        AppLog.info("transfer request on \(s.id): waiting for the user")
        transferRequest = TransferRequest(callId: s.id, uri: target, number: number, name: callerName(for: number))
    }

    /// The user accepted: the call goes on hold and the target is dialed. The PBX ends the first call when the target
    /// answers (it is then recorded as transferred); if the new call fails, the first call stays on hold.
    func acceptTransferRequest() {
        guard let r = transferRequest else { return }
        transferRequest = nil
        guard let s = fsm.find(r.callId), s.engineCallHandle >= 0 else { return }
        let handle = Int32(s.engineCallHandle)
        guard focus.count == 1, consultation == nil, fsm.fire(s.id, .transferStarted) else {
            // things changed since the request was shown: tell the PBX (603) rather than leave it waiting
            engine.answerTransfer(handle, accept: false) { _, _ in }
            return
        }
        let n = fsm.create(direction: .outgoing, accountId: s.accountId, remoteUri: r.uri, remoteNumber: r.number,
                           displayName: r.name)
        focus.add(n.id)
        followedTransfers[n.id] = s.id
        bringToFront(n.id)   // the transferred call becomes the second call
        fsm.fire(n.id, .dial)
        engine.answerTransfer(handle, accept: true) { [weak self] err, callId in
            guard let self else { return }
            if err != 0 {
                AppLog.warning("transfer request not followed: \(SipEngine.errorText(err))")
                self.fsm.fire(n.id, .disconnected, sipStatus: 500, reason: SipEngine.errorText(err))
            } else {
                self.fsm.bindEngineHandle(n, Int(callId))
            }
        }
    }

    /// The user declined: the PBX is told (603) and the call goes on.
    func declineTransferRequest() {
        guard let r = transferRequest else { return }
        transferRequest = nil
        guard let s = fsm.find(r.callId), s.engineCallHandle >= 0 else { return }
        engine.answerTransfer(Int32(s.engineCallHandle), accept: false) { _, _ in }
    }

    /// Ends the consultation call; the original call stays on hold in front until the user resumes it.
    func cancelConsultation() {
        guard let c = consultation else { return }
        hangup(c.call)
    }

    /// Answers the ringing call: the one in front, or `id` (a call waiting). A call that is talking is put on hold
    /// first, so only one call has the microphone; the answered call comes to the front.
    func answer(_ id: UUID? = nil) {
        guard let s = id.flatMap({ fsm.find($0) }) ?? currentSession(), s.state == .incomingRinging,
              focus.contains(s.id) else { return }
        requestMicrophone {
            guard s.state == .incomingRinging else { return }
            self.holdOthers(than: s.id)
            self.engine.answer(Int32(s.engineCallHandle))
            self.fsm.fire(s.id, .answer)
            self.bringToFront(s.id)
        }
    }

    /// Hang up, cancel, or decline (the engine sends BYE, CANCEL or 603 Decline as appropriate): the call in front, or
    /// `id` (declining a call waiting).
    func hangup(_ id: UUID? = nil) {
        guard let s = id.flatMap({ fsm.find($0) }) ?? currentSession() else { return }
        s.hangupRequestedLocally = true
        if s.engineCallHandle >= 0 { engine.hangup(Int32(s.engineCallHandle)) }
        if !fsm.fire(s.id, .hangup) || s.engineCallHandle < 0 { fsm.fire(s.id, .disconnected, sipStatus: 487) }
    }

    /// A call waiting: ends the call in front and answers the waiting one.
    func endAndAnswer() {
        guard let w = otherCall, w.state == .incomingRinging, call != nil else { return }
        hangup()
        answer(w.id)
    }

    /// Two answered calls: the one in front goes on hold and the other one is resumed and comes to the front.
    func swapCalls() {
        guard let o = focus.other, let os = fsm.find(o), os.isLive, os.state != .transferring,
              let f = currentSession(), f.state != .transferring, f.conferenceGroup == nil else { return }
        holdOthers(than: o)
        if os.state == .localHold, os.engineCallHandle >= 0 { engine.setHold(Int32(os.engineCallHandle), false) }
        bringToFront(o)
    }

    func toggleHold() {
        guard let s = currentSession(), s.engineCallHandle >= 0 else { return }
        switch s.state {
        case .active, .remoteHold:
            for m in conferenceMembers(s) where m.state == .active || m.state == .remoteHold {
                engine.setHold(Int32(m.engineCallHandle), true)
            }
        case .localHold:
            holdOthers(than: s.id)   // only one call (or one conference) talks at a time
            for m in conferenceMembers(s) where m.state == .localHold { engine.setHold(Int32(m.engineCallHandle), false) }
        default: break
        }
    }

    func toggleMute() {
        guard let s = currentSession(), s.engineCallHandle >= 0, s.isLive else { return }
        let mute = !s.isMuted
        for m in conferenceMembers(s) where m.isLive {   // in a conference the microphone goes to every call
            m.isMuted = mute
            engine.setMute(Int32(m.engineCallHandle), mute)
            publish(m)
        }
    }

    /// The call and the calls merged with it (just the call when it is not in a conference).
    private func conferenceMembers(_ s: CallSession) -> [CallSession] {
        guard let g = s.conferenceGroup else { return [s] }
        return [focus.focused, focus.other].compactMap { $0 }.compactMap { fsm.find($0) }
            .filter { $0.conferenceGroup == g && $0.engineCallHandle >= 0 }
    }

    /// Merges the front call and the second call into a conference, as Windows' CallManager.MergeAsync: the held one is
    /// resumed and the engine joins their audio. Mute follows the front call.
    func mergeCalls() {
        guard consultation == nil, let f = currentSession(), let o = focus.other, let os = fsm.find(o),
              f.conferenceGroup == nil, f.engineCallHandle >= 0, os.engineCallHandle >= 0,
              [.active, .localHold, .remoteHold].contains(f.state), [.active, .localHold, .remoteHold].contains(os.state)
        else { return }
        engine.conference([Int32(f.engineCallHandle), Int32(os.engineCallHandle)], join: true) { [weak self] err in
            guard let self else { return }
            guard err == 0, f.isLive, os.isLive else {
                if err != 0 { AppLog.warning("merge failed: \(SipEngine.errorText(err))") }
                self.notice = "Call_MergeFailed_Mac"
                return
            }
            let group = UUID()
            for s in [f, os] {
                s.conferenceGroup = group
                if s.state == .localHold { self.engine.setHold(Int32(s.engineCallHandle), false) }
                if s.isMuted != f.isMuted { s.isMuted = f.isMuted; self.engine.setMute(Int32(s.engineCallHandle), f.isMuted) }
                self.publish(s)
            }
        }
    }

    /// Where call recordings go: "IVRTOP Recordings" in the app's Documents (inside the sandbox container; Settings >
    /// General shows it in Finder). Only on this Mac: nothing is uploaded.
    static var recordingsFolder: URL {
        FileManager.default.urls(for: .documentDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("IVRTOP Recordings", isDirectory: true)
    }

    /// Starts or stops recording the front call (one WAV with both sides, as Windows). The engine ends the recording
    /// when the call ends.
    func toggleRecording() {
        guard let s = currentSession(), s.engineCallHandle >= 0, s.isLive else { return }
        let handle = Int32(s.engineCallHandle)
        if s.isRecording {
            engine.stopRecording(handle)
            s.isRecording = false
            publish(s)
            return
        }
        let folder = Self.recordingsFolder
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        } catch {
            AppLog.warning("recordings folder: \(error.localizedDescription)")
            notice = "Call_RecordFailed_Mac"
            return
        }
        let name = RecordingName.make(number: s.remoteNumber, direction: s.direction, at: Date())
        let url = RecordingName.unique(name, in: folder) { FileManager.default.fileExists(atPath: $0.path) }
        s.isRecording = true   // at once, so a second click does not start another one
        publish(s)
        engine.startRecording(handle, path: url.path) { [weak self] err in
            guard let self, err != 0 else { return }
            AppLog.warning("recording not started: \(SipEngine.errorText(err))")
            s.isRecording = false
            self.publish(s)
            self.notice = "Call_RecordFailed_Mac"
        }
    }

    func showRecordings() {
        let folder = Self.recordingsFolder
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        NSWorkspace.shared.open(folder)
    }

    /// Puts every other call that is talking on hold (re-INVITE), before answering or resuming a call.
    private func holdOthers(than id: UUID) {
        let group = fsm.find(id)?.conferenceGroup
        for other in [focus.focused, focus.other].compactMap({ $0 }) where other != id {
            guard let o = fsm.find(other), o.engineCallHandle >= 0, o.state == .active || o.state == .remoteHold,
                  group == nil || o.conferenceGroup != group else { continue }
            engine.setHold(Int32(o.engineCallHandle), true)
        }
    }

    /// Shows `id` in front and the previous front call as the second one.
    private func bringToFront(_ id: UUID) {
        focus.bringToFront(id)
        refreshSnapshots()
    }

    private func refreshSnapshots() {
        if let f = focus.focused, let fs = fsm.find(f) { call = CallSnapshot(fs) }
        otherCall = focus.other.flatMap { fsm.find($0) }.map { CallSnapshot($0) }
    }

    /// Updates the snapshot the views show for this call.
    private func publish(_ s: CallSession) {
        if focus.focused == s.id || (call?.id == s.id && !focus.contains(s.id)) {
            call = CallSnapshot(s)   // in front, or ended and still shown for a moment
        } else if focus.other == s.id {
            otherCall = CallSnapshot(s)
        }
    }

    /// Plays what the calls need: the ringtone on the ringer device while a call rings and no other call is in
    /// progress; the short call-waiting tone in the call's own device while one is (as Windows); nothing otherwise.
    /// DND calls (silentCalls) never ring.
    private func updateRinging() {
        let calls = [focus.focused, focus.other].compactMap { $0 }.compactMap { fsm.find($0) }
        let ringing = calls.contains { $0.state == .incomingRinging && !silentCalls.contains($0.id) }
        let inCall = calls.contains { $0.state != .incomingRinging && !$0.isTerminal }
        let tone = !ringing ? nil : inCall ? "call-waiting" : settings.ringtone
        guard tone != ringingTone else { return }
        ringingTone = tone
        if !ringing {
            ringer.stop()
        } else if inCall {
            ringer.start(ringtone: "call-waiting", deviceUID: settings.outputDeviceUID, volume: settings.ringerVolume)
        } else {
            let outputs = audioDevices.filter(\.hasOutput).map(\.uid)
            ringer.start(ringtone: settings.ringtone,
                         targets: RingPlan.targets(settings, connectedOutputs: outputs, defaultOutput: AudioDevices.defaultOutputUID()))
        }
    }

    func sendDTMF(_ digit: Character) {
        guard let s = currentSession(), s.engineCallHandle >= 0, s.isLive else { return }
        engine.sendDTMF(Int32(s.engineCallHandle), String(digit), mode: dtmfMode(of: s.accountId))
        keyTone(digit)
    }

    /// Rebuilds the suggestions shortly after the last key (Windows waits 120 ms too), so fast typing does not search on
    /// every key.
    private func scheduleDialSuggestions() {
        suggestTask?.cancel()
        suggestTask = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: 120_000_000)
            guard !Task.isCancelled, let self else { return }
            self.dialSuggestions = DialSuggestions.build(self.dialText, contacts: self.contacts, history: self.history)
        }
    }

    /// A suggestion under the number field was clicked: dials it at once (the user pressed it, like "Call" on Windows).
    func callSuggestion(_ s: DialSuggestion) {
        startCall(s.number, preferredAccount: nil, displayName: s.isFromHistory ? nil : s.name)
    }

    // MARK: - BLF (extensions)

    /// Replaces the monitored extensions with the ones in the text. Returns how many entries were not extensions.
    @discardableResult
    func setBlfExtensions(_ text: String) -> Int {
        let r = BlfExtensions.parse(text)
        settings.blfExtensions = r.list
        return r.invalid
    }

    /// Subscribes the engine to settings.blfExtensions on the first account's PBX (Windows uses the default account),
    /// after the engine started. Runs again when the list or the accounts change, and changes only the difference: a
    /// removed extension gets an un-SUBSCRIBE, a new one a SUBSCRIBE, the others keep theirs (and their state).
    /// The engine sends the SUBSCRIBEs once an account is registered and stops after an authentication failure.
    private func syncBuddies() {
        guard engineReady else { return }
        let account = accounts.first(where: \.isEnabled) ?? accounts.first
        let list = account == nil ? [] : settings.blfExtensions
        let uris = account.map { a in list.map { BlfExtensions.uri($0, account: a) } } ?? []
        let wanted = Dictionary(zip(uris, list), uniquingKeysWith: { a, _ in a })
        guard wanted != buddyWanted else { return }
        buddyWanted = wanted
        for (uri, id) in buddyIds where wanted[uri] == nil {
            engine.removeBuddy(id)
            buddyIds[uri] = nil
            buddies[id] = nil
            pendingBuddyStates[id] = nil
        }
        var states: [String: BlfState] = [:]
        for (uri, ext) in wanted { states[ext] = buddyIds[uri] != nil ? blfStates[ext] ?? .unknown : .unknown }
        blfStates = states
        for (ext, uri) in zip(list, uris) where buddyIds[uri] == nil && !buddyAdding.contains(uri) {
            buddyAdding.insert(uri)
            engine.addBuddy(uri) { [weak self] err, id in
                guard let self else { return }
                self.buddyAdding.remove(uri)
                guard err == 0 else {
                    AppLog.warning("BLF \(ext): \(SipEngine.errorText(err))")
                    return
                }
                // Removed (or the account changed) while this SUBSCRIBE was being set up: drop it.
                guard let current = self.buddyWanted[uri] else {
                    self.engine.removeBuddy(id)
                    self.pendingBuddyStates[id] = nil
                    return
                }
                self.buddyIds[uri] = id
                self.buddies[id] = current
                if let state = self.pendingBuddyStates.removeValue(forKey: id) { self.blfStates[current] = state }
            }
        }
    }

    // MARK: - voicemail (MWI)

    /// New voicemail counts from the PBX. A notification when new messages arrived (not when they were heard).
    private func handleMwi(account engineId: Int32, newMessages: Int, oldMessages: Int, messageAccount: String?) {
        guard let id = accountId(forEngine: engineId) else { return }
        fillVoicemailNumber(id, messageAccount: messageAccount)
        let status = VoicemailStatus(newMessages: newMessages, oldMessages: oldMessages)
        let previous = voicemail[id]
        voicemail[id] = status
        if VoicemailStatus.shouldNotify(previous: previous, current: status) {
            notifier.showVoicemail(account: id, count: status.newMessages,
                                   accountName: accounts.first { $0.id == id }?.displayName)
        }
    }

    /// An account without a voicemail number takes it from the PBX's Message-Account (as Windows does). Saved only:
    /// nothing changes in the engine, so it never causes a new REGISTER.
    private func fillVoicemailNumber(_ id: UUID, messageAccount: String?) {
        guard let i = accounts.firstIndex(where: { $0.id == id }),
              (accounts[i].voicemailNumber ?? "").trimmingCharacters(in: .whitespaces).isEmpty,
              let number = MessageAccount.voicemailNumber(messageAccount, ownUser: accounts[i].username) else { return }
        accounts[i].voicemailNumber = number
        AccountStore.save(accounts)
        AppLog.info("voicemail number \(number) taken from the PBX (Message-Account)")
    }

    // MARK: - transfer

    /// Blind transfer of the current call to a number or extension (Windows BlindTransferAsync): the PBX gets a REFER.
    /// False when the target is not a number or the call cannot be transferred now; the caller shows a message.
    @discardableResult
    func blindTransfer(to text: String) -> Bool {
        guard let s = currentSession(), s.engineCallHandle >= 0,
              let account = accounts.first(where: { $0.id == s.accountId }) else { return false }
        let target = PhoneNumberNormalizer.parse(text)
        guard target.kind != .empty, target.kind != .invalid else { return false }
        let uri = SipUri.destination(target, account: account)
        if transferRequest?.callId == s.id { declineTransferRequest() }   // the user transfers it their own way
        let wasHeld = s.state == .localHold
        guard fsm.fire(s.id, .transferStarted) else { return false }
        if !wasHeld { transferFromActive.insert(s.id) }
        engine.transfer(Int32(s.engineCallHandle), to: uri) { [weak self] err in
            guard err != 0, let self else { return }
            AppLog.warning("transfer not sent: \(SipEngine.errorText(err))")
            self.transferFailed(s.id, code: 0)
        }
        return true
    }

    private func handleTransfer(call callId: Int32, code: Int, isFinal: Bool) {
        // Non-final reports (100 Trying, or a REFER the other side sent us) change nothing.
        guard isFinal, let s = fsm.find(engineHandle: Int(callId)), s.state == .transferring else { return }
        if code / 100 == 2 {
            // The target took the call. The engine ends this call itself (baresip closes it after the 2xx NOTIFY);
            // it is recorded as transferred.
            transferFromActive.remove(s.id)
            fsm.markTransferred(s.id)
            if let c = consultation, c.original == s.id {
                // Asterisk ends the replaced (consultation) call itself with BYE. If it is still up after 5 s, end it.
                let consult = c.call
                Task { @MainActor [weak self] in
                    try? await Task.sleep(nanoseconds: 5_000_000_000)
                    guard let self, let b = self.fsm.find(consult), !b.isTerminal else { return }
                    AppLog.warning("consultation call still up after the transfer: hanging up")
                    self.hangup(consult)
                }
            }
        } else {
            transferFailed(s.id, code: code)
        }
    }

    /// The transfer failed: the call goes on. The state machine puts it on hold (as Windows); a call that was not held
    /// before the transfer is still talking (no re-INVITE was sent), so it goes straight back to active.
    private func transferFailed(_ id: UUID, code: Int) {
        fsm.fire(id, .transferFailed, sipStatus: code)
        if transferFromActive.remove(id) != nil { fsm.fire(id, .resumeLocal) }
        notice = "Call_TransferFailed"
    }

    /// A keypad press in the dialer.
    func pressKey(_ digit: Character) {
        dialText.append(digit)
        keyTone(digit)
    }

    private func keyTone(_ digit: Character) {
        if settings.keypadTones { ringer.keyTone(digit, deviceUID: settings.outputDeviceUID) }
    }

    private func currentSession() -> CallSession? {
        guard let id = call?.id else { return nil }
        return fsm.find(id)
    }

    private func handleIncoming(account engineId: Int32, call callId: Int32, remote: String, sipCallId: String,
                                assertedIdentity: String) {
        guard let accountId = accountId(forEngine: engineId) else {
            engine.hangup(callId, code: 486)
            return
        }
        // P-Asserted-Identity (set by the PBX) is preferred over From, like Windows.
        let from = SipUri.parseNameAddr(remote)
        let pai = SipUri.parseNameAddr(assertedIdentity)
        let uri = pai.uri.isEmpty ? from.uri : pai.uri
        let callerDisplay = pai.display ?? from.display
        let number = SipUri.userPart(uri)
        let anonymous = BlockListEvaluator.isAnonymousCaller(uriUser: number, displayName: callerDisplay)
        // A saved contact gives the name (over the caller's own display name, as Windows) and "favourite" for DND; macOS
        // Contacts (when on) give only the name.
        let known = anonymous ? nil : contact(for: number)
        let display = known?.displayName ?? (anonymous ? nil : macContactIndex.find(number)?.displayName) ?? callerDisplay
        let policyNumber = anonymous ? "" : number

        // Call waiting (on by default): a second call rings with a short tone; off, it gets 486 (the policy's "busy").
        // A third call always gets 486 (CallFocus.maxCalls).
        let account = accounts.first(where: { $0.id == accountId })
        var decision = settings.decide(IncomingContext(
            voicemailNumber: account?.voicemailNumber, callerNumber: policyNumber, callerIsAnonymous: anonymous, callerIsFavorite: known?.isFavorite == true,
            activeCallCount: focus.count,
            callWaitingEnabled: settings.callWaiting, recentCallsFromSameNumber: recentIncoming(from: policyNumber)))
        if focus.isFull, decision.kind == .ring || decision.kind == .ringSilently {
            decision = IncomingDecision(.reject, reason: "busy")
        }
        AppLog.info("incoming call on \(accountId): \(decision.kind.rawValue) (\(decision.reason ?? "-"))")

        switch decision.kind {
        case .block, .reject:
            let code: Int32 = decision.reason == "busy" ? 486 : 603
            engine.hangup(callId, code: code)
            let now = Date()
            addToHistory(CallRecord(accountId: accountId, direction: .incoming,
                                    outcome: decision.kind == .block ? .blocked : .rejected, remoteNumber: number,
                                    remoteDisplayName: display, startedAt: now, endedAt: now, sipStatus: Int(code),
                                    sipCallId: sipCallId.isEmpty ? nil : sipCallId))
            return
        case .ring, .ringSilently, .redirectVoicemail, .forward:
            break
        }

        let s = fsm.create(direction: .incoming, accountId: accountId, remoteUri: uri, remoteNumber: number, displayName: display)
        s.sipCallId = sipCallId
        let silent = decision.kind != .ring
        if silent { silentCalls.insert(s.id) }
        // DND voicemail / forward (as Windows): 302 to the target. The call ends with the engine's 302 event and goes to
        // Recent calls as declined; nothing is shown. If the target or the redirect fails, it rings silently instead.
        let redirectUri = (decision.kind == .redirectVoicemail || decision.kind == .forward)
            ? account.flatMap { redirectTarget(decision.target, account: $0) } : nil
        if redirectUri != nil {
            redirectingCalls.insert(s.id)   // not shown: it joins the calls only if the redirect fails
            s.hangupRequestedLocally = true
        } else {
            focus.add(s.id)
        }
        fsm.bindEngineHandle(s, Int(callId))
        fsm.fire(s.id, .incoming)
        if let redirectUri {
            AppLog.info("incoming call on \(accountId): redirected (\(decision.kind.rawValue))")
            redirect(s, to: redirectUri)
            return
        }
        guard !silent else { return }   // DND: it shows in the app and in Recent calls, nothing else
        // The window opens without taking the keyboard from the app the user is typing in; the notification has
        // Answer / Decline. Without notification permission the notifier asks for the window to come to the front instead.
        openWindowAction?(id: "main")
        NSApp.requestUserAttention(.criticalRequest)
        notifier.showIncoming(call: s.id, title: s.title, number: s.remoteNumber,
                              account: accounts.count > 1 ? account?.displayName : nil)
    }

    /// The SIP URI a call is redirected to: a dialable number or SIP URI (as the dialer takes it), nil otherwise.
    private func redirectTarget(_ target: String?, account: SipAccount) -> String? {
        let t = PhoneNumberNormalizer.parse(target)
        guard t.kind != .empty, t.kind != .invalid else { return nil }
        return SipUri.destination(t, account: account)
    }

    /// Sends 302 for a ringing call. On failure (the caller hung up first, or the engine refused) the call is shown
    /// again, ringing silently, so it is not lost.
    private func redirect(_ s: CallSession, to uri: String) {
        engine.redirect(Int32(s.engineCallHandle), to: uri) { [weak self] err in
            guard let self, err != 0 else { return }
            AppLog.warning("redirect failed: \(SipEngine.errorText(err))")
            self.redirectingCalls.remove(s.id)
            guard s.state == .incomingRinging else { return }
            if self.focus.isFull || (self.focus.count > 0 && !self.settings.callWaiting) {
                self.engine.hangup(Int32(s.engineCallHandle), code: 486)   // busy, as without DND
                return
            }
            s.hangupRequestedLocally = false
            self.silentCalls.insert(s.id)
            self.focus.add(s.id)
            self.publish(s)
        }
    }

    /// "Send to voicemail" is offered for a ringing call when its account has a voicemail number.
    var canSendToVoicemail: Bool {
        guard let s = currentSession(), s.state == .incomingRinging, s.engineCallHandle >= 0,
              let account = accounts.first(where: { $0.id == s.accountId }) else { return false }
        return redirectTarget(account.voicemailNumber, account: account) != nil
    }

    func sendToVoicemail() {
        guard canSendToVoicemail, let s = currentSession(),
              let account = accounts.first(where: { $0.id == s.accountId }),
              let uri = redirectTarget(account.voicemailNumber, account: account) else { return }
        s.hangupRequestedLocally = true
        let wasSilent = silentCalls.contains(s.id)
        silentCalls.insert(s.id)   // stops its ringing at once
        updateRinging()
        engine.redirect(Int32(s.engineCallHandle), to: uri) { [weak self] err in
            guard let self, err != 0 else { return }
            AppLog.warning("send to voicemail failed: \(SipEngine.errorText(err))")
            guard s.state == .incomingRinging else { return }
            s.hangupRequestedLocally = false
            if !wasSilent { self.silentCalls.remove(s.id) }
            self.updateRinging()
        }
    }

    /// When the same number called before (newest first, last 30 minutes), for DND's "repeat caller".
    private func recentIncoming(from number: String) -> [Date] {
        let key = PhoneNumberNormalizer.toMatchKey(number)
        guard !key.isEmpty else { return [] }
        let since = Date().addingTimeInterval(-30 * 60)
        return Array(history.lazy
            .filter { $0.direction == .incoming && $0.startedAt >= since && PhoneNumberNormalizer.toMatchKey($0.remoteNumber) == key }
            .map(\.startedAt).prefix(5))
    }

    private func handleCallState(call callId: Int32, state: Int, lastStatus: Int, reason: String, earlyMedia: Bool, sipCallId: String) {
        guard let s = fsm.find(engineHandle: Int(callId)) else { return }
        if s.sipCallId == nil, !sipCallId.isEmpty { s.sipCallId = sipCallId }
        guard let trigger = CallStateMachine.trigger(engineState: state, lastStatus: lastStatus, hasEarlyMedia: earlyMedia, direction: s.direction) else { return }
        fsm.fire(s.id, trigger, sipStatus: lastStatus, reason: reason)
    }

    private func handleMedia(call callId: Int32, active: Bool, localHold: Bool, remoteHold: Bool) {
        guard let s = fsm.find(engineHandle: Int(callId)) else { return }
        if localHold {
            fsm.fire(s.id, .holdLocal)
        } else if remoteHold {
            fsm.fire(s.id, s.state == .localHold ? .resumeLocal : .remoteHoldOn)
        } else if active {
            if s.state == .localHold { fsm.fire(s.id, .resumeLocal) }
            else if s.state == .remoteHold { fsm.fire(s.id, .remoteHoldOff) }
        }
    }

    private func callChanged(_ change: CallStateChange) {
        let s = change.session
        AppLog.info("call \(s.id): \(change.from.rawValue) -> \(change.to.rawValue) (\(change.trigger.rawValue), \(s.lastSipStatus))")
        publish(s)
        let silent = silentCalls.contains(s.id)
        if change.from == .incomingRinging, change.to != .incomingRinging {
            notifier.removeIncoming(call: s.id)
        }
        // A second call that starts talking while the front call talks (an outgoing call answered after the user took a
        // call waiting) goes on hold at once: only one call has the microphone.
        if change.to == .active, focus.other == s.id, s.engineCallHandle >= 0, s.conferenceGroup == nil,
           let f = focus.focused, let fs = fsm.find(f), fs.state == .active || fs.state == .remoteHold {
            engine.setHold(Int32(s.engineCallHandle), true)
        }
        if change.to == .active, s.answeredAt != nil, ![.localHold, .remoteHold, .transferring].contains(change.from),
           let sequence = pendingPostDial.removeValue(forKey: s.id) {
            runPostDial(s.id, sequence)
        }
        if change.to == .active, let original = followedTransfers.removeValue(forKey: s.id) {
            // A followed transfer: the target answered. The PBX ends the first call; if it is still up after 5 s, end it.
            fsm.markTransferred(original)
            Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: 5_000_000_000)
                guard let self, let o = self.fsm.find(original), !o.isTerminal else { return }
                AppLog.warning("transferred call still up after the target answered: hanging up")
                self.hangup(original)
            }
        }
        if change.to == .ended {
            s.isRecording = false   // the engine closed the file with the call
            if let g = s.conferenceGroup {   // the engine took it out of the conference
                s.conferenceGroup = nil
                let left = [focus.focused, focus.other].compactMap { $0 }.compactMap { fsm.find($0) }
                    .filter { $0.id != s.id && $0.conferenceGroup == g }
                if left.count == 1, let last = left.first { last.conferenceGroup = nil; publish(last) }
            }
            if transferRequest?.callId == s.id { transferRequest = nil }
            if let original = followedTransfers.removeValue(forKey: s.id),
               let o = fsm.find(original), o.state == .transferring {
                transferFailed(original, code: s.lastSipStatus)   // the first call stays, on hold
            }
            pendingPostDial[s.id] = nil
            silentCalls.remove(s.id)
            redirectingCalls.remove(s.id)
            transferFromActive.remove(s.id)
            if let c = consultation, c.original == s.id || c.call == s.id { consultation = nil }
            if s.direction == .incoming && s.outcome == .missed && !silent {
                notifier.showMissed(title: s.title, number: s.remoteNumber)
            }
            addToHistory(CallRecord(session: s))
            let wasFront = focus.focused == s.id
            focus.remove(s.id)
            if otherCall?.id == s.id { otherCall = nil }
            if wasFront, focus.focused != nil {
                // The second call moves to the front; a held call stays on hold until the user resumes it.
                refreshSnapshots()
            } else if wasFront {
                let id = s.id
                Task { @MainActor [weak self] in
                    try? await Task.sleep(nanoseconds: 2_000_000_000)
                    if self?.call?.id == id { self?.call = nil }
                }
            }
        }
        updateRinging()
    }

    // MARK: - engine events

    private func handle(_ event: EngineEvent) {
        switch event {
        case let .registration(account, code, reason, active):
            if detector.handleRegistration(engineId: account, code: code, active: active) { return }   // a test REGISTER
            handleRegistration(account: account, code: code, reason: reason, active: active)
        case let .incoming(account, callId, remote, sipCallId, assertedIdentity):
            stopEchoTest()   // the engine has ended it for the call
            handleIncoming(account: account, call: callId, remote: remote, sipCallId: sipCallId, assertedIdentity: assertedIdentity)
        case let .callState(callId, state, lastStatus, reason, earlyMedia, sipCallId, _):
            handleCallState(call: callId, state: state, lastStatus: lastStatus, reason: reason, earlyMedia: earlyMedia, sipCallId: sipCallId)
        case let .media(callId, active, localHold, remoteHold):
            handleMedia(call: callId, active: active, localHold: localHold, remoteHold: remoteHold)
        case .dtmf:
            break
        case let .transfer(callId, code, isFinal):
            handleTransfer(call: callId, code: code, isFinal: isFinal)
        case let .buddy(id, state, _):
            if let ext = buddies[id] { blfStates[ext] = state } else { pendingBuddyStates[id] = state }
        case let .mwi(account, newMessages, oldMessages, messageAccount):
            handleMwi(account: account, newMessages: newMessages, oldMessages: oldMessages, messageAccount: messageAccount)
        case let .transferRequest(callId, target):
            handleTransferRequest(call: callId, target: target)
        }
    }

    // MARK: - helpers

    /// Asks for the microphone the first time (the system prompt uses NSMicrophoneUsageDescription), then continues.
    /// The call goes ahead either way; without permission the other side hears silence.
    private func requestMicrophone(_ then: @escaping () -> Void) {
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .notDetermined:
            Task { @MainActor in
                _ = await AVCaptureDevice.requestAccess(for: .audio)
                then()
            }
        default:
            then()
        }
    }

    /// The account's DTMF mode (RFC 4733 unless the user chose SIP INFO in the account editor).
    private func dtmfMode(of accountId: UUID) -> DtmfMode {
        accounts.first(where: { $0.id == accountId })?.dtmfMode ?? .rfc4733
    }

    /// Sends the post-dial DTMF: digit groups with 2 s per "," (PostDial). Stops when the call is no longer live.
    private func runPostDial(_ callId: UUID, _ sequence: String) {
        let steps = PostDial.steps(sequence)
        guard !steps.isEmpty else { return }
        Task { @MainActor [weak self] in
            for step in steps {
                guard let self, let s = self.fsm.find(callId), s.isLive, s.engineCallHandle >= 0 else { return }
                switch step {
                case .pause:
                    try? await Task.sleep(nanoseconds: UInt64(PostDial.pauseSeconds * 1_000_000_000))
                case .digits(let digits):
                    self.engine.sendDTMF(Int32(s.engineCallHandle), digits, mode: self.dtmfMode(of: s.accountId))
                }
            }
        }
    }

    // MARK: - history

    private func addToHistory(_ record: CallRecord) {
        var r = record
        if r.isMissed && mainTab == .recent && NSApp.isActive { r.seen = true }   // already on screen
        history = CallHistory.adding(r, to: history)
        HistoryStore.save(history)
        updateDockBadge()
    }

    var unseenMissedCount: Int { CallHistory.unseenMissedCount(history) }

    /// The user looked at Recent calls: clears the missed-call count.
    func markMissedSeen() {
        guard unseenMissedCount > 0 else { return }
        history = CallHistory.markingMissedSeen(history)
        HistoryStore.save(history)
        updateDockBadge()
    }

    func deleteHistory(_ id: UUID) {
        history.removeAll { $0.id == id }
        HistoryStore.save(history)
        updateDockBadge()
    }

    func clearHistory() {
        history = []
        HistoryStore.save(history)
        updateDockBadge()
    }

    private func updateDockBadge() {
        let n = unseenMissedCount
        NSApp.dockTile.badgeLabel = n > 0 ? String(n) : nil
    }

    // MARK: - audio

    func testRinger() {
        guard call?.state != .incomingRinging else { return }
        ringer.test(ringtone: settings.ringtone, deviceUID: settings.ringerDeviceUID, volume: settings.ringerVolume)
    }

    /// The microphone level, 0...1 (during a call or the echo test).
    func microphoneLevel() -> Double {
        engineReady ? engine.captureLevel() : 0
    }

    /// Plays the microphone back on the call speaker for 10 seconds (Settings > Audio), with the devices chosen for calls.
    /// Not during a call. Asks for the microphone first, like a call.
    func startEchoTest() {
        guard engineReady, !echoTestRunning, call == nil, otherCall == nil else { return }
        echoTestFailed = false
        echoTestRunning = true
        requestMicrophone { [weak self] in
            guard let self else { return }
            let status = AVCaptureDevice.authorizationStatus(for: .audio)
            self.microphoneDenied = status == .denied || status == .restricted
            guard self.echoTestRunning, !self.microphoneDenied else {
                self.echoTestRunning = false
                return
            }
            self.engine.echoTest(true) { [weak self] err in
                guard let self else { return }
                if err != 0 {
                    AppLog.warning("echo test not started: \(SipEngine.errorText(err))")
                    self.echoTestRunning = false
                    self.echoTestFailed = true
                    return
                }
                guard self.echoTestRunning else { return }   // stopped meanwhile: the stop is queued after the start
                self.echoTestEnd = Task { @MainActor [weak self] in
                    try? await Task.sleep(nanoseconds: 10_000_000_000)
                    if !Task.isCancelled { self?.stopEchoTest() }
                }
            }
        }
    }

    func stopEchoTest() {
        echoTestEnd?.cancel()
        echoTestEnd = nil
        guard echoTestRunning else { return }
        echoTestRunning = false
        engine.echoTest(false) { _ in }
    }

    private func audioDevicesChanged() {
        audioDevices = AudioDevices.all()
        applyAudioDevices(refresh: true)
    }

    /// The engine knows devices by name: pass the names of the chosen devices that are connected now. A chosen device that
    /// is gone (unplugged headset) means the system default until it is back; the choice itself stays in the settings.
    private func applyAudioDevices(refresh: Bool) {
        guard engineReady else { return }
        let input = audioDevices.first { $0.uid == settings.inputDeviceUID && $0.hasInput }?.name
        let output = audioDevices.first { $0.uid == settings.outputDeviceUID && $0.hasOutput }?.name
        engine.setAudioDevices(input: input, output: output, refresh: refresh)
    }

    // MARK: - contacts

    /// The saved contact with this number (caller ID), if any.
    func contact(for number: String) -> Contact? {
        contactIndex.find(number)
    }

    /// The name to show for a number: a saved contact, else macOS Contacts (when that setting is on), else nil.
    func callerName(for number: String) -> String? {
        contact(for: number)?.displayName ?? macContactIndex.find(number)?.displayName
    }

    /// The macOS Contacts setting changed: on asks macOS for access the first time (the system prompt); refused, the
    /// setting goes back off and Settings explains where to allow it. Off forgets the names read.
    private func macContactsSettingChanged() {
        guard settings.macContacts else {
            macContactsDenied = false
            macContacts.stop()
            return
        }
        switch MacContacts.access {
        case .granted:
            macContactsDenied = false
            macContacts.start()
        case .notAsked:
            macContacts.requestAccess { [weak self] granted in
                guard let self, self.settings.macContacts else { return }
                if granted { self.macContactsDenied = false; self.macContacts.start() } else { self.macContactRefused() }
            }
        case .denied:
            DispatchQueue.main.async { [weak self] in self?.macContactRefused() }   // not inside settings' didSet
        }
    }

    private func macContactRefused() {
        AppLog.info("macOS Contacts: no access")
        settings.macContacts = false   // its didSet clears the flag: set it after
        macContactsDenied = true
    }

    /// Opens the editor for a new contact, optionally with a number and name (from Recent calls).
    func newContact(number: String? = nil, name: String? = nil) {
        var c = Contact()
        if let number, !number.isEmpty { c.phones = [ContactPhone(number: number)] }
        if let name, !name.isEmpty, name != number { c.firstName = name }
        editingContact = c
    }

    /// Saves (adds or replaces, same id) a contact from the editor. False when there is nothing to save.
    @discardableResult
    func saveContact(_ contact: Contact) -> Bool {
        guard var c = ContactBook.validated(contact) else { return false }
        c.updatedAt = Date()
        var replacedPhoto: String?
        if let i = contacts.firstIndex(where: { $0.id == c.id }) {
            if contacts[i].photo != c.photo { replacedPhoto = contacts[i].photo }
            contacts[i] = c
        } else {
            guard contacts.count < ContactBook.maxContacts else { return false }
            contacts.append(c)
        }
        ContactStore.save(contacts)
        ContactPhotos.delete(replacedPhoto)   // after the list no longer names it
        return true
    }

    func deleteContact(_ id: UUID) {
        let photo = contacts.first(where: { $0.id == id })?.photo
        contacts.removeAll { $0.id == id }
        ContactStore.save(contacts)
        ContactPhotos.delete(photo)
    }

    func toggleFavorite(_ id: UUID) {
        guard let i = contacts.firstIndex(where: { $0.id == id }) else { return }
        contacts[i].isFavorite.toggle()
        contacts[i].updatedAt = Date()
        ContactStore.save(contacts)
    }

    /// "Call" on a contact's number: dials at once (the user pressed the button).
    func callNumber(_ number: String, name: String?) {
        startCall(number, preferredAccount: nil, displayName: name)
    }

    // MARK: - import / export (files the user picked in an open / save panel)

    /// Adds the contacts of a vCard or CSV file. The file is read and parsed off the main thread; contacts already saved
    /// (the same number, or the same name without a number) are skipped.
    func importContacts(from url: URL) {
        Task { @MainActor in
            let parsed = await Task.detached(priority: .userInitiated) { () -> [Contact]? in
                let access = url.startAccessingSecurityScopedResource()
                defer { if access { url.stopAccessingSecurityScopedResource() } }
                guard let size = try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize,
                      size <= ContactInterchange.maxImportBytes,
                      let data = try? Data(contentsOf: url) else { return nil }
                switch url.pathExtension.lowercased() {
                case "csv": return ContactInterchange.importCsv(data)
                case "vcf", "vcard": return ContactInterchange.importVcf(data)
                default:
                    let cards = ContactInterchange.importVcf(data)
                    return cards.isEmpty ? ContactInterchange.importCsv(data) : cards
                }
            }.value
            guard let parsed else { notice = "Contacts_ImportFailed"; return }
            guard contacts.count < ContactBook.maxContacts else {
                notice = localized("Contacts_ImportFull", String(ContactBook.maxContacts))
                return
            }
            let added = ContactBook.importable(parsed, existing: contacts)
            guard !added.isEmpty else { notice = "Contacts_ImportNone"; return }
            contacts.append(contentsOf: added)
            ContactStore.save(contacts)
            notice = localized("Contacts_Imported", String(added.count))
        }
    }

    func exportContacts(to url: URL, vcard: Bool) {
        let list = ContactBook.sorted(contacts)
        let data = vcard ? ContactInterchange.exportVcf(list) : ContactInterchange.exportCsv(list)
        notice = write(data, to: url) ? localized("Contacts_Exported", String(list.count)) : "Common_SaveFailed"
    }

    func exportHistory(to url: URL) {
        let names = Dictionary(accounts.map { ($0.id, $0.displayName.isEmpty ? $0.username : $0.displayName) },
                               uniquingKeysWith: { a, _ in a })
        let data = ContactInterchange.exportHistoryCsv(history, accountName: { names[$0] ?? "" })
        notice = write(data, to: url) ? localized("History_Exported", String(history.count)) : "Common_SaveFailed"
    }

    private func write(_ data: Data, to url: URL) -> Bool {
        let access = url.startAccessingSecurityScopedResource()
        defer { if access { url.stopAccessingSecurityScopedResource() } }
        return (try? data.write(to: url, options: .atomic)) != nil
    }

    // MARK: - Do Not Disturb

    /// DND is on now: the manual switch (until its time is up) or the weekly schedule.
    var isDndActive: Bool { settings.dnd.isManualActive(at: Date()) || isScheduledDndActive }

    /// The manual switch. minutes nil = until the user turns it off.
    func setDnd(minutes: Int?) {
        settings.dnd.manualOn = true
        settings.dnd.until = minutes.map { Date().addingTimeInterval(TimeInterval($0 * 60)) }
    }

    func turnOffDnd() {
        settings.dnd.manualOn = false
        settings.dnd.until = nil
    }

    private func scheduleDndExpiry() {
        dndExpiry?.cancel()
        dndExpiry = nil
        if settings.dnd.manualOn, let until = settings.dnd.until {
            // Always from a Task, never from inside the settings didSet (turning it off comes back here). An expired
            // time (the app was closed) is turned off at once.
            // The wait is capped (a far date in a hand-edited file must not overflow); after it, check again.
            let wait = min(max(0, until.timeIntervalSinceNow), 24 * 3600) + 0.5
            dndExpiry = Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000))
                guard !Task.isCancelled, let self, self.settings.dnd.until == until else { return }
                if until <= Date() { self.turnOffDnd() } else { self.scheduleDndExpiry() }
            }
        }
        updateScheduledDnd()
        dndClock?.cancel()
        dndClock = nil
        guard settings.dnd.schedule.enabled, !settings.dnd.schedule.windows.isEmpty else { return }
        dndClock = Task { @MainActor [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 30_000_000_000)
                guard let self else { return }
                self.updateScheduledDnd()
            }
        }
    }

    private func updateScheduledDnd() {
        let on = settings.dnd.schedule.enabled
            && DndEvaluator.isInSchedule(settings.dnd.schedule, now: Date(), timeZone: .current)
        if on != isScheduledDndActive { isScheduledDndActive = on }
    }

    // MARK: - blocked numbers

    func isBlocked(_ number: String) -> Bool {
        let key = PhoneNumberNormalizer.toMatchKey(number)
        return !key.isEmpty && settings.blockRules.contains {
            !$0.isAllow && $0.kind == .exactNumber && PhoneNumberNormalizer.toMatchKey($0.pattern) == key
        }
    }

    /// Adds a rule; false when the pattern is not a number (or the same rule is there already, which is fine too).
    @discardableResult
    func addRule(kind: BlockRuleKind, pattern: String, isAllow: Bool, note: String? = nil) -> Bool {
        let p = pattern.trimmingCharacters(in: .whitespacesAndNewlines)
        guard BlockRule.isValidPattern(p, kind: kind), settings.blockRules.count < AppSettings.maxBlockRules else { return false }
        let key = PhoneNumberNormalizer.toMatchKey(p)
        let exists = settings.blockRules.contains {
            $0.kind == kind && $0.isAllow == isAllow && (kind == .anonymous || PhoneNumberNormalizer.toMatchKey($0.pattern) == key)
        }
        if !exists {
            let n = note?.trimmingCharacters(in: .whitespacesAndNewlines)
            settings.blockRules.append(BlockRule(kind: kind, pattern: kind == .anonymous ? "" : p,
                                                 note: (n?.isEmpty ?? true) ? nil : String(n!.prefix(256)), isAllow: isAllow))
        }
        return true
    }

    /// "Block number" in Recent calls.
    func blockNumber(_ number: String) {
        addRule(kind: .exactNumber, pattern: number, isAllow: false)
    }

    func unblockNumber(_ number: String) {
        let key = PhoneNumberNormalizer.toMatchKey(number)
        settings.blockRules.removeAll {
            !$0.isAllow && $0.kind == .exactNumber && PhoneNumberNormalizer.toMatchKey($0.pattern) == key
        }
    }

    func removeRule(_ id: UUID) {
        settings.blockRules.removeAll { $0.id == id }
    }

    // MARK: - notifications

    private func notificationAction(_ action: CallNotifier.Action) {
        switch action {
        case .answer(let id):
            showMainWindow()
            if focus.contains(id) { answer(id) }
        case .decline(let id):
            if focus.contains(id) { hangup(id) }
        case .callBack(let number):
            dialText = number          // fills in only: the user still presses Call (CLAUDE.md rule 4)
            mainTab = .dialer
            showMainWindow()
        case .open:
            showMainWindow()
        }
    }
}
