import CoreGraphics
import Darwin
import Foundation
import UniformTypeIdentifiers

public struct ClipboardCapture: Sendable {
    public let png: Data
    public let tiff: Data
    public let file: AutoSave?

    public init(job: ExportJob, settings: Settings) throws {
        let image = try job.render()
        png = try ExportJob.encode(image, as: .png)
        tiff = try ExportJob.encode(image, as: .tiff)
        if settings.autoSaveCapture {
            file = settings.format == .png ? .png(png) : .jpg(image)
        } else {
            file = nil
        }
    }
}

// Defer optional JPEG encoding until the clipboard has succeeded. PNG can reuse its bytes.
public enum AutoSave: Sendable {
    case png(Data)
    case jpg(CGImage)

    @discardableResult
    public func write(in directory: URL, now: Date = Date()) throws -> URL {
        let manager = FileManager.default
        try manager.createDirectory(at: directory, withIntermediateDirectories: true)
        let format: SaveFormat
        let data: Data
        switch self {
        case .png(let bytes):
            format = .png
            data = bytes
        case .jpg(let image):
            format = .jpg
            data = try ExportJob.encode(image, as: .jpeg)
        }

        // Stage beside the destination. An exclusive rename publishes only complete files
        // and cannot replace a file created between the existence check and the rename.
        let temp = directory.appendingPathComponent(".NanoSnip-\(UUID().uuidString).tmp")
        try data.write(to: temp, options: .withoutOverwriting)
        defer { try? manager.removeItem(at: temp) }
        var conflicts = Set<URL>()
        while true {
            let url = Settings.makeAutoSaveURL(in: directory, format: format, now: now) {
                conflicts.contains($0) || manager.fileExists(atPath: $0.path)
            }
            if renamex_np(temp.path, url.path, UInt32(RENAME_EXCL)) == 0 { return url }
            let code = errno
            guard code == EEXIST else { throw POSIXError(POSIXErrorCode(rawValue: code) ?? .EIO) }
            conflicts.insert(url)
        }
    }
}
