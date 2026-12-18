import XCTest
@testable import IVRTOPCore

/// Runs contracts/test-vectors/*.json: the same files the Windows tests (SharedVectorsTests.cs) run, so both apps read
/// links, numbers and log redaction the same way. All mismatches of a file are reported together.
final class SharedVectorsTests: XCTestCase {
    private static let vectorsDir: URL = {
        var dir = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        while dir.pathComponents.count > 1 {
            let candidate = dir.appendingPathComponent("contracts").appendingPathComponent("test-vectors")
            if FileManager.default.fileExists(atPath: candidate.path) { return candidate }
            dir.deleteLastPathComponent()
        }
        fatalError("contracts/test-vectors not found above \(#filePath)")
    }()

    private func load(_ name: String) throws -> [String: Any] {
        let data = try Data(contentsOf: Self.vectorsDir.appendingPathComponent(name))
        return try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
    }

    private func cases(_ root: [String: Any], _ key: String) throws -> [[String: Any]] {
        try XCTUnwrap(root[key] as? [[String: Any]], "missing \(key)")
    }

    private func check<T: Equatable>(_ failures: inout [String], _ what: String, _ expected: T?, _ actual: T?) {
        if expected != actual {
            failures.append("\(what): expected <\(expected.map { "\($0)" } ?? "nil")> got <\(actual.map { "\($0)" } ?? "nil")>")
        }
    }

    func testSetupLinks() throws {
        var failures: [String] = []
        for c in try cases(load("setup-links.json"), "cases") {
            let text = c["text"] as? String
            let tag = "[\(text ?? "nil")]"
            let result = SetupLink.parseText(text)
            if let expectedError = c["error"] as? String {
                switch result {
                case .success: failures.append("\(tag) expected error \(expectedError), parsed OK")
                case .failure(let e): check(&failures, "\(tag) error", expectedError, e.code)
                }
                continue
            }
            guard case .success(let list) = result else {
                if case .failure(let e) = result { failures.append("\(tag) failed: \(e.code)") }
                continue
            }
            let expected = try XCTUnwrap(c["accounts"] as? [[String: Any]])
            check(&failures, "\(tag) count", expected.count, list.count)
            for (i, (e, a)) in zip(expected, list).enumerated() {
                let p = "\(tag) #\(i + 1)"
                check(&failures, p + " domain", e["domain"] as? String, a.domain)
                check(&failures, p + " user", e["user"] as? String, a.username)
                check(&failures, p + " pass", e["pass"] as? String, a.password)
                check(&failures, p + " auth", e["auth"] as? String, a.authUsername)
                check(&failures, p + " name", e["name"] as? String, a.displayName)
                check(&failures, p + " transport", (e["transport"] as? String) ?? "auto", a.transport.rawValue)
                check(&failures, p + " port", e["port"] as? Int, a.port)
                check(&failures, p + " proxy", e["proxy"] as? String, a.outboundProxy)
            }
        }
        XCTAssertTrue(failures.isEmpty, "\n" + failures.joined(separator: "\n"))
    }

    func testActivation() throws {
        var failures: [String] = []
        for c in try cases(load("activation.json"), "cases") {
            let uri = c["uri"] as? String
            let r = ActivationParser.fromURI(uri)
            let tag = "[\(uri ?? "nil")]"
            check(&failures, "\(tag) kind", c["kind"] as? String, r.kind.rawValue)
            if let number = c["number"] as? String { check(&failures, "\(tag) number", number, r.get("number")) }
            if let reason = c["reason"] as? String { check(&failures, "\(tag) reason", reason, r.get("reason")) }
        }
        XCTAssertTrue(failures.isEmpty, "\n" + failures.joined(separator: "\n"))
    }

    func testPhoneNumbers() throws {
        var failures: [String] = []
        let root = try load("phone-numbers.json")
        for c in try cases(root, "parse") {
            let input = c["input"] as? String
            let t = PhoneNumberNormalizer.parse(input)
            let tag = "parse [\(input ?? "nil")]"
            check(&failures, "\(tag) kind", c["kind"] as? String, t.kind.rawValue)
            check(&failures, "\(tag) value", c["value"] as? String, t.value)
        }
        for c in try cases(root, "matchKey") {
            let input = c["input"] as? String
            check(&failures, "matchKey [\(input ?? "nil")]", c["value"] as? String, PhoneNumberNormalizer.toMatchKey(input))
        }
        for c in try cases(root, "dialFormat") {
            let input = try XCTUnwrap(c["input"] as? String)
            let format = try XCTUnwrap(DialNumberFormat(rawValue: try XCTUnwrap(c["format"] as? String)))
            check(&failures, "dialFormat [\(input)] \(format)", c["value"] as? String, PhoneNumberNormalizer.applyDialFormat(input, format))
        }
        for c in try cases(root, "display") {
            let input = try XCTUnwrap(c["input"] as? String)
            check(&failures, "display [\(input)]", c["value"] as? String, PhoneNumberNormalizer.formatForDisplay(input))
        }
        XCTAssertTrue(failures.isEmpty, "\n" + failures.joined(separator: "\n"))
    }

