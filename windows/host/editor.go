package main

import (
	"bufio"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"syscall"
	"time"
	"unsafe"
)

type editor struct {
	exe, pipe  string
	pid        int
	exited     chan struct{}
	onSettings func(string) string
}

func (e *editor) running() bool {
	if e.exited == nil {
		return false
	}
	select {
	case <-e.exited:
		return false
	default:
		return true
	}
}

func (e *editor) start() error {
	e.pipe = "NanoSnip_" + nonce()
	cmd := exec.Command(e.exe, "--pipe", e.pipe)
	cmd.Dir = filepath.Dir(e.exe)
	if err := cmd.Start(); err != nil {
		return err
	}
	e.pid = cmd.Process.Pid
	done := make(chan struct{})
	e.exited = done
	go func() { _ = cmd.Wait(); close(done) }()
	return nil
}

var serverPID = kernel.NewProc("GetNamedPipeServerProcessId")
var allowForeground = user.NewProc("AllowSetForegroundWindow")

// The random name is private to this host/editor pair. Check the server PID before sending a mapping name.
func (e *editor) connect() (*os.File, error) {
	deadline := time.Now().Add(10 * time.Second)
	for time.Now().Before(deadline) {
		if !e.running() {
			return nil, fmt.Errorf("编辑器已退出，请重新解压完整的 NanoSnip 发布包后重试。")
		}
		path := "\\\\.\\pipe\\" + e.pipe
		h, err := syscall.CreateFile(wide(path), syscall.GENERIC_READ|syscall.GENERIC_WRITE, 0, nil, syscall.OPEN_EXISTING, 0, 0)
		if err == nil {
			var pid uint32
			ok, _, _ := serverPID.Call(uintptr(h), uintptr(unsafe.Pointer(&pid)))
			if ok == 0 || int(pid) != e.pid {
				syscall.CloseHandle(h)
				return nil, fmt.Errorf("编辑器进程校验失败")
			}
			allowForeground.Call(uintptr(pid))
			return os.NewFile(uintptr(h), path), nil
		}
		if err != syscall.ERROR_FILE_NOT_FOUND && err != syscall.Errno(231) {
			return nil, err
		}
		time.Sleep(8 * time.Millisecond)
	}
	return nil, fmt.Errorf("等待编辑器超时")
}

func (e *editor) request(settings bool, auto bool) (string, error) {
	// Start the editor in parallel with BitBlt. It cannot display anything until it receives the frame.
	warm := e.running()
	var launched chan error
	if !warm {
		launched = make(chan error, 1)
		go func() { launched <- e.start() }()
	}
	f := frame{command: "Settings 0"}
	if auto {
		f.command = "Settings 1"
	}
	var err error
	if !settings {
		f, err = capture()
	}
	defer f.release()
	if launched != nil {
		if launchErr := <-launched; launchErr != nil {
			return "", launchErr
		}
	}
	if err != nil {
		return "", err
	}
	reply, err := e.exchange(&f)
	if warm && err != nil && reply == "" {
		// The hot editor may have reached its idle deadline as we connected.
		select {
		case <-e.exited:
			if err = e.start(); err == nil {
				return e.exchange(&f)
			}
		case <-time.After(250 * time.Millisecond):
		}
	}
	return reply, err
}

func (e *editor) exchange(f *frame) (string, error) {
	pipe, err := e.connect()
	if err != nil {
		return "", err
	}
	defer pipe.Close()
	if _, err = fmt.Fprintln(pipe, f.command); err != nil {
		return "", err
	}
	in := bufio.NewReader(pipe)
	type response struct {
		line string
		err  error
	}
	first := make(chan response, 1)
	go func() {
		s, err := in.ReadString('\n')
		first <- response{strings.TrimSpace(s), err}
	}()
	select {
	case r := <-first:
		if r.err != nil {
			return "", r.err
		}
		if f.command == "Shutdown" && r.line == "Done" {
			return r.line, nil
		}
		if r.line != "Taken" && r.line != "Ready" {
			return r.line, fmt.Errorf("%s", strings.TrimPrefix(r.line, "Error "))
		}
		f.release()
	case <-time.After(10 * time.Second):
		f.release()
		return "timeout", fmt.Errorf("编辑器接收超时")
	}
	// No time limit while the user is editing. Never replay an acknowledged action.
	for {
		line, err := in.ReadString('\n')
		if err != nil {
			return "accepted", err
		}
		line = strings.TrimSpace(line)
		if strings.HasPrefix(line, "Error ") {
			return line, fmt.Errorf("%s", strings.TrimPrefix(line, "Error "))
		}
		if !strings.HasPrefix(f.command, "Settings ") || line == "Done" {
			return line, nil
		}
		if e.onSettings == nil || !(line == "CheckUpdate" || line == "Reload" ||
			strings.HasPrefix(line, "CheckHotkey ") || strings.HasPrefix(line, "ApplySettings ")) {
			return "accepted", fmt.Errorf("无法处理设置请求，请确认托盘和编辑器版本一致")
		}
		if _, err = fmt.Fprintln(pipe, e.onSettings(line)); err != nil {
			return "accepted", err
		}
	}
}
