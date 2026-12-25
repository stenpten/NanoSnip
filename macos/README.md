# NanoSnip for macOS · v1.4.0

原生菜单栏截屏与标注工具。macOS 13+，Swift 5.9 与 AppKit，无第三方依赖。截图只在本机处理。

- **全屏免打扰** 默认开启，仅在按下快捷键时检测。右键菜单栏选择「暂停快捷键（游戏模式）」可将按键交还游戏。单击剪刀图标仍可截屏。
- **自动保存** 与 Windows 一致。打开「偏好设置 → 截图保存」，可在复制时另存 PNG 或 JPG。默认关闭，未选目录时保存到「图片」。

## 构建与启动

在安装 Xcode 15 或更高版本的 Mac 上，从仓库根目录执行以下命令。需要 macOS 14 或更高版本的 SDK 来编译 ScreenCaptureKit 分支。生成的应用最低部署版本仍为 13。

```bash
cd macos
swift test -Xswiftc -strict-concurrency=complete
bash build-app.sh
open dist/NanoSnip.app
```

脚本默认编译本机架构，另可指定 `arm64`、`x86_64` 或 `universal`。如果工作副本没有保留可执行位，可先执行 `chmod +x build-app.sh`，再用 `swift test && ./build-app.sh universal`。

- `dist/NanoSnip.app` 包含 Release 可执行文件、Info.plist 和原生生成的 AppIcon.icns。
- `dist/NanoSnip-macos.zip` 用 ditto 打包，解压即得应用。通用版通过 lipo 合并并校验两个架构。
- `dist/SHA256SUMS.txt` 记录 ZIP 的 SHA-256。构建后可运行 `(cd dist && shasum -a 256 -c SHA256SUMS.txt)` 验证。
- 默认使用本地 ad hoc 签名，可通过环境变量 `CODE_SIGN_IDENTITY` 选择本机签名身份。脚本不执行公证。建议将应用放到固定位置（例如“应用程序”）再授予权限。更换签名或移动应用后，系统可能再次请求授权。

## 权限与操作

首次截屏会检查屏幕录制权限。按提示打开「系统设置 → 隐私与安全性 → 屏幕录制」（部分系统显示「屏幕与系统音频录制」），允许 NanoSnip，然后按系统提示退出重开。全局快捷键通过 Carbon 注册，无需辅助功能权限。

| 场景 | 操作 |
| --- | --- |
| 截屏 | 左键点菜单栏剪刀图标，或按 `⌘⇧A`。右键或 Control 点击图标可打开偏好设置或退出 |
| 选区 | 移动指针吸附可见窗口，单击确认，拖动自由选区。每次导出位于一块显示器上，窗口跨屏时只选当前屏部分。添加标注前可在另一屏重新选择 |
| 微调 | 拖动八个手柄调整大小，取消工具选中后拖动空白处平移。方向键移动选区或选中标注 1 个物理像素，按住 Shift 移动 10 个像素 |
| 放大镜 | 选区确认前或调整手柄时显示 15 × 11 像素。Shift 切换 HEX / RGB，C 复制色值并退出 |
| 切换工具 | 按 1–9 或 R / O / A / P / H / M / B / N / T，依次对应矩形、椭圆、箭头、画笔、荧光笔、马赛克、模糊、序号、文字。再点当前工具可取消选中 |
| 属性 | 二级栏选择粗细、颜色或打码方式。Shift 约束正圆 / 正方形。序号单击创建、拖动拉出尖尾 |
| 二次编辑 | 单击已有标注可拖动，Delete 删除。双击文字重新编辑，支持输入法，Return 确认，Shift + Return 换行，Esc 放弃此次文字修改 |
| 历史 | `⌘Z` 撤销，`⌘⇧Z` 重做。文字输入时使用文本编辑器自身的撤销栈 |
| 输出 | Return 或双击选区复制 PNG 和 TIFF，`⌘S` 选择 PNG / JPG 并保存，记住上次保存目录。Esc 或右键取消截屏 |

偏好设置中可直接录制物理按键、勾选修饰键并选择主键，也可点四种预设。录制时按 Esc 恢复之前的组合。普通主键须带 ⌘、⌥ 或 ⌃，F1–F20 可单独使用。系统功能键映射可能需要同时按 Fn。设置窗口打开期间暂停呼出截图。Carbon 检测到冲突时会保留原绑定并显示错误。

