import XCTest
@testable import IVRTOPCore

final class AccountEditTests: XCTestCase {
    private let account = SipAccount(displayName: "Office", phoneNumber: "0501234567", username: "101", domain: "pbx.example.com")

    func testRoundTripKeepsValues() throws {
        var e = AccountEdit(account)
        XCTAssertEqual(e.voicemailNumber, "")
        e.voicemailNumber = " *97 "
        e.dialFormat = .israeliLocal
        let a = try e.applied(to: account).get()
        XCTAssertEqual(a.voicemailNumber, "*97")
        XCTAssertEqual(a.dialFormat, .israeliLocal)
        XCTAssertEqual(a.displayName, "Office")
        XCTAssertEqual(AccountEdit(a).voicemailNumber, "*97")
        XCTAssertEqual(a.id, account.id)
    }

    func testNumbersAreNormalizedAndEmptyMeansNone() throws {
        var e = AccountEdit(account)
        e.phoneNumber = "050-123 4567"
        e.voicemailNumber = "   "
        let a = try e.applied(to: account).get()
        XCTAssertEqual(a.phoneNumber, "0501234567")
        XCTAssertNil(a.voicemailNumber)
    }

    func testInvalidNumbersAreRejected() {
        var e = AccountEdit(account)
        e.voicemailNumber = "voicemail"
        XCTAssertEqual(try? e.applied(to: account).get(), nil)
        if case .failure(let p) = e.applied(to: account) { XCTAssertEqual(p, .invalidVoicemail) } else { XCTFail() }
        e.voicemailNumber = "*97"
        e.phoneNumber = "abc"
        if case .failure(let p) = e.applied(to: account) { XCTAssertEqual(p, .invalidPhoneNumber) } else { XCTFail() }
    }

    func testNameIsCleanedAndLimited() throws {
        var e = AccountEdit(account)
        e.displayName = "  \u{200F}Sales\n line\u{0007}  "
        XCTAssertEqual(try e.applied(to: account).get().displayName, "Sales line")
        e.displayName = String(repeating: "x", count: 100)
        XCTAssertEqual(try e.applied(to: account).get().displayName.count, AccountEdit.maxNameLength)
        e.displayName = " "
        XCTAssertEqual(try e.applied(to: account).get().displayName, "101@pbx.example.com")
    }

    func testSetupLinkUpdateKeepsLocalFields() throws {
        var existing = account
        existing.voicemailNumber = "*97"
        existing.dialFormat = .e164
        existing.displayName = "My line"
        existing.dtmfMode = .sipInfo
        let fromLink = SetupLink.toAccount(try SetupLink.parseText("user=101&pass=x&domain=pbx.example.com").get()[0])
        let merged = AccountEdit.keepingLocalFields(fromLink, existing: existing, linkHasName: false)
        XCTAssertEqual(merged.voicemailNumber, "*97")
        XCTAssertEqual(merged.dialFormat, .e164)
        XCTAssertEqual(merged.displayName, "My line")
        XCTAssertEqual(merged.phoneNumber, "0501234567")
        XCTAssertEqual(merged.dtmfMode, .sipInfo)
        let named = AccountEdit.keepingLocalFields(fromLink, existing: existing, linkHasName: true)
        XCTAssertEqual(named.displayName, fromLink.displayName)
    }

    func testOldSettingsFileWithoutVoicemailDecodes() throws {
        let json = #"{"id":"6F9619FF-8B86-D011-B42D-00C04FC964FF","displayName":"A","phoneNumber":"","username":"1","domain":"d","transport":"udp","srtp":"disabled","isEnabled":true,"dialFormat":"AsTyped"}"#
        let a = try JSONDecoder().decode(SipAccount.self, from: Data(json.utf8))
        XCTAssertNil(a.voicemailNumber)
        XCTAssertEqual(a.dtmfMode, .rfc4733)
    }

    func testDtmfModeIsEditedAndStored() throws {
        XCTAssertEqual(account.dtmfMode, .rfc4733)
        XCTAssertEqual(account.dtmfMode.engineMethod, 0)
        var e = AccountEdit(account)
        e.dtmfMode = .sipInfo
        let a = try e.applied(to: account).get()
        XCTAssertEqual(a.dtmfMode, .sipInfo)
        XCTAssertEqual(a.dtmfMode.engineMethod, 1)
        XCTAssertEqual(AccountEdit(a).dtmfMode, .sipInfo)
        let back = try JSONDecoder().decode(SipAccount.self, from: JSONEncoder().encode(a))
        XCTAssertEqual(back.dtmfMode, .sipInfo)
    }

