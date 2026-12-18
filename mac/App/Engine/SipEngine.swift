import Foundation
import IVRTOPCore
import IVRTOPSip

/// Engine events, copied out of the C callbacks (their strings are valid only during the callback).
enum EngineEvent {
    case registration(account: Int32, code: Int, reason: String, active: Bool)
    /// assertedIdentity: P-Asserted-Identity from the PBX ("" when the native layer does not report it).
    case incoming(account: Int32, call: Int32, remote: String, sipCallId: String, assertedIdentity: String)
    case callState(call: Int32, state: Int, lastStatus: Int, reason: String, earlyMedia: Bool, sipCallId: String, remote: String)
    case media(call: Int32, active: Bool, localHold: Bool, remoteHold: Bool)
    case dtmf(call: Int32, digit: Character)
    /// A blind transfer's progress: isFinal with a 2xx code = the transfer target took the call (the engine then ends
    /// this call itself); isFinal with another code = it failed and the call goes on.
    case transfer(call: Int32, code: Int, isFinal: Bool)
    /// A monitored extension changed state (BLF). note: the PBX's PIDF note ("Ready", "On the phone", ...).
    case buddy(id: Int32, state: BlfState, note: String)
    /// Voicemail counts (MWI) of an account: the engine subscribes after the account registered.
    case mwi(account: Int32, newMessages: Int, oldMessages: Int, messageAccount: String?)
    /// A REFER received on a call (the PBX or the other side asks us to call `target`, a SIP URI). Nothing is dialed
    /// until answerTransfer. An empty target: the request was withdrawn (it expired or the transferor gave up).
    case transferRequest(call: Int32, target: String)
}

/// Swift side of the ivrtop_sip C ABI (implemented over baresip in mac/native/ivrtop_sip_baresip.c).
/// - Every engine command runs on one serial queue, never on the main thread (the Windows EngineWorker pattern).
/// - The C callbacks run on the engine thread, possibly while engine locks are held: they only copy their arguments
///   and post an event to the main queue. They never call back into the engine.
final class SipEngine {
    static let shared = SipEngine()

    /// Engine events, always delivered on the main queue, in order.
    var onEvent: ((EngineEvent) -> Void)?

    private let queue = DispatchQueue(label: "top.ivr.dialer.engine", qos: .userInitiated)
    private var running = false   // touched only on `queue`

    private init() {}

    // MARK: - callbacks (C function pointers: no captured context)

    private static func post(_ e: EngineEvent) {
        DispatchQueue.main.async { SipEngine.shared.onEvent?(e) }
    }

    private static func text(_ p: UnsafePointer<CChar>?) -> String {
        guard let p else { return "" }
        return String(cString: p)
    }

    private static func makeCallbacks() -> ivr_callbacks {
        var cb = ivr_callbacks()
        cb.on_reg_state = { acc, code, reason, _, active in
            SipEngine.post(.registration(account: acc, code: Int(code), reason: SipEngine.text(reason), active: active != 0))
        }
        cb.on_incoming_call = { acc, call, remote, sipCallId, assertedIdentity, _, _ in
            SipEngine.post(.incoming(account: acc, call: call, remote: SipEngine.text(remote), sipCallId: SipEngine.text(sipCallId),
                                     assertedIdentity: SipEngine.text(assertedIdentity)))
        }
        cb.on_call_state = { call, state, last, reason, early, sipCallId, remote in
            SipEngine.post(.callState(call: call, state: Int(state), lastStatus: Int(last), reason: SipEngine.text(reason),
                                      earlyMedia: early != 0, sipCallId: SipEngine.text(sipCallId), remote: SipEngine.text(remote)))
        }
        cb.on_call_media_state = { call, active, localHold, remoteHold in
            SipEngine.post(.media(call: call, active: active != 0, localHold: localHold != 0, remoteHold: remoteHold != 0))
        }
        cb.on_dtmf = { call, digit in
            if let scalar = Unicode.Scalar(UInt32(truncatingIfNeeded: digit)) {
                SipEngine.post(.dtmf(call: call, digit: Character(scalar)))
            }
        }
        cb.on_buddy_state = { id, state, note in
            SipEngine.post(.buddy(id: id, state: BlfState(engineValue: Int(state)), note: SipEngine.text(note)))
        }
        cb.on_mwi = { acc, newMessages, oldMessages, messageAccount in
            let text = SipEngine.text(messageAccount)
            SipEngine.post(.mwi(account: acc, newMessages: Int(newMessages), oldMessages: Int(oldMessages),
                                messageAccount: text.isEmpty ? nil : text))
        }
        cb.on_transfer_status = { call, code, isFinal in
            SipEngine.post(.transfer(call: call, code: Int(code), isFinal: isFinal != 0))
        }
        cb.on_log = { level, msg in
            AppLog.engine(level: Int(level), SipEngine.text(msg))
        }
        return cb
    }

