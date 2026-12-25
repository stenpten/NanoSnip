import Foundation
import CoreGraphics
import CoreText
import ImageIO
import UniformTypeIdentifiers

public typealias Bitmaps = [Tool: CGImage]

public enum Renderer {
    public static func color(_ rgb: UInt32, alpha: CGFloat = 1) -> CGColor {
        CGColor(srgbRed: CGFloat((rgb >> 16) & 255) / 255,
                green: CGFloat((rgb >> 8) & 255) / 255,
                blue: CGFloat(rgb & 255) / 255, alpha: alpha)
    }

    public static func fontSize(_ item: Annotation) -> CGFloat { item.style.width * 6 + 6 }

    private static func line(_ string: String, size: CGFloat, color: CGColor,
                             bold: Bool = false) -> CTLine {
        let font = CTFontCreateWithName((bold ? "Helvetica-Bold" : "Helvetica") as CFString, size, nil)
        let attributes: [NSAttributedString.Key: Any] = [
            NSAttributedString.Key(kCTFontAttributeName as String): font,
            NSAttributedString.Key(kCTForegroundColorAttributeName as String): color
        ]
        return CTLineCreateWithAttributedString(NSAttributedString(string: string, attributes: attributes))
    }

    private static func lines(_ item: Annotation) -> [CTLine] {
        item.text.components(separatedBy: "\n").map {
            line($0, size: fontSize(item), color: color(item.style.rgb))
        }
    }

    public static func path(_ item: Annotation) -> CGPath {
        let p = CGMutablePath()
        if item.isStroke {
            return Stroke.replay(item.points, radius: item.tool.isEffect ? item.strokeWidth / 2 : nil)
        }
        switch item.tool {
        case .rectangle, .mosaic, .blur: p.addRect(item.rect)
        case .ellipse: p.addEllipse(in: item.rect)
        case .arrow: return Geometry.arrow(item.start, item.end, width: item.style.width)
        case .number:
            let a = item.start, b = item.end
            let r = item.style.width * 5 + 2
            let d = hypot(b.x - a.x, b.y - a.y)
            // One continuous outline, including the pointer if the tip is outside.
            let angle = atan2(b.y - a.y, b.x - a.x)
            if d <= r {
                p.addEllipse(in: CGRect(x: a.x - r, y: a.y - r, width: 2 * r, height: 2 * r))
                return p
            }
            let gap: CGFloat = 0.4
            p.addArc(center: a, radius: r, startAngle: angle + gap,
                     endAngle: angle + 2 * .pi - gap, clockwise: false)
            p.addLine(to: b)
            p.closeSubpath()
        case .text:
            let rows = lines(item)
            let w = rows.map { CGFloat(CTLineGetTypographicBounds($0, nil, nil, nil)) }.max() ?? 0
            p.addRect(CGRect(origin: item.start, size: CGSize(
                width: max(w, 1), height: CGFloat(rows.count) * fontSize(item) * 1.25)))
        case .pen, .highlighter: break
        }
        return p
    }

    public static func bounds(_ item: Annotation, path: CGPath) -> CGRect {
        let margin = item.tool.isEffect || item.tool == .text ? 0 : item.strokeWidth / 2
        return path.boundingBoxOfPath.insetBy(dx: -margin, dy: -margin)
            .offsetBy(dx: item.offset.dx, dy: item.offset.dy)
    }

    public static func hit(_ item: Annotation, at point: CGPoint, tolerance: CGFloat) -> Bool {
        let p = CGPoint(x: point.x - item.offset.dx, y: point.y - item.offset.dy)
        let shape = path(item)
        let filled = item.tool.isEffect || [.text, .number, .arrow].contains(item.tool)
        if filled && shape.contains(p, using: .winding) { return true }
        let width = (filled ? 0 : item.strokeWidth) + 2 * tolerance
        return shape.copy(strokingWithWidth: width, lineCap: .round, lineJoin: .round,
                          miterLimit: 1).contains(p)
    }

