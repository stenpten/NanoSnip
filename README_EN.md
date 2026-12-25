<div align="center">

# NanoSnip

**Just 2.6 MB at idle. Unzip and run. No extra runtime.**

[简体中文](./README.md) · **English**

[![Windows x64](https://img.shields.io/badge/Windows-x64-2563EB?style=flat-square)](https://github.com/stenpten/NanoSnip/releases)
[![macOS 13+](https://img.shields.io/badge/macOS-13%2B-33363B?style=flat-square)](./macos/README.md)
[![MIT](https://img.shields.io/badge/License-MIT-59636E?style=flat-square)](./LICENSE)

<br />

![NanoSnip Demo](./assets/nanosnip-demo.gif)

</div>

<br />

## Highlights

- **Ready on Windows.** Windows 10 (1903+) and Windows 11 include .NET Framework 4.8 or newer.
- **About 2.6 MB at idle.** The Windows ZIP is about 2.7 MB. Only the tray app stays open.
- **Nine Feishu-style vector tools.** Reposition arrows, edit text and number steps. Both Windows and macOS can auto-save a PNG or JPG when you copy.
- **Fullscreen Do Not Disturb.** On by default. Right-click the tray or menu bar icon and choose Pause Hotkey (Game Mode) to give the keys back to your game. Click the icon to capture anytime.
- **100% offline by default.** Screenshots stay on your device. No telemetry. Startup update checks are opt-in.

## Windows benchmarks

| Metric | Original single process | v1.3.0 |
|:---|---:|---:|
| Idle private working set | 120.2 MB | **2.6 MB** |
| Total working set | 229.7 MB | **16.9 MB** |
| Committed memory | 207.3 MB | **14.1 MB** |
| Mosaic cache | 15.63 MiB | **0.11 MiB** |

<sub>Windows 11 x64. Historical baseline compared with the idle tray app. Cache sizes calculated for a 2560 × 1600 capture.</sub>

## Quick start

**Windows x64** · Download `NanoSnip-v1.4.0-win-x64.zip` from [GitHub Releases](https://github.com/stenpten/NanoSnip/releases). Extract both files and double-click **`NanoSnip.exe`**. No .NET installation required.

Press `Ctrl + Shift + A`, drag to select, then press `Enter` to copy. To keep a file too, right-click the tray icon and open Preferences → Screenshot saving (偏好设置 → 截图保存). Enable auto-save, choose a folder and select PNG or JPG.

**macOS 13+ (Apple Silicon & Intel)** · Download `NanoSnip-v1.4.0-macos-universal.zip` (~1.3 MB) from [GitHub Releases](https://github.com/stenpten/NanoSnip/releases), extract, and move `NanoSnip.app` to Applications. Since the release uses ad-hoc signing (not notarized), right-click → Open or run `xattr -cr /Applications/NanoSnip.app` on first launch.

Press `⌘ ⇧ A` to capture and grant Screen Recording permission when prompted. [macOS guide & source build (Chinese)](./macos/README.md)

<br />

<details>
<summary><strong>Two-process architecture · Windows</strong></summary>

```mermaid
flowchart LR
    H["NanoSnip.exe<br/>Go · Win32 tray"] -->|BitBlt| M["Shared memory<br/>Physical pixels"]
    M -->|1:1| E["NanoSnip.Editor.exe<br/>WPF · Vector layers"]
    H <-->|Named pipe| E
    E --> C["Clipboard · Optional file"]
```

The editor starts on demand and exits after 20 idle seconds. DrawingVisual layers keep annotations editable. The 12 × 12 mosaic and blur run in the background.

</details>

<details>
<summary><strong>Keyboard shortcuts · Windows</strong></summary>

| Action | Shortcut |
|:---|:---|
| Start capture | `Ctrl + Shift + A` or click the tray icon |
| Select a window / region | Click / drag |
| Copy color / toggle HEX and RGB | `C` / `Shift` before selecting |
| Rectangle, ellipse, arrow, pen, highlighter | `1–5` or `R O A P H` |
| Mosaic, blur, number, text | `6–9` or `M B N T` |
| Move the selection or annotation | Arrow keys for 1 pixel, hold `Shift` for 10 |
| Undo / redo / delete | `Ctrl + Z` / `Ctrl + Y` / `Delete` |
| Finish and copy | `Enter`, `Ctrl + C` or double-click the selection |
| Save as / cancel | `Ctrl + S` / `Esc` |

</details>

<details>
<summary><strong>Build from source</strong></summary>

Build on Windows x64 with the .NET 8 SDK and Go 1.25+. Run the following command from the repository root. The net48 reference assemblies are used only at compile time.

```powershell
.\windows\build.ps1 -Integration -Package
```

After testing, `windows/dist/` contains two executables, the ZIP and `SHA256SUMS.txt`. Keep both executables together (about 6.6 MB extracted). The tray updater verifies SHA-256 before installing.

To test and build the universal macOS app, run

```bash
cd macos && swift test && bash build-app.sh universal
```

</details>
