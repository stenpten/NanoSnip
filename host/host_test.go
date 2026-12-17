package main

import (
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
	if err != nil || s.label() != "Ctrl+Shift+A" || keys[s.HotkeyKey].vk != 65 {
		t.Fatal(s, err)
	}
	if err = os.WriteFile(configPath, []byte(`{"HotkeyKey":90,"HotkeyModifiers":0,"ColorFormat":"RGB"}`), 0600); err != nil {
		t.Fatal(err)
	}
	s, err = loadSettings()
	if err != nil || s.label() != "F1" || keys[s.HotkeyKey].vk != 112 {
		t.Fatal(s, err)
	}
	s.AutoStart = true
	if err = saveSettings(s); err != nil {
		t.Fatal(err)
	}
	data, err := os.ReadFile(configPath)
	if err != nil || !strings.Contains(string(data), "RGB") || !strings.Contains(string(data), "true") {
		t.Fatal(string(data), err)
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
	if e.exe == "" {
		t.Skip("opt in with build.ps1 -Integration")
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
	// Register only for this thread. No user configuration or Run values are changed.
	tr := tray{}
	first := settings{HotkeyModifiers: 7, HotkeyKey: 113}
	if err := tr.apply(first); err != nil {
		t.Fatal(err)
	}
	defer func() { unregisterHotkey.Call(0, tr.hotkey) }()
	next := settings{HotkeyModifiers: 7, HotkeyKey: 112}
	if ok, _, err := registerHotkey.Call(0, 42, 0x4007, keys[next.HotkeyKey].vk); ok == 0 {
		t.Fatal(err)
	}
	defer unregisterHotkey.Call(0, 42)
	if err := tr.apply(next); err == nil || tr.config != first {
		t.Fatal("lost old binding on conflict")
	}
	unregisterHotkey.Call(0, 42)
	if err := tr.apply(next); err != nil || tr.config != next {
		t.Fatal("reload", err)
	}
}
