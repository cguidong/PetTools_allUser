# 有盼（OffWorkWidget.WinUI）项目移交与架构审查文档

> 文档用途：供外部模型/架构师进行**代码健康度、稳定性、性能与可维护性深度诊断**  
> 当前版本：`v1.1.82`（2026-11-30）｜平台：Windows 10/11 x64（基准环境：2K 144Hz 125% DPI）

---

## 1. 项目概况与技术栈

- **产品形态**：Windows 桌面常驻液态玻璃（Liquid Glass）下班倒计时小组件，集成键鼠金币激励、宠物动画、20+ 款 2D/3D 背景特效（含 3D 锦鲤养成/繁殖/讨食、3D 地球/月球）、节假日自动识别、喝水/久坐提醒及隐私加密存储。
- **技术栈与依赖**（`OffWorkWidget.WinUI.csproj`）：
  - `net8.0-windows10.0.19041.0`，开启 `AllowUnsafeBlocks = true`
  - `Microsoft.WindowsAppSDK 2.2.0`、`Microsoft.Windows.SDK.BuildTools 10.0.28000.2270`
  - `LiquidGlassWinUI 1.0.3`、`WinUIEx 2.5.1`
- **双渠道构建**：
  - 独立 EXE（`WindowsPackageType=None`）：自包含发布 + Inno Setup 安装包 + GitHub/Cloudflare 代理自动更新。
  - Microsoft Store（`-p:StorePackage=true`，`WindowsPackageType=MSIX`）：原生开机自启、商店更新、自动屏蔽无权限的桌面采集路径。
- **代码规模**：共 **72 个 `.cs` 文件，总计 44,205 行代码**，全部 UI 采用**纯 C# 代码动态构树**（无 `MainWindow.xaml` / `SettingsWindow.xaml`）。

---

## 2. 模块结构与大文件分布（耦合热点）

| 文件 | 行数 | 职责 |
|---|---:|---|
| `MainWindow.cs` | 5,216 | 主窗体生命周期、排版、毛玻璃/文字过渡、息屏模式、热键、弹窗调度 |
| `Koi3DAquariumRenderer.cs` | 4,825 | 3D 锦鲤 CPU `unsafe` 软渲染器、程序化 512² 纹理烘焙、物理/群体/繁殖动画 |
| `SettingsWindow.cs` | 4,141 | 设置主窗、主题切换截屏淡入、折叠手风琴、工作日排班、缩放拖拽 |
| `SettingsWindow.EffectShop.cs` | 2,556 | 特效商店滚轮、实时参数微调、3D 锦鲤养成/繁殖/起名/接生面板 |
| `PrivacyStore.cs` | 1,787 | DPAPI 加密 + 后台串行异步 SQLite 读写（金币、解锁、锦鲤池、心愿等） |
| `SettingsWindow.AppearanceAndLayout.cs` | 1,601 | 外观、宠物/字体滚轮、息屏淡隐/简约息屏滑块与预览 |
| `WindowBackdropCapture.cs` | 1,587 | 窗口级背景采集、透明黑屏覆盖层过滤（NVIDIA/UU/ToDesk/RTSS 等） |
| `DesktopGlassSource.cs` | 1,466 | 桌面毛玻璃源、拖拽大纹理图集（Drag Atlas）、帧上传节流 |
| `MainWindow.DragAndHover.cs` | 1,374 | 拖拽惯性、边缘磁吸停靠、33ms 穿透悬停轮询、点击投喂判定 |
| `Planet3DRenderer.cs` | 1,366 | 3D 地球/月球 CPU 软渲染器（NASA 2K/4K 贴图热切、HDR/ACES 映射） |
| `MainWindow.CoinsAndEffects.cs` | 1,318 | 特效调度、全屏游戏检测与自动隐藏、金币飞入与心愿达成庆祝 |
| `AppUpdateService.cs` | 1,118 | GitHub Release / Cloudflare 代理更新检查、SHA256 校验与静默安装 |

> 其余核心模块：`SettingsWindow.RestAndAbout.cs`（1,095 行）、`RedesignedShopEffects.cs`（996 行）、`SettingsWindow.TimeWheel.cs`（868 行）、`CompositorWindowCapture.cs`、`DxgiDesktopCapture.cs`、`Koi3DHungryFishWindow*.cs`、`StreamingText.cs`、`FeatureFaultBoundary.cs`、`WidgetInputActivity.cs`（Raw Input）。

---

## 3. 核心底层管线

