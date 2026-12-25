import CoreGraphics
import Foundation
import ImageIO
import NanoSnipCore
import UniformTypeIdentifiers
import XCTest

final class CaptureTests: XCTestCase {
    func testLegacyPreferencesAndExplicitOverrides() throws {
        let legacy = Data(#"{"shortcut":{"key":0,"modifiers":768},"format":"jpg","checkUpdatesOnStartup":true}"#.utf8)
        var settings = try JSONDecoder().decode(Settings.self, from: legacy)
        XCTAssertEqual(settings.shortcut, Shortcut.presets[0])
        XCTAssertEqual(settings.format, .jpg)
        XCTAssertTrue(settings.checkUpdatesOnStartup)
        XCTAssertFalse(settings.autoSaveCapture)
        XCTAssertTrue(settings.suppressInFullscreen)
        XCTAssertEqual(settings.resolvedDirectory, FileManager.default.urls(for: .picturesDirectory, in: .userDomainMask).first)

        settings.autoSaveCapture = true
        settings.suppressInFullscreen = false
        settings.directory = URL(fileURLWithPath: "/tmp/截图 目录", isDirectory: true)
        let bytes = try JSONEncoder().encode(settings)
        let decoded = try JSONDecoder().decode(Settings.self, from: bytes)
        XCTAssertEqual(decoded, settings)
        XCTAssertEqual(decoded.resolvedDirectory, settings.directory)
    }

    func testLocalFilenameAndFirstFreeSuffix() throws {
        let directory = FileManager.default.temporaryDirectory
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = .current
        let now = try XCTUnwrap(calendar.date(from: DateComponents(year: 2026, month: 2, day: 3,
                                                                   hour: 14, minute: 5, second: 9)))
        let stem = "NanoSnip_20260203_140509"
        for format in [SaveFormat.png, .jpg] {
            var names: [String] = []
            let result = Settings.makeAutoSaveURL(in: directory, format: format, now: now) {
                names.append($0.lastPathComponent)
                return names.count <= 2
            }
            XCTAssertEqual(names, ["", "-1", "-2"].map { stem + $0 + "." + format.rawValue })
            XCTAssertEqual(result, directory.appendingPathComponent(names[2]))
        }
    }

    func testAtomicAutoSaveAndClipboardFormats() throws {
        let manager = FileManager.default
        let root = manager.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? manager.removeItem(at: root) }
        let directory = root.appendingPathComponent("截图 目录", isDirectory: true)
        let image = try XCTUnwrap(Effects.bitmap(width: 17, height: 12).makeImage())
        let job = ExportJob(source: image, area: CGRect(x: 0, y: 0, width: 17, height: 12), items: [], effects: [:])
        var settings = Settings()
        XCTAssertNil(try ClipboardCapture(job: job, settings: settings).file)
        settings.autoSaveCapture = true
        let clipboard = try ClipboardCapture(job: job, settings: settings)
        let file = try XCTUnwrap(clipboard.file)
        let now = Date()
        let original = try file.write(in: directory, now: now)
        let second = try AutoSave.png(Data([42])).write(in: directory, now: now)
        XCTAssertEqual(second.lastPathComponent, original.deletingPathExtension().lastPathComponent + "-1.png")
        XCTAssertEqual(try Data(contentsOf: original), clipboard.png)
        XCTAssertEqual(try Data(contentsOf: second), Data([42]))
        settings.format = .jpg
        let jpgCopy = try ClipboardCapture(job: job, settings: settings)
        let jpeg = try XCTUnwrap(jpgCopy.file).write(in: directory, now: now)
        XCTAssertEqual(jpeg.pathExtension, "jpg")
        XCTAssertEqual(try manager.contentsOfDirectory(atPath: directory.path).count, 3)
        XCTAssertThrowsError(try file.write(in: original))
        let payloads = [jpgCopy.png, jpgCopy.tiff, try Data(contentsOf: jpeg)]
        XCTAssertEqual(payloads.count, 3)
        for (bytes, type) in zip(payloads, [UTType.png, .tiff, .jpeg]) {
            let source = try XCTUnwrap(CGImageSourceCreateWithData(bytes as CFData, nil))
            let identifier = try XCTUnwrap(CGImageSourceGetType(source))
            XCTAssertEqual(identifier as String, type.identifier)
            let decoded = try XCTUnwrap(CGImageSourceCreateImageAtIndex(source, 0, nil))
            XCTAssertEqual(decoded.width, 17)
            XCTAssertEqual(decoded.height, 12)
        }
    }

    func testExclusiveRenamePreservesDanglingSymlink() throws {
        let manager = FileManager.default
        let folder = manager.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try manager.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? manager.removeItem(at: folder) }
        let now = Date()
        let first = Settings.makeAutoSaveURL(in: folder, format: .png, now: now)
        // A dangling link can pass fileExists but must never be replaced at publication.
        try manager.createSymbolicLink(atPath: first.path, withDestinationPath: "missing")
        let saved = try AutoSave.png(Data([1])).write(in: folder, now: now)
        XCTAssertEqual(try manager.destinationOfSymbolicLink(atPath: first.path), "missing")
        XCTAssertEqual(saved.lastPathComponent, first.deletingPathExtension().lastPathComponent + "-1.png")
        XCTAssertEqual(try manager.contentsOfDirectory(atPath: folder.path).count, 2)
    }

    func testFullscreenRequiresVisibleFrontmostNormalWindowOnOneDisplay() {
        let main = CGRect(x: 0, y: 0, width: 1440, height: 900)
        let left = CGRect(x: -1080, y: -120, width: 1080, height: 1920)
        func matches(_ frame: CGRect, layer: Int = 0, owner: Int32 = 42, front: Int32 = 42) -> Bool {
            FullscreenDetector.isFullscreenWindow(bounds: frame, layer: layer, ownerPID: owner,
                                                   frontmostPID: front, ownPID: 7, displays: [main, left])
        }
        XCTAssertTrue(matches(main))
        XCTAssertTrue(matches(left))
        XCTAssertTrue(matches(left.insetBy(dx: -1, dy: -1)))
        XCTAssertFalse(matches(main.insetBy(dx: 60, dy: 40)))
        XCTAssertFalse(matches(main.offsetBy(dx: -1, dy: 0)))
        XCTAssertFalse(matches(main.insetBy(dx: 0, dy: 12)))
        XCTAssertFalse(matches(.zero))
        XCTAssertFalse(matches(.infinite))
        XCTAssertFalse(matches(main, layer: -2147483623))
        XCTAssertFalse(matches(main, layer: 24))
        XCTAssertFalse(matches(main, owner: 41))
        XCTAssertFalse(matches(main, owner: 7, front: 7))
        XCTAssertFalse(FullscreenDetector.isFullscreenWindow(bounds: main, layer: 0, ownerPID: 42,
                                                              frontmostPID: 42, ownPID: 7, displays: []))
    }
}