偏好设置保存在当前用户的 UserDefaults 中。登录启动由 [SMAppService.mainApp](https://developer.apple.com/documentation/servicemanagement/smappservice) 管理，若系统要求确认，可从设置窗口进入系统登录项。

v1.2.0 起可从右键菜单或偏好设置手动检查更新。启动检查默认关闭，开启后仅在启动时检查一次。检查只请求 GitHub Releases 公开接口，使用 5 秒超时的临时会话。发现新版后可阅读摘要并打开发布页手动下载。

## 代码与内存生命周期

| 目录 | 责任 |
| --- | --- |
| `Sources/NanoSnipCore` | 模型、历史、快捷键与设置、几何、分块效果、共享渲染与 ImageIO 编码，无 AppKit 依赖 |
| `Sources/NanoSnip` | 状态栏、Carbon、偏好设置、CaptureSession、分屏画布、工具栏、文本编辑和保存面板 |
| `Tests/NanoSnipTests` | XCTest 测试，使用合成图像，无需授予屏幕权限 |
| `Tools/Icon.swift`、`Resources/Info.plist` | 用 CoreGraphics 生成各尺寸图标，声明应用身份、最低系统和 LSUIElement |

- 常驻时应用不创建截屏窗口、图层树或位图缓存。打开偏好设置时按需创建窗口。截屏会话关闭时取消任务、解除回调、移除窗口内容并清空缓存。正在执行的系统捕获或编码调用可能在返回后才释放所持数据，AppKit 和窗口服务器也会管理自己的缓存。
- macOS 14+ 用 [SCScreenshotManager](https://developer.apple.com/documentation/screencapturekit/scscreenshotmanager) 并发获取各屏图像，macOS 13 用 CGDisplayCreateImage。尺寸由各屏 backing 坐标决定，捕获后校验像素尺寸。这里的 1:1 指系统输出的 backing 像素，在缩放模式下可能与面板硬件分辨率不同。显示器布局变化会结束当前会话。
- 画布和导出都使用屏幕局部左上角像素坐标。背景直接引用 CGImage，已完成与活动标注各有独立的图层支持视图，四个遮罩矩形和手柄由 CALayer 合成。底层加速由 Core Animation 和系统管理。活动笔迹增量构造路径，提交后保留不可变点数组，移动只改变 CGVector。历史命令保存受影响的单个标注。
- 每个马赛克格求有效区域均值。4 字节像素的效果缓存为 `4 × ceil(w/12) × ceil(h/12)` 字节，2560 × 1600 下是 114,704 字节，较原始像素数据减少约 99.3%。这只计算马赛克缓存，完整截图、条带工作区、图层及编码数据另计。最近邻绘制至整格大小后裁剪边缘，移动遮罩不会改变网格原点。
- 打码涂抹由同绕向胶囊组成，使用 nonzero 裁剪。模糊通过 Accelerate 的 [vImage 盒式卷积](https://developer.apple.com/documentation/accelerate/vimageboxconvolve_argb8888(_:_:_:_:_:_:_:_:_:)) 逐条带处理，并保留相邻行以防接缝。两种效果按需在后台生成，条带之间检查取消。计算中显示不透明占位，导出等待所有所需效果，缺失或尺寸不符时拒绝导出。马赛克和模糊仍会保留颜色和轮廓，敏感信息请检查最终图像。
- 无标注时直接调用 `CGImage.cropping(to:)`，省去重绘整张底图。有标注时分配选区大小的合成缓冲。图像编码和文件写入在后台执行。

## 验证

### 静态审查清单

| 文件 | 检查内容 |
| --- | --- |
| `Package.swift` | Swift tools 5.9，macOS 13，应用和测试均只依赖核心库 |
| `App.swift`、`GlobalHotKey.swift` | 入口和状态栏运行在 MainActor，Carbon 回调只转交热键 ID，退出移除处理器 |
| `Settings.swift`、`Preferences.swift` | 物理键码、修饰位、坏配置回退、录制事件拦截、候选键注册与错误回滚、SMAppService 状态 |
| `CaptureSession.swift` | 14+ API 可用性分支、权限、显示器 ID 与像素尺寸、窗口吸附坐标、取消和面板释放 |
| `Canvas.swift`、`Layers.swift` | 左上角坐标、点与像素换算、四块遮罩、活动路径局部重绘、取色缓冲和弱引用 |
| `Palette.swift`、`Editing.swift` | 工具与按钮顺序、属性条、输入法标记文本、文字二次编辑与焦点恢复 |
| `Annotation.swift`、`Geometry.swift` | 单项命令、重做分支、点数组与平移分离、短箭头、折返及单点胶囊 |
| `Effects.swift` | sRGB 像素布局、余数格、模糊边界扩展、任务取消点 |
| `Renderer.swift`、`Export.swift` | CoreText、ImageIO、UTType、裁剪方向、遮罩与网格解耦、异步等待、失败阻止输出 |
| `CoreTests.swift`、`RasterTests.swift` | 隔离 UserDefaults，使用合成像素验证坐标、打码和编码，无桌面依赖 |
| `Tools/Icon.swift`、`Resources/Info.plist`、`build-app.sh` | 十个图标尺寸、应用入口、LSUIElement、架构切片、签名及压缩路径 |

### 在 Mac 上复验

```bash
swift test -Xswiftc -strict-concurrency=complete
bash build-app.sh universal
codesign --verify --strict dist/NanoSnip.app
lipo -archs dist/NanoSnip.app/Contents/MacOS/NanoSnip
unzip -t dist/NanoSnip-macos.zip
```

[macOS CI](../.github/workflows/macos.yml) 使用 macOS 15 运行测试并构建通用版。发布前还需在真实桌面检查以下场景。

1. 分别在 macOS 13 和 14+ 上验证拒绝权限、重新授权、混合缩放横竖屏、负屏幕坐标、移动显示器与屏幕边缘取色。用已知尺寸和颜色的测试图核对导出像素。
2. 测试已占用的组合、保存失败后原快捷键、中文输入法、登录项批准、剪贴板两种类型和 JPEG 保存。快速连续画折返笔迹后立即复制，确认遮罩完整。
3. 用 Instruments 的 Allocations、Leaks 和 Core Animation 分别记录冷启动空闲、首次截图、长笔迹、连续取消 50 次及退出会话后的数据。观察 CaptureSession、Canvas、效果位图和面板是否随次数积累。使用同一机器和屏幕配置记录延迟分位数与常驻内存。Windows 的 2.6 MB 测量值不适用于 macOS。
