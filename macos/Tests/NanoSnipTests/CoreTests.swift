import XCTest
import CoreGraphics
import NanoSnipCore

final class CoreTests: XCTestCase {
    func testPhysicalKeyMappingAndCodec() throws {
        XCTAssertEqual(Shortcut.presets.map(\.display), ["⌘⇧A", "⌥A", "⌃⇧A", "F1"])
        XCTAssertEqual(Shortcut.presets[0].modifiers.rawValue, 768)
        XCTAssertEqual(Shortcut.keys.count, Set(Shortcut.keys.map { $0.1 }).count)
        for (name, code) in Shortcut.keys {
            let key = Shortcut(code, [.control, .option])
            XCTAssertEqual(key.name, name)
            XCTAssertTrue(key.valid)
            let bytes = try JSONEncoder().encode(key)
            XCTAssertEqual(try JSONDecoder().decode(Shortcut.self, from: bytes), key)
        }
    }

    func testUnsafeOrUnknownKeys() {
        XCTAssertFalse(Shortcut(3, []).valid) // F is not F1
        XCTAssertFalse(Shortcut(0, .shift).valid)
        XCTAssertFalse(Shortcut(999, .command).valid)
        XCTAssertFalse(Shortcut(122, Modifiers(rawValue: 1)).valid)
        XCTAssertTrue(Shortcut(90, []).valid)
        XCTAssertTrue(Shortcut.presets.allSatisfy(\.valid))
    }

    func testSettingsRoundTripAndFailurePreservesPrevious() throws {
        let suite = "NanoSnip.tests." + UUID().uuidString
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        XCTAssertEqual(Settings.load(from: defaults), Settings())
        var settings = Settings()
        settings.shortcut = Shortcut.presets[1]
        settings.format = .jpg
        settings.directory = URL(fileURLWithPath: "/tmp")
        try settings.save(to: defaults)
        XCTAssertEqual(Settings.load(from: defaults), settings)
        settings.shortcut = Shortcut(0, [])
        XCTAssertThrowsError(try settings.save(to: defaults))
        XCTAssertEqual(Settings.load(from: defaults).shortcut, Shortcut.presets[1])
        defaults.set(Data([255]), forKey: "NanoSnip.preferences.v1")
        XCTAssertEqual(Settings.load(from: defaults), Settings())
    }

    func testHistoryOrderOffsetsAndBranching() {
        let points = (0..<10000).map { CGPoint(x: $0, y: $0) }
        let a = Annotation(.pen, InkStyle(), from: .zero, to: .zero, points: points)
        let b = Annotation(.number, InkStyle(), from: .zero, to: .zero, number: 1)
        var history = History()
        history.undo()
        history.add(a)
        history.add(b)
        history.replace(a.moved(dx: 10, dy: -1))
        history.delete(a.id)
        XCTAssertEqual(history.items.map(\.id), [b.id])
        history.undo()
        XCTAssertEqual(history.items.map(\.id), [a.id, b.id])
        XCTAssertEqual(history.items[0].offset.dx, 10)
        XCTAssertEqual(history.items[0].points, points)
        history.undo()
        XCTAssertEqual(history.items[0].offset.dy, 0)
        history.redo()
        XCTAssertEqual(history.items[0].offset.dy, -1)
        XCTAssertEqual(history.nextNumber, 2)
        history.delete(b.id)
        XCTAssertFalse(history.canRedo)
        XCTAssertEqual(history.nextNumber, 1)
        while history.canUndo { history.undo() }
        XCTAssertTrue(history.items.isEmpty)
    }

    func testTextReeditAndUndo() {
        var history = History()
        var item = Annotation(.text, InkStyle(), from: .zero, to: .zero, text: "第一个版本")
        history.add(item)
        item.text = "下一行\n🔍"
        history.replace(item)
        history.undo()
        XCTAssertEqual(history.items.first?.text, "第一个版本")
        history.redo()
        XCTAssertEqual(history.items.first?.text, item.text)
        XCTAssertTrue(Renderer.hit(item, at: CGPoint(x: 1, y: 1), tolerance: 0))
    }

    func testCapsuleReversalsClicksAndCrossingsUseNonzero() {
        let stroke = Stroke(maskRadius: 4)
        let a = CGPoint(x: 2, y: 30), b = CGPoint(x: 60, y: 30)
        stroke.append(a)
        stroke.append(a)
        XCTAssertTrue(stroke.path.contains(CGPoint(x: 1, y: 31)))
        for p in [b, a, CGPoint(x: 30, y: 0), CGPoint(x: 30, y: 60), a, b, a] {
            stroke.append(p)
        }
        for x in 1...61 {
            for y in 27...33 {
                XCTAssertTrue(stroke.path.contains(CGPoint(x: x, y: y), using: .winding))
            }
        }
        XCTAssertFalse(stroke.path.contains(CGPoint(x: 100, y: 100)))
    }

    func testArrowTaperRotationAndZeroLength() {
        XCTAssertTrue(Geometry.arrow(.zero, .zero, width: 3).isEmpty)
        let arrow = Geometry.arrow(.zero, CGPoint(x: 100, y: 0), width: 3)
        XCTAssertFalse(arrow.contains(CGPoint(x: 1, y: 1.5)))
        XCTAssertTrue(arrow.contains(CGPoint(x: 75, y: 1.5)))
        XCTAssertEqual(arrow.boundingBoxOfPath.maxX, 100, accuracy: 0.001)
        let short = Geometry.arrow(.zero, CGPoint(x: 0, y: -1), width: 6)
        XCTAssertEqual(short.boundingBoxOfPath.minY, -1, accuracy: 0.001)
    }

    func testAllHandlesAndPixelClamp() {
        let area = CGRect(x: 0, y: 0, width: 400, height: 300)
        let r = CGRect(x: 10, y: 20, width: 100, height: 80)
        let handles = Geometry.handles(r)
        XCTAssertEqual(Set(handles.map { "\($0.x),\($0.y)" }).count, 8)
        for i in handles.indices {
            XCTAssertEqual(Geometry.resize(r, handle: i, to: handles[i]), r)
            let resized = Geometry.resize(r, handle: i, to: CGPoint(x: 110, y: 100))
            XCTAssertGreaterThanOrEqual(min(resized.width, resized.height), 1)
        }
        XCTAssertEqual(Geometry.move(r, dx: 800, dy: -30, in: area).origin, CGPoint(x: 300, y: 0))
        XCTAssertEqual(Geometry.move(r, dx: 1, dy: 10, in: area).origin, CGPoint(x: 11, y: 30))
    }
}
