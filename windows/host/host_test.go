package main

import (
	"encoding/base64"
	"encoding/json"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"syscall"
	"testing"
	"time"
	"unsafe"
)

func TestSettings(t *testing.T) {
	old := configPath
	defer func() { configPath = old }()
	configPath = filepath.Join(t.TempDir(), "settings.json")
	s, err := loadSettings()
	if err != nil || !s.SuppressInFullscreen || s.label() != "Ctrl+Shift+A" || keys[s.HotkeyKey].vk != 65 {
		t.Fatal(s, err)
	}
	if err = os.WriteFile(configPath, []byte(`{"HotkeyKey":90,"HotkeyModifiers":0,"ColorFormat":"RGB"}`), 0600); err != nil {
		t.Fatal(err)
	}
	s, err = loadSettings()
	if err != nil || !s.SuppressInFullscreen || s.label() != "F1" || keys[s.HotkeyKey].vk != 112 {
		t.Fatal(s, err)
	}
	s.AutoStart = true
	s.SuppressInFullscreen = false
	if err = saveSettings(s); err != nil {
		t.Fatal(err)
	}
	data, err := os.ReadFile(configPath)
	if err != nil || !strings.Contains(string(data), "RGB") || !strings.Contains(string(data), "true") {
		t.Fatal(string(data), err)
	}
	if loaded, err := loadSettings(); err != nil || loaded != s {
		t.Fatal(loaded, err)
	}
}

func TestFullscreenHotkey(t *testing.T) {
	tr := tray{config: defaults, hotkey: 1}
	for state := uint32(0); state <= 8; state++ {
		calls := 0
		accepted := tr.acceptHotkey(1, func() uint32 { calls++; return state })
		if calls != 1 || accepted != (state != 2 && state != 3) {
			t.Fatalf("state %d, accepted %v, queries %d", state, accepted, calls)
		}
	}
	unexpected := func() uint32 { t.Fatal("unexpected shell query"); return 0 }
	if tr.acceptHotkey(2, unexpected) {
		t.Fatal("accepted stale ID")
	}
	tr.busy = true
	if tr.acceptHotkey(1, unexpected) {
		t.Fatal("accepted during preferences")
	}
	tr.busy = false
	tr.config.SuppressInFullscreen = false
	if !tr.acceptHotkey(1, unexpected) {
		t.Fatal("disabled DND blocked capture")
	}
}

func TestPausedPreferences(t *testing.T) {
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	old := configPath
	defer func() { configPath = old }()
	configPath = filepath.Join(t.TempDir(), "settings.json")
	tr := tray{}
	if err := tr.apply(settings{HotkeyModifiers: 7, HotkeyKey: 113, SuppressInFullscreen: true}); err != nil {
		t.Fatal(err)
	}
	defer func() {
		if tr.hotkey != 0 {
			unregisterHotkey.Call(0, tr.hotkey)
		}
	}()
	claim := func(key int) {
		t.Helper()
		if ok, _, err := registerHotkey.Call(0, 42, 0x4007, keys[key].vk); ok == 0 {
			t.Fatal("binding was not released", key, err)
		}
	}
	defer unregisterHotkey.Call(0, 42)
	tr.togglePause()
	if !tr.paused || tr.hotkey != 0 || tr.tooltip() != "NanoSnip（快捷键已暂停）" || tr.acceptHotkey(1, nil) {
		t.Fatal("pause failed")
	}
	claim(113)
	if reply := tr.handleSettings("CheckHotkey 7 113"); reply != "Conflict" {
		t.Fatal("failed to probe original shortcut", reply)
	}
	unregisterHotkey.Call(0, 42)
	path := base64.StdEncoding.EncodeToString([]byte(t.TempDir()))
	command := "ApplySettings 7 112 0 jpg 1 1 " + path
	if err := os.Mkdir(configPath+".host.tmp", 0700); err != nil {
		t.Fatal(err)
	}
	if reply := tr.handleSettings(command + " 0"); !strings.HasPrefix(reply, "Error ") ||
		!tr.paused || tr.hotkey != 0 || tr.config.HotkeyKey != 113 || !tr.config.SuppressInFullscreen {
		t.Fatal("failed paused save", reply, tr.config)
	}
	claim(112)
	unregisterHotkey.Call(0, 42)
	if err := os.Remove(configPath + ".host.tmp"); err != nil {
		t.Fatal(err)
	}
	for _, cmd := range []string{"CheckHotkey 7 112", command + " 0", command, "ApplySettings 7 112 0 jpg 1", "ApplySettings 7 112 0 jpg"} {
		if reply := tr.handleSettings(cmd); reply != "OK" || !tr.paused || tr.hotkey != 0 {
			t.Fatal(cmd, reply, tr.hotkey)
		}
		claim(112)
		unregisterHotkey.Call(0, 42)
	}
	if saved, err := loadSettings(); err != nil || saved != tr.config || saved.HotkeyKey != 112 || saved.SuppressInFullscreen {
		t.Fatal("paused settings or legacy request", saved, err)
	}
	claim(112)
	if reply := tr.handleSettings(command + " 1"); reply != "Conflict" || tr.config.SuppressInFullscreen {
		t.Fatal("conflicting save", reply)
	}
	tr.togglePause()
	if tr.paused || tr.hotkey != 0 || tr.tooltip() != "NanoSnip" {
		t.Fatal("resume conflict")
	}
	unregisterHotkey.Call(0, 42)
	tr.togglePause()
	if reply := tr.handleSettings(command + " 1"); reply != "OK" || !tr.config.SuppressInFullscreen {
		t.Fatal("re-enable DND", reply)
	}
	tr.togglePause()
	if tr.paused || tr.hotkey == 0 || tr.tooltip() != "NanoSnip" {
		t.Fatal("resume failed")
	}
	if ok, _, _ := registerHotkey.Call(0, 42, 0x4007, keys[112].vk); ok != 0 {
		t.Fatal("resumed shortcut is not registered")
	}
}

