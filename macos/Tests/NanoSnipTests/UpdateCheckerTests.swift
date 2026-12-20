import Foundation
import XCTest
import NanoSnipCore

final class UpdateCheckerTests: XCTestCase {
    func testSemVer() throws {
        let values = ["1.1.0", "1.2.0-alpha", "1.2.0-alpha.1", "1.2.0-alpha.beta",
                      "1.2.0-beta", "1.2.0-beta.2", "1.2.0-beta.11", "1.2.0-rc.1",
                      "v1.2.0", "1.10.0", "999999999999999999999.0.0"]
        let versions = try values.map { try XCTUnwrap(SemanticVersion($0)) }
        for (a, b) in zip(versions, versions.dropFirst()) {
            XCTAssertLessThan(a, b)
        }
        XCTAssertEqual(SemanticVersion("v1.2.0+build.01"), SemanticVersion("1.2.0"))
        for invalid in ["", "1", "v1.2", "1.01.0", "1.2.3.4", "1.2.3-", "1.2.3-00",
                        "1.2.3-a..b", "1.2.3+", "1.2.3+a+b", "1.2.3-β", "1.2.3\n"] {
            XCTAssertNil(SemanticVersion(invalid), invalid)
        }
    }

    func testRelease() throws {
        let url = "https://github.com/stenpten/NanoSnip/releases/tag/v1.2.0"
        let data = Data("""
        {"tag_name":"v1.2.0","html_url":"\(url)","body":"Release notes","assets":[]}
        """.utf8)
        let release = try XCTUnwrap(UpdateChecker.available(data, current: "1.2.0-rc.1"))
        XCTAssertEqual(release.page.absoluteString, url)
        XCTAssertEqual(release.version, "1.2.0")
        XCTAssertEqual(release.body, "Release notes")
        XCTAssertNil(try UpdateChecker.available(data, current: "v1.2.0+local"))
        XCTAssertNil(try UpdateChecker.available(data, current: "1.3.0"))
        XCTAssertThrowsError(try UpdateChecker.available(data, current: "bad"))
        let foreign = Data(#"{"tag_name":"v1.3.0","html_url":"https://example.org/"}"#.utf8)
        XCTAssertThrowsError(try UpdateChecker.available(foreign, current: "1.2.0"))
        XCTAssertThrowsError(try UpdateChecker.available(Data(), current: "1.2.0"))
    }

    func testSHA256() {
        let name = "NanoSnip-macos.zip"
        let digest = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        let line = "\(digest.uppercased()) *\(name)\r\n"
        let manifest = "\u{FEFF}\(digest)  other.zip\n" + line
        XCTAssertEqual(UpdateChecker.checksum(in: manifest, filename: name), digest)
        XCTAssertTrue(UpdateChecker.verify(Data("abc".utf8), filename: name, manifest: manifest))
        XCTAssertFalse(UpdateChecker.verify(Data("abcd".utf8), filename: name, manifest: manifest))
        XCTAssertNil(UpdateChecker.checksum(in: line + line, filename: name))
        XCTAssertNil(UpdateChecker.checksum(in: line, filename: "macos.zip"))
        XCTAssertNil(UpdateChecker.checksum(in: "abc  \(name)", filename: name))
        XCTAssertNil(UpdateChecker.checksum(in: String(repeating: "Z", count: 64) + "  " + name, filename: name))
    }

    func testOldSettingsStayOffline() throws {
        XCTAssertFalse(Settings().checkUpdatesOnStartup)
        var original = Settings()
        original.shortcut = Shortcut.presets[1]
        original.format = .jpg
        original.directory = URL(fileURLWithPath: "/tmp")
        let encoded = try JSONEncoder().encode(original)
        var old = try XCTUnwrap(JSONSerialization.jsonObject(with: encoded) as? [String: Any])
        old.removeValue(forKey: "checkUpdatesOnStartup")
        let migrated = try JSONDecoder().decode(Settings.self, from: JSONSerialization.data(withJSONObject: old))
        XCTAssertEqual(migrated, original)
        original.checkUpdatesOnStartup = true
        XCTAssertEqual(try JSONDecoder().decode(Settings.self, from: JSONEncoder().encode(original)), original)
    }
}
