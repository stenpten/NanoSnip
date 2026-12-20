package main

import (
	"archive/zip"
	"bufio"
	"bytes"
	"crypto/sha256"
	_ "embed"
	"errors"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"syscall"
	"time"
	"unsafe"
)

//go:embed install.ps1
var installer []byte

var (
	errManual  = errors.New("请从发布页手动更新。")
	errPackage = errors.New("更新包损坏或缺少程序文件，未安装。")
	binaries   = [...]string{"NanoSnip.Editor.exe", "NanoSnip.exe"}
)

func openRelease(page string) error {
	ok, _, _ := syscall.NewLazyDLL("shell32.dll").NewProc("ShellExecuteW").Call(
		0, uintptr(unsafe.Pointer(wide("open"))), uintptr(unsafe.Pointer(wide(page))), 0, 0, 1)
	if ok <= 32 {
		return errors.New("无法打开浏览器，请在 GitHub 上访问 NanoSnip 发布页。")
	}
	return nil
}

// Only write the two known root entries. Never use archive paths as destinations.
func extractUpdate(file *os.File, dir string) error {
	size, err := file.Seek(0, io.SeekCurrent)
	if err != nil {
		return err
	}
	z, err := zip.NewReader(file, size)
	if err != nil {
		return errPackage
	}
	for _, name := range binaries {
		var entry *zip.File
		for _, f := range z.File {
			if f.Name != name {
				continue
			}
			if entry != nil || !f.Mode().IsRegular() || f.UncompressedSize64 == 0 || f.UncompressedSize64 > 64<<20 {
				return errPackage
			}
			entry = f
		}
		if entry == nil {
			return errPackage
		}
		src, err := entry.Open()
		if err != nil {
			return errPackage
		}
		dst, err := os.OpenFile(filepath.Join(dir, name), os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
		if err != nil {
			src.Close()
			return err
		}
		n, copyErr := io.Copy(dst, io.LimitReader(src, 64<<20+1))
		src.Close()
		err = dst.Close()
		if copyErr != nil || uint64(n) != entry.UncompressedSize64 {
			return errPackage
		}
		if err != nil {
			return err
		}
	}
	return nil
}

func fetchUpdate(r *release, dir string) error {
	var sums bytes.Buffer
	if err := download(r.sums.URL, true, &sums, 128<<10); err != nil {
		return err
	}
	want, err := checksum(sums.String(), r.zip.Name)
	if errors.Is(err, errMissingSum) {
		return errManual
	}
	if err != nil {
		return err
	}

	file, err := os.CreateTemp(dir, "download-*")
	if err != nil {
		return err
	}
	defer os.Remove(file.Name())
	defer file.Close()
	hash := sha256.New()
	if err = download(r.zip.URL, true, io.MultiWriter(file, hash), 64<<20); err != nil {
		return err
	}
	if !bytes.Equal(hash.Sum(nil), want[:]) {
		return errChecksum
	}
	return extractUpdate(file, dir)
}

func prepareUpdate(r *release, base string) (string, error) {
	if r.zip.Name == "" || r.sums.Name == "" {
		return "", errManual
	}
	for _, name := range binaries {
		info, err := os.Lstat(filepath.Join(base, name))
		if err != nil || !info.Mode().IsRegular() || info.Mode().Perm()&0200 == 0 {
			return "", errManual
		}
	}
	// Same volume as both targets, even if %TEMP% lives on a different drive.
	dir, err := os.MkdirTemp(base, ".nanosnip-update-")
	if err != nil {
		return "", errManual
	}
	if err = fetchUpdate(r, dir); err == nil {
		err = os.WriteFile(filepath.Join(dir, "install.ps1"), installer, 0600)
	}
	if err != nil {
		os.RemoveAll(dir)
		if errors.Is(err, os.ErrPermission) {
			return "", errManual
		}
		return "", err
	}
	return dir, nil
}

func installerCommand(dir string, hostPID, editorPID int) *exec.Cmd {
	ps := filepath.Join(os.Getenv("SystemRoot"), "System32", "WindowsPowerShell", "v1.0", "powershell.exe")
	cmd := exec.Command(ps, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "RemoteSigned", "-File",
		filepath.Join(dir, "install.ps1"), strconv.Itoa(hostPID), strconv.Itoa(editorPID))
	cmd.Dir = filepath.Dir(dir)
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}
	return cmd
}

// Don't exit if PowerShell is unavailable or refuses to run the script.
func launchInstaller(dir string, editorPID int) error {
	cmd := installerCommand(dir, os.Getpid(), editorPID)
	out, err := cmd.StdoutPipe()
	if err != nil {
		return errManual
	}
	if err = cmd.Start(); err != nil {
		return errManual
	}
	ready := make(chan bool, 1)
	go func() {
		scanner := bufio.NewScanner(out)
		ready <- scanner.Scan() && scanner.Text() == "Ready"
	}()
	select {
	case ok := <-ready:
		if ok {
			go cmd.Wait()
			return nil
		}
	case <-time.After(10 * time.Second):
	}
	_ = cmd.Process.Kill()
	_ = cmd.Wait()
	return errManual
}

func (t *tray) install(r *release) {
	t.installing = true
	t.balloon("正在准备更新 "+r.Tag+"…", false)
	go func() {
		dir, err := prepareUpdate(r, filepath.Dir(t.editor.exe))
		if err == nil {
			pid := 0
			if t.editor.running() {
				pid = t.editor.pid
				// Only an idle editor can be present while installing.
				_, _ = t.editor.exchange(&frame{command: "Shutdown"})
			}
			err = launchInstaller(dir, pid)
			if err != nil {
				os.RemoveAll(dir)
			}
		}
		if errors.Is(err, errManual) {
			err = openRelease(r.Page)
			if err == nil {
				err = errManual
			}
		}
		t.installDone <- err
		post.Call(t.window, installMessage, 0, 0)
	}()
}
