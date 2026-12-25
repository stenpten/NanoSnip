package main

import (
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"syscall"
	"time"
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
	if t.busy || t.installing {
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

func notificationState() uint32 {
	var state uint32
	hr, _, _ := queryNotificationState.Call(uintptr(unsafe.Pointer(&state)))
	if int32(hr) < 0 {
		return 0 // Fail open if the shell cannot report a state.
	}
	return state
}

func (t *tray) acceptHotkey(id uintptr, query func() uint32) bool {
	if t.busy || t.installing || t.paused || id == 0 || id != t.hotkey {
		return false
	}
	if t.config.SuppressInFullscreen {
		switch query() {
		case 2, 3: // QUNS_BUSY, QUNS_RUNNING_D3D_FULL_SCREEN
			return false
		}
	}
	return true
}

func windowProc(hwnd, msg, w, l uintptr) uintptr {
	switch msg {
	case 0x312: // WM_HOTKEY: swallow the current binding while preferences are open.
		if app.acceptHotkey(w, notificationState) {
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
			if call.command == "CheckUpdate" {
				app.beginCheck(false, call.reply)
			} else {
				call.reply <- app.handleSettings(call.command)
			}
		default:
		}
	case startupCheck:
		if app.config.CheckUpdatesOnStartup && !app.installing && app.available == nil {
			app.beginCheck(false, nil)
		}
	case checkMessage:
		select {
		case res := <-app.checked:
			app.finishCheck(res)
		default:
		}
	case installMessage:
		select {
		case err := <-app.installDone:
			app.installing = false
			if err == nil {
				destroyWindow.Call(hwnd)
			} else if err != errManual {
				app.balloon(err.Error(), true)
			}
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
		if !app.installing {
			destroyWindow.Call(hwnd)
		}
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
	app.checked = make(chan updateResult, 1)
	app.installDone = make(chan error, 1)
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
	case len(os.Args) > 1 && os.Args[1] == "--update-failed":
		app.balloon("更新失败，已恢复原版本。请从 GitHub 发布页手动更新。", true)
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
	if config.CheckUpdatesOnStartup {
		time.AfterFunc(6*time.Second, func() { post.Call(app.window, startupCheck, 0, 0) })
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