    func testMessageAccount() throws {
        var failures: [String] = []
        for c in try cases(load("message-account.json"), "cases") {
            let header = c["header"] as? String
            check(&failures, "[\(header ?? "nil")] own \(c["own"] as? String ?? "nil")", c["number"] as? String,
                  MessageAccount.voicemailNumber(header, ownUser: c["own"] as? String))
        }
        XCTAssertTrue(failures.isEmpty, "\n" + failures.joined(separator: "\n"))
    }

    func testRedaction() throws {
        var failures: [String] = []
        for c in try cases(load("redaction.json"), "cases") {
            let input = try XCTUnwrap(c["input"] as? String)
            let r = LogRedactor.redact(input)
            if !r.contains("[REDACTED]") { failures.append("[\(input)] nothing redacted") }
            for secret in (c["secrets"] as? [String]) ?? [] where r.contains(secret) {
                failures.append("[\(input)] still contains \(secret): \(r)")
            }
        }
        XCTAssertTrue(failures.isEmpty, "\n" + failures.joined(separator: "\n"))
    }

    func testIncomingPolicy() throws {
        var failures: [String] = []
        let iso = ISO8601DateFormatter()
        func time(_ s: String) throws -> Date { try XCTUnwrap(iso.date(from: s), "bad time \(s)") }
        for c in try cases(load("incoming-policy.json"), "cases") {
            let name = (c["name"] as? String) ?? "?"
            let account = (c["account"] as? [String: Any]) ?? [:]
            var dnd = DndSettings()
            if let d = c["dnd"] as? [String: Any] {
                dnd.manualOn = (d["manualOn"] as? Bool) ?? false
                if let u = d["until"] as? String { dnd.until = try time(u) }
                if let a = d["action"] as? String { dnd.action = try XCTUnwrap(DndAction(rawValue: a), "action \(a)") }
                dnd.forwardTo = d["forwardTo"] as? String
                dnd.allowFavorites = (d["allowFavorites"] as? Bool) ?? true
                dnd.repeatCallerMinutes = (d["repeatCallerMinutes"] as? Int) ?? 0
                if let s = d["schedule"] as? [String: Any] {
                    dnd.schedule.enabled = (s["enabled"] as? Bool) ?? false
                    for w in (s["windows"] as? [[String: Any]]) ?? [] {
                        let day = try XCTUnwrap(Weekday(rawValue: (w["day"] as? String) ?? ""), "[\(name)] day")
                        let from = try XCTUnwrap(DndWindow.parseTime((w["from"] as? String) ?? ""), "[\(name)] from")
                        let to = try XCTUnwrap(DndWindow.parseTime((w["to"] as? String) ?? ""), "[\(name)] to")
                        dnd.schedule.windows.append(DndWindow(day: day, from: from, to: to))
                    }
                }
            }
            let rules = try ((c["rules"] as? [[String: Any]]) ?? []).map { r in
                BlockRule(kind: try XCTUnwrap(BlockRuleKind(rawValue: (r["kind"] as? String) ?? ""), "[\(name)] kind"),
                          pattern: (r["pattern"] as? String) ?? "", isAllow: (r["allow"] as? Bool) ?? false)
            }
            let mode = try (c["blockMode"] as? String).map { try XCTUnwrap(BlockListMode(rawValue: $0), "[\(name)] mode") }
            let tz = try XCTUnwrap(TimeZone(secondsFromGMT: ((c["tzOffsetMinutes"] as? Int) ?? 120) * 60))
            let ctx = IncomingContext(
                acceptIncoming: (account["acceptIncoming"] as? Bool) ?? true, accountDnd: (account["dnd"] as? Bool) ?? false,
                voicemailNumber: account["voicemail"] as? String, callerNumber: (c["number"] as? String) ?? "",
                callerIsAnonymous: (c["anonymous"] as? Bool) ?? false, callerIsFavorite: (c["favorite"] as? Bool) ?? false,
                activeCallCount: (c["activeCalls"] as? Int) ?? 0, callWaitingEnabled: (c["callWaiting"] as? Bool) ?? true,
                now: try time((c["now"] as? String) ?? "2026-12-07T12:00:00+02:00"), timeZone: tz,
                recentCallsFromSameNumber: try ((c["recent"] as? [String]) ?? []).map(time))
            let d = IncomingCallPolicy.decide(ctx, dnd: dnd, blockMode: mode ?? .blockList,
                                              blockAnonymous: (c["blockAnonymous"] as? Bool) ?? false, rules: rules)
            let e = try XCTUnwrap(c["expect"] as? [String: Any])
            check(&failures, "[\(name)] kind", e["kind"] as? String, d.kind.rawValue)
            check(&failures, "[\(name)] reason", e["reason"] as? String, d.reason)
            check(&failures, "[\(name)] target", e["target"] as? String, d.target)
        }
        XCTAssertTrue(failures.isEmpty, "\n" + failures.joined(separator: "\n"))
    }