func TestCapturePreferences(t *testing.T) {
	old := configPath
	defer func() { configPath = old }()
	configPath = filepath.Join(t.TempDir(), "settings.json")
	// Reuse the current binding so this test does not register a global hotkey.
	tr := tray{config: defaults, hotkey: 1}
	dir := filepath.Join(t.TempDir(), "截图 目录")
	path := base64.StdEncoding.EncodeToString([]byte(dir))
	for _, flag := range []string{"1", "0"} {
		if reply := tr.handleSettings("ApplySettings 6 44 0 jpg 1 " + flag + " " + path); reply != "OK" {
			t.Fatal(reply)
		}
		if err := saveSettings(tr.config); err != nil {
			t.Fatal(err)
		}
		data, err := os.ReadFile(configPath)
		var saved struct {
			AutoSaveCapture   *bool
			LastSaveDirectory string
			DefaultSaveFormat string
		}
		if err != nil || json.Unmarshal(data, &saved) != nil || saved.AutoSaveCapture == nil ||
			*saved.AutoSaveCapture != (flag == "1") || saved.LastSaveDirectory != dir || saved.DefaultSaveFormat != "jpg" {
			t.Fatal("lost capture preferences", string(data), err)
		}
	}
	for _, suffix := range []string{"0 ???", "2 " + path, "1 Li4=", "1 " + path + " 2"} {
		if reply := tr.handleSettings("ApplySettings 6 44 0 jpg 1 " + suffix); !strings.HasPrefix(reply, "Error ") {
			t.Fatal("invalid input accepted", suffix)
		}
	}
}

func TestWin32Layout(t *testing.T) {
	if unsafe.Sizeof(notifyData{}) != 976 || unsafe.Sizeof(message{}) != 48 || unsafe.Sizeof(bitmapHeader{}) != 40 ||
		unsafe.Sizeof(iconInfo{}) != 32 || unsafe.Sizeof(windowClass{}) != 72 {
		t.Fatal("invalid x64 ABI")
	}
	if topDown(10, 20).height != -20 {
		t.Fatal("bottom-up DIB")
	}
	h := icon()
	if h == 0 {
		t.Fatal("icon creation failed")
	}
	if ok, _, _ := destroyIcon.Call(h); ok == 0 {
		t.Fatal("icon destruction failed")
	}
}

// Only close a test-owned top-level window. No input simulation, clipboard writes or saved screenshots.
func closeTestWindow(pid int) bool {
	enum := user.NewProc("EnumWindows")
	getPID := user.NewProc("GetWindowThreadProcessId")
	visible := user.NewProc("IsWindowVisible")
	var found uintptr
	cb := syscall.NewCallback(func(hwnd, param uintptr) uintptr {
		var id uint32
		getPID.Call(hwnd, uintptr(unsafe.Pointer(&id)))
		if int(id) == pid {
			if ok, _, _ := visible.Call(hwnd); ok != 0 {
				found = hwnd
				return 0
			}
		}
		return 1
	})
	until := time.Now().Add(5 * time.Second)
	for time.Now().Before(until) {
		enum.Call(cb, 0)
		if found != 0 {
			time.Sleep(180 * time.Millisecond)
			post.Call(found, 0x10, 0, 0)
			return true
		}
		time.Sleep(20 * time.Millisecond)
	}
	return false
}

