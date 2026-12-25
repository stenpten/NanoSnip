import AppKit
import CoreGraphics
@preconcurrency import ScreenCaptureKit
import NanoSnipCore

private struct Display: Sendable {
    let id: CGDirectDisplayID
    let width: Int
    let height: Int
    @MainActor init?(_ screen: NSScreen) {
        guard let number = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")]
                as? NSNumber else { return nil }
        id = number.uint32Value
        let size = screen.convertRectToBacking(screen.frame).size
        width = Int(size.width.rounded())
        height = Int(size.height.rounded())
    }
}

private enum CaptureError: LocalizedError {
    case unavailable
    var errorDescription: String? { "无法获取显示器原始分辨率图像。请检查屏幕录制权限及显示器连接。" }
}

private enum Screens {
    static func take(_ displays: [Display]) async throws -> [CGDirectDisplayID: CGImage] {
        let content: SCShareableContent?
        if #available(macOS 14.0, *) {
            content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        } else {
            content = nil
        }
        return try await withThrowingTaskGroup(of: (CGDirectDisplayID, CGImage).self) { group in
            for display in displays {
                let target = content?.displays.first { $0.displayID == display.id }
                group.addTask { @Sendable [display, target] in
                    try Task.checkCancellation()
                    let image: CGImage
                    if #available(macOS 14.0, *) {
                        guard let target else { throw CaptureError.unavailable }
                        let filter = SCContentFilter(display: target, excludingWindows: [])
                        let config = SCStreamConfiguration()
                        config.width = display.width
                        config.height = display.height
                        config.showsCursor = false
                        image = try await SCScreenshotManager.captureImage(contentFilter: filter,
                                                                          configuration: config)
                    } else {
                        guard let frame = autoreleasepool(invoking: { CGDisplayCreateImage(display.id) })
                        else { throw CaptureError.unavailable }
                        image = frame
                    }
                    guard image.width == display.width, image.height == display.height else {
                        throw CaptureError.unavailable
                    }
                    return (display.id, image)
                }
            }
            var frames: [CGDirectDisplayID: CGImage] = [:]
            for try await (id, image) in group { frames[id] = image }
            return frames
        }
    }
}

@MainActor
private final class OverlayPanel: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}

@MainActor
final class CaptureSession: NSObject {
    private var panels: [OverlayPanel] = []
    private var capture: Task<Void, Never>?
    private var onClose: (@MainActor () -> Void)?
    private weak var active: Canvas?
    private var saving = false

    init(onClose: @escaping @MainActor () -> Void) { self.onClose = onClose }

