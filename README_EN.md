<div align="center">

# NanoSnip

**Native screenshots and vector annotations. Offline by default, with zero telemetry.**

An offline, open-source screenshot tool for Windows and macOS inspired by Lark/Feishu. Windows uses a **Go Win32 tray host and an on-demand .NET 8 WPF editor**. [NanoSnip for macOS](./macos/README.md) uses **Swift and AppKit**.

[简体中文](./README.md) · **English**

[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20(x64)-0078D6?style=flat-square&logo=windows)](https://github.com/stenpten/NanoSnip/releases)
[![macOS](https://img.shields.io/badge/macOS-13%2B-24292F?style=flat-square&logo=apple)](./macos/README.md)
[![Idle Memory](https://img.shields.io/badge/Idle%20Memory-~2.1%20MB-3370FF?style=flat-square)](#-memory--performance-benchmarks)
[![Offline](https://img.shields.io/badge/Offline%20by%20default-Zero%20Telemetry-34C724?style=flat-square)](#-privacy--security)
[![License](https://img.shields.io/badge/License-MIT-F5F5F7?style=flat-square)](./LICENSE)

<br />

![NanoSnip Demo](./assets/nanosnip-demo.gif)

</div>

---

## Optional, privacy-first update checks

Starting with **v1.2.0**, right-click the Windows tray icon or macOS menu bar icon and choose **Check for Updates**. Preferences also shows the current version and offers a manual check.

**Check on startup is off by default.** Leave it off and skip manual checks to keep NanoSnip entirely offline. If enabled, NanoSnip checks once six seconds after launch. There is no periodic polling. Startup failures are silent. Manual checks show an error if they fail.

Each check sends one GET request to the [public GitHub Releases API](https://api.github.com/repos/stenpten/NanoSnip/releases/latest) with a five-second timeout and the User-Agent `NanoSnip/<version>`. Screenshots, preferences, device IDs and user identifiers stay private.

- **Windows** shows a tray notification when an update is available. Click the new version in the tray menu to download the ZIP and `SHA256SUMS.txt`. Once SHA-256 verification succeeds, NanoSnip exits, backs up and replaces each executable, then restarts. A checksum failure stops installation and removes temporary files. Missing assets, a missing checksum entry or a read-only installation folder open the release page instead. The download link in Preferences always opens the release page.
- **macOS** shows the new version and a summary. Choose **Open Download Page** to download manually. Compare the output of `shasum -a 256 NanoSnip-macos.zip` with the entry in `SHA256SUMS.txt` from the same release.

## NanoSnip for macOS

The native menu bar app for macOS 13+ captures each Retina display separately. It includes window snapping, a pixel picker, nine annotation tools, and PNG and TIFF clipboard output. Press `⌘⇧A` or click the scissors icon to capture. Right-click the icon for preferences. Grant Screen Recording access when prompted.

On a Mac with Xcode 15 or later, build a universal app with the following commands. Omit `universal` to build for the current architecture.

```bash
cd macos
swift test && bash build-app.sh universal
open dist/NanoSnip.app
```

See the [macOS build and verification guide](./macos/README.md). The sections below cover the Windows client, including its architecture, shortcuts, and memory measurements.

## ✨ Windows Highlights

- **Ultra-Low ~2.1 MB Idle Footprint**
  - Only a tiny native Go Win32 host stays resident in the system tray (no Electron, no browser engine, no idle CLR).
  - The WPF annotation editor launches on demand via shared memory & named pipe, stays warm for **20 seconds** for instant back-to-back captures, then exits completely to return all .NET / WPF / WIC / GPU memory to Windows.
  - The Windows ZIP contains two executables and is about **2.7 MiB**.
- **True 1:1 Multi-Monitor & Mixed-DPI Capture**
  - Explicit `PerMonitorV2` DPI awareness across mixed-scaling setups (100% / 125% / 150% / 200%).
  - Uses Win32 `CreateDIBSection` + `BitBlt` directly into a named file mapping (`Bgr32`), eliminating full-frame managed LOH copies.
- **Smart Window Snapping & Zero-Allocation Pixel Magnifier**
  - Detects visible top-level windows and child panes via `DWMWA_EXTENDED_FRAME_BOUNDS` (shadow-free borders).
  - Smooth drag-to-select, 8-handle resizing, `1px` / `10px` arrow-key nudging, and a high-refresh reusable `WriteableBitmap` magnifier with one-key `HEX / RGB` color copy.
- **Complete Vector Annotation Suite**
  - **9 Tools**: Rectangle, Ellipse (`Shift` for square/circle), tapered solid Arrow, smooth Pen, translucent Highlighter, **12×12 gap-free Mosaic** (brush & box), **async Blur** (brush & box), **auto-incrementing Number Badges ① ② ③** (click for badge, drag for pointer callout), and **inline Text** (IME-ready, double-click to re-edit).
  - **True Vector Editing**: Select and move any annotation after drawing, delete with `Delete`, full **Command-pattern Undo/Redo (`Ctrl+Z` / `Ctrl+Y`)**, and layered `DrawingVisual` rendering.
- **Offline by default**
  - No telemetry or account required. Screenshots copy directly to the clipboard and only touch disk when you explicitly save.

---

## 📊 Memory & Performance Benchmarks

These benchmarks predate optional update checks. Measurements used a Release x64 build on Windows 11 x64 at 2560 × 1600 (150% DPI).

| Metric | Before (Single-Process WPF) | NanoSnip Dual-Process | Reduction |
|---|---:|---:|---:|
| **Idle Memory (Task Manager Private WS)** | 120.2 MB | **2.1 MB** | **↓ 98.3%** |
| **Total Working Set (incl. shared DLLs)** | 229.7 MB | **13.6 MB** | ↓ 94.1% |
| **Committed Memory (Private Bytes)** | 207.3 MB | **13.5 MB** | ↓ 93.5% |
| **12×12 Mosaic Surface (2560×1600)** | 15.63 MB | **0.11 MB** | **↓ 99.3%** |
| **Total Distribution Size** | — | **~2.7 MB** | — |

---

## 🏗️ Architecture

```mermaid
flowchart LR
    A["NanoSnip.exe<br/>Go Native Win32 Tray Host<br/>~2.1 MB Idle"] -->|"1. Ctrl+Shift+A<br/>CreateDIBSection + BitBlt"| B["Named Shared Memory<br/>Bgr32 Physical Pixels"]
    A -->|"2. Named Pipe Wakeup"| C["NanoSnip.Editor.exe<br/>.NET 8 Pure WPF Editor<br/>Layered DrawingVisual"]
    B -->|"3. Freeze BitmapSource<br/>& Release Mapping Immediately"| C
    C -->|"4. Copy / Save<br/>Auto-Exit After 20s Idle"| A
```

- **Host (`host/`)**: Pure Go 1.25 calling Win32 APIs directly (`Shell_NotifyIconW`, `RegisterHotKey`, `CreateDIBSection`, `CreateFileMapping`, `CreatePopupMenu`) with zero external GUI dependencies.
- **Editor (root C# project)**: Pure .NET 8 WPF (zero WinForms / `System.Drawing` / GDI+ dependencies), launched on demand and automatically reclaimed after 20 seconds of inactivity.

---

## 🚀 Getting Started

### Option 1: Download Prebuilt Binary (Recommended)

1. Download `NanoSnip-vX.Y.Z-win-x64.zip` from [**GitHub Releases**](https://github.com/stenpten/NanoSnip/releases).
2. Extract both `NanoSnip.exe` and `NanoSnip.Editor.exe` into the same folder.
3. Run **`NanoSnip.exe`** — it starts quietly in the system tray.
   > Note: The on-demand editor requires [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0).

### Option 2: Build from Source

Building requires Windows 10/11 (x64), the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and [Go 1.25+](https://go.dev/dl/).

```powershell
git clone https://github.com/stenpten/NanoSnip.git
cd NanoSnip

# Build NanoSnip.exe and NanoSnip.Editor.exe into .\dist
.\build.ps1

# Build and run all unit & dual-process integration tests
.\build.ps1 -Integration

# Set both versions and produce the Windows ZIP and SHA256SUMS.txt
.\build.ps1 -Version 1.2.0 -Package
```

When publishing both platforms, combine the checksum entries into a single `SHA256SUMS.txt` and upload it alongside both ZIPs. Keep exactly one entry per filename.

---

## ⌨️ Keyboard Shortcuts

Open **Preferences** from the tray menu. Click the recording field and press a shortcut, or press `Esc` to cancel recording. You can also pick a preset or combine `Ctrl`, `Shift`, `Alt` and `Win` with a main key. Use `F1`–`F12` or `PrintScreen` alone, or choose up to `F24` with modifiers.

Hotkey capture pauses while Preferences is open. NanoSnip checks availability on selection and again on save. If Windows or another app reserves the shortcut, the dialog stays open and the previous binding is preserved.

| Category | Shortcut / Action | Description |
|---|---|---|
| **Capture** | `Ctrl + Shift + A` / Tray Click | Global capture hotkey (customizable in tray Preferences with conflict detection) |
| **Selection** | Click / Drag | Click to snap detected window; drag to freely select; Arrow keys nudge `1px` (`Shift` = `10px`) |
| | `C` / `Shift` | While magnifier is active: `C` copies pixel color, `Shift` toggles `HEX` / `RGB` |
| **Annotations** | `1`–`9` or `R/O/A/P/H/M/B/N/T` | Rectangle, Ellipse, Arrow, Pen, Highlighter, Mosaic, Blur, Number ①, Text |
| | `Shift` / Drag | Hold `Shift` for square/circle; drag with Number tool for a pointer callout tail |
| **Edit & Export** | `Ctrl + Z` / `Ctrl + Y` | Command-based Undo / Redo (`Ctrl + Shift + Z` also supported) |
| | `Enter` / Double-Click | Copy 1:1 native-resolution image to clipboard (Bitmap + lossless PNG stream) |
| | `Ctrl + S` / `Esc` | Save as PNG / JPG (remembers last folder) / Cancel capture |

---

## 🔒 Privacy & Security

- **Offline by default**. Only manual or explicitly enabled startup checks contact GitHub. No analytics or cloud uploads.
- **No Hidden History**: Completing a capture copies only to the clipboard; files are only written when you explicitly save.
- **Transparent Config**: Settings are stored locally in `%LOCALAPPDATA%\NanoSnip\settings.json`.

---

## 📄 License

Released under the [MIT License](./LICENSE). Stars, issues, and PRs are warmly welcome!
