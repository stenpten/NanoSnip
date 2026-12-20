import AppKit
import Carbon
import ServiceManagement
import NanoSnipCore

// Intercept physical keys before menu equivalents or the input method.
@MainActor
private final class RecordingWindow: NSWindow {
    var consume: ((NSEvent) -> Bool)?
    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if consume?(event) == true { return true }
        return super.performKeyEquivalent(with: event)
    }
    override func sendEvent(_ event: NSEvent) {
        if consume?(event) != true { super.sendEvent(event) }
    }
}

@MainActor
final class Preferences: NSWindowController, NSWindowDelegate {
    private let hotKey: GlobalHotKey
    private let updater: Updater
    private let startupUpdates = NSButton(checkboxWithTitle: "启动时检查新版本（仅请求 GitHub Releases，默认关闭）",
                                          target: nil, action: nil)
    private let onClose: () -> Void
    private var model = Settings.load()
    private var recording = false
    private let record = NSButton()
    private let keys = NSPopUpButton(frame: .zero, pullsDown: false)
    private var checks: [NSButton] = []
    private var presets: [NSButton] = []
    private let login = NSButton(checkboxWithTitle: "登录时自动启动 NanoSnip", target: nil, action: nil)
    private let format = NSPopUpButton(frame: .zero, pullsDown: false)
    private let message = NSTextField(wrappingLabelWithString: "")
    private let save = NSButton()

