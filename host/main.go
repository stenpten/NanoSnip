package main

import (
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"syscall"
	"unsafe"
)

var (
	defWindow      = user.NewProc("DefWindowProcW")
	destroyWindow  = user.NewProc("DestroyWindow")
	quit           = user.NewProc("PostQuitMessage")
	taskbarCreated uintptr
	app            tray
)

type windowClass struct {
	style                              uint32
	proc                               uintptr
	classExtra, windowExtra            int32
	instance, icon, cursor, background uintptr
	menu, name                         *uint16
}
type message struct {
	hwnd           uintptr
	id             uint32
	wparam, lparam uintptr
	time           uint32
	x, y           int32
	private        uint32
}
type result struct {
	reply string
	err   error
}
type settingsCall struct {
	command string
	reply   chan string
}
type tray struct {
	window, icon, hotkey uintptr
	config               settings
	busy                 bool
	editor               editor
	results              chan result
	settingsCalls        chan settingsCall
}

// RegisterHotKey must run on the thread that owns the tray window.
// The pipe worker waits for one reply at a time, leaving the message loop free.
func (t *tray) dispatchSettings(command string) string {
	call := settingsCall{command, make(chan string, 1)}
	t.settingsCalls <- call
	if ok, _, _ := post.Call(t.window, settingsMessage, 0, 0); ok == 0 {
		<-t.settingsCalls
		return "Error 无法通知托盘进程，请重试。"
	}
	return <-call.reply
}

func (t *tray) request(preferences bool) {
	if t.busy {
		return
	}
	t.busy = true
	auto := t.config.AutoStart
	go func() {
		reply, err := t.editor.request(preferences, auto)
		t.results <- result{reply, err}
		post.Call(t.window, operationDone, 0, 0)
	}()
}

func windowProc(hwnd, msg, w, l uintptr) uintptr {
	switch msg {
	case 0x312: // WM_HOTKEY: swallow the current binding while preferences are open.
		if !app.busy && app.hotkey != 0 && w == app.hotkey {
			app.request(false)
		}
	case startCapture:
		app.request(false)
	case trayMessage:
		switch l {
		case 0x202:
			app.request(false)
		case 0x205:
			app.menu()
		}
	case settingsMessage:
		select {
		case call := <-app.settingsCalls:
			call.reply <- app.handleSettings(call.command)
		default:
		}
	case operationDone:
		select {
		case res := <-app.results:
			app.busy = false
			switch {
			case res.err != nil:
				app.balloon("操作失败："+res.err.Error(), true)
			case strings.HasPrefix(res.reply, "Done "):
				app.balloon(strings.TrimPrefix(res.reply, "Done "), false)
			}
		default:
		}
	case 0x10:
		destroyWindow.Call(hwnd)
	case 2:
		quit.Call(0)
	case taskbarCreated:
		if app.icon != 0 {
			app.add()
		}
	default:
		value, _, _ := defWindow.Call(hwnd, msg, w, l)
		return value
	}
	return 0
}

func main() {
	runtime.LockOSThread()
	dpi := user.NewProc("SetProcessDpiAwarenessContext")
	if dpi.Find() == nil {
		dpi.Call(^uintptr(3))
	}
	mutex, _, err := kernel.NewProc("CreateMutexW").Call(0, 0, uintptr(unsafe.Pointer(wide("Local\\NanoSnip_Host_Mutex"))))
	if mutex == 0 {
		return
	}
	defer syscall.CloseHandle(syscall.Handle(mutex))
	if err == syscall.ERROR_ALREADY_EXISTS {
		return
	}

	exe, err := os.Executable()
	if err != nil {
		return
	}
	app.editor.exe = filepath.Join(filepath.Dir(exe), "NanoSnip.Editor.exe")
	app.editor.onSettings = app.dispatchSettings
	app.settingsCalls = make(chan settingsCall, 1)
	app.results = make(chan result, 1)
	instance, _, _ := kernel.NewProc("GetModuleHandleW").Call(0)
	taskbarCreated, _, _ = user.NewProc("RegisterWindowMessageW").Call(uintptr(unsafe.Pointer(wide("TaskbarCreated"))))
	wc := windowClass{proc: syscall.NewCallback(windowProc), instance: instance, name: wide("NanoSnipHost")}
	atom, _, _ := user.NewProc("RegisterClassW").Call(uintptr(unsafe.Pointer(&wc)))
	if atom == 0 {
		return
	}
	app.window, _, _ = user.NewProc("CreateWindowExW").Call(0, atom, 0, 0, 0, 0, 0, 0, 0, 0, instance, 0)
	if app.window == 0 {
		return
	}
	app.icon = icon()
	if app.icon == 0 {
		return
	}
	defer app.dispose()
	app.add()
	config, configErr := loadSettings()
	config.AutoStart = autoEnabled()
	app.config = config
	hotkeyErr := app.apply(config)
	captureNow := len(os.Args) > 1 && os.Args[1] == "--capture"
	switch {
	case hotkeyErr != nil:
		app.balloon(hotkeyErr.Error(), true)
	case configErr != nil:
		app.balloon("设置读取失败，已使用默认快捷键。", true)
	case !captureNow:
		app.balloon("按 "+config.label()+" 或单击托盘图标开始截图。", false)
	}
	if captureNow {
		post.Call(app.window, startCapture, 0, 0)
	}
	get := user.NewProc("GetMessageW")
	dispatch := user.NewProc("DispatchMessageW")
	translate := user.NewProc("TranslateMessage")
	var msg message
	for {
		ok, _, _ := get.Call(uintptr(unsafe.Pointer(&msg)), 0, 0, 0)
		if int32(ok) <= 0 {
			return
		}
		translate.Call(uintptr(unsafe.Pointer(&msg)))
		dispatch.Call(uintptr(unsafe.Pointer(&msg)))
	}
}
