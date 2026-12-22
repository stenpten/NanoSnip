package main

import (
	"crypto/rand"
	"fmt"
	"runtime"
	"syscall"
	"unsafe"
)

var (
	user         = syscall.NewLazyDLL("user32.dll")
	kernel       = syscall.NewLazyDLL("kernel32.dll")
	gdi          = syscall.NewLazyDLL("gdi32.dll")
	getMetric    = user.NewProc("GetSystemMetrics")
	getDC        = user.NewProc("GetDC")
	releaseDC    = user.NewProc("ReleaseDC")
	createDC     = gdi.NewProc("CreateCompatibleDC")
	deleteDC     = gdi.NewProc("DeleteDC")
	createDIB    = gdi.NewProc("CreateDIBSection")
	selectObject = gdi.NewProc("SelectObject")
	deleteObject = gdi.NewProc("DeleteObject")
	bitBlt       = gdi.NewProc("BitBlt")
	flush        = gdi.NewProc("GdiFlush")
)

func wide(s string) *uint16 {
	p, err := syscall.UTF16PtrFromString(s)
	if err != nil {
		panic(err)
	}
	return p
}

type bitmapHeader struct {
	size                   uint32
	width, height          int32
	planes, bits           uint16
	compression, imageSize uint32
	x, y                   int32
	used, important        uint32
}

func topDown(width, height int32) bitmapHeader {
	return bitmapHeader{size: 40, width: width, height: -height, planes: 1, bits: 32}
}

func nonce() string {
	var id [16]byte
	rand.Read(id[:])
	return fmt.Sprintf("%x", id)
}

type frame struct {
	mapping syscall.Handle
	command string
}

func (f *frame) release() {
	if f.mapping != 0 {
		syscall.CloseHandle(f.mapping)
		f.mapping = 0
	}
}

func capture() (frame, error) {
	// GDI batching and the desktop DC belong to this OS thread.
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	metric := func(id uintptr) int32 { v, _, _ := getMetric.Call(id); return int32(v) }
	x, y, w, h := metric(76), metric(77), metric(78), metric(79)
	size := int64(w) * int64(h) * 4
	if w <= 0 || h <= 0 || size <= 0 || size > 0x7fffffff {
		return frame{}, fmt.Errorf("无效的桌面尺寸 %d × %d", w, h)
	}
	name := "Local\\NanoSnip_Frame_" + nonce()
	handle, err := syscall.CreateFileMapping(syscall.InvalidHandle, nil, syscall.PAGE_READWRITE, 0, uint32(size), wide(name))
	if err != nil {
		if handle != 0 {
			syscall.CloseHandle(handle)
		}
		return frame{}, err
	}
	if err = captureDesktop(handle, x, y, w, h); err != nil {
		syscall.CloseHandle(handle)
		return frame{}, err
	}
	return frame{handle, fmt.Sprintf("Capture %s %d %d %d %d", name, x, y, w, h)}, nil
}

func captureDesktop(mapping syscall.Handle, x, y, w, h int32) error {
	desktop, _, err := getDC.Call(0)
	if desktop == 0 {
		return fmt.Errorf("GetDC: %w", err)
	}
	defer releaseDC.Call(0, desktop)
	return blit(mapping, desktop, x, y, w, h, 0x40cc0020) // SRCCOPY | CAPTUREBLT
}

func blit(mapping syscall.Handle, desktop uintptr, x, y, w, h int32, operation uintptr) error {
	memory, _, err := createDC.Call(desktop)
	if memory == 0 {
		return fmt.Errorf("CreateCompatibleDC: %w", err)
	}
	defer deleteDC.Call(memory)
	header := topDown(w, h)
	var bits *byte
	dib, _, err := createDIB.Call(desktop, uintptr(unsafe.Pointer(&header)), 0, uintptr(unsafe.Pointer(&bits)), uintptr(mapping), 0)
	if dib == 0 {
		return fmt.Errorf("CreateDIBSection: %w", err)
	}
	defer deleteObject.Call(dib)
	previous, _, err := selectObject.Call(memory, dib)
	if previous == 0 || previous == ^uintptr(0) {
		return fmt.Errorf("SelectObject: %w", err)
	}
	defer selectObject.Call(memory, previous)
	ok, _, err := bitBlt.Call(memory, 0, 0, uintptr(w), uintptr(h), desktop, uintptr(x), uintptr(y), operation)
	if ok == 0 {
		return fmt.Errorf("BitBlt: %w", err)
	}
	if ok, _, err = flush.Call(); ok == 0 {
		return fmt.Errorf("GdiFlush: %w", err)
	}
	return nil
}
