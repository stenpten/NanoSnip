package main

import (
	"encoding/base64"
	"errors"
	"fmt"
	"path/filepath"
	"strconv"
	"strings"
	"syscall"
	"unicode/utf8"
	"unsafe"
)

const (
	trayMessage     = 0x8001
	operationDone   = 0x8002
	startCapture    = 0x8003
	settingsMessage = 0x8004
	startupCheck    = 0x8005
	checkMessage    = 0x8006
	installMessage  = 0x8007
)

var (
	shell                  = syscall.NewLazyDLL("shell32.dll")
	notify                 = shell.NewProc("Shell_NotifyIconW")
	queryNotificationState = shell.NewProc("SHQueryUserNotificationState")
	createIcon             = user.NewProc("CreateIconIndirect")
	destroyIcon            = user.NewProc("DestroyIcon")
	createBitmap           = gdi.NewProc("CreateBitmap")
	createMenu             = user.NewProc("CreatePopupMenu")
	appendMenu             = user.NewProc("AppendMenuW")
	trackMenu              = user.NewProc("TrackPopupMenuEx")
	destroyMenu            = user.NewProc("DestroyMenu")
	getCursor              = user.NewProc("GetCursorPos")
	foreground             = user.NewProc("SetForegroundWindow")
	post                   = user.NewProc("PostMessageW")
	registerHotkey         = user.NewProc("RegisterHotKey")
	unregisterHotkey       = user.NewProc("UnregisterHotKey")
)

type tray struct {
	window, icon, hotkey              uintptr
	config                            settings
	busy, paused                      bool
	editor                            editor
	results                           chan result
	settingsCalls                     chan settingsCall
	available                         *release
	checking, notifyCheck, installing bool
	checkReply                        chan string
	checked                           chan updateResult
	installDone                       chan error
}

type iconInfo struct {
	icon, x, y  uint32
	mask, color uintptr
}

type notifyData struct {
	size                uint32
	window              uintptr
	id, flags, callback uint32
	icon                uintptr
	tip                 [128]uint16
	state, stateMask    uint32
	info                [256]uint16
	timeout             uint32
	title               [64]uint16
	infoFlags           uint32
	guid                [16]byte
	balloonIcon         uintptr
}

func icon() uintptr {
	const n = 32
	head := topDown(n, n)
	var pixels *uint32
	color, _, _ := createDIB.Call(0, uintptr(unsafe.Pointer(&head)), 0, uintptr(unsafe.Pointer(&pixels)), 0, 0)
	if color == 0 {
		return 0
	}
	defer deleteObject.Call(color)
	mask, _, _ := createBitmap.Call(n, n, 1, 1, 0)
	if mask == 0 {
		return 0
	}
	defer deleteObject.Call(mask)
	// Mirror a quarter of the blue tile, leaving four white finder corners.
	buf := unsafe.Slice(pixels, n*n)
	for i := range buf {
		x, y := min(i%n, n-1-i%n), min(i/n, n-1-i/n)
		if x < 7 && y < 7 && (7-x)*(7-x)+(7-y)*(7-y) > 52 {
			buf[i] = 0
			continue
		}
		buf[i] = 0xff3370ff
		if x >= 6 && y >= 6 && x < 14 && y < 14 && (x < 9 || y < 9) || x >= 14 && y >= 14 {
			buf[i] = 0xffffffff
		}
	}
	ii := iconInfo{icon: 1, mask: mask, color: color}
	h, _, _ := createIcon.Call(uintptr(unsafe.Pointer(&ii)))
	return h
}

func put(dst []uint16, text string) {
	buf, err := syscall.UTF16FromString(text)
	if err == nil {
		copy(dst[:len(dst)-1], buf)
	}
}

func (t *tray) data() notifyData {
	return notifyData{size: uint32(unsafe.Sizeof(notifyData{})), window: t.window, id: 1, callback: trayMessage, icon: t.icon}
}

func (t *tray) tooltip() string {
	if t.paused {
		return "NanoSnip（快捷键已暂停）"
	}
	return "NanoSnip"
}

func (t *tray) add() bool {
	n := t.data()
	n.flags = 7
	put(n.tip[:], t.tooltip())
	ok, _, _ := notify.Call(0, uintptr(unsafe.Pointer(&n)))
	return ok != 0
}

func (t *tray) balloon(message string, warning bool) {
	n := t.data()
	n.flags = 16
	n.infoFlags = 1
	if warning {
		n.infoFlags = 2
	}
	put(n.title[:], "NanoSnip")
	put(n.info[:], message)
	notify.Call(1, uintptr(unsafe.Pointer(&n)))
}

