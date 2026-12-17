package main

import (
	"fmt"
	"syscall"
	"unsafe"
)

const (
	trayMessage   = 0x8001
	operationDone = 0x8002
	startCapture  = 0x8003
)

var (
	notify           = syscall.NewLazyDLL("shell32.dll").NewProc("Shell_NotifyIconW")
	createIcon       = user.NewProc("CreateIconIndirect")
	destroyIcon      = user.NewProc("DestroyIcon")
	createBitmap     = gdi.NewProc("CreateBitmap")
	createMenu       = user.NewProc("CreatePopupMenu")
	appendMenu       = user.NewProc("AppendMenuW")
	trackMenu        = user.NewProc("TrackPopupMenuEx")
	destroyMenu      = user.NewProc("DestroyMenu")
	getCursor        = user.NewProc("GetCursorPos")
	foreground       = user.NewProc("SetForegroundWindow")
	post             = user.NewProc("PostMessageW")
	registerHotkey   = user.NewProc("RegisterHotKey")
	unregisterHotkey = user.NewProc("UnregisterHotKey")
)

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

func (t *tray) add() bool {
	n := t.data()
	n.flags = 7
	put(n.tip[:], "NanoSnip")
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

func (t *tray) menu() {
	menu, _, _ := createMenu.Call()
	if menu == 0 {
		return
	}
	defer destroyMenu.Call(menu)
	add := func(id, flags uintptr, title string) {
		appendMenu.Call(menu, flags, id, uintptr(unsafe.Pointer(wide(title))))
	}
	var check, disabled uintptr
	if t.config.AutoStart {
		check = 8
	}
	if t.busy {
		disabled = 1
	}
	label := t.config.label()
	if t.hotkey == 0 {
		label += "（冲突）"
	}
	add(1, disabled, "截图\t"+label)
	add(2, disabled, "偏好设置")
	add(3, check|disabled, "开机自动启动")
	add(0, 0x800, "")
	add(4, 0, "退出")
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
	}
}

func (t *tray) apply(next settings) error {
	// Register a new ID first so a conflict never destroys the old binding.
	if t.hotkey == 0 || t.config.HotkeyModifiers != next.HotkeyModifiers || t.config.HotkeyKey != next.HotkeyKey {
		id := 1 + t.hotkey%2
		ok, _, _ := registerHotkey.Call(t.window, id, uintptr(next.HotkeyModifiers)|0x4000, keys[next.HotkeyKey].vk)
		if ok == 0 {
			return fmt.Errorf("快捷键 %s 已被占用，请在偏好设置中更换，或单击托盘图标截图。", next.label())
		}
		if t.hotkey != 0 {
			unregisterHotkey.Call(t.window, t.hotkey)
		}
		t.hotkey = id
	}
	t.config = next
	return nil
}

func (t *tray) reload() {
	next, err := loadSettings()
	if err != nil {
		t.balloon(err.Error(), true)
		return
	}
	previous := t.config
	if err = t.apply(next); err != nil {
		if saveErr := saveSettings(previous); saveErr != nil {
			err = fmt.Errorf("%v %v", err, saveErr)
		}
		t.balloon(err.Error(), true)
		return
	}
	if next.AutoStart || previous.AutoStart {
		if err = setAuto(next.AutoStart); err != nil {
			t.config.AutoStart = autoEnabled()
			_ = saveSettings(t.config)
			t.balloon("无法更新开机自启："+err.Error(), true)
			return
		}
	}
	t.balloon("设置已保存，按 "+next.label()+" 截图。", false)
}
