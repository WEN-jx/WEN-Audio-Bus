# WEN Audio Bus — Stage 0 施工前完整工程审计

| 项目 | 内容 |
|---|---|
| 阶段 | **Stage 0 — 完整工程审计** |
| 依据 | 《WEN Audio Bus — 独立 V1 完整交付施工单》§三 |
| 执行日期 | 2026-10-13 |
| 审计对象 | `E:\Visualstudio\WENAudioBus`（分支 `main`，HEAD `a9f7d95`，工作区干净） |
| 审计方式 | 以**当前代码**逐项实测复核；**不照抄任何旧审计结论** |
| 本阶段改动 | 仅新增本文件（`docs/V1/preconstruction-audit.md`）；**零业务代码改动** |
| 结论 | **PASS（审计完成）**，但**发现 6 项必须由用户裁决的重大问题**，见 §15 |

> **纪律声明**：本报告严格区分 BUILD / TEST / RUNTIME / REAL AUDIO / PERFORMANCE 等级。
> 未实测项一律标 **NOT VERIFIED**。本阶段只做审计，未执行任何功能验收。

---

## 1. 审计范围与方法

按施工单 §三 要求，逐项检查：解决方案与项目结构、Driver 目录、Engine 目录、WPF/UI 项目、
Core Audio 控制代码、IPC 代码、设备枚举与热插拔代码、进程音频会话枚举、音量/静音/输出设备控制、
Snapshot 实现、后台服务与托盘生命周期、构建工具链与 WDK、已有测试、现有设备与驱动依赖。

方法：文件系统清点 + 源码检索（`grep`）+ 关键文件通读 + 工具链探测 + 实际构建 + 运行期只读探测。
所有结论均给出可复现证据（路径 / 行号 / 命令）。

---

## 2. 工程与解决方案结构（真实）

### 2.1 仓库根

```
E:\Visualstudio\WENAudioBus\
├── .gitignore                    按「扩展名」忽略；不用 x64/Debug/Release 目录级规则
├── Engine\                       ⚠️ 空目录（0 个条目）—— 历史残留
├── NuGet.config
├── WENAudioBus.slnx              解决方案
├── archive\                      冻结区（FROZEN）
│   ├── Driver\                   199 文件 / 7 个 .vcxproj
│   ├── WENAudioEngine\           6 文件（WENAudioEngine.cpp 845 行）
│   └── FROZEN.md
├── docs\                         README / Product Constitution / Architecture Baseline /
│                                 Frozen Assets / Proposals / Stage Records / stage-reports
└── src\WenAudioBus\              V1 唯一活跃工程
```

### 2.2 解决方案内容（关键事实）

`WENAudioBus.slnx` 全文仅 **一个** `<Project>`：

```xml
<Solution>
  <Folder Name="/src/">
    <Project Path="src/WenAudioBus/WenAudioBus.csproj" />
  </Folder>
</Solution>
```

→ **Driver 与 Engine 均不在解决方案内，不参与 V1 构建。**

### 2.3 活跃工程规模

| 指标 | 数值 |
|---|---|
| `.cs` 文件 | **24** |
| `.xaml` 文件 | **4** |
| 代码总行数（cs+xaml，排除 bin/obj） | **7 413** |
| 第三方包引用（`PackageReference`） | **0** |
| 项目引用（`ProjectReference`） | **0** |

`WenAudioBus.csproj`：`net10.0-windows` / `UseWPF` / `Nullable` / `Version 0.7.0` / `AssemblyName WENAudioBus`。

模块划分（按目录，非按依赖推测）：

| 目录 | 文件 | 行数量级 |
|---|---|---|
| `Core/Audio/` | CoreAudioInterop(413)、AudioSessionDiscovery(914)、MasterVolumeController(678)、EndpointVolumeControl(232)、SessionVolumeControl(152)、AudioSessionSnapshot(149) | 2 538 |
| `Core/Apps/` | AudioAppModel(570) | 570 |
| `Core/Settings/` | SettingsStore(408)、WenSettings(233)、SnapshotRestore(154) | 795 |
| `Platform/` | TrayIcon(326)、StartupRegistration(268)、WindowPlacement(266)、SingleInstance(132)、AppIconProvider(92) | 1 084 |
| `ViewModels/` | MixerViewModel(419)、AudioAppViewModel(397)、MasterVolumeViewModel(228)、IMixerDragSink(26) | 1 070 |
| `Views/` + `App.xaml.cs` | MixerWindow.xaml(201)、CompactWindow.xaml(69)、MixerWindow.xaml.cs(27)、CompactWindow.xaml.cs(42)、App.xaml.cs(475) | 814 |
| `Controls/` + `Themes/` | ClickSlider(205)、MixerTheme.xaml(311) | 516 |
| `Core/` | ProductInfo(14) | 14 |