// Supply a memory DC instead of reading the interactive desktop during integration tests.
func syntheticFrame(mapping syscall.Handle) error {
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	src, _, err := createDC.Call(0)
	if src == 0 {
		return err
	}
	defer deleteDC.Call(src)
	header := topDown(320, 240)
	var pixels *uint32
	dib, _, err := createDIB.Call(src, uintptr(unsafe.Pointer(&header)), 0, uintptr(unsafe.Pointer(&pixels)), 0, 0)
	if dib == 0 {
		return err
	}
	defer deleteObject.Call(dib)
	old, _, err := selectObject.Call(src, dib)
	if old == 0 {
		return err
	}
	defer selectObject.Call(src, old)
	data := unsafe.Slice(pixels, 320*240)
	for i := range data {
		data[i] = 0x3370ff + uint32(i/320)<<16
	}
	return blit(mapping, src, 0, 0, 320, 240, 0xcc0020)
}

func testExchange(e *editor, settings bool) (string, error) {
	f := frame{command: "Settings 0"}
	if !settings {
		name := "Local\\NanoSnip_Frame_" + nonce()
		h, err := syscall.CreateFileMapping(syscall.InvalidHandle, nil, syscall.PAGE_READWRITE, 0, 320*240*4, wide(name))
		if err != nil {
			return "", err
		}
		f = frame{h, "Capture " + name + " 0 0 320 240"}
		defer f.release()
		if err = syntheticFrame(h); err != nil {
			return "", err
		}
	}
	reply, err := e.exchange(&f)
	if f.mapping != 0 && err == nil {
		return "", os.ErrInvalid
	}
	return reply, err
}

func TestPublishedEditor(t *testing.T) {
	e := editor{exe: os.Getenv("NANOSNIP_TEST_EDITOR")}
	var checks []string
	e.onSettings = func(command string) string {
		checks = append(checks, command)
		return "OK"
	}
	if e.exe == "" {
		t.Skip("opt in with windows/build.ps1 -Integration")
	}
	if err := e.start(); err != nil {
		t.Fatal(err)
	}
	pid := e.pid
	for _, prefs := range []bool{false, false, true} {
		done := make(chan result, 1)
		go func() {
			reply, err := testExchange(&e, prefs)
			done <- result{reply, err}
		}()
		closed := closeTestWindow(pid)
		select {
		case r := <-done:
			if r.err != nil || !closed || !strings.HasPrefix(r.reply, "Done") || e.pid != pid {
				t.Fatalf("closed=%v result=%+v err=%v", closed, r, r.err)
			}
			t.Logf("PID %d, settings=%v: %s", pid, prefs, r.reply)
		case <-time.After(8 * time.Second):
			t.Fatal("Editor did not respond")
		}
	}
	if len(checks) != 1 || !strings.HasPrefix(checks[0], "CheckHotkey ") {
		t.Fatalf("unexpected settings exchange: %v", checks)
	}
	start := time.Now()
	select {
	case <-e.exited:
		if elapsed := time.Since(start); elapsed < 19*time.Second {
			t.Fatalf("early exit: %v", elapsed)
		} else {
			t.Log("idle exit", elapsed)
		}
	case <-time.After(25 * time.Second):
		t.Fatal("idle editor still alive")
	}
}

func TestHotkeyConflict(t *testing.T) {
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	old := configPath
	defer func() { configPath = old }()
	configPath = filepath.Join(t.TempDir(), "settings.json")
	original := `{"HotkeyModifiers":7,"HotkeyKey":113,"ColorFormat":"RGB","DefaultSaveFormat":"png"}`
	if err := os.WriteFile(configPath, []byte(original), 0600); err != nil {
		t.Fatal(err)
	}
	// Register only for this thread. No user configuration or Run values are changed.
	tr := tray{}
	first := settings{HotkeyModifiers: 7, HotkeyKey: 113}
	if err := tr.apply(first); err != nil {
		t.Fatal(err)
	}
	defer func() { unregisterHotkey.Call(0, tr.hotkey) }()
	oldID := tr.hotkey
	next := settings{HotkeyModifiers: 7, HotkeyKey: 112, DefaultSaveFormat: "jpg"}
	expect := func(command, want string) {
		t.Helper()
		if reply := tr.handleSettings(command); reply != want {
			t.Fatalf("%s: got %q, want %q", command, reply, want)
		}
	}
	expect("CheckHotkey 7 113", "OK")
	expect("CheckHotkey 7 112", "OK")
	// Another application can claim a successful probe before the user saves.
	if ok, _, err := registerHotkey.Call(0, 42, 0x4007, keys[next.HotkeyKey].vk); ok == 0 {
		t.Fatal(err)
	}
	defer unregisterHotkey.Call(0, 42)
	expect("CheckHotkey 7 112", "Conflict")
	expect("ApplySettings 7 112 0 jpg", "Conflict")
	unregisterHotkey.Call(0, 42)
	// A directory in place of the temporary file forces a write failure.
	if err := os.Mkdir(configPath+".host.tmp", 0700); err != nil {
		t.Fatal(err)
	}
	if reply := tr.handleSettings("ApplySettings 7 112 0 jpg"); !strings.HasPrefix(reply, "Error ") {
		t.Fatal(reply)
	}
	if err := os.Remove(configPath + ".host.tmp"); err != nil {
		t.Fatal(err)
	}
	if data, err := os.ReadFile(configPath); err != nil || string(data) != original || tr.config != first || tr.hotkey != oldID {
		t.Fatal("failed change altered previous settings", string(data), err, tr.config)
	}
	if ok, _, _ := registerHotkey.Call(0, 43, 0x4007, keys[first.HotkeyKey].vk); ok != 0 {
		unregisterHotkey.Call(0, 43)
		t.Fatal("lost original binding")
	}
	expect("ApplySettings 7 112 0 jpg", "OK")
	if s, err := loadSettings(); err != nil || s != next || tr.config != next || tr.hotkey == oldID {
		t.Fatal("apply", s, err, tr.config)
	}
	if data, err := os.ReadFile(configPath); err != nil || !strings.Contains(string(data), "RGB") {
		t.Fatal("lost Editor fields", string(data), err)
	}
	if ok, _, err := registerHotkey.Call(0, 43, 0x4007, keys[first.HotkeyKey].vk); ok == 0 {
		t.Fatal("old hotkey still registered", err)
	}
	defer unregisterHotkey.Call(0, 43)
	if ok, _, _ := registerHotkey.Call(0, 44, 0x4007, keys[next.HotkeyKey].vk); ok != 0 {
		unregisterHotkey.Call(0, 44)
		t.Fatal("new hotkey not registered")
	}
}

