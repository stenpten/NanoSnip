import AppKit
import Carbon
import NanoSnipCore

@MainActor
final class TextEditor: NSTextView {
    var finish: ((Bool) -> Void)?
    var saveImage: (() -> Void)?
    override func keyDown(with event: NSEvent) {
        if !hasMarkedText() {
            switch Int(event.keyCode) {
            case kVK_Escape: finish?(false); return
            case kVK_Return, kVK_ANSI_KeypadEnter:
                if !event.modifierFlags.contains(.shift) { finish?(true); return }
            default: break
            }
        }
        super.keyDown(with: event)
    }
    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if event.modifierFlags.contains(.command), !hasMarkedText() {
            switch Int(event.keyCode) {
            case kVK_ANSI_S: saveImage?(); return true
            case kVK_ANSI_A: selectAll(nil); return true
            case kVK_ANSI_C: copy(nil); return true
            case kVK_ANSI_X: cut(nil); return true
            case kVK_ANSI_V: pasteAsPlainText(nil); return true
            case kVK_ANSI_Z:
                if event.modifierFlags.contains(.shift) { undoManager?.redo() }
                else { undoManager?.undo() }
                return true
            default: break
            }
        }
        return super.performKeyEquivalent(with: event)
    }
}

extension Canvas {
    func editText(_ item: Annotation) {
        let size = Renderer.fontSize(item) / scale
        let x = (item.start.x + item.offset.dx) / scale
        let y = (item.start.y + item.offset.dy) / scale
        let box = TextEditor(frame: CGRect(x: x - 3, y: y - 3, width: max(80, bounds.width - x),
                                           height: ceil(size * 1.5 + 8)))
        box.isRichText = false
        box.allowsUndo = true
        box.isAutomaticQuoteSubstitutionEnabled = false
        box.isAutomaticDashSubstitutionEnabled = false
        box.isHorizontallyResizable = false
        box.isVerticallyResizable = true
        box.maxSize = CGSize(width: bounds.width, height: bounds.height)
        box.textContainerInset = NSSize(width: 3, height: 3)
        box.textContainer?.lineFragmentPadding = 0
        box.textContainer?.widthTracksTextView = false
        box.textContainer?.containerSize = CGSize(width: 100000, height: 100000)
        box.font = NSFont(name: "Helvetica", size: size) ?? .systemFont(ofSize: size)
        box.backgroundColor = NSColor.black.withAlphaComponent(0.22)
        box.textColor = NSColor(cgColor: Renderer.color(item.style.rgb))
        box.insertionPointColor = .white
        box.string = item.text
        box.finish = { [weak self] save in self?.commitText(save) }
        box.saveImage = { [weak self] in self?.performAction(.save) }
        editing = item
        editor = box
        addSubview(box, positioned: .below, relativeTo: palette)
        box.sizeToFit()
        box.setFrameSize(NSSize(width: max(80, bounds.width - x), height: max(box.frame.height, size * 1.5 + 8)))
        window?.makeFirstResponder(box)
        box.setSelectedRange(NSRange(location: (item.text as NSString).length, length: 0))
        refresh()
    }

    func commitText(_ save: Bool = true) {
        guard let box = editor, var item = editing else { return }
        editor = nil
        editing = nil
        box.unmarkText()
        let value = box.string
        box.removeFromSuperview()
        if save, value != item.text {
            item.text = value
            if value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                history.delete(item.id)
            } else if history.items.contains(where: { $0.id == item.id }) {
                history.replace(item)
            } else {
                history.add(item)
            }
        }
        refresh()
    }
}