---

## 3. Driver 目录审计（`archive\Driver\`）

| 检查项 | 实测结果 |
|---|---|
| 文件数 | **199** |
| 工程文件 | **7 个 `.vcxproj`**（含 `TabletAudioSample`、4 个 APO、`EndpointsCommon`、`KeywordDetectorContosoAdapter`） |
| `DriverType` | `KMDF` ×12、`Package` ×1 |
| `PlatformToolset` | `WindowsKernelModeDriver10.0` ×13、`WindowsApplicationForDrivers10.0` ×20 |
| 性质 | 微软 **SysVAD 示例完整副本** |
| WEN 业务代码 | **无**（`grep` 命中的 WEN 字符串仅出现在 `brand_and_minimize.py`、`ComponentizedAudioSample.inx`(+`.bak`)、`TabletAudioSample.vcxproj`、`.inf.bak` —— 均为**品牌改名产物**，非业务逻辑） |
| 是否参与 V1 构建 | **否**（不在 `WENAudioBus.slnx` 内） |
| 冻结状态 | FROZEN（`archive\FROZEN.md`） |

### 3.1 可编译性（实测）

| 环境项 | 实测结果 |
|---|---|
| Visual Studio | **VS 18 Community**，`E:\Visualstudio\Microsoft Visual Studio18Community`，版本 `18.10.12217.157` |
| MSVC 工具集 | **仅 `14.51.36231`**（v145 系）；**无 v143 / v144** |
| **WDK / Windows Kits** | **完全未安装** —— `C:\Program Files (x86)\Windows Kits` **不存在** |
| VS DriverKit 扩展 | **未安装**（`Common7\IDE\Extensions` 下无 Driver 相关条目） |

→ **结论：Driver 当前不可编译。** 原因比历史记录更根本：不只是「缺 WDK VS 集成」，而是
**本机根本没有安装 WDK**。工程所需的 `WindowsKernelModeDriver10.0` 工具集**无处可寻**。
**Driver 与 V1 无关，不阻塞 V1 封板。**

---

## 4. Engine 目录审计（`archive\WENAudioEngine\`）

| 检查项 | 实测结果 |
|---|---|
| 文件数 | 6（`.cpp` / `.cpp.bak` / `.slnx` / `.vcxproj` / `.filters` / `.user`） |
| 代码行数 | `WENAudioEngine.cpp` = **845 行** |
| `PlatformToolset` | `v145` |
| 性质 | 控制台原型引擎（PAUSE / FROZEN） |
| 是否参与 V1 构建 | **否** |

### 4.1 「是否能出声」——符号级复核（实测）

对 `WENAudioEngine.cpp` 逐符号计数：

| 符号 | 出现次数 | 含义 |
|---|---|---|
| `IAudioRenderClient` | **0** | **没有输出（渲染）环节** |
| `IAudioCaptureClient` | 1 | 只有采集 |
| `IAudioClient` | 2 | WASAPI 客户端（采集侧） |
| `GetBuffer` / `ReleaseBuffer` | 1 / 1 | 采集缓冲，非渲染缓冲 |
| `CoCreateInstance` | 1 | COM 创建 |

→ **结论（复核成立）：Engine 结构上不能出声。** `m_mixBuffer` 混完即丢，没有任何
`IAudioRenderClient` 写入物理端点。它走的是**进程回环采集**路线，与 Driver **零连接**。

### 4.2 Engine 与 UI 的 IPC

- Engine 为**独立控制台工程**，不在解决方案内。
- `src\WenAudioBus` 全量检索 IPC 关键字（见 §8）：**0 命中**。
- → **Engine 与 UI 之间不存在任何 IPC。**（复核成立）

---

## 5. `src\WenAudioBus` 活跃工程审计

### 5.1 技术栈

- WPF，`net10.0-windows`，**零第三方依赖**（无 `PackageReference`）。
- 唯一 COM 互操作层：`Core/Audio/CoreAudioInterop.cs`（手写 `[ComImport]`）。
- 组合根：`App.xaml.cs`（`ShutdownMode.OnExplicitShutdown`）。

