import CoreGraphics
import Foundation

// All coordinates are display-local pixels, with +Y pointing down.
public enum Geometry {
    public static func rect(_ a: CGPoint, _ b: CGPoint) -> CGRect {
        CGRect(x: min(a.x, b.x), y: min(a.y, b.y),
               width: abs(a.x - b.x), height: abs(a.y - b.y))
    }

    public static func clamped(_ p: CGPoint, in r: CGRect) -> CGPoint {
        CGPoint(x: min(max(p.x, r.minX), r.maxX), y: min(max(p.y, r.minY), r.maxY))
    }

    public static func move(_ r: CGRect, dx: CGFloat, dy: CGFloat, in area: CGRect) -> CGRect {
        let limits = CGRect(origin: area.origin, size: CGSize(
            width: max(0, area.width - r.width), height: max(0, area.height - r.height)))
        return CGRect(origin: clamped(CGPoint(x: r.minX + dx, y: r.minY + dy), in: limits),
                      size: r.size)
    }

    public static func handles(_ r: CGRect) -> [CGPoint] {
        [CGPoint(x: r.minX, y: r.minY), CGPoint(x: r.midX, y: r.minY),
         CGPoint(x: r.maxX, y: r.minY), CGPoint(x: r.maxX, y: r.midY),
         CGPoint(x: r.maxX, y: r.maxY), CGPoint(x: r.midX, y: r.maxY),
         CGPoint(x: r.minX, y: r.maxY), CGPoint(x: r.minX, y: r.midY)]
    }

    public static func resize(_ r: CGRect, handle i: Int, to p: CGPoint) -> CGRect {
        var a = r.origin
        var b = CGPoint(x: r.maxX, y: r.maxY)
        if [0, 6, 7].contains(i) { a.x = min(p.x, b.x - 1) }
        if [2, 3, 4].contains(i) { b.x = max(p.x, a.x + 1) }
        if [0, 1, 2].contains(i) { a.y = min(p.y, b.y - 1) }
        if [4, 5, 6].contains(i) { b.y = max(p.y, a.y + 1) }
        return rect(a, b)
    }

    public static func arrow(_ a: CGPoint, _ b: CGPoint, width: CGFloat) -> CGPath {
        let path = CGMutablePath()
        let length = hypot(b.x - a.x, b.y - a.y)
        guard length > 0, width > 0 else { return path }
        let ux = (b.x - a.x) / length
        let uy = (b.y - a.y) / length
        func vertex(_ d: CGFloat, _ v: CGFloat) -> CGPoint {
            CGPoint(x: a.x + ux * d - uy * v, y: a.y + uy * d + ux * v)
        }
        let head = min(12 * width, length * 0.65, width * 4.4 + length * 0.06)
        let wing = head * 0.44
        let neck = min(wing * 0.6, width * 0.68)
        let tail = min(neck * 0.5, width * 0.25)
        let d = length - head * 0.78
        let base = length - head
        path.addLines(between: [vertex(0, -tail), vertex(d, -neck), vertex(base, -wing),
                                b, vertex(base, wing), vertex(d, neck), vertex(0, tail)])
        path.closeSubpath()
        return path
    }

    public static func appendCapsule(to path: CGMutablePath, from a: CGPoint,
                                     to b: CGPoint, radius r: CGFloat) {
        guard r > 0 else { return }
        // Increasing angles are clockwise on the flipped canvas. Start a fresh
        // subpath even for single clicks and reversals, never mix in addEllipse.
        let theta = a == b ? 0 : atan2(b.y - a.y, b.x - a.x)
        let lo = theta - CGFloat.pi / 2
        let hi = theta + CGFloat.pi / 2
        path.move(to: CGPoint(x: a.x + r * cos(lo), y: a.y + r * sin(lo)))
        path.addArc(center: b, radius: r, startAngle: lo, endAngle: hi, clockwise: false)
        path.addArc(center: a, radius: r, startAngle: hi, endAngle: hi + .pi, clockwise: false)
        path.closeSubpath()
    }
}

// Incremental construction is shared by live drawing and history replay.
public final class Stroke {
    public let path = CGMutablePath()
    public private(set) var points: [CGPoint] = []
    private let radius: CGFloat?
    private var previous: CGPoint?

    public init(maskRadius: CGFloat?) { radius = maskRadius }
    public func append(_ p: CGPoint) {
        guard previous != p else { return }
        extend(to: p)
        points.append(p)
    }
    private func extend(to p: CGPoint) {
        let a = previous ?? p
        if let radius {
            Geometry.appendCapsule(to: path, from: a, to: p, radius: radius)
        } else if previous == nil {
            path.move(to: p)
            path.addLine(to: p)
        } else {
            path.addQuadCurve(to: CGPoint(x: (a.x + p.x) / 2, y: (a.y + p.y) / 2),
                              control: a)
        }
        previous = p
    }
    static func replay(_ points: [CGPoint], radius: CGFloat?) -> CGPath {
        let stroke = Stroke(maskRadius: radius)
        for p in points { stroke.extend(to: p) }
        if radius == nil, let last = points.last { stroke.path.addLine(to: last) }
        return stroke.path
    }
}
