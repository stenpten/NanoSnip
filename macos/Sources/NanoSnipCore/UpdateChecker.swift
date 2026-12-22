import Foundation
import CryptoKit

public struct SemanticVersion: Comparable, Sendable {
    private let core: [Substring]
    private let prerelease: [Substring]

    private static func numeric(_ part: Substring) -> Bool {
        !part.isEmpty && part.utf8.allSatisfy { (48...57).contains($0) }
    }

    private static func validNumber(_ part: Substring) -> Bool {
        numeric(part) && (part.count == 1 || part.first != "0")
    }

    private static func validIdentifier(_ part: Substring) -> Bool {
        !part.isEmpty && part.allSatisfy { $0.isASCII && ($0.isLetter || $0.isNumber || $0 == "-") }
    }

    public init?(_ tag: String) {
        let raw = tag.dropFirst(tag.hasPrefix("v") ? 1 : 0)
        let build = raw.split(separator: "+", maxSplits: 1, omittingEmptySubsequences: false)
        guard let version = build.first else { return nil }
        if build.count == 2 {
            let metadata = build[1].split(separator: ".", omittingEmptySubsequences: false)
            guard !metadata.isEmpty, metadata.allSatisfy(Self.validIdentifier) else { return nil }
        }
        let parts = version.split(separator: "-", maxSplits: 1, omittingEmptySubsequences: false)
        guard let base = parts.first else { return nil }
        let core = base.split(separator: ".", omittingEmptySubsequences: false)
        guard core.count == 3, core.allSatisfy(Self.validNumber) else { return nil }
        self.core = core
        if parts.count == 2 {
            let prerelease = parts[1].split(separator: ".", omittingEmptySubsequences: false)
            guard !prerelease.isEmpty, prerelease.allSatisfy(Self.validIdentifier),
                  prerelease.allSatisfy({ !Self.numeric($0) || Self.validNumber($0) }) else { return nil }
            self.prerelease = prerelease
        } else {
            prerelease = []
        }
    }

    // ASCII decimal strings without leading zeroes can be ordered without integer overflow.
    private static func less(_ a: Substring, _ b: Substring) -> Bool {
        let an = numeric(a), bn = numeric(b)
        if an != bn { return an }
        if an && a.count != b.count { return a.count < b.count }
        return a < b
    }

    public static func < (lhs: Self, rhs: Self) -> Bool {
        for (a, b) in zip(lhs.core, rhs.core) where a != b { return less(a, b) }
        if lhs.prerelease.isEmpty != rhs.prerelease.isEmpty { return rhs.prerelease.isEmpty }
        for (a, b) in zip(lhs.prerelease, rhs.prerelease) where a != b { return less(a, b) }
        return lhs.prerelease.count < rhs.prerelease.count
    }
}

public enum UpdateChecker {
    public struct Release: Sendable {
        public let version: String
        public let page: URL
        public let body: String
    }

    private struct Response: Decodable {
        let tagName: String
        let htmlURL: String
        let body: String?

        enum CodingKeys: String, CodingKey {
            case tagName = "tag_name", htmlURL = "html_url", body
        }
    }

    public enum Failure: Error { case invalidRelease }

    public static func available(_ data: Data, current: String) throws -> Release? {
        let response = try JSONDecoder().decode(Response.self, from: data)
        let tag = response.tagName
        guard let latest = SemanticVersion(tag), let local = SemanticVersion(current),
              response.htmlURL == "https://github.com/stenpten/NanoSnip/releases/tag/\(tag)",
              let page = URL(string: response.htmlURL) else { throw Failure.invalidRelease }
        guard local < latest else { return nil }
        let version = tag.hasPrefix("v") ? String(tag.dropFirst()) : tag
        return Release(version: version, page: page, body: response.body ?? "")
    }

    public static func available(redirectLocation: String, current: String) throws -> Release? {
        let prefix = "https://github.com/stenpten/NanoSnip/releases/tag/"
        guard redirectLocation.hasPrefix(prefix) else { throw Failure.invalidRelease }
        let tag = String(redirectLocation.dropFirst(prefix.count))
        guard !tag.isEmpty, !tag.contains("/"), !tag.contains("?"), !tag.contains("#"),
              let latest = SemanticVersion(tag), let local = SemanticVersion(current),
              let page = URL(string: redirectLocation) else { throw Failure.invalidRelease }
        guard local < latest else { return nil }
        let version = tag.hasPrefix("v") ? String(tag.dropFirst()) : tag
        return Release(version: version, page: page, body: "")
    }

    public static func checksum(in manifest: String, filename: String) -> String? {
        var result: String?
        let text = manifest.dropFirst(manifest.hasPrefix("\u{FEFF}") ? 1 : 0)
        for line in text.split(whereSeparator: { $0.isNewline }) {
            let fields = line.split(whereSeparator: { $0.isWhitespace })
            guard fields.count >= 2, fields[1] == filename || fields[1] == "*" + filename else { continue }
            guard result == nil, fields.count == 2, fields[0].utf8.count == 64,
                  fields[0].allSatisfy({ $0.isASCII && $0.isHexDigit }) else { return nil }
            result = fields[0].lowercased()
        }
        return result
    }

    public static func verify(_ data: Data, filename: String, manifest: String) -> Bool {
        guard let expected = checksum(in: manifest, filename: filename) else { return false }
        return SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined() == expected
    }
}
