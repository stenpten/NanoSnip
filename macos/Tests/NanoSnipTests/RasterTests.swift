import XCTest
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers
import NanoSnipCore

final class RasterTests: XCTestCase {
    private func make(_ w: Int, _ h: Int, _ red: (Int, Int) -> UInt8) throws -> CGImage {
        let ctx = try Effects.bitmap(width: w, height: h)
        let p = try XCTUnwrap(ctx.data).assumingMemoryBound(to: UInt8.self)
        for y in 0..<h {
            for x in 0..<w {
                let i = y * ctx.bytesPerRow + x * 4
                p[i] = red(x, y)
                p[i + 1] = 0
                p[i + 2] = 0
                p[i + 3] = 255
            }
        }
        return try XCTUnwrap(ctx.makeImage())
    }

    private func red(_ image: CGImage, _ x: Int, _ y: Int) throws -> Int {
        let ctx = try Effects.bitmap(width: image.width, height: image.height)
        ctx.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        let p = try XCTUnwrap(ctx.data).assumingMemoryBound(to: UInt8.self)
        return Int(p[y * ctx.bytesPerRow + 4 * x])
    }

    func testMosaicMeanRemaindersAndStripBoundary() throws {
        let image = try make(25, 197) { x, y in UInt8(x + y) }
        let small = try Effects.mosaic(image)
        XCTAssertEqual(small.width, 3)
        XCTAssertEqual(small.height, 17)
        XCTAssertEqual(try red(small, 0, 0), 11)
        XCTAssertEqual(try red(small, 1, 0), 23)
        XCTAssertEqual(try red(small, 2, 16), 218)
        let pixel = try make(1, 1) { _, _ in 51 }
        XCTAssertEqual(try red(Effects.mosaic(pixel), 0, 0), 51)
    }

    func testBlurKernelEdgesAndSeams() throws {
        let image = try make(19, 265) { x, y in
            (x == 9 && y == 128) || (x == 0 && y == 0) ? 180 : 0
        }
        let blurred = try Effects.blur(image, radius: 1)
        XCTAssertEqual(try red(blurred, 0, 0), 80)
        XCTAssertEqual(try red(blurred, 8, 127), 20)
        XCTAssertEqual(try red(blurred, 9, 128), 20)
        XCTAssertEqual(try red(blurred, 10, 129), 20)
        XCTAssertEqual(try red(blurred, 9, 130), 0)
        XCTAssertThrowsError(try Effects.blur(image, radius: -1))
        XCTAssertEqual(try red(Effects.blur(image, radius: 0), 9, 128), 180)
    }

    func testCropAndTranslatedMaskKeepOriginalGrid() throws {
        let image = try make(27, 14) { x, y in UInt8(x * 4 + y * 2) }
        let area = CGRect(x: 4, y: 3, width: 22, height: 11)
        let crop = try ExportJob(source: image, area: area, items: [], effects: [:]).render()
        XCTAssertEqual(try red(crop, 0, 0), 22)
        var style = InkStyle()
        style.box = true
        let mask = Annotation(.mosaic, style, from: .zero, to: CGPoint(x: 23, y: 14)).moved(dx: 6, dy: 0)
        let job = ExportJob(source: image, area: area, items: [mask], effects: [.mosaic: try Effects.mosaic(image)])
        let output = try job.render()
        XCTAssertEqual(try red(output, 0, 0), 22)
        XCTAssertEqual(try red(output, 7, 0), 33)
        XCTAssertEqual(try red(output, 8, 0), 81)
        XCTAssertEqual(try red(output, 20, 10), 125)
    }

    func testMissingEitherEffectBlocksEntireExport() throws {
        let image = try make(30, 30) { _, _ in 80 }
        let area = CGRect(x: 0, y: 0, width: 30, height: 30)
        let items = [Tool.mosaic, .blur].map {
            Annotation($0, InkStyle(), from: .zero, to: .zero, points: [.zero])
        }
        let mosaic = try Effects.mosaic(image)
        for partial in [[Tool.mosaic: mosaic], [Tool.blur: image]] {
            let job = ExportJob(source: image, area: area, items: items, effects: partial)
            XCTAssertThrowsError(try job.encode(nil)) { error in
                guard case RasterError.missingEffect = error else { return XCTFail("\(error)") }
            }
        }
    }

    func testInvalidEffectDimensionsOrEmptyBrushBlockExport() throws {
        let image = try make(23, 24) { _, _ in 90 }
        let small = try Effects.mosaic(image)
        let area = CGRect(x: 0, y: 0, width: 23, height: 24)
        let empty = Annotation(.mosaic, InkStyle(), from: .zero, to: .zero)
        let click = Annotation(.mosaic, InkStyle(), from: .zero, to: .zero, points: [.zero])
        XCTAssertThrowsError(try ExportJob(source: image, area: area, items: [empty],
                                           effects: [.mosaic: small]).render())
        XCTAssertThrowsError(try ExportJob(source: image, area: area, items: [click],
                                           effects: [.mosaic: image]).render())
    }

    func testReversedBrushMasksPixelsThroughCrossing() throws {
        let image = try make(64, 64) { x, _ in x.isMultiple(of: 2) ? 0 : 200 }
        let area = CGRect(x: 0, y: 0, width: 64, height: 64)
        let a = CGPoint(x: 10, y: 30), b = CGPoint(x: 54, y: 30)
        let points = [a, b, a, CGPoint(x: 30, y: 10), CGPoint(x: 30, y: 50)]
        let mask = Annotation(.mosaic, InkStyle(), from: a, to: b, points: points)
        let job = ExportJob(source: image, area: area, items: [mask],
                            effects: [.mosaic: try Effects.mosaic(image)])
        let output = try job.render()
        for x in [10, 11, 23, 30, 31, 42, 54] {
            XCTAssertEqual(try red(output, x, 30), 100)
        }
        XCTAssertEqual(try red(output, 63, 0), 200)
    }

    func testEveryToolAndClipboardFormats() throws {
        let image = try make(120, 72) { x, _ in UInt8(x) }
        let a = CGPoint(x: 10, y: 10), b = CGPoint(x: 80, y: 48)
        let items = Tool.allCases.map {
            Annotation($0, InkStyle(), from: a, to: b, points: [a, b], text: "文字", number: 1)
        }
        let effects: Bitmaps = [.mosaic: try Effects.mosaic(image), .blur: try Effects.blur(image)]
        let job = ExportJob(source: image, area: CGRect(x: 0, y: 0, width: 120, height: 72),
                            items: items, effects: effects)
        let data = try job.encode(nil) + job.encode(.jpg)
        XCTAssertEqual(data.count, 3)
        for (blob, type) in zip(data, [UTType.png, .tiff, .jpeg]) {
            let source = try XCTUnwrap(CGImageSourceCreateWithData(blob as CFData, nil))
            let detected = try XCTUnwrap(CGImageSourceGetType(source))
            XCTAssertEqual(detected as String, type.identifier)
            let decoded = try XCTUnwrap(CGImageSourceCreateImageAtIndex(source, 0, nil))
            XCTAssertEqual(decoded.width, 120)
            XCTAssertEqual(decoded.height, 72)
        }
    }

    func testCancelledWorkerExitsBeforeProcessing() async throws {
        let image = try make(12, 12) { _, _ in 1 }
        let worker = Task.detached {
            withUnsafeCurrentTask { $0?.cancel() }
            return try Effects.mosaic(image)
        }
        do {
            _ = try await worker.value
            XCTFail("Cancelled task returned an image")
        } catch is CancellationError {}
    }
}