    public static func draw(_ item: Annotation, path: CGPath, in ctx: CGContext, effects: Bitmaps) {
        ctx.saveGState()
        defer { ctx.restoreGState() }
        ctx.translateBy(x: item.offset.dx, y: item.offset.dy)
        ctx.setLineWidth(item.strokeWidth)
        ctx.setLineCap(.round)
        ctx.setLineJoin(.round)
        let ink = color(item.style.rgb, alpha: item.tool == .highlighter ? 0.38 : 1)
        ctx.setFillColor(ink)
        ctx.setStrokeColor(ink)
        switch item.tool {
        case .mosaic, .blur:
            ctx.setShouldAntialias(false)
            ctx.addPath(path)
            ctx.clip(using: .winding)
            // Move the mask, never the source pixels or the block grid.
            ctx.translateBy(x: -item.offset.dx, y: -item.offset.dy)
            if let image = effects[item.tool] {
                Effects.draw(image, in: ctx, scale: item.tool == .mosaic ? Effects.block : 1)
            } else {
                ctx.setFillColor(color(0x202939))
                ctx.fill(ctx.boundingBoxOfClipPath)
            }
        case .arrow:
            ctx.addPath(path)
            ctx.fillPath()
        case .number:
            ctx.addPath(path)
            ctx.setStrokeColor(color(0xffffff))
            ctx.setLineWidth(max(1, item.style.width * 0.55))
            ctx.drawPath(using: .fillStroke)
            let size = item.style.width * (item.number >= 100 ? 4 : 5.6)
            let dark = [0xffffff, 0xffd43b].contains(item.style.rgb)
            let label = line(String(item.number), size: size, color: color(dark ? 0x182030 : 0xffffff), bold: true)
            let width = CGFloat(CTLineGetTypographicBounds(label, nil, nil, nil))
            drawLine(label, at: CGPoint(x: item.start.x - width / 2, y: item.start.y + size * 0.36), in: ctx)
        case .text:
            let size = fontSize(item)
            for (i, row) in lines(item).enumerated() {
                drawLine(row, at: CGPoint(x: item.start.x,
                                          y: item.start.y + size * (1 + 1.25 * CGFloat(i))), in: ctx)
            }
        case .rectangle, .ellipse, .pen, .highlighter:
            ctx.addPath(path)
            ctx.strokePath()
        }
    }

    private static func drawLine(_ row: CTLine, at p: CGPoint, in ctx: CGContext) {
        ctx.saveGState()
        ctx.translateBy(x: p.x, y: p.y)
        ctx.scaleBy(x: 1, y: -1)
        ctx.textMatrix = .identity
        ctx.textPosition = .zero
        CTLineDraw(row, ctx)
        ctx.restoreGState()
    }
}

public struct ExportJob: Sendable {
    let source: CGImage
    let area: CGRect
    let items: [Annotation]
    let effects: Bitmaps

    public init(source: CGImage, area: CGRect, items: [Annotation], effects: Bitmaps) {
        self.source = source
        self.area = area
        self.items = items
        self.effects = effects
    }

    public func render() throws -> CGImage {
        for item in items where item.tool.isEffect {
            let step = item.tool == .mosaic ? Effects.block : 1
            guard let bitmap = effects[item.tool],
                  bitmap.width == (source.width + step - 1) / step,
                  bitmap.height == (source.height + step - 1) / step,
                  item.isStroke ? !item.points.isEmpty : !item.rect.isEmpty else {
                throw RasterError.missingEffect
            }
        }
        if items.isEmpty {
            guard let crop = source.cropping(to: area) else { throw RasterError.allocation }
            return crop
        }
        let ctx = try Effects.bitmap(width: Int(area.width), height: Int(area.height))
        ctx.translateBy(x: -area.minX, y: area.maxY)
        ctx.scaleBy(x: 1, y: -1)
        Effects.draw(source, in: ctx)
        ctx.setBlendMode(.normal)
        for item in items {
            try Task.checkCancellation()
            Renderer.draw(item, path: Renderer.path(item), in: ctx, effects: effects)
        }
        guard let image = ctx.makeImage() else { throw RasterError.allocation }
        return image
    }

    public func encode(_ format: SaveFormat?) throws -> [Data] {
        let image = try render()
        if let format { return [try Self.encode(image, as: format == .png ? .png : .jpeg)] }
        return try [Self.encode(image, as: .png), Self.encode(image, as: .tiff)]
    }

    static func encode(_ image: CGImage, as type: UTType) throws -> Data {
        try Task.checkCancellation()
        guard let bytes = CFDataCreateMutable(nil, 0),
              let dest = CGImageDestinationCreateWithData(bytes, type.identifier as CFString, 1, nil)
        else { throw RasterError.encoding }
        let options = [kCGImageDestinationLossyCompressionQuality: 0.94] as CFDictionary
        CGImageDestinationAddImage(dest, image, type == .jpeg ? options : nil)
        guard CGImageDestinationFinalize(dest) else { throw RasterError.encoding }
        return bytes as Data
    }
}
