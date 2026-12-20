import AppKit
import QuartzCore
import NanoSnipCore

@MainActor
final class InkLayer: NSView {
    var paint: ((CGContext) -> Void)?
    override var isFlipped: Bool { true }
    override func hitTest(_ point: NSPoint) -> NSView? { nil }
    override func draw(_ dirtyRect: NSRect) {
        guard let context = NSGraphicsContext.current?.cgContext else { return }
        context.clear(dirtyRect)
        paint?(context)
    }
}

@MainActor
final class Shade {
    let root = CALayer()
    private let masks = (0..<4).map { _ in CALayer() }
    private let handles = (0..<8).map { _ in CALayer() }
    private let border = CALayer()
    private let focus = CAShapeLayer()
    private let size = CATextLayer()

    init() {
        let blue = Renderer.color(0x3370ff)
        for mask in masks {
            mask.backgroundColor = Renderer.color(0, alpha: 0.42)
            root.addSublayer(mask)
        }
        root.addSublayer(border)
        border.borderColor = blue
        border.borderWidth = 1.5
        for handle in handles {
            handle.borderColor = blue
            handle.borderWidth = 1.5
            handle.cornerRadius = 4
            handle.backgroundColor = Renderer.color(0xffffff)
            root.addSublayer(handle)
        }
        size.alignmentMode = .center
        size.fontSize = 12
        size.backgroundColor = Renderer.color(0x111827, alpha: 0.9)
        size.cornerRadius = 5
        root.addSublayer(size)
        focus.lineDashPattern = [4, 3]
        focus.strokeColor = blue
        focus.fillColor = nil
        root.addSublayer(focus)
    }

    func update(bounds: CGRect, selection: CGRect?, scale: CGFloat, locked: Bool, selected: CGRect?) {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        defer { CATransaction.commit() }
        root.frame = bounds
        let r = (selection ?? .zero).applying(CGAffineTransform(scaleX: 1 / scale, y: 1 / scale))
        masks[0].frame = CGRect(x: 0, y: 0, width: bounds.width, height: r.minY)
        masks[1].frame = CGRect(x: 0, y: r.maxY, width: bounds.width, height: max(0, bounds.height - r.maxY))
        masks[2].frame = CGRect(x: 0, y: r.minY, width: r.minX, height: r.height)
        masks[3].frame = CGRect(x: r.maxX, y: r.minY, width: max(0, bounds.width - r.maxX), height: r.height)
        border.frame = r.insetBy(dx: -1, dy: -1)
        border.isHidden = selection == nil
        for (handle, p) in zip(handles, Geometry.handles(r)) {
            handle.isHidden = !locked
            handle.frame = CGRect(x: p.x - 4, y: p.y - 4, width: 8, height: 8)
        }
        size.isHidden = selection == nil
        size.contentsScale = scale
        size.frame = CGRect(x: max(0, min(bounds.width - 108, r.minX)),
                            y: r.minY >= 27 ? r.minY - 26 : r.minY + 6, width: 108, height: 19)
        if let selection { size.string = "\(Int(selection.width)) × \(Int(selection.height))" }
        focus.path = selected.map {
            let rect = $0.applying(CGAffineTransform(scaleX: 1 / scale, y: 1 / scale))
            return CGPath(rect: rect.insetBy(dx: -3, dy: -3), transform: nil)
        }
    }
}

@MainActor
final class Loupe: NSView {
    private let buffer: CGContext
    private var channels = (0, 0, 0)
    var rgb = false { didSet { needsDisplay = true } }
    var value: String {
        let (r, g, b) = channels
        return rgb ? "RGB(\(r), \(g), \(b))" : String(format: "#%02X%02X%02X", r, g, b)
    }
    override var isFlipped: Bool { true }
    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    init(buffer: CGContext) {
        self.buffer = buffer
        super.init(frame: NSRect(x: 0, y: 0, width: 158, height: 144))
        wantsLayer = true
        layer?.cornerRadius = 9
        layer?.masksToBounds = true
        isHidden = true
    }
    required init?(coder: NSCoder) { fatalError() }

    func sample(_ image: CGImage, point: CGPoint, scale: CGFloat, bounds: CGRect) {
        let x = min(image.width - 1, max(0, Int(point.x)))
        let y = min(image.height - 1, max(0, Int(point.y)))
        buffer.setFillColor(Renderer.color(0x182030))
        buffer.fill(CGRect(x: 0, y: 0, width: 15, height: 11))
        buffer.draw(image, in: CGRect(x: 7 - x, y: 6 + y - image.height,
                                      width: image.width, height: image.height))
        if let bytes = buffer.data?.assumingMemoryBound(to: UInt8.self) {
            let i = 5 * buffer.bytesPerRow + 7 * 4
            channels = (Int(bytes[i]), Int(bytes[i + 1]), Int(bytes[i + 2]))
        }
        let px = point.x / scale, py = point.y / scale
        let left = px + 22 + frame.width > bounds.width
        let up = py + 22 + frame.height > bounds.height
        setFrameOrigin(CGPoint(x: left ? px - 22 - frame.width : px + 22,
                               y: up ? py - 22 - frame.height : py + 22))
        isHidden = false
        needsDisplay = true
    }

    override func draw(_ dirtyRect: NSRect) {
        guard let ctx = NSGraphicsContext.current?.cgContext, let image = buffer.makeImage() else { return }
        ctx.setFillColor(Renderer.color(0x182030))
        ctx.fill(bounds)
        ctx.saveGState()
        ctx.translateBy(x: 4, y: 4)
        Effects.draw(image, in: ctx, scale: 10)
        ctx.restoreGState()
        ctx.setStrokeColor(Renderer.color(0xffffff))
        ctx.stroke(CGRect(x: 73, y: 53, width: 12, height: 12), width: 2)
        ctx.setStrokeColor(Renderer.color(0x3370ff))
        ctx.stroke(CGRect(x: 74, y: 54, width: 10, height: 10), width: 1)
        (value as NSString).draw(at: NSPoint(x: 9, y: 120), withAttributes: [
            .font: NSFont.monospacedSystemFont(ofSize: 12, weight: .medium), .foregroundColor: NSColor.white
        ])
    }
}