    // MARK: - lifecycle

    /// `audioFlags`: ivr_audio_flags (AppSettings.engineAudioFlags).
    func start(audioFlags: Int32, completion: @escaping (Int32) -> Void) {
        queue.async {
            var err: Int32 = 0
            if !self.running {
                var cb = SipEngine.makeCallbacks()
                var cfg = ivr_init_config()
                let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0"
                err = "IVRTOP Dialer/\(version) (macOS)".withCString { ua in
                    cfg.user_agent = ua
                    cfg.log_level = 3
                    cfg.max_calls = 4
                    cfg.audio_flags = audioFlags
                    return ivr_init(&cfg, &cb)
                }
                self.running = err == 0
                if err == 0 {
                    _ = ivr_set_transfer_request_handler { call, target in
                        SipEngine.post(.transferRequest(call: call, target: SipEngine.text(target)))
                    }
                }
            }
            DispatchQueue.main.async { completion(err) }
        }
    }

    /// Blocks until the engine has stopped (used when the app quits).
    func shutdownAndWait() {
        queue.sync {
            if running { _ = ivr_shutdown() }
            running = false
        }
    }

    static func errorText(_ err: Int32) -> String {
        var buf = [CChar](repeating: 0, count: 160)
        _ = ivr_strerror(err, &buf, Int32(buf.count))
        return "\(err) " + String(cString: buf)
    }

    // MARK: - accounts

    /// Adds an account. The password is copied into the engine and the temporary C copy is wiped.
    func addAccount(_ c: EngineAccountConfig, password: String, register: Bool, completion: @escaping (Int32, Int32) -> Void) {
        queue.async {
            var id: Int32 = -1
            let err: Int32 = Self.withCStrings([c.idUri, c.registrarUri, c.proxyUri, c.authUsername, c.realm, password]) { p in
                var ac = ivr_account_config()
                ac.id_uri = p[0]
                ac.registrar_uri = p[1]
                ac.proxy_uri = p[2]
                ac.auth_username = p[3]
                ac.realm = p[4]
                ac.password = p[5]
                ac.transport = Self.transportCode(c.transport)
                ac.reg_expires = Int32(c.regExpires)
                ac.keep_alive = 30
                ac.srtp = Self.srtpCode(c.srtp)
                ac.srtp_secure_signaling = c.srtpSecureSignaling ? 1 : 0
                ac.rtcp_mux = 1
                ac.mwi = 1
                ac.register_on_add = register ? 1 : 0
                return ivr_account_add(&ac, &id)
            }
            DispatchQueue.main.async { completion(err, id) }
        }
    }

    func removeAccount(_ id: Int32) { run { ivr_account_remove(id) } }

    /// One REGISTER (renew) or un-REGISTER. The engine never retries by itself: retries come only from RegistrationPolicy.
    func setRegistration(_ id: Int32, renew: Bool) { run { ivr_account_set_registration(id, renew ? 1 : 0) } }

    // MARK: - calls

    /// `headers`: "Name: value" lines for the INVITE; the engine keeps only X- headers and one P-Preferred-Identity.
    func makeCall(account: Int32, uri: String, headers: String? = nil, completion: @escaping (Int32, Int32) -> Void) {
        queue.async {
            var callId: Int32 = -1
            let err: Int32 = uri.withCString { u in
                if let headers { return headers.withCString { ivr_call_make(account, u, $0, &callId) } }
                return ivr_call_make(account, u, nil, &callId)
            }
            DispatchQueue.main.async { completion(err, callId) }
        }
    }