### 5.2 实际使用的 Core Audio 接口面

`CoreAudioInterop.cs` 头部（第 24–53 行）自述并已核对，实际使用：

```
IMMDeviceEnumerator.EnumAudioEndpoints / GetDefaultAudioEndpoint /
  RegisterEndpointNotificationCallback / UnregisterEndpointNotificationCallback
IMMDeviceCollection.GetCount / Item
IMMDevice.GetId / Activate
IAudioSessionManager2.GetSessionEnumerator / RegisterSessionNotification / UnregisterSessionNotification
IAudioSessionEnumerator.GetCount / GetSession
IAudioSessionControl2.GetState / GetDisplayName / GetSessionIdentifier /
  GetSessionInstanceIdentifier / GetProcessId / IsSystemSoundsSession /
  RegisterAudioSessionNotification / UnregisterAudioSessionNotification
IAudioSessionNotification.OnSessionCreated
IAudioSessionEvents.OnStateChanged / OnSessionDisconnected / OnSimpleVolumeChanged
ISimpleAudioVolume.GetMasterVolume / SetMasterVolume / GetMute / SetMute        (M3)
IAudioEndpointVolume.GetMasterVolumeLevelScalar / SetMasterVolumeLevelScalar /
  GetMute / SetMute / RegisterControlChangeNotify / UnregisterControlChangeNotify  (M7)
IAudioEndpointVolumeCallback.OnNotify                                          (M7)
IMMNotificationClient.OnDefaultDeviceChanged / OnDeviceStateChanged / OnDeviceRemoved  (M9)
```

**明确「故意不存在」（第 50–53 行，原文）：**

```
Deliberately absent: IAudioClient, IAudioRenderClient, IAudioCaptureClient,
IChannelAudioVolume, IAudioMeterInformation,
IPolicyConfig, IAudioPolicyConfigFactory,
ActivateAudioInterfaceAsync / process loopback.
```

→ 这直接决定：**无音频流、无 Meter、无输出设备路由、无进程回环**。

> **V2 补记（2026-10-19，`8e0cbec`）** —— 该注释块在 V2 已修改：`IAudioMeterInformation` 从
> 「故意不存在」移出，仅以**只读**形态加入（只调用 `GetPeakValue`，不开流、不写入、不存储），
> 供「输出音量平衡」提示使用。`IAudioClient` / Render / Capture / `IChannelAudioVolume` /
> Loopback / 路由 / 策略 仍为「故意不存在」。

### 5.3 线程与计时器（低功耗关键）

全 `src` 检索 `new Thread` / `Task.Run` / `DispatcherTimer` / `System.Timers` / `ThreadPool` / `avrt`：

| 类型 | 位置 | 周期 | 性质 |
|---|---|---|---|
| `DispatcherTimer` | `App.xaml.cs:115` `_compactHideTimer` | 120 ms | **一次性**（收起面板防抖） |
| `DispatcherTimer` | `AudioSessionDiscovery.cs:124` `_reconcileTimer` | 10 s | 低频兜底 reconcile |
| `DispatcherTimer` | `SettingsStore.cs:64` `_timer` | 1.5 s | 合并写（有变更才触发） |
| `Thread` | `SingleInstance.cs:40` `WaitForActivation` | — | 后台线程，**阻塞在 `EventWaitHandle.WaitOne()`**，空闲零唤醒 |

- **无音频线程**：`avrt.dll` / WASAPI 流式调用在 `src` 中 0 命中。
- **无高频轮询**：唯一的周期计时器是 10 s reconcile。
- → **复核成立：不存在「未经用户启用就持续工作的音频线程」。**

### 5.4 应用身份模型（`Core/Apps/AudioAppModel.cs`）

- 稳定 App Key（`BuildKey`，第 468–491 行）：`sys:sounds` → `exe:`+全路径小写 → `proc:`+进程名 → `sid:` → `inst:`。
- **PID 不在 Key 内**（第 79 行注释明示）。
- **不删除原则**：Session 消失只移除 Session，App Identity 永久保留（第 295–321 行）。
- **M3 硬规则**：`ApplyControl`（第 356–394 行）**只有恰好 1 个活跃 Session 时可控**；
  多 Session → `MultipleSessions`，**绝不聚合/平均/猜主 Session**。

