import AppKit
import Carbon
import NanoSnipCore

private let signature: OSType = 0x4E534E50 // NSNP

private func hotKeyCallback(_ next: EventHandlerCallRef?, _ event: EventRef?,
                            _ userData: UnsafeMutableRawPointer?) -> OSStatus {
    var value = EventHotKeyID(signature: 0, id: 0)
    let status = GetEventParameter(event, EventParamName(kEventParamDirectObject),
                                   EventParamType(typeEventHotKeyID), nil,
                                   numericCast(MemoryLayout<EventHotKeyID>.size), nil, &value)
    guard status == noErr, value.signature == signature else { return OSStatus(eventNotHandledErr) }
    let id = value.id
    Task { @MainActor in (NSApp.delegate as? AppDelegate)?.pressed(id) }
    return noErr
}

@MainActor
final class GlobalHotKey {
    private var handler: EventHandlerRef?
    private var active: EventHotKeyRef?
    private var current: Shortcut?
    private var counter: UInt32 = 0
    private var activeID: UInt32 = 0
    private(set) var paused = false

    enum Failure: LocalizedError {
        case invalid, conflict(OSStatus), handler, unregister
        var errorDescription: String? {
            switch self {
            case .invalid: return "请选择 ⌘、⌥ 或 ⌃ 搭配主键，或单独使用 F1–F20。"
            case .conflict(let status): return "快捷键已被占用或系统不允许注册（\(status)），请换一个组合。"
            case .handler: return "无法安装全局快捷键处理程序。"
            case .unregister: return "无法释放快捷键，请重试。"
            }
        }
    }

    func install() throws {
        var type = EventTypeSpec(eventClass: OSType(kEventClassKeyboard),
                                 eventKind: UInt32(kEventHotKeyPressed))
        guard InstallEventHandler(GetApplicationEventTarget(), hotKeyCallback, 1, &type, nil,
                                  &handler) == noErr else { throw Failure.handler }
    }
    func matches(_ id: UInt32) -> Bool { active != nil && id == activeID }

    func suspend() throws {
        if let active, UnregisterEventHotKey(active) != noErr { throw Failure.unregister }
        active = nil
        current = nil
        paused = true
    }

    func resume() throws {
        paused = false
        try change(to: Settings.load().shortcut) {}
    }

    private func register(_ key: Shortcut) throws -> EventHotKeyRef {
        guard key.valid else { throw Failure.invalid }
        guard handler != nil else { throw Failure.handler }
        counter &+= 1
        var ref: EventHotKeyRef?
        let id = EventHotKeyID(signature: signature, id: counter)
        let status = RegisterEventHotKey(key.key, key.modifiers.rawValue, id,
                                         GetApplicationEventTarget(), 0, &ref)
        guard status == noErr, let ref else { throw Failure.conflict(status) }
        return ref
    }
    func probe(_ key: Shortcut) throws {
        if key != current, UnregisterEventHotKey(try register(key)) != noErr { throw Failure.unregister }
    }
    func change(to key: Shortcut, commit: () throws -> Void) throws {
        if paused {
            try probe(key)
            try commit()
            return
        }
        if key == current {
            try commit()
            return
        }
        let candidate = try register(key)
        let id = counter
        do { try commit() } catch {
            UnregisterEventHotKey(candidate)
            throw error
        }
        if let active { UnregisterEventHotKey(active) }
        active = candidate
        activeID = id
        current = key
    }
    func stop() {
        if let active { UnregisterEventHotKey(active) }
        if let handler { RemoveEventHandler(handler) }
        handler = nil
        active = nil
        current = nil
    }
}