    func testT9() throws {
        let v = try load("t9.json")
        var failures: [String] = []
        for c in try cases(v, "encode") {
            let text = try XCTUnwrap(c["text"] as? String)
            check(&failures, "encode [\(text)]", c["t9"] as? String, T9.encode(text))
        }
        for c in try cases(v, "matches") {
            let name = try XCTUnwrap(c["name"] as? String), digits = try XCTUnwrap(c["digits"] as? String)
            check(&failures, "matches [\(name)] [\(digits)]", c["match"] as? Bool, T9.matches(T9.encode(name), digits))
        }
        XCTAssertTrue(failures.isEmpty, "\n" + failures.joined(separator: "\n"))
    }

    // MARK: - contact import / export

    /// A contact as the vectors write it: only the fields both apps have.
    private func describe(_ c: Contact) -> String {
        "\(c.firstName)|\(c.lastName)|\(c.company ?? "∅")|\(c.email ?? "∅")|\(c.notes ?? "∅")|\(c.isFavorite ? 1 : 0)|"
            + c.phones.map { "\($0.label.rawValue)=\($0.number)" }.joined(separator: ";")
    }

    private func vectorContact(_ e: [String: Any]) throws -> Contact {
        let phones = try ((e["phones"] as? [[String: Any]]) ?? []).map { p in
            ContactPhone(number: try XCTUnwrap(p["number"] as? String),
                         label: try XCTUnwrap(PhoneLabel(rawValue: (p["label"] as? String) ?? ""), "label"))
        }
        return Contact(firstName: (e["first"] as? String) ?? "", lastName: (e["last"] as? String) ?? "",
                       company: e["company"] as? String, email: e["email"] as? String, notes: e["notes"] as? String,
                       isFavorite: (e["favorite"] as? Bool) ?? false, phones: phones)
    }

    /// Control characters made visible in failure messages.
    private func show(_ s: String) -> String {
        s.unicodeScalars.map { u -> String in
            switch u {
            case "\r": return "\\r"
            case "\n": return "\\n"
            case "\t": return "\\t"
            default: return String(u)
            }
        }.joined()
    }

    func testInterchange() throws {
        let v = try load("interchange.json")
        var failures: [String] = []

        for c in try cases(v, "csvEscape") {
            let input = try XCTUnwrap(c["input"] as? String)
            check(&failures, "csvEscape [\(show(input))]", show(try XCTUnwrap(c["output"] as? String)),
                  show(ContactInterchange.csvEscape(input)))
        }

        for c in try cases(v, "parseCsv") {
            let text = try XCTUnwrap(c["text"] as? String)
            let expected = try XCTUnwrap(c["rows"] as? [[String]])
                .map { $0.map { "[" + show($0) + "]" }.joined(separator: ",") }.joined(separator: " | ")
            let actual = ContactInterchange.parseCsv(text)
                .map { $0.map { "[" + show($0) + "]" }.joined(separator: ",") }.joined(separator: " | ")
            check(&failures, "parseCsv [\(show(text))]", expected, actual)
        }

        for (section, csv) in [("importCsv", true), ("importVcf", false)] {
            for c in try cases(v, section) {
                let name = (c["name"] as? String) ?? "?"
                let data = Data(try XCTUnwrap(c["text"] as? String).utf8)
                let list = csv ? ContactInterchange.importCsv(data) : ContactInterchange.importVcf(data)
                let expected = try XCTUnwrap(c["contacts"] as? [[String: Any]]).map(vectorContact).map(describe)
                check(&failures, "\(section) [\(name)] count", expected.count, list.count)
                for (i, (e, a)) in zip(expected, list).enumerated() {
                    check(&failures, "\(section) [\(name)] #\(i)", show(e), show(describe(a)))
                }
            }
        }

        for (section, csv) in [("exportCsv", true), ("exportVcf", false)] {
            for c in try cases(v, section) {
                let name = (c["name"] as? String) ?? "?"
                let contacts = try XCTUnwrap(c["contacts"] as? [[String: Any]]).map(vectorContact)
                let data = csv ? ContactInterchange.exportCsv(contacts) : ContactInterchange.exportVcf(contacts)
                let bom = data.starts(with: [0xEF, 0xBB, 0xBF])
                check(&failures, "\(section) [\(name)] BOM", csv, bom)
                let text = String(decoding: bom ? data.dropFirst(3) : data, as: UTF8.self)
                check(&failures, "\(section) [\(name)] text", show(try XCTUnwrap(c["text"] as? String)), show(text))
            }
        }

        XCTAssertTrue(failures.isEmpty, "\n" + failures.joined(separator: "\n"))
    }