> ⚠️ 这带来一个**已知产品级后果**：多渲染设备机器上 `System Sounds` 天然多 Session →
> 永远不可控（历史记录 Q-1）。新工单 §4.3 要求「不将同名不同进程错误合并」已满足，
> 但「多 Session 应用不可控」是新工单 §4.3 未明确覆盖的**既有边界**，需在 Stage 1 一并评估。

---

## 6. Core Audio 控制能力现状

| 能力 | 状态 | 证据 |
|---|---|---|
| 应用会话枚举 | **已实现** | `AudioSessionDiscovery.cs:158` `GetSessionEnumerator` |
| 应用身份 / 名称 / 图标 | **已实现** | `AudioAppModel.BuildKey` / `DescribeName`；`AppIconProvider.cs` |
| Per-App 音量 | **已实现** | `SessionVolumeControl.cs`（`ISimpleAudioVolume`） |
| Per-App 静音 | **已实现** | `AudioSessionDiscovery.cs:561` `TrySetMute` |
| 主音量（端点） | **已实现** | `MasterVolumeController.cs`（`IAudioEndpointVolume`） |
| 主静音（端点） | **已实现** | 同上 |
| 外部变化同步 | **已实现** | `IAudioSessionEvents` + `IAudioEndpointVolumeCallback`；自有 EventContext 区分自身/外部 |
| **App 输出设备路由** | **未实现（故意缺席）** | `IPolicyConfig` / `IAudioPolicyConfigFactory` 在 `CoreAudioInterop.cs:52` 列为「故意不存在」；全 `src` **0 处调用** |
| Meter（电平） | **未实现（故意缺席）** | `IAudioMeterInformation` 列在「故意不存在」 |

---

## 7. 设备枚举与热插拔现状

- 设备枚举：`AudioSessionDiscovery.cs:265` `EnumAudioEndpoints(EDataFlow.eRender, DeviceState.Active, out collection)` —— **只读**，用于遍历渲染端点上的会话。
- 默认设备变化：`MasterVolumeController.cs:663` `OnDefaultDeviceChanged`，**仅 `flow==eRender && role==eConsole`** 生效。
- M9 已实现的最小安全行为：默认设备变更 → 重取端点音量控件；写入失败 → 降级 + 重取一次。
- **不持有 `IMMDevice`**（避免 RCW 别名导致引用计数无法归属）。

**未实现（对照新工单 §4.8）：**

| §4.8 要求 | 现状 |
|---|---|
| 播放设备接入 | **未实现**（`OnDeviceAdded` 故意为空操作） |
| 播放设备断开 | 仅当**被跟随设备**消失时降级；无设备列表 |
| 默认设备变化 | **已实现**（M9） |
| 默认设备被外部软件修改 | **已实现**（同上，走 `OnDefaultDeviceChanged`） |
| **设备重命名** | **未实现**（`OnPropertyValueChanged` 故意为空操作） |
| 应用会话创建/销毁 | **已实现**（`IAudioSessionNotification` / `IAudioSessionEvents`） |

---

## 8. IPC 现状

对 `src`（`*.cs` / `*.xaml`）检索：
`NamedPipe` / `PipeStream` / `CreateFile` / `MemoryMapped` / `Socket` / `WCF` / `gRPC` /
`WEN.Audio.Platform` / `JSON-RPC` / `JsonRpc`

→ **0 命中。**

**结论：V1 当前不存在任何 IPC，也不存在 Platform Adapter。**（新工单 §六 为待建项）

---

## 9. Snapshot / 设置 / 生命周期 / 托盘

### 9.1 设置与 Snapshot（`Core/Settings/`）