    init(hotKey: GlobalHotKey, updater: Updater, onClose: @escaping () -> Void) {
        self.hotKey = hotKey
        self.updater = updater
        self.onClose = onClose
        let panel = RecordingWindow(contentRect: NSRect(x: 0, y: 0, width: 454, height: 460),
                                    styleMask: [.titled, .closable], backing: .buffered, defer: false)
        super.init(window: panel)
        panel.title = "NanoSnip · 偏好设置"
        panel.isReleasedWhenClosed = false
        panel.delegate = self
        panel.consume = { [weak self] in self?.handle($0) ?? false }
        panel.center()
        guard let content = panel.contentView else { return }
        func place(_ view: NSView, _ x: CGFloat, _ y: CGFloat, _ w: CGFloat, _ h: CGFloat = 30) {
            view.frame = NSRect(x: x, y: y, width: w, height: h)
            content.addSubview(view)
        }
        func label(_ title: String, _ y: CGFloat) {
            let field = NSTextField(labelWithString: title)
            field.font = .systemFont(ofSize: 13, weight: .semibold)
            place(field, 24, y, 125, 22)
        }
        label("全局截图快捷键", 411)
        record.bezelStyle = .rounded
        record.target = self
        record.action = #selector(begin)
        place(record, 149, 407, 280)
        for (i, pair) in Modifiers.labels.enumerated() {
            let check = NSButton(checkboxWithTitle: pair.1, target: self, action: #selector(selectKey))
            checks.append(check)
            place(check, 26 + CGFloat(i) * 70, 362, 63)
        }
        keys.addItems(withTitles: Shortcut.keys.map { $0.0 })
        keys.target = self
        keys.action = #selector(selectKey)
        place(keys, 307, 362, 122)
        for (i, key) in Shortcut.presets.enumerated() {
            let button = NSButton(title: key.display, target: self, action: #selector(preset(_:)))
            button.setButtonType(.pushOnPushOff)
            button.tag = i
            presets.append(button)
            place(button, 22 + CGFloat(i) * 103, 319, 99)
        }
        let divider = NSBox()
        divider.boxType = .separator
        place(divider, 24, 300, 406, 1)
        label("默认文件格式", 255)
        format.addItems(withTitles: ["PNG", "JPG"])
        format.selectItem(at: model.format == .png ? 0 : 1)
        place(format, 307, 253, 122)
        let status = SMAppService.mainApp.status
        login.state = status == .enabled || status == .requiresApproval ? .on : .off
        place(login, 24, 207, 245)
        let manage = NSButton(title: "系统登录项…", target: self, action: #selector(manageLogin))
        place(manage, 300, 207, 129)
        startupUpdates.state = model.checkUpdatesOnStartup ? .on : .off
        place(startupUpdates, 24, 167, 406)
        let version = NSTextField(labelWithString: "NanoSnip v\(updater.version)")
        place(version, 24, 130, 266, 22)
        let update = NSButton(title: "检查更新", target: self, action: #selector(checkUpdate))
        place(update, 300, 127, 129)
        message.textColor = .systemRed
        place(message, 25, 64, 404, 52)
        let cancel = NSButton(title: "取消", target: self, action: #selector(cancelChanges))
        cancel.keyEquivalent = "\u{1b}"
        place(cancel, 229, 18, 96)
        save.title = "保存"
        save.bezelStyle = .rounded
        save.keyEquivalent = "\r"
        save.target = self
        save.action = #selector(persist)
        place(save, 332, 18, 97)
        sync()
    }
    required init?(coder: NSCoder) { fatalError() }
    func windowWillClose(_ notification: Notification) { onClose() }
    func windowDidResignKey(_ notification: Notification) {
        if recording { sync() }
    }
    func showError(_ text: String) { message.stringValue = text }
    @objc private func manageLogin() { SMAppService.openSystemSettingsLoginItems() }
    @objc private func checkUpdate() { updater.check(manual: true) }
    @objc private func cancelChanges() { window?.close() }
    @objc private func begin() {
        if recording { sync(); return }
        recording = true
        message.stringValue = ""
        save.isEnabled = false
        record.title = "请按快捷键 · Esc 取消"
        window?.makeFirstResponder(nil)
    }

    func currentPressed() {
        if recording {
            model.shortcut = Settings.load().shortcut
            sync()
        }
    }
    private func handle(_ event: NSEvent) -> Bool {
        guard recording else { return false }
        if event.type == .leftMouseDown { sync(); return false }
        guard event.type == .keyDown || event.type == .flagsChanged else { return false }
        var mods: Modifiers = []
        let flags = event.modifierFlags
        if flags.contains(.command) { mods.insert(.command) }
        if flags.contains(.shift) { mods.insert(.shift) }
        if flags.contains(.control) { mods.insert(.control) }
        if flags.contains(.option) { mods.insert(.option) }
        if event.type == .flagsChanged {
            record.title = mods.symbols + " …"
        } else {
            if Int(event.keyCode) != kVK_Escape { model.shortcut = Shortcut(UInt32(event.keyCode), mods) }
            sync()
        }
        return true
    }

    @objc private func preset(_ sender: NSButton) {
        model.shortcut = Shortcut.presets[sender.tag]
        sync()
    }
    @objc private func selectKey() {
        var mods: Modifiers = []
        for (i, button) in checks.enumerated() where button.state == .on {
            mods.insert(Modifiers.labels[i].0)
        }
        let index = keys.indexOfSelectedItem
        if index >= 0 { model.shortcut.key = Shortcut.keys[index].1 }
        model.shortcut.modifiers = mods
        sync()
    }
    private func sync() {
        recording = false
        let key = model.shortcut
        record.title = key.display + "    ·    点击录制"
        keys.selectItem(at: Shortcut.keys.firstIndex { $0.1 == key.key } ?? -1)
        for (i, button) in checks.enumerated() {
            button.state = key.modifiers.contains(Modifiers.labels[i].0) ? .on : .off
        }
        for (i, button) in presets.enumerated() {
            button.state = key == Shortcut.presets[i] ? .on : .off
        }
        do {
            try hotKey.probe(key)
            message.stringValue = ""
            save.isEnabled = true
        } catch {
            showError(error.localizedDescription)
            save.isEnabled = false
        }
    }
    @objc private func persist() {
        guard !recording else { return }
        model.format = format.indexOfSelectedItem == 0 ? .png : .jpg
        model.checkUpdatesOnStartup = startupUpdates.state == .on
        do {
            try hotKey.change(to: model.shortcut) {
                let service = SMAppService.mainApp
                let enabled = service.status == .enabled || service.status == .requiresApproval
                if login.state == .on && !enabled { try service.register() }
                if login.state == .off && enabled { try service.unregister() }
                try model.save()
            }
            if login.state == .on && SMAppService.mainApp.status == .requiresApproval {
                SMAppService.openSystemSettingsLoginItems()
            }
            window?.close()
        } catch { showError(error.localizedDescription) }
    }
}