    func testUnknownDtmfModeReadsAsRfc4733() throws {
        // "Auto" exists on Windows (it sends RFC 4733 there too); an unknown one must not lose the account.
        for raw in ["Auto", "", "sipinfo", "inband"] {
            let json = #"{"id":"6F9619FF-8B86-D011-B42D-00C04FC964FF","displayName":"A","phoneNumber":"","username":"1","domain":"d","transport":"udp","srtp":"disabled","isEnabled":true,"dialFormat":"AsTyped","dtmf":"\#(raw)"}"#
            let a = try JSONDecoder().decode(SipAccount.self, from: Data(json.utf8))
            XCTAssertEqual(a.dtmfMode, .rfc4733, raw)
        }
        let json = #"{"id":"6F9619FF-8B86-D011-B42D-00C04FC964FF","displayName":"A","phoneNumber":"","username":"1","domain":"d","transport":"udp","srtp":"disabled","isEnabled":true,"dialFormat":"AsTyped","dtmf":"SipInfo"}"#
        XCTAssertEqual(try JSONDecoder().decode(SipAccount.self, from: Data(json.utf8)).dtmfMode, .sipInfo)
    }

    func testInBandDtmfLikeWindows() throws {
        // Windows' DtmfMode.InBand = "InBand", engine method IVR_DTMF_INBAND = 2
        let json = #"{"id":"6F9619FF-8B86-D011-B42D-00C04FC964FF","displayName":"A","phoneNumber":"","username":"1","domain":"d","transport":"udp","srtp":"disabled","isEnabled":true,"dialFormat":"AsTyped","dtmf":"InBand"}"#
        let a = try JSONDecoder().decode(SipAccount.self, from: Data(json.utf8))
        XCTAssertEqual(a.dtmfMode, .inBand)
        XCTAssertEqual(a.dtmfMode.engineMethod, 2)
        let back = try JSONDecoder().decode(SipAccount.self, from: JSONEncoder().encode(a))
        XCTAssertEqual(back.dtmfMode, .inBand)
    }

    func testCallerIdsAreParsedAndTheChoiceFollowsTheList() throws {
        var e = AccountEdit(account)
        XCTAssertEqual(e.callerIds, "")
        e.callerIds = "03-555-1234, 0722223333; 035551234"
        var a = try e.applied(to: account).get()
        XCTAssertEqual(a.allowedCallerIds, ["035551234", "0722223333"])
        XCTAssertEqual(AccountEdit(a).callerIds, "035551234, 0722223333")
        a.outgoingCallerId = "0722223333"
        XCTAssertEqual(CallerIdRules.preferredIdentity(a), "<sip:0722223333@pbx.example.com>")

        var e2 = AccountEdit(a)
        e2.callerIds = "035551234"   // the chosen number removed: back to the PBX's own
        let b = try e2.applied(to: a).get()
        XCTAssertNil(b.outgoingCallerId)
        XCTAssertNil(CallerIdRules.preferredIdentity(b))

        var e3 = AccountEdit(a)
        e3.callerIds = ""
        XCTAssertNil(try e3.applied(to: a).get().allowedCallerIds)
    }

    func testInvalidCallerIdIsRejected() {
        var e = AccountEdit(account)
        e.callerIds = "035551234, *97"
        XCTAssertEqual(try? e.applied(to: account).get(), nil)
        if case .failure(let p) = e.applied(to: account) { XCTAssertEqual(p, .invalidCallerId) } else { XCTFail("accepted") }
    }

    func testSetupLinkKeepsTheCallerIdChoice() {
        var existing = account
        existing.allowedCallerIds = ["035551234"]
        existing.outgoingCallerId = "035551234"
        let fromLink = SipAccount(displayName: "", username: "101", domain: "pbx.example.com")
        let a = AccountEdit.keepingLocalFields(fromLink, existing: existing, linkHasName: false)
        XCTAssertEqual(a.allowedCallerIds, ["035551234"])
        XCTAssertEqual(a.outgoingCallerId, "035551234")
    }

    func testOlderSavedAccountsDecodeWithoutCallerIds() throws {
        let json = #"{"id":"6F9619FF-8B86-D011-B42D-00C04FC964FF","displayName":"x","phoneNumber":"","username":"101","domain":"d","transport":"auto","srtp":"disabled","isEnabled":true,"dialFormat":"AsTyped"}"#
        let a = try JSONDecoder().decode(SipAccount.self, from: Data(json.utf8))
        XCTAssertNil(a.allowedCallerIds)
        XCTAssertNil(CallerIdRules.preferredIdentity(a))
    }
}