- 存储位置：`E:\WEN Audio Bus Data\`，`settings.json` + `settings.backup.json`。
- 持久化字段（`WenSettings`）：`Version / StartupEnabled / LastUiMode / FullWindow / SavedUtc / Apps[]`，
  其中 `AppSetting { Key, Name, Volume, Mute }`。
- **原子写**：写 `.tmp` → `File.Replace(tmp, json, backup, ignoreMetadataErrors: true)`，失败回退 `Copy`+`Delete`。
- **合并写**：一次性 `DispatcherTimer`（1.5 s）。
- **恢复一次性语义**：`SnapshotRestore` 以 **session instance id** 为键（`_restoredSessions`），
  无 Timer、无轮询 —— 这是「永不背着用户重申音量」的机制。

**Snapshot 当前实际覆盖**：应用音量、应用静音、界面模式、完整窗口几何、开机自启。
**未覆盖**：主音量 / 主静音（M11 建议不纳入，待裁决 D-1）、**应用输出设备**（V1 不存在该能力）。

### 9.2 生命周期与托盘

- 单实例：`Mutex(@"Local\WENAudioBus.SingleInstance")` + `EventWaitHandle(@"Local\WENAudioBus.Activate")`。
- 第二实例行为：`SignalPrimary()` 后 `Shutdown()`，**不启动第二套 discovery / 托盘 / 控制器**（`App.xaml.cs:84-94`）。
- 托盘：裸 `Shell_NotifyIcon` + 隐藏 `HwndSource`（`WS_EX_TOOLWINDOW`）；`X` 只隐藏，退出走托盘「退出」。
- 启动顺序（`App.xaml.cs:81-156`）：单实例 → 设置加载 → 自启登记 → ViewModel.Start → 建窗 → 托盘 → flush。
- **无 Windows 服务、无计划任务、无驱动、无注册表自启项**（`StartupRegistration` 用 Startup 文件夹 `.lnk`）。

---

## 10. 构建工具链与 WDK

| 项 | 实测 |
|---|---|
| .NET SDK | **10.0.401**（`C:\Program Files\dotnet\dotnet.exe`，不在 PATH） |
| Visual Studio | **18 Community**，`18.10.12217.157` |
| MSVC 工具集 | 仅 **14.51.36231** |
| **WDK** | **未安装**（`C:\Program Files (x86)\Windows Kits` 不存在） |
| Git | 2.55.0.windows.3 |

### 10.1 实际构建结果（本阶段实测）

```
dotnet build src/WenAudioBus/WenAudioBus.csproj -c Release -o E:\Temp\v1build

已成功生成。
    0 个警告
    0 个错误