// Exercise the pipe worker -> tray message queue handoff with a real HWND.
func TestSettingsDispatch(t *testing.T) {
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	previous, path := app, configPath
	defer func() { app, configPath = previous, path }()
	configPath = filepath.Join(t.TempDir(), "settings.json")
	hwnd, _, err := user.NewProc("CreateWindowExW").Call(0, uintptr(unsafe.Pointer(wide("STATIC"))),
		0, 0, 0, 0, 0, 0, ^uintptr(2), 0, 0, 0) // HWND_MESSAGE
	if hwnd == 0 {
		t.Fatal(err)
	}
	defer destroyWindow.Call(hwnd)
	app = tray{window: hwnd, busy: true, settingsCalls: make(chan settingsCall, 1)}
	defer func() { unregisterHotkey.Call(hwnd, app.hotkey) }()
	peek := user.NewProc("PeekMessageW")
	for _, command := range []string{"CheckHotkey 7 113", "ApplySettings 7 113 0 png 1", "Reload"} {
		done := make(chan string, 1)
		go func() { done <- app.dispatchSettings(command) }()
		deadline := time.After(3 * time.Second)
	wait:
		for {
			select {
			case reply := <-done:
				if reply != "OK" {
					t.Fatal(command, reply)
				}
				break wait
			case <-deadline:
				t.Fatal("tray dispatch timeout")
			default:
				var msg message
				if ok, _, _ := peek.Call(uintptr(unsafe.Pointer(&msg)), hwnd, settingsMessage, settingsMessage, 1); ok != 0 {
					windowProc(hwnd, uintptr(msg.id), msg.wparam, msg.lparam)
				}
				time.Sleep(time.Millisecond)
			}
		}
	}
	if app.hotkey == 0 || app.config.HotkeyKey != 113 || !app.config.CheckUpdatesOnStartup || !app.busy {
		t.Fatal("lost binding or ended session before Done")
	}
}

func TestHotkeyValidation(t *testing.T) {
	for _, s := range []settings{
		{HotkeyKey: 90}, {HotkeyKey: 101}, {HotkeyKey: 30},
		{HotkeyModifiers: 15, HotkeyKey: 113}, {HotkeyModifiers: 8, HotkeyKey: 34},
	} {
		if !s.validHotkey() {
			t.Fatal("rejected", s)
		}
	}
	for i, key := range keys {
		switch key.label {
		case "ImeProcessed", "System", "LeftCtrl", "RightShift", "LWin", "RWin", "LeftAlt", "None", "Escape":
			if (settings{HotkeyModifiers: 2, HotkeyKey: i}).validHotkey() {
				t.Fatal("accepted", key.label)
			}
		}
	}
	tr := tray{}
	for _, cmd := range []string{"", "CheckHotkey", "CheckHotkey -1 44", "CheckHotkey 16 44",
		"CheckHotkey 0 44", "CheckHotkey 0 102", "CheckHotkey 1 999", "CheckHotkey 2 -1",
		"ApplySettings x 44 0 png", "ApplySettings 6 44 3 jpg", "ApplySettings 6 44 0 exe"} {
		if reply := tr.handleSettings(cmd); !strings.HasPrefix(reply, "Error ") {
			t.Fatal(cmd, reply)
		}
	}
}
