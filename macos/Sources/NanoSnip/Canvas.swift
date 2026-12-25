import AppKit
import Carbon
import QuartzCore
import NanoSnipCore

@MainActor
final class Canvas: NSView {
    private enum Drag {
        case select(CGPoint), resize(CGRect, Int), pan(CGRect, CGPoint)
        case move(Annotation, CGPoint), draw
    }
    weak var session: CaptureSession?
    let source: CGImage
    let scale: CGFloat
    let extent: CGRect
    let palette = Palette(frame: .zero)
    let completed = InkLayer(frame: .zero)
    let live = InkLayer(frame: .zero)
    let shade = Shade()
    let loupe: Loupe
    private let windows: [CGRect]
    private let background = CALayer()
    private var hover: CGRect?
    private var drag: Drag?
    private var stroke: Stroke?
    private var draft: Annotation?
    private var movingPath: CGPath?
    var selection: CGRect?
    var history = History()
    var selected: UUID?
    var editor: TextEditor?
    var editing: Annotation?
    var effects: Bitmaps = [:]
    var workers: [Tool: Task<CGImage, Error>] = [:]
    var exportTask: Task<Void, Never>?
    var encoder: Task<ClipboardCapture?, Error>?
    var savePanel: NSSavePanel?
    var busy: Bool { exportTask != nil || savePanel != nil }

    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    init(size: CGSize, image: CGImage, windows: [CGRect], session: CaptureSession) throws {
        self.session = session
        self.windows = windows
        source = image
        extent = CGRect(x: 0, y: 0, width: image.width, height: image.height)
        scale = CGFloat(image.width) / size.width
        loupe = Loupe(buffer: try Effects.bitmap(width: 15, height: 11))
        super.init(frame: CGRect(origin: .zero, size: size))
        wantsLayer = true
        background.frame = bounds
        background.contents = image
        background.contentsScale = scale
        background.magnificationFilter = .nearest
        background.minificationFilter = .nearest
        layer?.addSublayer(background)
        for ink in [completed, live] {
            ink.frame = bounds
            ink.wantsLayer = true
            ink.layerContentsRedrawPolicy = .onSetNeedsDisplay
            ink.isHidden = true
            addSubview(ink)
        }
        completed.paint = { [weak self] in self?.paint($0, active: false) }
        live.paint = { [weak self] in self?.paint($0, active: true) }
        layer?.addSublayer(shade.root)
        addSubview(loupe)
        addSubview(palette)
        palette.onAction = { [weak self] in self?.performAction($0) }
        palette.onTool = { [weak self] tool in
            guard let self else { return }
            self.commitText()
            self.selected = nil
            if let tool, tool.isEffect { self.prepare(tool) }
            self.refresh()
        }
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.activeAlways, .inVisibleRect,
            .mouseMoved, .mouseEnteredAndExited], owner: self, userInfo: nil))
        updateShade()
    }
    required init?(coder: NSCoder) { fatalError() }

    func dispose() {
        session = nil
        savePanel?.cancel(nil)
        savePanel = nil
        exportTask?.cancel()
        encoder?.cancel()
        for worker in workers.values { worker.cancel() }
        workers.removeAll()
        effects.removeAll()
        editor?.removeFromSuperview()
        editor = nil
        background.contents = nil
        completed.paint = nil
        live.paint = nil
    }

    private func paint(_ ctx: CGContext, active: Bool) {
        guard let selection else { return }
        ctx.saveGState()
        defer { ctx.restoreGState() }
        ctx.scaleBy(x: scale, y: scale)
        ctx.clip(to: selection)
        if active {
            if let draft {
                let activePath: CGPath
                if let stroke { activePath = stroke.path }
                else { activePath = movingPath ?? Renderer.path(draft) }
                Renderer.draw(draft, path: activePath, in: ctx, effects: effects)
            }
        } else {
            for item in history.items where item.id != draft?.id && item.id != editing?.id {
                Renderer.draw(item, path: Renderer.path(item), in: ctx, effects: effects)
            }
        }
    }

    func updateShade() {
        var focus: CGRect?
        if let selected, draft == nil, editing == nil,
           let item = history.items.first(where: { $0.id == selected }) {
            focus = Renderer.bounds(item, path: Renderer.path(item))
        }
        shade.update(bounds: bounds, selection: selection ?? hover, scale: scale,
                     locked: selection != nil, selected: focus)
    }

    func refresh() {
        completed.isHidden = history.items.isEmpty
        completed.needsDisplay = true
        live.isHidden = draft == nil
        live.needsDisplay = true
        updateShade()
        if let selection, !busy, drag == nil {
            palette.update(history: history)
            palette.place(near: selection.applying(CGAffineTransform(scaleX: 1 / scale, y: 1 / scale)),
                          inside: bounds)
        } else { palette.isHidden = true }
        if editor == nil { window?.makeFirstResponder(self) }
    }

    private func pixel(_ local: CGPoint) -> CGPoint {
        Geometry.clamped(CGPoint(x: floor(local.x * scale), y: floor(local.y * scale)), in: extent)
    }
    private func pixel(_ event: NSEvent) -> CGPoint {
        pixel(convert(event.locationInWindow, from: nil))
    }
    private func snapped(_ p: CGPoint) -> CGRect {
        windows.first(where: { $0.contains(p) })?.intersection(extent) ?? extent
    }

    func updateHover() {
        guard selection == nil, drag == nil, session?.canHover(self) == true, let window else { return }
        if !window.isKeyWindow { window.makeKey() }
        let p = pixel(convert(window.mouseLocationOutsideOfEventStream, from: nil))
        hover = snapped(p)
        updateShade()
        loupe.sample(source, point: p, scale: scale, bounds: bounds)
    }
    func hideHover() {
        hover = nil
        loupe.isHidden = true
        updateShade()
    }
    override func mouseEntered(with event: NSEvent) { updateHover() }
    override func mouseMoved(with event: NSEvent) { updateHover() }
    override func mouseExited(with event: NSEvent) {
        if selection == nil && drag == nil { hideHover() }
    }
    override func rightMouseDown(with event: NSEvent) { if !busy { session?.close() } }

    override func mouseDown(with event: NSEvent) {
        guard !busy, drag == nil, session?.focus(self) == true else { return }
        commitText()
        let p = pixel(event)
        selected = nil
        guard let area = selection else {
            drag = .select(p)
            hover = snapped(p)
            return
        }
        let hit = history.items.reversed().first { Renderer.hit($0, at: p, tolerance: 4 * scale) }
        if event.clickCount == 2, area.contains(p) {
            if let hit, hit.tool == .text { editText(hit) }
            else { performAction(.copy) }
            return
        }
        if let index = Geometry.handles(area).firstIndex(where: { hypot($0.x - p.x, $0.y - p.y) <= 7 * scale }) {
            drag = .resize(area, index)
        } else if !area.contains(p) {
            drag = .select(p)
            selection = nil
            hover = snapped(p)
        } else if let hit {
            selected = hit.id
            movingPath = Renderer.path(hit)
            drag = .move(hit, p)
        } else if let tool = palette.tool {
            var style = palette.style
            style.width *= scale
            let item = Annotation(tool, style, from: p, to: p, number: tool == .number ? history.nextNumber : 0)
            if tool == .text { editText(item); return }
            if tool.isEffect { prepare(tool) }
            draft = item
            if item.isStroke {
                stroke = Stroke(maskRadius: tool.isEffect ? item.strokeWidth / 2 : nil)
                stroke?.append(p)
            }
            drag = .draw
        } else {
            drag = .pan(area, p)
        }
        refresh()
    }

    override func mouseDragged(with event: NSEvent) {
        guard let drag, !busy else { return }
        let p = pixel(event)
        switch drag {
        case .select(let a):
            let r = Geometry.rect(a, p)
            hover = r.isEmpty ? snapped(a) : r
            loupe.sample(source, point: p, scale: scale, bounds: bounds)
        case .resize(let r, let i):
            selection = Geometry.resize(r, handle: i, to: p)
            loupe.sample(source, point: p, scale: scale, bounds: bounds)
            completed.needsDisplay = true
        case .pan(let r, let a):
            selection = Geometry.move(r, dx: p.x - a.x, dy: p.y - a.y, in: extent)
            completed.needsDisplay = true
        case .move(let item, let a):
            if draft == nil { completed.needsDisplay = true }
            draft = item.moved(dx: p.x - a.x, dy: p.y - a.y)
            live.isHidden = false
            live.needsDisplay = true
        case .draw:
            guard var item = draft, let selection else { return }
            var end = Geometry.clamped(p, in: selection)
            if [.rectangle, .ellipse].contains(item.tool), event.modifierFlags.contains(.shift) {
                let dx = end.x - item.start.x, dy = end.y - item.start.y
                let d = min(abs(dx), abs(dy))
                end = CGPoint(x: item.start.x + (dx < 0 ? -d : d), y: item.start.y + (dy < 0 ? -d : d))
            }
            let previous = item.end
            item.end = end
            draft = item
            if let stroke {
                // A quadratic segment starts halfway between the preceding two samples.
                let n = stroke.points.count
                let anchor = n > 1 ? stroke.points[n - 2] : previous
                let pad = item.strokeWidth / 2 + 2
                let dirty = Geometry.rect(anchor, previous).union(Geometry.rect(previous, end))
                    .insetBy(dx: -pad, dy: -pad)
                stroke.append(end)
                live.setNeedsDisplay(dirty.applying(CGAffineTransform(scaleX: 1 / scale, y: 1 / scale)))
            } else {
                live.needsDisplay = true
            }
            return
        }
        updateShade()
    }

    override func mouseUp(with event: NSEvent) {
        guard let drag else { return }
        // AppKit may coalesce the last drag sample with mouse-up.
        switch drag {
        case .draw, .resize, .pan: mouseDragged(with: event)
        case .move(_, let start):
            if draft != nil || start != pixel(event) { mouseDragged(with: event) }
        case .select: break
        }
        switch drag {
        case .select(let a):
            let rect = Geometry.rect(a, pixel(event))
            selection = rect.isEmpty ? snapped(a) : rect
        case .move:
            if let draft { history.replace(draft) }
        case .draw:
            if var item = draft {
                if let stroke {
                    item = Annotation(item.tool, item.style, from: item.start, to: item.end,
                                      points: stroke.points)
                }
                if item.isStroke || item.tool == .number || !item.rect.isEmpty ||
                    (item.tool == .arrow && item.start != item.end) {
                    history.add(item)
                }
            }
        case .resize, .pan: break
        }
        self.drag = nil
        draft = nil
        movingPath = nil
        stroke = nil
        hover = nil
        loupe.isHidden = true
        refresh()
    }

    override func flagsChanged(with event: NSEvent) {
        if Int(event.keyCode) == kVK_Shift || Int(event.keyCode) == kVK_RightShift {
            if !loupe.isHidden && event.modifierFlags.contains(.shift) { loupe.rgb.toggle() }
        }
    }
    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if let editor { return editor.performKeyEquivalent(with: event) }
        if event.modifierFlags.contains(.command), [kVK_ANSI_Z, kVK_ANSI_S].contains(Int(event.keyCode)) {
            keyDown(with: event)
            return true
        }
        return super.performKeyEquivalent(with: event)
    }

    override func keyDown(with event: NSEvent) {
        let code = Int(event.keyCode), mods = event.modifierFlags
        if code == kVK_Escape { session?.close(); return }
        guard !busy else { return }
        if code == kVK_ANSI_C, !loupe.isHidden {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(loupe.value, forType: .string)
            session?.close()
            return
        }
        guard drag == nil, let selection else { return }
        if mods.contains(.command) {
            if code == kVK_ANSI_Z { performAction(mods.contains(.shift) ? .redo : .undo) }
            if code == kVK_ANSI_S { performAction(.save) }
            return
        }
        let delta: CGFloat = mods.contains(.shift) ? 10 : 1
        var dx: CGFloat = 0, dy: CGFloat = 0
        switch code {
        case kVK_Return, kVK_ANSI_KeypadEnter: performAction(.copy); return
        case kVK_Delete, kVK_ForwardDelete:
            if let selected { history.delete(selected); self.selected = nil; refresh() }
            return
        case kVK_LeftArrow: dx = -delta
        case kVK_RightArrow: dx = delta
        case kVK_UpArrow: dy = -delta
        case kVK_DownArrow: dy = delta
        default:
            let letters = [15, 31, 0, 35, 4, 46, 11, 45, 17]
            let digits = [18, 19, 20, 21, 23, 22, 26, 28, 25]
            if let i = letters.firstIndex(of: code) ?? digits.firstIndex(of: code) {
                palette.choose(Tool(rawValue: i))
            }
            return
        }
        if let selected, let item = history.items.first(where: { $0.id == selected }) {
            history.replace(item.moved(dx: dx, dy: dy))
        } else {
            self.selection = Geometry.move(selection, dx: dx, dy: dy, in: extent)
        }
        refresh()
    }

    func performAction(_ action: Palette.Action) {
        guard !busy, drag == nil else { return }
        commitText()
        selected = nil
        switch action {
        case .undo: history.undo()
        case .redo: history.redo()
        case .save: askDestination(); return
        case .copy: export(to: nil); return
        case .cancel: session?.close(); return
        }
        refresh()
    }
}
