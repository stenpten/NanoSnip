import AppKit
import CoreGraphics
import UniformTypeIdentifiers
import NanoSnipCore

extension Canvas {
    func prepare(_ tool: Tool) {
        guard tool.isEffect, workers[tool] == nil, effects[tool] == nil else { return }
        let task = Task.detached(priority: .userInitiated) { [source] in
            try autoreleasepool {
                try Task.checkCancellation()
                if tool == .mosaic { return try Effects.mosaic(source) }
                return try Effects.blur(source)
            }
        }
        workers[tool] = task
        Task { @MainActor [weak self] in
            let result = await task.result
            guard let self, self.session != nil else { return }
            if case .success(let image) = result { self.effects[tool] = image }
            self.workers[tool] = nil
            self.completed.needsDisplay = true
            self.live.needsDisplay = true
        }
    }

    func askDestination() {
        let settings = Settings.load()
        let panel = NSSavePanel()
        let picker = NSPopUpButton(frame: NSRect(x: 0, y: 0, width: 160, height: 28), pullsDown: false)
        picker.addItems(withTitles: ["PNG", "JPG"])
        picker.selectItem(at: settings.format == .png ? 0 : 1)
        picker.target = self
        picker.action = #selector(changeFormat(_:))
        panel.accessoryView = picker
        panel.allowedContentTypes = [settings.format == .png ? .png : .jpeg]
        panel.canCreateDirectories = true
        panel.directoryURL = settings.resolvedDirectory
        panel.nameFieldStringValue = "NanoSnip-\(Int(Date().timeIntervalSince1970)).\(settings.format.rawValue)"
        savePanel = panel
        session?.setSaving(true)
        panel.begin { [weak self, weak panel] response in
            guard let self, self.session != nil else { return }
            let destination = panel?.url
            self.savePanel = nil
            self.session?.setSaving(false)
            self.window?.makeKeyAndOrderFront(nil)
            if response == .OK, let url = destination {
                self.export(to: url, format: picker.indexOfSelectedItem == 0 ? .png : .jpg)
            } else {
                self.refresh()
            }
        }
    }

    @objc private func changeFormat(_ picker: NSPopUpButton) {
        guard let panel = savePanel else { return }
        let format: SaveFormat = picker.indexOfSelectedItem == 0 ? .png : .jpg
        let base = (panel.nameFieldStringValue as NSString).deletingPathExtension
        panel.allowedContentTypes = [format == .png ? .png : .jpeg]
        panel.nameFieldStringValue = base + "." + format.rawValue
    }

    func export(to url: URL?, format: SaveFormat? = nil) {
        guard let area = selection, !area.isEmpty, !busy else { return }
        let items = history.items
        let required = Set(items.map(\.tool).filter { $0.isEffect })
        for tool in required { prepare(tool) }
        let pending = workers.filter { required.contains($0.key) }
        let cached = effects.filter { required.contains($0.key) }
        palette.isHidden = true
        exportTask = Task { @MainActor [weak self, source] in
            do {
                var ready = cached
                for (tool, worker) in pending {
                    ready[tool] = try await worker.value
                }
                try Task.checkCancellation()
                let job = ExportJob(source: source, area: area, items: items, effects: ready)
                let settings = Settings.load()
                let encoding = Task.detached(priority: .userInitiated) { () throws -> ClipboardCapture? in
                    try autoreleasepool {
                        guard let url else { return try ClipboardCapture(job: job, settings: settings) }
                        let data = try job.encode(format ?? settings.format)
                        try Task.checkCancellation()
                        try data[0].write(to: url, options: .atomic)
                        return nil
                    }
                }
                self?.encoder = encoding
                let copy = try await encoding.value
                try Task.checkCancellation()
                guard let self, let session = self.session else { return }
                if let url {
                    var updated = settings
                    updated.directory = url.deletingLastPathComponent()
                    try? updated.save()
                } else if let copy {
                    let item = NSPasteboardItem()
                    guard item.setData(copy.png, forType: .png), item.setData(copy.tiff, forType: .tiff)
                    else { throw RasterError.encoding }
                    let board = NSPasteboard.general
                    board.clearContents()
                    guard board.writeObjects([item]) else { throw RasterError.encoding }
                }
                session.close()
                if let file = copy?.file {
                    Self.saveCopy(file, settings: settings)
                }
            } catch {
                guard !Task.isCancelled, let self, let session = self.session else { return }
                self.encoder = nil
                self.exportTask = nil
                session.setSaving(true)
                let alert = NSAlert()
                alert.messageText = "导出失败"
                alert.informativeText = error.localizedDescription + " 请重试，或取消本次截图。"
                alert.runModal()
                session.setSaving(false)
                self.window?.makeKeyAndOrderFront(nil)
                self.refresh()
            }
        }
    }

    // The session is already closed. Keep the optional write independent of the canvas
    // and its cancellation, even when a removable drive is slow or unavailable.
    private static func saveCopy(_ file: AutoSave, settings: Settings) {
        let now = Date()
        Task.detached(priority: .utility) {
            do {
                try autoreleasepool { _ = try file.write(in: settings.resolvedDirectory, now: now) }
            } catch {
                let detail = error.localizedDescription
                await MainActor.run {
                    let alert = NSAlert()
                    alert.messageText = "截图已复制，自动保存失败"
                    alert.informativeText = detail
                    alert.runModal()
                }
            }
        }
    }
}
