import Foundation
import CoreGraphics

public enum Tool: Int, CaseIterable, Sendable {
    case rectangle, ellipse, arrow, pen, highlighter, mosaic, blur, number, text

    public var isEffect: Bool { self == .mosaic || self == .blur }
}

public struct InkStyle: Equatable, Sendable {
    public var rgb: UInt32 = 0xF53F3F
    public var width: CGFloat = 3
    public var box = false
    public init() {}
}

public struct Annotation: Identifiable, Sendable {
    public let id = UUID()
    public let tool: Tool
    public let style: InkStyle
    public let start: CGPoint
    public var end: CGPoint
    public let points: [CGPoint]
    public var offset = CGVector.zero
    public var text: String
    public let number: Int

    public init(_ tool: Tool, _ style: InkStyle, from start: CGPoint, to end: CGPoint,
                points: [CGPoint] = [], text: String = "", number: Int = 0) {
        self.tool = tool
        self.style = style
        self.start = start
        self.end = end
        self.points = points
        self.text = text
        self.number = number
    }
    public var rect: CGRect { Geometry.rect(start, end) }
    public var isStroke: Bool {
        tool == .pen || tool == .highlighter || (tool.isEffect && !style.box)
    }
    public var strokeWidth: CGFloat {
        if tool.isEffect { return style.width * 10 }
        return tool == .highlighter ? style.width * 5 : style.width
    }
    public func moved(dx: CGFloat, dy: CGFloat) -> Self {
        var result = self
        result.offset = CGVector(dx: offset.dx + dx, dy: offset.dy + dy)
        return result
    }
}

// Each command owns just the affected element, with point storage shared by Swift COW.
public struct History {
    private struct Edit {
        let index: Int
        let before: Annotation?
        let after: Annotation?
    }
    public private(set) var items: [Annotation] = []
    private var past: [Edit] = []
    private var future: [Edit] = []
    public init() {}
    public var canUndo: Bool { !past.isEmpty }
    public var canRedo: Bool { !future.isEmpty }
    public var nextNumber: Int { (items.map(\.number).max() ?? 0) + 1 }

    public mutating func add(_ item: Annotation) {
        commit(Edit(index: items.count, before: nil, after: item))
    }
    public mutating func replace(_ item: Annotation) {
        guard let i = items.firstIndex(where: { $0.id == item.id }) else { return }
        commit(Edit(index: i, before: items[i], after: item))
    }
    public mutating func delete(_ id: UUID) {
        guard let i = items.firstIndex(where: { $0.id == id }) else { return }
        commit(Edit(index: i, before: items[i], after: nil))
    }
    private mutating func apply(_ edit: Edit, forward: Bool) {
        let old = forward ? edit.before : edit.after
        let new = forward ? edit.after : edit.before
        if old != nil { items.remove(at: edit.index) }
        if let new { items.insert(new, at: edit.index) }
    }
    private mutating func commit(_ edit: Edit) {
        apply(edit, forward: true)
        past.append(edit)
        future.removeAll()
    }
    public mutating func undo() {
        guard let edit = past.popLast() else { return }
        apply(edit, forward: false)
        future.append(edit)
    }
    public mutating func redo() {
        guard let edit = future.popLast() else { return }
        apply(edit, forward: true)
        past.append(edit)
    }
}