```

→ **BUILD PASS**（输出到项目外目录，规避运行实例的文件锁）。
**注意**：这是**编译级**通过，**不等于**测试或运行期通过。

---

## 11. 已有测试现状

| 检查项 | 实测结果 |
|---|---|
| 测试工程（`*.Tests.csproj` / `*Test*.csproj`） | **0 个** |
| 测试框架引用（xunit / nunit / mstest / Microsoft.NET.Test） | **0 处** |
| 仓库内 `*test*` / `*spec*` 文件（排除 archive、obj） | **0 个** |
| `tests/` 目录 | **不存在** |

→ **结论：V1 当前没有任何自动化测试。** 新工单 §七 要求的 13 类测试**全部为待建**。
这是 Stage 0 发现的**最大工程缺口之一**。

---

## 12. 现有设备与驱动依赖

- V1 活跃工程对**设备**的依赖：仅 `IMMDeviceEnumerator` 的**只读**枚举与默认端点访问；**无设备列表、无设备选择**。
- V1 活跃工程对**驱动**的依赖：**零**。不引用 Driver、不引用 Engine、不加载任何 `.sys`。
- V1 活跃工程对**第三方库**的依赖：**零**。

---

## 13. 五项历史问题复核（逐条，以最新代码为准）

| # | 历史问题 | 复核结论 | 证据 |
|---|---|---|---|
| 1 | Driver 是否仍缺必要 VS/WDK 工具集 | **成立，且更严重** | 工程需 `WindowsKernelModeDriver10.0`；本机 **WDK 完全未安装** |
| 2 | Engine 是否仍只是 Loopback 捕获 + 混音，无真实输出闭环 | **成立** | `IAudioRenderClient` = **0**；`IAudioCaptureClient` = 1 |
| 3 | Engine 与 UI 是否已有稳定 IPC | **不成立（仍无 IPC）** | 全 `src` IPC 关键字 **0 命中** |
| 4 | 是否存在未经用户启用就持续工作的音频线程 | **不成立（无此类线程）** | `src` 无 WASAPI 流式调用；仅 3 个 `DispatcherTimer` + 1 个阻塞式后台线程 |
| 5 | 是否存在设备热插拔时状态不同步 | **部分成立** | M9 已处理「默认设备变化」；但**设备接入 / 断开 / 重命名未处理**；且 M9 运行期 **NOT VERIFIED** |

---

## 14. 与新版工单 V1 范围的差距清单

| 工单条目 | 现状 | 差距 / 备注 |
|---|---|---|
| §4.1 Tray | 已实现 | 需运行期验证 |
| §4.2 Compact Panel | 已实现 | ⚠️ 需确认紧凑面板是否显示「当前默认播放设备」（工单 §4.2 要求）；当前设备信息在**完整 Mixer 诊断区** |
| §4.3 App Volume | 已实现 | 需运行期验证；多 Session 应用不可控为既有边界 |
| §4.4 App Mute | 已实现 | 需运行期验证 |
| **§4.5 App Output Device** | **未实现** | ⚠️ **与产品宪法 §4.1.1 冲突**，见 §15 C-1 |
| §4.6 Master Volume | 已实现 | 需运行期验证 |
| §4.7 Snapshot | 部分实现 | 覆盖应用音量/静音；**未覆盖主音量、未覆盖应用输出设备**（后者 V1 无此能力），见 §15 C-3 |
| **§4.8 Hot Plug** | **部分实现** | 仅默认设备变化；**接入/断开/重命名未实现**，见 §15 C-2 |
| §4.9 One Click | 已实现 | 托盘单击 → 紧凑面板；紧凑面板 → 完整 Mixer |
| §4.10 低功耗 | 设计达标，**未实测** | 历史实测 30 min CPU 390.6 ms，但当前 **NOT VERIFIED** |
| §五 Engine/Driver 边界 | 已成立 | V1 不依赖 Driver、不依赖 Engine |
| §六 Platform Adapter | **未建** | 无 IPC、无 Adapter、无 SDK 接入；且 Platform 侧前提未成立（见 §15 C-5） |
| §七 V1 测试（13 类） | **全部未建** | 仓库无任何测试工程 |
| §八 封板门槛 16 项 | 多数未验证 | 见 §15 C-6 运行期阻塞 |

---

## 15. 需要用户裁决的重大问题

> **⚖️ 裁决状态：已于 2026-10-13 全部裁决（C-1 … C-6）。**
> 正式裁决记录见 **`docs/V1/scope-decisions.md`**；修订后的 V1 范围见 **`docs/V1/v1-scope.md`**；
> Stage 1 计划见 **`docs/V1/stage-1-plan.md`**。
> 本章以下内容为 **Stage 0 当时的原始呈报**，保留以记录裁决前状态，**不再作为待办**。

> 依据施工单 §十：「如果遇到**重大产品方向变化**、驱动安装风险、不可逆操作或安全风险，**必须暂停并报告**。」

### C-1（最高优先级）App Output Device 与产品宪法的直接冲突

- **工单要求**：§二 原则 6「App Output Device」、§4.5 完整功能要求、§八 封板清单**必选项**。
- **宪法现状**：`docs/Product Constitution.md` §4.1.1 **明确将「输出设备选择 / App 级输出路由」排除出 V1**，
  归属 **V2+**，理由为用户裁决 **C-4（exclude）**：Windows **无公开、受支持 API**，
  只能依赖未公开接口 `IPolicyConfig` / `IAudioPolicyConfigFactory`，**风险不可接受**。
- **冲突性质**：这是**产品范围的方向性变化**，不是实现细节。
- **需要裁决**：
  - (a) **维持宪法**：App Output Device 不进 V1，按 §4.5 后半句「研究官方支持的方案，明确限制」出具**能力限制说明**，封板清单中该项标 **NOT IN V1**；
  - (b) **修改宪法**：经 ADR 修订 §4.1.1，启用 `IPolicyConfig` 路线（需接受未公开接口的兼容性与稳定性风险）；
  - (c) 其他。

> 注：工单 §4.5 自带的限定语（「如果 Windows 原生 API 无法在当前系统版本实现…必须研究官方支持的方案，明确限制，不允许假装已经完成」）
> 与宪法 §4.1.1 的推理**一致**，因此 (a) 是与工单文本相容的解。但 §八 把该项列为**必选勾选框**，
> 与 (a) 不兼容 —— 故必须由用户明确。

### C-2 Hot Plug 范围冲突

- **工单要求**：§4.8 要求设备**接入 / 断开 / 默认设备变化 / 外部修改 / 重命名 / 会话创建销毁**全部正确反映到 UI。
- **宪法现状**：§4.1.1 将「完整设备热插拔」延后至 **V2+**（用户裁决 C-2 defer）；V1 只做 §4.4 的**最小安全行为**。
- **需要裁决**：V1 是否扩展到「设备接入/断开/重命名」的完整 UI 反映；还是维持 §4.4 最小范围。

### C-3 Snapshot 内容冲突

- **工单要求**：§4.7 要求 Snapshot 保存「应用输出设备」「主音量和静音状态」「必要的设备标识和恢复策略」。
- **现状**：
  - 应用输出设备 → V1 无此能力（见 C-1）；
  - **主音量是否进入 Snapshot** → M11 结论为**建议不纳入**（理由：M5 恢复机制依赖 session instance id 的「一次性」触发；
    端点没有对应物，任何恢复都会覆盖用户刚改的音量）；用户裁决 **D-1 至今未定**。
- **需要裁决**：D-1（主音量是否进 Snapshot）与设备标识/恢复策略的边界。

### C-4 原则清单不一致

- 工单 §二 标注「产品宪法：不可违反」，但列出的 **14 条**与已生效宪法 `§2.1` 的 **9 条**不同
  （工单额外列入 App Output Device、Hot Plug 等**能力项**）。
- **需要裁决**：以哪一份为准？若以工单为准，需修订宪法 §2.1 与 §4.1.1 并记录 ADR。

### C-5 Platform 侧前提未成立

- 工单 §六 称「Platform **已经完成**」。
- **实测（P0 专项工程）**：Platform 目录 `E:\WorkBuddy Ai\2026-10-12-21-01-52\WEN-Audio-Platform`
  **不是 Git 仓库**（全树无 `.git`），且 M10 复核显示其契约域为**音频资产**，
  全仓检索 `AudioBus` / `Mixer` / `音量` **0 命中** —— **不存在 Audio Bus 接入点**。
- **需要裁决**：Platform Adapter（Stage 6）在**无正式接口规范、无真实可运行集成条件**下，
  只能做**独立骨架 + 接口占位**，不得发明协议、不得用 Mock 冒充集成（宪法 §9.4）。

### C-6 运行期阻塞（影响 §七 实际测试）

- **现状**：`WENAudioBus.exe` **pid 20020** 正在运行（Release 构建，
  路径 `src\WenAudioBus\bin\Release\net10.0-windows\WENAudioBus.exe`）；
  单实例互斥体 `Local\WENAudioBus.SingleInstance` **被持有**；
  构建输出 `WENAudioBus.dll` / `.exe` / `Assets` **被锁定**（`PermissionError`）。
- **变化**：历史上被保护的 **PID 21860 已不存在**；当前实例为 **pid 20020**。
- **影响**：工单 §七 的「设备热插拔测试 / 托盘生命周期测试 / 异常退出重启测试 / 长时间运行测试」
  需要**实际启动新构建**；单实例互斥体会让新实例**启动即退出**。
- **需要裁决**：是否允许为测试**结束 pid 20020**（或将测试改为「使用运行中实例 + 项目外构建」策略）。
  **在获得明确授权前，我不会结束任何进程。**

---

## 16. Stage 0 结论

**Stage 0（完整工程审计）：PASS。**

审计已按工单 §三 全项完成，所有结论均基于**当前代码实测**（非旧记录），证据可复现。
构建级验证为 **BUILD PASS（0 警告 0 错误）**；运行期与功能级一律 **NOT VERIFIED**。

**审计确认的核心事实（供后续 Stage 使用）：**

1. V1 = `src\WenAudioBus` 单一 WPF 工程，7 413 行，**零第三方依赖**，**零驱动/引擎依赖**。
2. Driver 与 Engine 均在 `archive\`（FROZEN）、均不在解决方案内、**均不阻塞 V1**。
3. Engine 结构上不能出声（`IAudioRenderClient`=0）；**Engine↔UI 无 IPC**。
4. **无持续音频线程、无 Loopback、无 DSP、无高频轮询** —— 低功耗架构成立（待实测）。
5. 已具备：会话枚举、App 身份、Per-App 音量/静音、端点主音量/静音、默认设备变化安全行为、
   托盘/单实例/自启、设置持久化与一次性 Snapshot 恢复。
6. **不具备**：App 输出设备路由、Meter、完整热插拔、IPC、Platform Adapter、**任何自动化测试**。
7. 本机 **WDK 完全未安装** → Driver 不可编译（与 V1 无关）。

**在用户就 §15 的 C-1…C-6 作出裁决前，不进入 Stage 1。**