func (t *tray) dispose() {
	if t.hotkey != 0 {
		unregisterHotkey.Call(t.window, t.hotkey)
	}
	n := t.data()
	notify.Call(2, uintptr(unsafe.Pointer(&n)))
	destroyIcon.Call(t.icon)
}

func (t *tray) togglePause() {
	if !t.paused {
		if t.hotkey != 0 {
			if ok, _, _ := unregisterHotkey.Call(t.window, t.hotkey); ok == 0 {
				t.balloon("无法暂停快捷键，请重试。", true)
				return
			}
			t.hotkey = 0
		}
		t.paused = true
	} else {
		t.paused = false
		if err := t.apply(t.config); err != nil {
			t.balloon(err.Error(), true)
		}
	}
	n := t.data()
	n.flags = 4 // NIF_TIP
	put(n.tip[:], t.tooltip())
	notify.Call(1, uintptr(unsafe.Pointer(&n))) // NIM_MODIFY
	if t.paused {
		t.balloon("已暂停全局快捷键（游戏模式），右键托盘可随时恢复。", false)
	}
}

func (t *tray) menu() {
	menu, _, _ := createMenu.Call()
	if menu == 0 {
		return
	}
	defer destroyMenu.Call(menu)
	add := func(id, flags uintptr, title string) {
		appendMenu.Call(menu, flags, id, uintptr(unsafe.Pointer(wide(title))))
	}
	var check, pauseCheck, disabled uintptr
	if t.config.AutoStart {
		check = 8
	}
	if t.busy || t.installing {
		disabled = 1
	}
	label := t.config.label()
	if t.paused {
		label = "已暂停（游戏模式）"
		pauseCheck = 8
	} else if t.hotkey == 0 {
		label += "（冲突）"
	}
	add(1, disabled, "截图\t"+label)
	add(6, pauseCheck|disabled, "暂停快捷键（游戏模式）")
	add(2, disabled, "偏好设置")
	add(3, check|disabled, "开机自动启动")
	offer := t.available
	switch {
	case t.installing:
		add(5, 1, "正在准备更新…")
	case t.checking:
		add(5, 1, "正在检查更新…")
	case offer != nil:
		add(5, disabled, "发现新版本 v"+strings.TrimPrefix(offer.Tag, "v")+"（点击更新）")
	default:
		add(5, disabled, "检查更新... (v"+appVersion+")")
	}
	add(0, 0x800, "")
	if t.installing {
		add(4, 1, "退出")
	} else {
		add(4, 0, "退出")
	}
	var pt [2]int32
	getCursor.Call(uintptr(unsafe.Pointer(&pt)))
	foreground.Call(t.window)
	id, _, _ := trackMenu.Call(menu, 0x102, uintptr(pt[0]), uintptr(pt[1]), t.window, 0)
	post.Call(t.window, 0, 0, 0)
	switch id {
	case 1:
		t.request(false)
	case 2:
		t.request(true)
	case 6:
		t.togglePause()
	case 3:
		if t.busy {
			return
		}
		enabled := !t.config.AutoStart
		if err := setAuto(enabled); err != nil {
			t.balloon("无法更新开机自启："+err.Error(), true)
			return
		}
		t.config.AutoStart = enabled
		if err := saveSettings(t.config); err != nil {
			t.balloon("无法保存设置："+err.Error(), true)
		}
	case 4:
		post.Call(t.window, 0x10, 0, 0)
	case 5:
		if t.busy || t.installing {
			return
		}
		if offer != nil && offer == t.available && !t.checking {
			t.install(offer)
		} else {
			t.beginCheck(true, nil)
		}
	}
}

var errConflict = errors.New("快捷键已被占用")

// Keep the current ID registered throughout both probing and persistence.
func (t *tray) reserve(next settings) (uintptr, error) {
	if !next.validHotkey() {
		return 0, fmt.Errorf("无效的快捷键组合")
	}
	if t.hotkey != 0 && next.HotkeyModifiers == t.config.HotkeyModifiers && next.HotkeyKey == t.config.HotkeyKey {
		return t.hotkey, nil
	}
	id := 1 + t.hotkey%2
	ok, _, err := registerHotkey.Call(t.window, id, uintptr(next.HotkeyModifiers)|0x4000, keys[next.HotkeyKey].vk)
	if ok == 0 {
		if err == syscall.Errno(1409) { // ERROR_HOTKEY_ALREADY_REGISTERED
			return 0, fmt.Errorf("%w：%s，请在偏好设置中更换。", errConflict, next.label())
		}
		return 0, fmt.Errorf("无法注册快捷键 %s：%v", next.label(), err)
	}
	return id, nil
}