    func testCallerId() throws {
        var failures: [String] = []
        let v = try load("caller-id.json")
        check(&failures, "maxNumbers", v["maxNumbers"] as? Int, CallerIdRules.maxNumbers)
        for c in try cases(v, "normalize") {
            let input = c["input"] as? String
            check(&failures, "normalize [\(input ?? "nil")]", c["expected"] as? String, CallerIdRules.normalize(input))
        }
        for c in try cases(v, "parseList") {
            let input = c["input"] as? String ?? ""
            let r = CallerIdRules.parseList(input)
            check(&failures, "parseList [\(input)] numbers", (c["numbers"] as? [String])?.joined(separator: "|"), r.numbers.joined(separator: "|"))
            check(&failures, "parseList [\(input)] invalid", (c["invalid"] as? [String])?.joined(separator: "|"), r.invalid.joined(separator: "|"))
        }
        for c in try cases(v, "preferredIdentity") {
            var a = SipAccount(displayName: "x", username: "101", domain: c["domain"] as? String ?? "")
            a.allowedCallerIds = c["allowed"] as? [String]
            a.outgoingCallerId = c["chosen"] as? String
            check(&failures, "preferredIdentity \(a.domain) \(a.outgoingCallerId ?? "nil")", c["expected"] as? String,
                  CallerIdRules.preferredIdentity(a))
        }
        XCTAssertTrue(failures.isEmpty, "\n" + failures.joined(separator: "\n"))
    }

    func testContactPhoto() throws {
        var failures: [String] = []
        let v = try load("contact-photo.json")
        check(&failures, "size", v["size"] as? Int, ContactPhotoRules.size)
        check(&failures, "maxFileBytes", (v["maxFileBytes"] as? NSNumber)?.int64Value, ContactPhotoRules.maxFileBytes)
        check(&failures, "maxPixels", (v["maxPixels"] as? NSNumber)?.int64Value, ContactPhotoRules.maxPixels)
        check(&failures, "maxAspect", v["maxAspect"] as? Int, ContactPhotoRules.maxAspect)
        for c in try cases(v, "scaledSize") {
            let w = c["width"] as? Int ?? 0, h = c["height"] as? Int ?? 0
            let s = ContactPhotoRules.scaledSize(width: w, height: h)
            check(&failures, "scaledSize \(w)x\(h)", "\(c["expectedWidth"] as? Int ?? -1)x\(c["expectedHeight"] as? Int ?? -1)",
                  s.map { "\($0.width)x\($0.height)" })
        }
        for c in try cases(v, "acceptable") {
            let w = c["width"] as? Int ?? 0, h = c["height"] as? Int ?? 0
            check(&failures, "acceptable \(w)x\(h)", c["expected"] as? Bool, ContactPhotoRules.isAcceptable(width: w, height: h))
        }
        for c in try cases(v, "centerSquare") {
            let w = c["width"] as? Int ?? 0, h = c["height"] as? Int ?? 0
            let s = ContactPhotoRules.centerSquare(width: w, height: h)
            check(&failures, "centerSquare \(w)x\(h)", "\(c["x"] as? Int ?? -1),\(c["y"] as? Int ?? -1),\(c["side"] as? Int ?? -1)",
                  s.map { "\($0.x),\($0.y),\($0.side)" })
        }
        for c in try cases(v, "storedName") {
            let name = c["name"] as? String
            check(&failures, "storedName [\(name ?? "nil")]", c["expected"] as? Bool, ContactPhotoRules.isStoredFileName(name))
        }
        XCTAssertNil(ContactPhotoRules.scaledSize(width: 0, height: 10))
        XCTAssertNil(ContactPhotoRules.centerSquare(width: 10, height: 0))
        XCTAssertTrue(failures.isEmpty, "\n" + failures.joined(separator: "\n"))
    }
}
