<div align="center">

# NanoSnip

**原生截屏与矢量标注 · 默认离线 · 零遥测**

一款面向 Windows 和 macOS 的离线开源截屏工具，灵感源自飞书截图体验。
Windows 版采用 **Go Win32 托盘 + 按需 .NET 8 WPF 编辑器**，[macOS 版](./macos/README.md)使用 **Swift + AppKit**。

**简体中文** · [English](./README_EN.md)

[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20(x64)-0078D6?style=flat-square&logo=windows)](https://github.com/stenpten/NanoSnip/releases)
[![macOS](https://img.shields.io/badge/macOS-13%2B-24292F?style=flat-square&logo=apple)](./macos/README.md)
[![Idle Memory](https://img.shields.io/badge/Idle%20Memory-~2.1%20MB-3370FF?style=flat-square)](#-性能与内存实测)
[![Offline](https://img.shields.io/badge/Offline%20by%20default-Zero%20Telemetry-34C724?style=flat-square)](#-隐私与安全)
[![License](https://img.shields.io/badge/License-MIT-F5F5F7?style=flat-square)](./LICENSE)

<br />

![NanoSnip Demo](./assets/nanosnip-demo.gif)

</div>

---

## 隐私优先的可选检查更新

从 **v1.2.0** 起，Windows 和 macOS 都可以右键点击托盘或菜单栏图标，选择「检查更新」，也可以在偏好设置中查看当前版本并手动检查。

「启动时检查新版本」**默认关闭**。保持关闭且不手动检查时，NanoSnip 不发起网络请求。开启并保存后，每次启动延迟 6 秒检查一次，不定时轮询。启动检查失败时静默跳过，手动检查会显示错误。

检查只向 [GitHub Releases 公开接口](https://api.github.com/repos/stenpten/NanoSnip/releases/latest) 发送一次 GET 请求，超时为 5 秒。请求使用 `NanoSnip/<版本号>` 作为 User-Agent，不上传截图、设置、机器 ID 或用户标识。

- **Windows** 在发现新版后会弹出一次托盘提示。点击「发现新版本」才会下载发布包和 `SHA256SUMS.txt`。SHA-256 匹配后，程序会退出、备份并逐个替换两个 EXE，然后重启。校验失败会删除临时文件并中止。缺少对应资产、校验记录或安装目录不可写时，改为打开发布页。偏好设置里的「前往下载」始终打开发布页。
- **macOS** 在弹窗中显示版本和更新摘要。点击「打开下载页」后自行下载。可用 `shasum -a 256 NanoSnip-macos.zip` 对照同一发布页的 `SHA256SUMS.txt`。

## NanoSnip for macOS

macOS 13+ 原生菜单栏客户端，使用 Carbon 注册全局快捷键，按显示器捕获 Retina 图像。支持窗口吸附、像素取色、九种标注工具和 PNG / TIFF 双格式剪贴板。默认按 `⌘⇧A` 或左键点击菜单栏剪刀图标截屏，右键打开偏好设置。首次截屏请按提示授权屏幕录制。

在配有 Xcode 15+ 的 Mac 上构建通用版，省略 `universal` 可仅编译本机架构。

```bash
cd macos
swift test && bash build-app.sh universal
open dist/NanoSnip.app
```

详见 [macOS 构建、操作与性能验证](./macos/README.md)。以下功能说明、架构、快捷键及内存实测均针对 Windows 版。

## ✨ Windows 核心特性

- **极致轻量，仅 ~2.1 MB 后台常驻**
  - 常驻系统托盘的仅为一个纯原生 Go Win32 宿主进程（无 Electron、无浏览器内核、无常驻 CLR）。
  - 截屏编辑器按需唤起，截完保留 **20 秒热待机**（连续截屏零冷启动延迟），超时后自动彻底退出，完整归还 .NET / WPF / WIC / GPU 内存。
  - Windows ZIP 发布包约 **2.7 MiB**，内含两个可执行文件。
- **多屏 & 高 DPI 1:1 清晰捕获**
  - 完整支持 `PerMonitorV2` DPI 感知与多显示器混合缩放（100% / 125% / 150% / 200%）。
  - 通过 Win32 `CreateDIBSection` + `BitBlt` 直接捕获到共享内存，消除整帧托管像素拷贝，截图 1:1 锐利不发虚。
- **窗口自动吸附 + 零分配像素放大镜**
  - 呼出截图瞬间识别可见顶层窗口与内部子控件边界（基于 `DWMWA_EXTENDED_FRAME_BOUNDS` 剔除透明阴影）。
  - 支持自由拖拽框选、8 方向控制点微调、方向键 `1px` / `10px` 精调，以及复用 `WriteableBitmap` 的高刷像素放大镜与 `HEX / RGB` 一键取色。
- **顺手的完整矢量标注工具栏**
  - **9 种工具**：矩形、椭圆（`Shift` 正圆/正方形）、渐粗楔形实心箭头、平滑画笔、半透明荧光笔、**12×12 无漏码马赛克**（涂抹/框选）、**异步模糊打码**（涂抹/框选）、**自动递增序号 ① ② ③**（支持拖拽拉出气泡尖尾）、**原地文字标注**（支持 IME 与双击二次编辑）。
  - **真矢量二次编辑**：点击任意已画标注即可拖动位置或 `Delete` 删除；采用**命令模式撤销/重做（`Ctrl+Z` / `Ctrl+Y`）**与 `DrawingVisual` 分层渲染，告别长笔迹卡顿与 `O(N²)` 内存膨胀。
- **默认离线，零遥测**
  - 不需要登录账号，截图在本机处理，默认仅写入剪贴板。

---

## 📊 性能与内存实测

以下为加入可选更新功能前的基准数据。测试使用 Windows 11 x64，2560 × 1600（150% 缩放），Release x64 构建。

| 指标 | 优化前（单进程 WPF 常驻） | NanoSnip 双进程架构 | 降幅 |
|---|---:|---:|---:|
| **后台常驻内存（任务管理器 Private WS）** | 120.2 MB | **2.1 MB** | **↓ 98.3%** |
| **总工作集（含共享 DLL）** | 229.7 MB | **13.6 MB** | ↓ 94.1% |
| **提交内存（Committed）** | 207.3 MB | **13.5 MB** | ↓ 93.5% |
| **12×12 马赛克底图缓存（2560×1600）** | 15.63 MB | **0.11 MB** | **↓ 99.3%** |
| **双文件总发布体积** | — | **~2.7 MB** | — |

---

## 🏗️ 双进程极轻架构

```mermaid
flowchart LR
    A["NanoSnip.exe<br/>Go 原生 Win32 托盘<br/>常驻 ~2.1 MB"] -->|"1. Ctrl+Shift+A<br/>CreateDIBSection + BitBlt"| B["命名共享内存<br/>Bgr32 物理像素"]
    A -->|"2. 命名管道唤醒/通知"| C["NanoSnip.Editor.exe<br/>.NET 8 纯 WPF 编辑器<br/>DrawingVisual 分层渲染"]
    B -->|"3. 接管为冻结 BitmapSource<br/>随后立即释放共享内存"| C
    C -->|"4. 复制/保存完成<br/>热待机 20s 后自动退出"| A
```

- **Host（`host/`）**：Go 1.25 直接调用 Win32 API（`Shell_NotifyIconW`、`RegisterHotKey`、`CreateDIBSection`、`CreateFileMapping`、`CreatePopupMenu`），零外部 GUI 框架依赖。
- **Editor（根目录 C# 项目）**：纯 .NET 8 WPF（零 WinForms / `System.Drawing` / GDI+ 依赖），按需启动，空闲 20 秒自动退出。

---

## 🚀 快速开始

### 方式一：直接下载（推荐）

1. 前往 [**GitHub Releases**](https://github.com/stenpten/NanoSnip/releases) 下载最新的 `NanoSnip-vX.Y.Z-win-x64.zip`。
2. 解压到任意文件夹（保持 `NanoSnip.exe` 与 `NanoSnip.Editor.exe` 在同一目录）。
3. 双击运行 **`NanoSnip.exe`**，程序会静默驻留在右下角系统托盘。
   > 运行提示：编辑器依赖 [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)（多数 Windows 开发机已内置；如未安装，系统会引导一键安装）。

### 方式二：从源码一键构建

环境要求：Windows 10/11 (x64)、[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)、[Go 1.25+](https://go.dev/dl/)。

```powershell
git clone https://github.com/stenpten/NanoSnip.git
cd NanoSnip

# 一键编译 NanoSnip.exe + NanoSnip.Editor.exe 到 .\dist
.\build.ps1

# 编译并运行全部单元测试 + 双进程集成测试
.\build.ps1 -Integration

# 统一注入版本号，并额外生成 Windows ZIP 和 SHA256SUMS.txt
.\build.ps1 -Version 1.2.0 -Package
```

发布双端版本时，将两端生成的校验记录合并到同一个 `SHA256SUMS.txt`，与两个 ZIP 一起上传。每个文件名只保留一条记录。

---

## ⌨️ 快捷键速查

右键托盘图标打开「偏好设置」，点击录制框后按下组合键，按 `Esc` 可取消录制。也可以勾选 `Ctrl`、`Shift`、`Alt`、`Win` 并选择主键，或直接点击预设。单键支持 `F1`–`F12` 和 `PrintScreen`，搭配修饰键时可选到 `F24`。

设置窗口打开期间会暂停快捷键截图。选择和保存时都会检查冲突，系统保留或其他软件占用的组合可能无法注册。保存失败时窗口保持打开，原快捷键保留。

| 场景 | 快捷键 / 操作 | 说明 |
|---|---|---|
| **呼出截图** | `Ctrl + Shift + A` / 单击托盘图标 | 默认全局快捷键，可在右键托盘「偏好设置」中自由修改（自动检测冲突） |
| **选区与取色** | 单击 / 拖拽 | 单击选中吸附窗口；拖拽自由框选；方向键 `1px`（`Shift` `10px`）微调 |
| | `C` / `Shift` | 放大镜模式下：`C` 一键复制色值，`Shift` 切换 `HEX` / `RGB` |
| **标注工具** | `1`~`9` 或 `R/O/A/P/H/M/B/N/T` | 快速切换：矩形、椭圆、箭头、画笔、荧光笔、马赛克、模糊、序号①、文字 |
| | 拖拽 `Shift` | 矩形/椭圆按住 `Shift` 绘制正方/正圆；序号拖拽拉出指向气泡尖尾 |
| **编辑与导出** | `Ctrl + Z` / `Ctrl + Y` | 命令模式多步撤销 / 重做（同样支持 `Ctrl + Shift + Z`） |
| | `Enter` / 双击选区 | 1:1 高清复制到剪贴板（同时写入标准位图与无损 PNG 流） |
| | `Ctrl + S` / `Esc` | 保存为 PNG / JPG（自动记忆目录） / 退出当前截图 |

---

## 🔒 隐私与安全

- **默认离线**。仅在手动检查或启用启动检查后访问 GitHub，没有遥测和云同步。
- **按需保存**：点“完成”仅复制到系统剪贴板，不会在硬盘偷偷留存截图历史；仅在手动保存时写入文件。
- **配置透明**：所有偏好设置以明文 JSON 保存在 `%LOCALAPPDATA%\NanoSnip\settings.json`。

---

## 📄 开源协议

本项目基于 [MIT License](./LICENSE) 开源，欢迎 Star、Issue 与 PR！
