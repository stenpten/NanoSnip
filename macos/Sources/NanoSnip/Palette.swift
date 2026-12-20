import AppKit
import NanoSnipCore

@MainActor
final class Palette: NSView {
    enum Action { case undo, redo, save, cancel, copy }
    var onAction: ((Action) -> Void)?
    var onTool: ((Tool?) -> Void)?
    private(set) var tool: Tool?
    private(set) var style = InkStyle()
    private let primary = NSVisualEffectView()
    private let properties = NSVisualEffectView()
    private let tools = [
        ("rectangle", "矩形 R"), ("circle", "椭圆 O"), ("arrow.up.right", "箭头 A"),
        ("pencil.tip", "画笔 P"), ("highlighter", "荧光笔 H"), ("square.grid.3x3.fill", "马赛克 M"),
        ("drop.halffull", "模糊 B"), ("1.circle", "序号 N"), ("textformat", "文字 T")
    ]
    private let commands: [(String, String, Action)] = [
        ("arrow.uturn.backward", "撤销 ⌘Z", .undo), ("arrow.uturn.forward", "重做 ⌘⇧Z", .redo),
        ("square.and.arrow.down", "保存 ⌘S", .save), ("xmark", "取消 Esc", .cancel),
        ("checkmark", "复制到剪贴板 ↩", .copy)
    ]
    private let colors: [UInt32] = [0xf53f3f, 0xff922b, 0xffd43b, 0x12b76a, 0x3370ff,
                                    0x9254de, 0xffffff, 0x1d2939]
    private var buttons: [NSButton] = []
    private let widths: [CGFloat] = [2, 3, 5]
    private var sizes: [NSButton] = []
    private var swatches: [NSButton] = []
    private let modes = NSSegmentedControl(labels: ["涂抹", "框选"], trackingMode: .selectOne,
                                            target: nil, action: nil)
    override var isFlipped: Bool { true }

    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        for card in [primary, properties] {
            card.material = .popover
            card.blendingMode = .withinWindow
            card.state = .active
            card.wantsLayer = true
            card.layer?.cornerRadius = 12
            card.layer?.masksToBounds = true
            card.layer?.borderColor = NSColor.separatorColor.cgColor
            card.layer?.borderWidth = 0.6
            addSubview(card)
        }
        for (i, entry) in (tools + commands.map { ($0.0, $0.1) }).enumerated() {
            let button = NSButton(frame: .zero)
            button.title = String(entry.1.prefix(1))
            if let icon = NSImage(systemSymbolName: entry.0, accessibilityDescription: entry.1) {
                button.image = icon
                button.imagePosition = .imageOnly
            }
            button.target = self
            button.action = #selector(pressed(_:))
            button.tag = i
            button.isBordered = false
            button.toolTip = entry.1
            button.wantsLayer = true
            button.layer?.cornerRadius = 7
            button.frame = NSRect(x: 6 + i * 34 + (i >= 9 ? 10 : 0), y: 6, width: 32, height: 32)
            buttons.append(button)
            primary.addSubview(button)
        }
        let line = NSBox(frame: NSRect(x: 315, y: 10, width: 1, height: 24))
        line.boxType = .separator
        primary.addSubview(line)
        for i in 0..<3 {
            let button = NSButton(title: "●", target: self, action: #selector(sizeChanged(_:)))
            button.isBordered = false
            button.font = .systemFont(ofSize: CGFloat(10 + 5 * i))
            button.frame = NSRect(x: 8 + i * 30, y: 5, width: 28, height: 28)
            button.tag = i
            sizes.append(button)
            properties.addSubview(button)
        }
        for (i, rgb) in colors.enumerated() {
            let b = NSButton(title: "", target: self, action: #selector(colorChanged(_:)))
            b.isBordered = false
            b.frame = NSRect(x: 110 + i * 28, y: 9, width: 20, height: 20)
            b.tag = i
            b.wantsLayer = true
            b.layer?.cornerRadius = 10
            b.layer?.backgroundColor = Renderer.color(rgb)
            swatches.append(b)
            properties.addSubview(b)
        }
        modes.frame = NSRect(x: 106, y: 5, width: 118, height: 28)
        modes.target = self
        modes.action = #selector(modeChanged)
        properties.addSubview(modes)
        isHidden = true
        refresh()
    }
    required init?(coder: NSCoder) { fatalError() }

    override func hitTest(_ point: NSPoint) -> NSView? {
        let result = super.hitTest(point)
        return result === self ? nil : result
    }
    func place(near area: CGRect, inside bounds: CGRect) {
        let width = min(498, bounds.width - 12)
        let height: CGFloat = tool == nil ? 44 : 88
        let below = area.maxY + 10
        let above = area.minY - height - 10
        let y = below + height < bounds.height ? below : (above >= 0 ? above : area.maxY - height - 12)
        frame = CGRect(x: max(6, min(bounds.width - width - 6, area.maxX - width)),
                       y: max(0, min(bounds.height - height, y)), width: width, height: height)
        primary.frame = CGRect(x: 0, y: 0, width: width, height: 44)
        primary.bounds.size.width = 498
        properties.frame = CGRect(x: 0, y: 50, width: tool?.isEffect == true ? 234 : 340, height: 38)
        isHidden = false
    }
    func update(history: History) {
        buttons[9].isEnabled = history.canUndo
        buttons[10].isEnabled = history.canRedo
    }
    func choose(_ next: Tool?) {
        tool = next
        refresh()
        onTool?(next)
    }
    @objc private func pressed(_ sender: NSButton) {
        if let next = Tool(rawValue: sender.tag) { choose(tool == next ? nil : next) }
        else { onAction?(commands[sender.tag - tools.count].2) }
    }
    @objc private func sizeChanged(_ sender: NSButton) {
        style.width = widths[sender.tag]
        refresh()
    }
    @objc private func colorChanged(_ sender: NSButton) {
        style.rgb = colors[sender.tag]
        refresh()
    }
    @objc private func modeChanged() { style.box = modes.selectedSegment == 1 }
    private func refresh() {
        for (i, button) in buttons.enumerated() {
            let selected = tool?.rawValue == i
            button.contentTintColor = selected || i == 13 ? .systemBlue : .labelColor
            button.layer?.backgroundColor = selected ? NSColor.systemBlue.withAlphaComponent(0.15).cgColor : nil
        }
        properties.isHidden = tool == nil
        modes.isHidden = tool?.isEffect != true
        modes.selectedSegment = style.box ? 1 : 0
        for (i, b) in sizes.enumerated() {
            b.contentTintColor = style.width == widths[i] ? .systemBlue : .secondaryLabelColor
        }
        for (i, b) in swatches.enumerated() {
            b.isHidden = !modes.isHidden
            b.layer?.borderWidth = style.rgb == colors[i] ? 2 : 0.5
            b.layer?.borderColor = (style.rgb == colors[i] ? NSColor.labelColor : .separatorColor).cgColor
        }
    }
}
