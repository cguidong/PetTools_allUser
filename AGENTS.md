# 有盼（YouPan / OffWorkWidget.WinUI）项目长期记忆与开发规范

> 本文档作为本仓库的持久化项目记忆，在未来所有会话中自动生效。

---

## 1. 项目概览与分层架构

- **技术栈**：.NET 8 + WinUI 3（Windows App SDK 2.2，x64 自包含），同时发布 **Inno Setup 独立安装包** 与 **Microsoft Store MSIX 商店包**。
- **三工程解决方案**（`OffWorkWidget.slnx`）：
  1. `src/OffWorkWidget.Core/`：纯 `net8.0` 领域核心类库，**严禁引入任何 `Microsoft.UI.Xaml` 或 Win32 依赖**。包含排班/节假日算法（`Core.cs`、`ChinaHolidays.cs`）、特效目录（含默认项）的单一事实源（`EffectCatalog.cs`）、防穿透策略（`OverlayFilterPolicy.cs`）、慢窗熔断器（`SourceCircuitBreaker.cs`）、布局过渡互斥协调器（`WidgetTransitionCoordinator.cs`）、薪资隐私状态机（`SalaryPrivacyController.cs`）与原子备份引擎（`DataBackupService.cs`）。
  2. `OffWorkWidget.WinUI.csproj`：WinUI 3 桌面壳层，按 `UI/Main/`、`UI/Settings/`、`Capture/`、`Effects/Koi3D/`、`Storage/`、`Interop/`、`Core/` 模块化组织。
  3. `tests/OffWorkWidget.Tests/`：xUnit 自动化回归测试套件（当前 68 条单测，~400ms 全跑完）。

---

## 2. 不可破坏的用户体验与兼容红线

1. **老用户数据 100% 向后兼容**：`settings.xml` 与 `privacy.db` 升级不可丢失已有配置、金币、特效解锁、3D 锦鲤与心愿。
2. **测试隔离红线**：自动化/实机测试**绝对禁止**杀掉用户真实运行的 `D:\YouPan\OffWorkWidget.WinUI.exe` 或读写 `%LOCALAPPDATA%\OffWorkWidget`；必须通过环境变量 `OFFWORKWIDGET_TEST_DATA=<临时目录>` 隔离运行，并用事件 `Local\OffWorkWidget-InstallerExit-<USERNAME>-WinUI-Isolated` 优雅退出。
3. **关键 UX 约定**：
   - 防窥时钟切换保持桌面无感静默过渡；进入防窥时立即挂起 3D 锦鲤讨食浮窗并取消跃出。
   - 薪资输入仅在点击保存时生效，点击空白处自动失焦并隐藏明文（避免 `PointerPressed` 同步改焦点/`IsEnabled` 导致 WinUI 重入闪退）。
   - 单鱼养成与繁殖模式的起名输入框占位符统一为 `起个名字`。
   - 「关于」页排布顺序固定为：`当前版本 / 检查更新` → `发现新版本更新说明卡片` / `错误重试横幅` → 分割线 → `使用说明` → 分割线 → `数据备份（导出 / 恢复）` → 分割线 → `联系作者`；右侧操作按钮字重统一为 `Medium`。
   - 浅色玻璃外观无硬边框；关闭系统动画（`UISettings.AnimationsEnabled == false`）时禁止创建 0ms `ScalarTransition` / `Vector3Transition` 或隐式 `OpacityTransition`。
   - 中国节假日：当年法定节假日与调休全部结束后自动衔接下一年。

---

## 3. 已根除的稳定性、性能与泄漏陷阱（严禁回退）

1. **WinUI 3 `SettingsWindow` 内存/句柄泄漏与懒加载**：
   - **禁止**开机即预建隐藏 `SettingsWindow` 或关闭后 1.5s 后台重建（开机懒加载可省 ~30 MB WS / ~22 MB Private / 17 条线程）。
   - **保持**未修改表单关闭时通过 `HideForReuse()` 隐藏并复用同一 HWND（需在 `WM_CLOSE` 与 `AppWindow.Closing` 均拦截，且 `formDirtyReady` 必须在 `BringToFront()` 之后通过低优先级队列开启，防止 `BuildContent()` 分块构建或 `band.SizeChanged` 误标脏）。
   - 任何草稿字段修改（含 `ChangeAppearance` 异步截图前）必须调用 `MarkFormDirty()`；修改后取消或点击保存必须走真实 `Close()`，在 `Closed` 解绑 `native.Changed` / `native.Closing` / `frameMonitor` 并置空 `Content = null`。
   - 窗口图标使用进程级缓存 `HICON` + `WM_SETICON`，**禁止**每次新建窗口重复调用 `AppWindow.SetIcon(string)`。
   - `SettingsSwitchStyle` 的 `LiquidGlassBrush` 仅在悬停/按下时挂载，并在 `Detach()` 清空 `glass.Background = null`。