    /// Records the call (both sides, one WAV) to `path`; the engine closes the file when the call ends. completion gets
    /// the engine error, on the main queue.
    func startRecording(_ call: Int32, path: String, completion: @escaping (Int32) -> Void) {
        queue.async {
            let err = path.withCString { ivr_call_record_start(call, $0) }
            DispatchQueue.main.async { completion(err) }
        }
    }

    func stopRecording(_ call: Int32) { run { ivr_call_record_stop(call) } }

    /// Joins the calls' audio (a conference: each hears the others) or takes them out of it. completion gets the
    /// engine error, on the main queue.
    func conference(_ calls: [Int32], join: Bool, completion: @escaping (Int32) -> Void) {
        queue.async {
            let err = calls.withUnsafeBufferPointer { ivr_call_conference($0.baseAddress, Int32($0.count), join ? 1 : 0) }
            DispatchQueue.main.async { completion(err) }
        }
    }

    /// Blind transfer (REFER). completion gets 0 when the REFER was sent; the result arrives as `.transfer` events.
    func transfer(_ call: Int32, to uri: String, completion: @escaping (Int32) -> Void) {
        queue.async {
            let err = uri.withCString { ivr_call_transfer(call, $0) }
            DispatchQueue.main.async { completion(err) }
        }
    }

    /// Attended transfer: REFER on `call` with Refer-To the consultation call's party and Replaces of that call. The
    /// result arrives as `.transfer` events on `call`; completion gets 0 when the REFER was sent.
    func transferReplaces(_ call: Int32, consultation: Int32, completion: @escaping (Int32) -> Void) {
        queue.async {
            let err = ivr_call_transfer_replaces(call, consultation)
            DispatchQueue.main.async { completion(err) }
        }
    }

    /// 302 Moved Temporarily to `uri`, for an incoming call that was not answered (DND voicemail / forward). The call
    /// ends with a `.callState` event (DISCONNECTED, 302); completion gets the engine error, 0 when the 302 was sent.
    func redirect(_ call: Int32, to uri: String, completion: @escaping (Int32) -> Void) {
        queue.async {
            let err = uri.withCString { ivr_call_redirect(call, $0) }
            DispatchQueue.main.async { completion(err) }
        }
    }

    /// Answers a received REFER (`.transferRequest`) after the user chose. accept: the engine holds `call` and dials the
    /// target; completion gets (error, new call id), the new call reporting like makeCall's. Decline: the call goes on.
    func answerTransfer(_ call: Int32, accept: Bool, completion: @escaping (Int32, Int32) -> Void) {
        queue.async {
            var newCall: Int32 = -1
            let err = ivr_call_answer_transfer(call, accept ? 1 : 0, &newCall)
            DispatchQueue.main.async { completion(err, newCall) }
        }
    }

    // MARK: - BLF (presence)

    /// SUBSCRIBEs to an extension's presence. The engine waits for a registered account, and stops a buddy after an
    /// authentication failure until the account registers again (Fail2Ban). completion: (error, buddy id).
    func addBuddy(_ uri: String, completion: @escaping (Int32, Int32) -> Void) {
        queue.async {
            var id: Int32 = -1
            let err = uri.withCString { ivr_buddy_add($0, &id) }
            DispatchQueue.main.async { completion(err, id) }
        }
    }

    func removeBuddy(_ id: Int32) { run { ivr_buddy_remove(id) } }

    func answer(_ call: Int32) { run { ivr_call_answer(call, 200) } }
    /// code 0: the engine picks BYE / CANCEL / 603 Decline / 486 Busy as appropriate.
    func hangup(_ call: Int32, code: Int32 = 0) { run { ivr_call_hangup(call, code, nil) } }
    func setHold(_ call: Int32, _ hold: Bool) { run { ivr_call_set_hold(call, hold ? 1 : 0) } }
    func setMute(_ call: Int32, _ mute: Bool) { run { ivr_call_set_mute(call, mute ? 1 : 0) } }
    func sendDTMF(_ call: Int32, _ digits: String, mode: DtmfMode) {
        let method = mode.engineMethod   // IVR_DTMF_RFC4733 / IVR_DTMF_SIP_INFO
        run { digits.withCString { ivr_call_send_dtmf(call, $0, method) } }
    }