    static func hasPermission() -> Bool {
        if CGPreflightScreenCaptureAccess() || CGRequestScreenCaptureAccess() { return true }
        let alert = NSAlert()
        alert.messageText = "需要允许屏幕录制"
        alert.informativeText = "请在「隐私与安全性」中允许 NanoSnip 录制屏幕，然后按系统提示重新打开应用。截图仅在本机处理。"
        alert.addButton(withTitle: "打开系统设置")
        alert.addButton(withTitle: "稍后")
        NSApp.activate(ignoringOtherApps: true)
        if alert.runModal() == .alertFirstButtonReturn,
           let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture") {
            NSWorkspace.shared.open(url)
        }
        return false
    }

    func start(windowBounds: [CGRect]? = nil) {
        NotificationCenter.default.addObserver(self, selector: #selector(displaysChanged(_:)),
            name: NSApplication.didChangeScreenParametersNotification, object: nil)
        let screens = NSScreen.screens
        let displays = screens.compactMap { Display($0) }
        capture = Task { @MainActor [weak self] in
            do {
                guard displays.count == screens.count, !displays.isEmpty else {
                    throw CaptureError.unavailable
                }
                let frames = try await Screens.take(displays)
                try Task.checkCancellation()
                try autoreleasepool {
                    guard let self else { return }
                    let windows = windowBounds ?? Self.visibleWindows().map(\.bounds)
                    for (screen, display) in zip(screens, displays) {
                        guard let image = frames[display.id] else { throw CaptureError.unavailable }
                        try self.show(screen, display.id, image, windows)
                    }
                    NSApp.activate(ignoringOtherApps: true)
                    for panel in self.panels { panel.orderFrontRegardless() }
                    let focus = self.panels.first { $0.frame.contains(NSEvent.mouseLocation) }
                    (focus ?? self.panels.first)?.makeKey()
                    (focus?.contentView as? Canvas)?.updateHover()
                }
            } catch {
                if !Task.isCancelled {
                    self?.close()
                    NSAlert(error: error).runModal()
                }
            }
        }
    }

    struct VisibleWindow {
        let bounds: CGRect
        let ownerPID: Int32
        let layer: Int
    }

    static func visibleWindows() -> [VisibleWindow] {
        let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements],
                                              kCGNullWindowID) as? [[String: Any]] ?? []
        return list.compactMap { row in
            guard let layer = row[kCGWindowLayer as String] as? Int, layer == 0,
                  (row[kCGWindowAlpha as String] as? Double ?? 1) > 0,
                  let bounds = row[kCGWindowBounds as String] as? NSDictionary,
                  let rect = CGRect(dictionaryRepresentation: bounds as CFDictionary),
                  rect.width > 1, rect.height > 1 else { return nil }
            let owner = (row[kCGWindowOwnerPID as String] as? NSNumber)?.int32Value ?? 0
            return VisibleWindow(bounds: rect, ownerPID: owner, layer: layer)
        }
    }

    private func show(_ screen: NSScreen, _ id: CGDirectDisplayID,
                      _ image: CGImage, _ windows: [CGRect]) throws {
        let panel = OverlayPanel(contentRect: screen.frame, styleMask: [.borderless],
                                 backing: .buffered, defer: false)
        panel.isReleasedWhenClosed = false
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        panel.hasShadow = false
        panel.hidesOnDeactivate = false
        panel.isFloatingPanel = true
        panel.level = .screenSaver
        panel.acceptsMouseMovedEvents = true
        panel.setFrame(screen.frame, display: false)
        let bounds = CGDisplayBounds(id)
        let sx = CGFloat(image.width) / bounds.width
        let sy = CGFloat(image.height) / bounds.height
        let local = windows.compactMap { rect -> CGRect? in
            let r = rect.intersection(bounds)
            guard !r.isNull else { return nil }
            return CGRect(x: (r.minX - bounds.minX) * sx, y: (r.minY - bounds.minY) * sy,
                          width: r.width * sx, height: r.height * sy).integral
        }
        let canvas = try Canvas(size: screen.frame.size, image: image, windows: local, session: self)
        panel.contentView = canvas
        panel.makeFirstResponder(canvas)
        panels.append(panel)
    }

    func focus(_ canvas: Canvas) -> Bool {
        guard !saving else { return false }
        if let active, active !== canvas {
            guard !active.busy, active.editor == nil, !active.history.canUndo, !active.history.canRedo else {
                active.window?.makeKey()
                return false
            }
            active.selection = nil
            active.refresh()
        }
        active = canvas
        canvas.window?.makeKey()
        for panel in panels where panel !== canvas.window {
            (panel.contentView as? Canvas)?.hideHover()
        }
        return true
    }

    func canHover(_ canvas: Canvas) -> Bool { active == nil || active === canvas }

    func setSaving(_ value: Bool) {
        saving = value
        for panel in panels {
            panel.ignoresMouseEvents = value
            panel.level = value ? .normal : .screenSaver
        }
    }

    @objc private func displaysChanged(_ notification: Notification) { close() }

    func close() {
        guard let finish = onClose else { return }
        onClose = nil
        NotificationCenter.default.removeObserver(self)
        capture?.cancel()
        capture = nil
        autoreleasepool {
            for panel in panels {
                (panel.contentView as? Canvas)?.dispose()
                panel.orderOut(nil)
                panel.contentView = nil
                panel.close()
            }
            panels.removeAll()
        }
        finish()
    }
}
