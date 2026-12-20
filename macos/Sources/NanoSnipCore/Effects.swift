import Accelerate
import CoreGraphics
import Foundation

public enum RasterError: LocalizedError {
    case allocation, filter, missingEffect, encoding
    public var errorDescription: String? {
        switch self {
        case .allocation: return "无法分配图像缓冲区。"
        case .filter: return "效果计算失败。"
        case .missingEffect: return "打码未完成，已阻止导出。"
        case .encoding: return "无法编码图像。"
        }
    }
}

public enum Effects {
    public static let block = 12

    // Opaque RGBA, top row first. No provider layout assumptions (including wide gamut).
    public static func bitmap(width: Int, height: Int) throws -> CGContext {
        guard width > 0, height > 0,
              let space = CGColorSpace(name: CGColorSpace.sRGB),
              let context = CGContext(data: nil, width: width, height: height,
                                      bitsPerComponent: 8, bytesPerRow: width * 4,
                                      space: space, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue |
                                        CGBitmapInfo.byteOrder32Big.rawValue) else {
            throw RasterError.allocation
        }
        context.interpolationQuality = .none
        context.setBlendMode(.copy)
        return context
    }

    public static func mosaic(_ image: CGImage) throws -> CGImage {
        let w = image.width, h = image.height
        let cols = (w + block - 1) / block, rows = (h + block - 1) / block
        let result = try bitmap(width: cols, height: rows)
        // A reusable strip bounds temporary memory even for an 8K display.
        let strip = try bitmap(width: w, height: min(h, block * 16))
        guard let input = strip.data?.assumingMemoryBound(to: UInt8.self),
              let output = result.data?.assumingMemoryBound(to: UInt8.self) else {
            throw RasterError.allocation
        }
        for y in stride(from: 0, to: h, by: strip.height) {
            try Task.checkCancellation()
            strip.draw(image, in: CGRect(x: 0, y: strip.height - h + y, width: w, height: h))
            let count = min(h - y, strip.height)
            for row in stride(from: 0, to: count, by: block) {
                let dy = min(block, count - row)
                for x in stride(from: 0, to: w, by: block) {
                    let dx = min(block, w - x)
                    var r = 0, g = 0, b = 0
                    for j in row..<(row + dy) {
                        var p = input.advanced(by: j * strip.bytesPerRow + 4 * x)
                        for _ in 0..<dx {
                            r += Int(p[0])
                            g += Int(p[1])
                            b += Int(p[2])
                            p += 4
                        }
                    }
                    let i = ((y + row) / block * cols + x / block) * 4
                    let n = dx * dy
                    output[i] = UInt8(r / n)
                    output[i + 1] = UInt8(g / n)
                    output[i + 2] = UInt8(b / n)
                    output[i + 3] = 255
                }
            }
        }
        guard let cg = result.makeImage() else { throw RasterError.allocation }
        return cg
    }

    public static func blur(_ image: CGImage, radius: Int = 15) throws -> CGImage {
        guard (0...1024).contains(radius) else { throw RasterError.filter }
        if radius == 0 { return image }
        let w = image.width, h = image.height
        let result = try bitmap(width: w, height: h)
        let strip = try bitmap(width: w, height: min(128 + radius * 2, h))
        guard let data = result.data, let pixels = strip.data else { throw RasterError.allocation }
        let kernel = UInt32(2 * radius + 1)
        // Include both halos in each source ROI. Only extend at the true display edge.
        for y in stride(from: 0, to: h, by: 128) {
            try Task.checkCancellation()
            let rows = min(128, h - y)
            let start = max(0, y - radius)
            let end = min(h, y + rows + radius)
            strip.draw(image, in: CGRect(x: 0, y: strip.height - h + start, width: w, height: h))
            var source = vImage_Buffer(data: pixels, height: vImagePixelCount(end - start),
                                       width: vImagePixelCount(w), rowBytes: strip.bytesPerRow)
            var dest = vImage_Buffer(data: data.advanced(by: y * result.bytesPerRow),
                                     height: vImagePixelCount(rows), width: vImagePixelCount(w),
                                     rowBytes: result.bytesPerRow)
            let status = vImageBoxConvolve_ARGB8888(&source, &dest, nil, 0, vImagePixelCount(y - start),
                                                     kernel, kernel, nil, vImage_Flags(kvImageEdgeExtend))
            guard status == kvImageNoError else { throw RasterError.filter }
        }
        guard let cg = result.makeImage() else { throw RasterError.allocation }
        return cg
    }

    // CGContext is already in top-left pixel coordinates. Extend partial blocks
    // beyond the right/bottom edge rather than rescaling the grid to fit.
    public static func draw(_ image: CGImage, in context: CGContext, scale: Int = 1) {
        let rect = CGRect(x: 0, y: 0, width: image.width * scale, height: image.height * scale)
        context.saveGState()
        context.interpolationQuality = .none
        context.translateBy(x: 0, y: rect.height)
        context.scaleBy(x: 1, y: -1)
        context.draw(image, in: rect)
        context.restoreGState()
    }
}
