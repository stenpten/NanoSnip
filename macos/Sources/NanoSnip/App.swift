import AppKit
import Carbon
import NanoSnipCore

@main
@MainActor
struct NanoSnipApp {
    static func main() {
        let app = NSApplication.shared
        let delegate = AppDelegate()
        app.delegate = delegate
        app.setActivationPolicy(.accessory)
        withExtendedLifetime(delegate) { app.run() }
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private var status: NSStatusItem?
    private let hotKey = GlobalHotKey()
    private let updater = Updater()
    private var session: CaptureSession?
    private var preferences: Preferences?
    private var prompting = false

    func applicationDidFinishLaunching(_ notification: Notification) {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        status = item
        item.button?.image = NSImage(systemSymbolName: "scissors", accessibilityDescription: "NanoSnip")
        item.button?.target = self
        item.button?.action = #selector(click)
        updateStatus()
        item.button?.sendAction(on: [.leftMouseUp, .rightMouseUp])
        updater.scheduleIfEnabled()
        do {
            try hotKey.install()
            try hotKey.change(to: Settings.load().shortcut) {}
        } catch {
            openPreferences()
            preferences?.showError(error.localizedDescription)
        }
    }

    func applicationWillTerminate(_ notification: Notification) {
        hotKey.stop()
        session?.close()
    }

    @objc private func click() {
        guard let button = status?.button else { return }
        if NSApp.currentEvent?.type == .rightMouseUp ||
            NSApp.currentEvent?.modifierFlags.contains(.control) == true {
            let menu = NSMenu()
            menu.addItem(withTitle: "截屏", action: #selector(start), keyEquivalent: "").target = self
            let pause = menu.addItem(withTitle: "暂停快捷键（游戏模式）", action: #selector(togglePause), keyEquivalent: "")
            pause.target = self
            pause.state = hotKey.paused ? .on : .off
            for (title, action) in [("偏好设置…", #selector(openPreferences)),
                                    (updater.menuTitle, #selector(checkUpdate)),
                                    ("退出 NanoSnip", #selector(quit))] {
                menu.addItem(withTitle: title, action: action, keyEquivalent: "").target = self
            }
            menu.popUp(positioning: nil, at: NSPoint(x: 0, y: button.bounds.height), in: button)
        } else {
            start()
        }
    }

    @objc private func quit() { NSApp.terminate(nil) }
    @objc private func checkUpdate() { updater.selectMenuItem() }

    private func updateStatus() {
        status?.button?.appearsDisabled = hotKey.paused
        status?.button?.toolTip = hotKey.paused ? "NanoSnip（快捷键已暂停）" : "NanoSnip"
    }

    @objc private func togglePause() {
        do {
            if hotKey.paused { try hotKey.resume() } else { try hotKey.suspend() }
        } catch {
            openPreferences()
            preferences?.showError(error.localizedDescription)
        }
        updateStatus()
    }

    @objc private func openPreferences() {
        guard session == nil else { return }
        if preferences == nil {
            preferences = Preferences(hotKey: hotKey, updater: updater) { [weak self] in self?.preferences = nil }
        }
        NSApp.activate(ignoringOtherApps: true)
        preferences?.window?.makeKeyAndOrderFront(nil)
    }

    func pressed(_ id: UInt32) {
        guard hotKey.matches(id) else { return }
        if let preferences { preferences.currentPressed(); return }
        guard session == nil, !prompting else { return }
        let ownPID = ProcessInfo.processInfo.processIdentifier
        guard Settings.load().suppressInFullscreen,
              let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier, pid != ownPID else {
            start()
            return
        }
        // Reuse this snapshot for window snapping when the hotkey is accepted.
        let windows = CaptureSession.visibleWindows()
        let displays = NSScreen.screens.compactMap { screen -> CGRect? in
            guard let id = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber
            else { return nil }
            return CGDisplayBounds(id.uint32Value)
        }
        let fullscreen = windows.contains {
            FullscreenDetector.isFullscreenWindow(bounds: $0.bounds, layer: $0.layer, ownerPID: $0.ownerPID,
                                                   frontmostPID: pid, ownPID: ownPID, displays: displays)
        }
        if !fullscreen { startCapture(windowBounds: windows.map(\.bounds)) }
    }

    @objc private func start() { startCapture(windowBounds: nil) }

    private func startCapture(windowBounds: [CGRect]?) {
        guard preferences == nil, session == nil, !prompting else { return }
        prompting = true
        defer { prompting = false }
        guard CaptureSession.hasPermission() else { return }
        let capture = CaptureSession { [weak self] in self?.session = nil }
        session = capture
        capture.start(windowBounds: windowBounds)
    }
}
