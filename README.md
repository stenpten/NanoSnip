<div align="center">

# NanoSnip

**轻至 2.6 MB 常驻。下载即用，无需另装运行库。**

**简体中文** · [English](./README_EN.md)

[![Windows x64](https://img.shields.io/badge/Windows-x64-2563EB?style=flat-square)](https://github.com/stenpten/NanoSnip/releases)
[![macOS 13+](https://img.shields.io/badge/macOS-13%2B-33363B?style=flat-square)](./macos/README.md)
[![MIT](https://img.shields.io/badge/License-MIT-59636E?style=flat-square)](./LICENSE)

<br />

![NanoSnip Demo](./assets/nanosnip-demo.gif)

</div>

<br />

## 核心特性

- **解压即用。** Windows 10 1903+ 与 Windows 11 自带所需的 .NET Framework 4.8 或更高版本。
- **常驻约 2.6 MB。** Windows 下载包约 2.7 MB。两个程序，只有托盘常驻。
- **九种飞书风矢量标注。** 箭头、序号和文字都能再编辑。Windows 与 macOS 均可在复制时自动保存 PNG 或 JPG。
- **全屏免打扰。** 默认开启。右键托盘或菜单栏，选择「暂停快捷键（游戏模式）」把按键交还游戏。单击图标仍可截图。
- **默认 100% 离线。** 截图留在本机。无遥测，启动检查更新默认关闭。

## Windows 实测

| 指标 | 早期单进程版 | v1.3.0 |
|:---|---:|---:|
| 空闲私有工作集 | 120.2 MB | **2.6 MB** |
| 总工作集 | 229.7 MB | **16.9 MB** |
| 提交内存 | 207.3 MB | **14.1 MB** |
| 马赛克底图缓存 | 15.63 MiB | **0.11 MiB** |

<sub>Windows 11 x64。旧版取历史基准，新版测量空闲托盘。缓存按 2560 × 1600 像素计算。</sub>

## 快速开始

**Windows x64** · 从 [GitHub Releases](https://github.com/stenpten/NanoSnip/releases) 下载 `NanoSnip-v1.4.0-win-x64.zip`。完整解压，双击 **`NanoSnip.exe`**。无需安装 .NET。

按 `Ctrl + Shift + A` 框选，按 `Enter` 复制。需要留档时，右键托盘图标，在「偏好设置 → 截图保存」中开启自动保存，选择目录和 PNG 或 JPG 格式。

**macOS 13+（Apple Silicon / Intel）** · 从 [GitHub Releases](https://github.com/stenpten/NanoSnip/releases) 下载 `NanoSnip-v1.4.0-macos-universal.zip`（约 1.3 MB），解压后拖入「应用程序」。首次打开若提示未公证，右键应用选「打开」或运行 `xattr -cr /Applications/NanoSnip.app`。

按 `⌘ ⇧ A` 截图，首次使用请允许屏幕录制。[macOS 使用说明与源码构建](./macos/README.md)

<br />

<details>
<summary><strong>双进程架构图 · Windows</strong></summary>

```mermaid
flowchart LR
    H["NanoSnip.exe<br/>Go · Win32 托盘"] -->|BitBlt| M["共享内存<br/>物理像素"]
    M -->|1:1| E["NanoSnip.Editor.exe<br/>WPF · 分层标注"]
    H <-->|命名管道| E
    E --> C["剪贴板 · 可选保存"]
```

编辑器按需启动，空闲 20 秒后退出。标注使用 DrawingVisual 分层绘制，12 × 12 马赛克和模糊在后台计算。

</details>

<details>
<summary><strong>快捷键速查 · Windows</strong></summary>

| 操作 | 快捷键 |
|:---|:---|
| 开始截图 | `Ctrl + Shift + A` 或单击托盘图标 |
| 选窗口 / 自由框选 | 单击 / 拖动 |
| 复制色值 / 切换 HEX、RGB | 选区前按 `C` / `Shift` |
| 矩形、椭圆、箭头、画笔、荧光笔 | `1–5` 或 `R O A P H` |
| 马赛克、模糊、序号、文字 | `6–9` 或 `M B N T` |
| 微调选区或标注 | 方向键移动 1 像素，按住 `Shift` 移动 10 像素 |
| 撤销 / 重做 / 删除 | `Ctrl + Z` / `Ctrl + Y` / `Delete` |
| 完成并复制 | `Enter`、`Ctrl + C` 或双击选区 |
| 另存为 / 取消 | `Ctrl + S` / `Esc` |

</details>

<details>
<summary><strong>从源码构建</strong></summary>

Windows x64 需 .NET 8 SDK 和 Go 1.25+。net48 引用程序集仅用于编译。仓库根目录下运行

```powershell
.\windows\build.ps1 -Integration -Package
```

测试通过后，`windows/dist/` 包含两个 EXE、ZIP 和 `SHA256SUMS.txt`。两个 EXE 解压后共约 6.6 MB，请放在同一目录。托盘更新会在安装前校验 SHA-256。

macOS 通用版构建和测试

```bash
cd macos && swift test && bash build-app.sh universal
```

</details>
