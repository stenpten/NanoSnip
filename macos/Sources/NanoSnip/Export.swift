import AppKit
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
        Task { [weak self] in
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
        panel.directoryURL = settings.directory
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
        exportTask = Task { [weak self, source] in
            do {
                var ready = cached
                for (tool, worker) in pending {
                    ready[tool] = try await worker.value
                }
                try Task.checkCancellation()
                let job = ExportJob(source: source, area: area, items: items, effects: ready)
                let encoding = Task.detached(priority: .userInitiated) {
                    let data = try autoreleasepool { try job.encode(format) }
                    try Task.checkCancellation()
                    if let url { try data[0].write(to: url, options: .atomic) }
                    return data
                }
                self?.encoder = encoding
                let data = try await encoding.value
                try Task.checkCancellation()
                guard let self, let session = self.session else { return }
                if let url {
                    var settings = Settings.load()
                    settings.directory = url.deletingLastPathComponent()
                    try? settings.save()
                } else {
                    let item = NSPasteboardItem()
                    guard item.setData(data[0], forType: .png), item.setData(data[1], forType: .tiff)
                    else { throw RasterError.encoding }
                    let board = NSPasteboard.general
                    board.clearContents()
                    guard board.writeObjects([item]) else { throw RasterError.encoding }
                }
                session.close()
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
}