1. **实时液态毛玻璃管线**：`DesktopGlassSource` 综合 WGC（`CompositorWindowCapture`）、DXGI（`DxgiDesktopCapture`）、窗口级裁剪与 `TranscodedWallpaper` 回退，将底层画面上传至 `WriteableBitmap` 驱动 `LiquidGlassWinUI`，拖拽时切换为预分配大图集以减少帧抖动。
2. **3D 特效渲染管线**：3D 锦鲤（768×432）、3D 地球/月球、炽岩陨环均采用**独立后台线程 CPU `unsafe` 软渲染 + 双/三缓冲交换 + UI 线程单 `WriteableBitmap.PixelBuffer.AsStream()` 上传**，避免 XAML 矢量元素爆炸和 DirectX SwapChain 透明合成兼容问题。
3. **息屏与细体过渡**：`MainWindow` 通过 `SetCardPointerInside` 实现移入 0ms 唤醒、移出 220ms 停顿后柔和淡出；`StreamingText` 通过双层 `TextBlock` + GPU `Storyboard` 实现 130ms 倒计时细体交叉渐变。
4. **隐私与容错**：`PrivacyStore` 使用 DPAPI 加密 + SQLite 异步串行写入；`FeatureFaultBoundary` 负责隔离可选特效异常。

---

## 4. 关键工程指标与已知薄弱点（供重点分析）

### 关键代码密度统计
- `[DllImport]` Win32 P/Invoke：**226 处**
- `CompositionTarget.Rendering` 挂载/解绑点：**113 处**
- `DispatcherQueueTimer` / 定时器：**30 处**
- `unsafe` 代码块：**15 处**｜`async void` 方法：**15 处**｜`Task.Run`：**26 处**｜`WriteableBitmap` 实例：**8 处**

### 已暴露或潜在的架构问题
1. **上帝类与高度状态耦合**：
   - `MainWindow`（含 partial 合计超 8,000 行）和 `SettingsWindow`（含 partial 合计超 11,000 行）承担了 UI 构造、动画时钟、Win32 窗口消息、业务状态、预览同步等全部职责；预览状态（`shopEffectPreview`、息屏/宠物/缩放预览）通过大量闭包回调在两窗口间双向同步，极易产生状态竞态或窗口关闭后的悬挂回调。
2. **WinUI 3 原生合成层崩溃面广（无 C# 堆栈）**：
   - **刚修复的真实事故（`v1.1.81 → v1.1.82`）**：在 `StreamingText` 中对承载 `ElementCompositionPreview.SetElementChildVisual` 的 `shadowHost` 及调用 `GetAlphaMask()` 的 `TextBlock` 设置了 `OpacityTransition`（`ScalarTransition`），切到 3D 特效时直接在 WinUI 3 原生提交阶段触发 `combase.dll 0x80070005` / `CoreMessagingXP.dll 0xc000027b` 闪退，完全绕过 `App.UnhandledException`。
   - 虽已全面排查移除 `0ms` Transition 并将 8 处窄 `catch (COMException)` 放宽为 `FeatureFaultBoundary.IsRecoverable`，但项目中仍大量混用 XAML `Storyboard`、隐式 `*Transition`、`Composition` 动画与 113 处 `CompositionTarget.Rendering` 手写弹簧循环，生命周期管理复杂度高。
3. **CPU 软渲染与高刷 UI 竞争**：
   - 3D 锦鲤与 3D 地球/月球使用 CPU 软渲染 + 每帧 `WriteableBitmap` 整帧拷贝，在 2K 144Hz 场景下与 `DesktopGlassSource` 毛玻璃采集存在 CPU 占用、内存带宽和 UI 线程纹理上传竞争（目前依赖手工错帧策略缓解）。
4. **工程化与测试覆盖不足**：
   - 无自动化单元测试 / UI 回归测试，重大改动主要依赖人工静态审计与实机回归。
   - 纯 C# 构树导致 UI 结构与逻辑强绑定，缺乏清晰 MVVM / ViewModel 边界。
   - Store `.msixupload` 打包受本机 .NET 11 SDK 兼容性影响，依赖 `SideloadOnly` + PowerShell 手工 zip 绕过；构建强依赖 7 张外部 NASA 贴图与 3 个本机 VC++ DLL 拷贝。

---

## 5. 建议重点分析的方向

请结合以上架构与指标，从以下维度给出客观诊断与可落地的重构优先级建议：
1. **稳定性与崩溃面收敛**：如何系统性地治理 113 处 `CompositionTarget.Rendering`、226 处 P/Invoke、15 处 `async void` 以及 WinUI 3 Composition 生命周期风险？
2. **架构拆分路线**：在不推倒重写的前提下，如何低风险拆解 `MainWindow`、`SettingsWindow` 与 `Koi3DAquariumRenderer` 的状态耦合？
3. **渲染与功耗优化**：CPU 软渲染 + `WriteableBitmap` 方案是否应长期保留，还是值得迁移至 Win2D / Direct2D / SwapChainPanel？迁移的收益与透明窗口兼容风险如何权衡？
4. **测试与发布工程化**：如何为这类强依赖 Win32/WinUI 3 的桌面小组件补齐最小成本的自动化核心逻辑测试与 CI 构建校验？
5. **容易被忽视的隐性隐患**：基于上述特征，还有哪些桌面常驻软件常见坑（内存/句柄泄漏、多屏 DPI 切换、睡眠唤醒、高帧率空转耗电、杀软误报等）需要优先排查？
