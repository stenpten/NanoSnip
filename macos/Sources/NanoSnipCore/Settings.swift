import Foundation

public struct Modifiers: OptionSet, Codable, Sendable {
    public let rawValue: UInt32
    public init(rawValue: UInt32) { self.rawValue = rawValue }

    // Carbon masks. Keep the core independent of an application event loop.
    public static let command = Self(rawValue: 1 << 8)
    public static let shift = Self(rawValue: 1 << 9)
    public static let option = Self(rawValue: 1 << 11)
    public static let control = Self(rawValue: 1 << 12)
    public static let labels: [(Self, String)] = [
        (.command, "⌘"), (.option, "⌥"), (.control, "⌃"), (.shift, "⇧")
    ]
    public var symbols: String {
        Self.labels.compactMap { contains($0.0) ? $0.1 : nil }.joined()
    }
}

public struct Shortcut: Codable, Equatable, Sendable {
    // ANSI virtual key codes, also used when recording with a non-Latin IME.
    public static let keys: [(String, UInt32)] = [
        ("A",0), ("B",11), ("C",8), ("D",2), ("E",14), ("F",3), ("G",5),
        ("H",4), ("I",34), ("J",38), ("K",40), ("L",37), ("M",46), ("N",45),
        ("O",31), ("P",35), ("Q",12), ("R",15), ("S",1), ("T",17), ("U",32),
        ("V",9), ("W",13), ("X",7), ("Y",16), ("Z",6),
        ("0",29), ("1",18), ("2",19), ("3",20), ("4",21), ("5",23),
        ("6",22), ("7",26), ("8",28), ("9",25), ("Space",49),
        ("F1",122), ("F2",120), ("F3",99), ("F4",118), ("F5",96), ("F6",97),
        ("F7",98), ("F8",100), ("F9",101), ("F10",109), ("F11",103), ("F12",111),
        ("F13",105), ("F14",107), ("F15",113), ("F16",106), ("F17",64),
        ("F18",79), ("F19",80), ("F20",90)
    ]
    public static let presets: [Self] = [
        Self(0, [.command, .shift]), Self(0, .option),
        Self(0, [.control, .shift]), Self(122, [])
    ]
    public var key: UInt32
    public var modifiers: Modifiers

    public init(_ key: UInt32, _ modifiers: Modifiers) {
        self.key = key
        self.modifiers = modifiers
    }
    public var name: String? { Self.keys.first { $0.1 == key }?.0 }
    public var display: String { modifiers.symbols + (name ?? "?") }
    public var valid: Bool {
        guard let name, modifiers.isSubset(of: [.control, .command, .option, .shift]) else {
            return false
        }
        return (name.hasPrefix("F") && name.count > 1) ||
            !modifiers.intersection([.command, .option, .control]).isEmpty
    }
}

public enum SaveFormat: String, Codable, Sendable { case png, jpg }

public struct Settings: Codable, Equatable, Sendable {
    public var shortcut = Shortcut.presets[0]
    public var format = SaveFormat.png
    public var directory: URL?
    public var autoSaveCapture = false
    public var suppressInFullscreen = true
    public var checkUpdatesOnStartup = false
    public init() {}

    public init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        shortcut = try values.decode(Shortcut.self, forKey: .shortcut)
        format = try values.decode(SaveFormat.self, forKey: .format)
        directory = try values.decodeIfPresent(URL.self, forKey: .directory)
        autoSaveCapture = try values.decodeIfPresent(Bool.self, forKey: .autoSaveCapture) ?? false
        suppressInFullscreen = try values.decodeIfPresent(Bool.self, forKey: .suppressInFullscreen) ?? true
        checkUpdatesOnStartup = try values.decodeIfPresent(Bool.self, forKey: .checkUpdatesOnStartup) ?? false
    }

    public var resolvedDirectory: URL {
        directory ?? FileManager.default.urls(for: .picturesDirectory, in: .userDomainMask).first
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Pictures", isDirectory: true)
    }

    public static func makeAutoSaveURL(in directory: URL, format: SaveFormat, now: Date = Date(),
                                       exists: (URL) -> Bool = { FileManager.default.fileExists(atPath: $0.path) }) -> URL {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyyMMdd_HHmmss"
        let stem = "NanoSnip_" + formatter.string(from: now)
        var number = 0
        while true {
            let suffix = number == 0 ? "" : "-\(number)"
            let url = directory.appendingPathComponent(stem + suffix + "." + format.rawValue)
            if !exists(url) { return url }
            number += 1
        }
    }

    private enum Invalid: Error { case shortcut }
    private static let key = "NanoSnip.preferences.v1"
    public static func load(from defaults: UserDefaults = .standard) -> Self {
        guard let data = defaults.data(forKey: key),
              var value = try? JSONDecoder().decode(Self.self, from: data) else { return Self() }
        if !value.shortcut.valid { value.shortcut = Shortcut.presets[0] }
        return value
    }
    public func save(to defaults: UserDefaults = .standard) throws {
        guard shortcut.valid else { throw Invalid.shortcut }
        defaults.set(try JSONEncoder().encode(self), forKey: Self.key)
    }
}