    // MARK: - audio devices

    /// Uses these devices for calls (new calls, and the active call now). The engine knows devices by their CoreAudio name;
    /// nil, or a name the engine does not list, means the system default. With `refresh` the audio driver re-reads the
    /// device list first (after a device was plugged in or removed; the engine skips that during a call).
    func setAudioDevices(input: String?, output: String?, refresh: Bool) {
        queue.async {
            guard self.running else { return }
            if refresh { _ = ivr_audio_refresh() }
            var capture: Int32 = -1, playback: Int32 = -2
            let count = ivr_audio_dev_count()
            var i: Int32 = 0
            while i < count {
                var d = ivr_audio_device()
                if ivr_audio_dev_info(i, &d) == 0 {
                    let name = withUnsafeBytes(of: d.name) { raw in
                        String(decoding: raw.prefix { $0 != 0 }, as: UTF8.self)
                    }
                    if capture < 0, d.input_count > 0, name == input { capture = i }
                    if playback < 0, d.output_count > 0, name == output { playback = i }
                }
                i += 1
            }
            if input != nil, capture < 0 { AppLog.info("microphone not in the engine's list, using the system default") }
            if output != nil, playback < 0 { AppLog.info("speaker not in the engine's list, using the system default") }
            let err = ivr_audio_set_devices(capture, playback)
            if err != 0 { AppLog.warning("audio devices not set: \(SipEngine.errorText(err))") }
        }
    }

    /// Echo cancellation on or off (ivr_audio_flags) for the calls that start after this; a call keeps what it started with.
    func setAudioProcessing(_ flags: Int32) {
        run { self.running ? ivr_audio_set_processing(flags, 0) : 0 }
    }

    // MARK: - microphone level and echo test

    /// The microphone level, 0...1, during a call or the echo test (0 otherwise: nothing opens the microphone to
    /// measure it). The engine keeps the value from its audio threads without a lock: safe to call from the main thread.
    func captureLevel() -> Double {
        Double(ivr_audio_capture_level()) / 255
    }

    /// Starts or stops the echo test: the microphone plays back on the call speaker. The engine refuses it while a call
    /// exists (EBUSY) and ends it when a call starts. completion gets the engine error, on the main queue.
    func echoTest(_ on: Bool, completion: @escaping (Int32) -> Void) {
        queue.async {
            let err = self.running ? ivr_audio_echo_test(on ? 1 : 0) : 0
            DispatchQueue.main.async { completion(err) }
        }
    }

    // MARK: - helpers

    private func run(_ work: @escaping () -> Int32) {
        queue.async {
            let err = work()
            if err != 0 { AppLog.warning("engine command failed: \(SipEngine.errorText(err))") }
        }
    }

    /// ivr_transport in ivrtop_sip.h: AUTO 0, UDP 1, TCP 2, TLS 3.
    private static func transportCode(_ t: SipTransport) -> Int32 {
        switch t {
        case .auto: return 0
        case .udp: return 1
        case .tcp: return 2
        case .tls: return 3
        }
    }

    /// ivr_srtp in ivrtop_sip.h: DISABLED 0, OPTIONAL 1, MANDATORY 2.
    private static func srtpCode(_ s: SrtpMode) -> Int32 {
        switch s {
        case .disabled: return 0
        case .optional: return 1
        case .mandatory: return 2
        }
    }

    /// Temporary C strings for one engine call; wiped and freed afterwards, because one of them is a password.
    private static func withCStrings<R>(_ values: [String?], _ body: ([UnsafePointer<CChar>?]) -> R) -> R {
        let owned: [UnsafeMutablePointer<CChar>?] = values.map { v in v.flatMap { strdup($0) } }
        defer {
            for p in owned {
                guard let p else { continue }
                let n = strlen(p)
                for i in 0..<n { p[i] = 0 }
                free(p)
            }
        }
        return body(owned.map { $0.map { UnsafePointer($0) } })
    }
}