func (t *tray) activate(next settings, id uintptr) {
	if t.hotkey != 0 && t.hotkey != id {
		unregisterHotkey.Call(t.window, t.hotkey)
	}
	t.hotkey, t.config = id, next
}

func (t *tray) apply(next settings) error {
	id, err := t.reserve(next)
	if err == nil {
		t.activate(next, id)
	}
	return err
}

func (t *tray) persist(next settings, capture *captureSettings) error {
	changed := next.AutoStart != t.config.AutoStart
	if changed {
		if err := setAuto(next.AutoStart); err != nil {
			return fmt.Errorf("无法更新开机自启：%v", err)
		}
	}
	if err := savePreferences(next, capture); err != nil {
		if changed {
			if restoreErr := setAuto(t.config.AutoStart); restoreErr != nil {
				t.config.AutoStart = autoEnabled()
				return fmt.Errorf("保存失败，无法恢复开机自启：%v", restoreErr)
			}
		}
		return fmt.Errorf("无法保存设置，请检查配置目录权限。")
	}
	return nil
}

func (t *tray) handleSettings(command string) string {
	if command == "Reload" {
		s, err := loadSettings()
		if err != nil {
			return "Error 无法重新读取设置。"
		}
		t.config.CheckUpdatesOnStartup = s.CheckUpdatesOnStartup
		t.config.SuppressInFullscreen = s.SuppressInFullscreen
		return "OK"
	}
	fields := strings.Fields(command)
	// A base64 UTF-8 path keeps spaces and non-ASCII characters in one pipe field.
	// Older editors omit the trailing DND flag and/or the capture fields.
	next := t.config
	if len(fields) == 9 && fields[0] == "ApplySettings" {
		if fields[8] != "0" && fields[8] != "1" {
			return "Error 无效的免打扰设置。"
		}
		next.SuppressInFullscreen = fields[8] == "1"
		fields = fields[:8]
	}
	var capture *captureSettings
	if len(fields) == 8 && fields[0] == "ApplySettings" {
		dir, err := base64.StdEncoding.DecodeString(fields[7])
		if (fields[6] != "0" && fields[6] != "1") || err != nil || !utf8.Valid(dir) ||
			!filepath.IsAbs(string(dir)) || strings.ContainsAny(string(dir), "\x00\r\n") {
			return "Error 无效的截图保存设置。"
		}
		capture = &captureSettings{AutoSaveCapture: fields[6] == "1", LastSaveDirectory: string(dir)}
		fields = fields[:6]
	}
	check := len(fields) == 3 && fields[0] == "CheckHotkey"
	if !check && ((len(fields) != 5 && len(fields) != 6) || fields[0] != "ApplySettings" ||
		(len(fields) == 6 && fields[5] != "0" && fields[5] != "1") ||
		(fields[3] != "0" && fields[3] != "1") || (fields[4] != "png" && fields[4] != "jpg")) {
		return "Error 无效的设置请求。"
	}
	mods, errMods := strconv.Atoi(fields[1])
	key, errKey := strconv.Atoi(fields[2])
	if errMods != nil || errKey != nil {
		return "Error 无效的快捷键。"
	}
	next.HotkeyModifiers, next.HotkeyKey = mods, key
	id, err := t.reserve(next)
	if errors.Is(err, errConflict) {
		return "Conflict"
	}
	if err != nil {
		return "Error " + err.Error()
	}
	// Paused shortcuts are probes too. Release them before any file or registry I/O.
	if check || t.paused {
		if id != t.hotkey {
			if ok, _, _ := unregisterHotkey.Call(t.window, id); ok == 0 {
				return "Error 无法释放临时快捷键，请重试。"
			}
		}
		if check {
			return "OK"
		}
		id = 0
	}
	// A failed write must release only the new reservation.
	defer func() {
		if id != 0 && id != t.hotkey {
			unregisterHotkey.Call(t.window, id)
		}
	}()
	next.AutoStart = fields[3] == "1"
	next.DefaultSaveFormat = fields[4]
	if len(fields) == 6 {
		next.CheckUpdatesOnStartup = fields[5] == "1"
	}
	if err = t.persist(next, capture); err != nil {
		return "Error " + err.Error()
	}
	t.activate(next, id)
	if t.paused {
		t.balloon("设置已保存，快捷键仍处于暂停状态（游戏模式）。", false)
	} else {
		t.balloon("设置已保存，按 "+next.label()+" 截图。", false)
	}
	return "OK"
}
