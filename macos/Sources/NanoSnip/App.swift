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
            for (title, action) in [("截屏", #selector(start)), ("偏好设置…", #selector(openPreferences)),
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
        if let preferences { preferences.currentPressed() } else { start() }
    }

    @objc private func start() {
        guard preferences == nil, session == nil, !prompting else { return }
        prompting = true
        defer { prompting = false }
        guard CaptureSession.hasPermission() else { return }
        let capture = CaptureSession { [weak self] in self?.session = nil }
        session = capture
        capture.start()
    }
}
