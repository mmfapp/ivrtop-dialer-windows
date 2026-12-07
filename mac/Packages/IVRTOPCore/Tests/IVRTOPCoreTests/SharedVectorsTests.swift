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
}