2. **特效联动与防卡死**：
   - 特效商店快速滚轮预览保持 80ms Leading+Trailing 合并器与异步 revision 校验；点击空白处隐藏悬浮层时防 `LayoutUpdated` 重入；所有 `CompositionTarget.Rendering` 订阅必须在 `Closed` 与卸载清理中解绑。
   - 后台活动金币刷盘频率仅在设置窗真实可见（`settingsShown == true`）时为 `1.5s`，其余为 `30s`。
3. **系统事件与边界安全**：
   - 监听 `WM_DISPLAYCHANGE`、`WM_DPICHANGED`、`WM_TIMECHANGE`、`WM_POWERBROADCAST`（休眠 `4` / 唤醒 `7,18` / 电源变化 `10`），释放双截屏缓存、钳制多屏负坐标、刷新时区缓存、挂起/恢复讨食浮窗与 WASAPI。
   - `#24 霓虹声浪`（`AudioSpectrumMonitor.cs`）使用 WASAPI `AUDCLNT_STREAMFLAGS_EVENTCALLBACK` 事件驱动（异常虚拟声卡自动回退），静音归零后退避 `600ms`，并保留声道 `<= 16`、`BlockAlign` 与 `framesRead <= 65536` 边界防护。
   - 支持 Windows 11 节能模式（`SystemStatusFlag & 1`，含插电开启）及直流低电量（`<= 20%`）自动 30fps 降帧。
   - 所有限长名称（心愿、锦鲤、自定义目标）必须通过 `Logic.TruncateSafe` 截断，禁止从 UTF-16 Emoji 代理对中间切断导致 `XmlSerializer` 抛异常。
   - `DataBackupService` 导出前须执行 `PRAGMA wal_checkpoint(TRUNCATE)`，恢复走 `pending-restore/` 启动前原子替换并自动生成 `backups/pre-restore-*.zip`；跨机恢复 DPAPI 月薪解密失败时由 `PrivacyStore.LoadSalary()` 安全归零重加密。

---

## 4. 资源与打包规范（v1.1.84 基线基准）

- **版本号同步 4 处**（必须完全一致）：
  1. `OffWorkWidget.WinUI.csproj`（`Version` / `AssemblyVersion` / `FileVersion`）
  2. `src/OffWorkWidget.Core/OffWorkWidget.Core.csproj`
  3. `Package.appxmanifest`（`X.Y.Z.0`）
  4. `installer/OffWorkWidget.iss`（`#define AppVersion`）
- **资源瘦身规范**：
  - `publish\` 仅保留 `zh-CN`、`zh-TW`、`en-US` 三个 WinUI MUI 目录，其余 80+ 外语 MUI 由 `OffWorkWidget.WinUI.csproj` 发布目标自动删除。
  - 3D 地球云层使用 2048×1024 预乘灰度 `assets/planets/earth_clouds_2048.jpg`（2K 档位由 WIC `Fant` 实时缩放），不再保留重复的 `earth_clouds_2048.png` / `earth_clouds_1024.png` / `earth_atmos_2048.jpg`。
- **v1.1.84 性能与体积验收基线（3D 锦鲤繁殖模式实测）**：
  - 开机待机：`WS ~310 MB` / `Private ~204.5 MB` / `GDI ~95` / `USER ~82` / `Handles ~1,487` / `Threads ~45`。
  - 连续 20 次开关设置窗稳态增量（Cycle 5 → 20）：`Private <= 0 MB`、`GDI == 0`、`USER <= 0`、`Threads <= 0`、重开延迟 `0 ms`。
  - 发布产物：`publish\` `~213 MB`（435 文件，0 多余 MUI）；独立安装包 `~88.2 MB`（`84.1 MiB`）；商店 `.msixupload` `~133 MB`（`126.8 MiB`）。

---

## 5. 标准构建、验证与发版命令

1. **运行单元测试**：
   `dotnet test tests\OffWorkWidget.Tests\OffWorkWidget.Tests.csproj -c Release --verbosity minimal`
2. **发布 x64 产物**：
   `powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Publish`
3. **编译 Inno Setup 独立安装包**（输出到 `D:\Pet\installer-out\` 并生成 `.sha256`）：
   使用 `C:\Users\17103\Documents\Codex\2026-10-21\b-w\work\installer-release\tools\InnoSetup\ISCC.exe` 传入 `/DPayloadDir=... /DOutputDir=D:\Pet\installer-out /DAppVersion=1.1.84 installer\OffWorkWidget.iss`。
4. **构建 Microsoft Store 包**：
   `dotnet build OffWorkWidget.WinUI.csproj -c Release -p:Platform=x64 -r win-x64 -p:StorePackage=true -p:UapAppxPackageBuildMode=SideloadOnly -p:AppxPackageSigningEnabled=false`，再用 `CompressionLevel.NoCompression` 打包为 `bin\StorePackages\OffWorkWidget.WinUI_<ver>.0_x64.msixupload`。
5. **发布前一键门禁校验**：
   `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\verify-release.ps1 -ExpectedVersion 1.1.84`
6. **GitHub Release 上传**：必须同时上传 `YouPan-Setup-<ver>-x64.exe` 与 `YouPan-Setup-<ver>-x64.exe.sha256`，否则内置自动更新 SHA256 校验会失败。
