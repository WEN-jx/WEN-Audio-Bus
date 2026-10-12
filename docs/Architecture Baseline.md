# WEN Audio Bus — Architecture Baseline（架构基线）

> **Status: ESTABLISHED（M1 建立；M2 增补只读发现层；M3 增补控制层；M4 增补常驻外壳与 Mixer UI 层；M5 增补设置与自启层；M6.5 同步 V1 范围；M7 增补端点主音量层；M8 范围收口；M9 增补设备安全行为；M10 更新 Platform 边界状态；M11 审查 Snapshot 与主音量关系）**
> 基线日期：M1（2026-10-08），最近修订：**M11（2026-10-12）**
> 适用范围：V1（Control Plane）
> V1 范围以 `Product Constitution.md` §4.1 / §4.1.1 为准（M6.5 裁决后：**不含**输出设备选择、Meter、完整设备热插拔）。
> ⚠️ **M7 与 M9 的运行期验收尚未执行（环境阻塞，见 `docs\stage-reports\M7_Master_Volume.md` §10 与 `docs\stage-reports\M9_Device_Safety.md` §10）。**
> ⚠️ **Platform 集成 = BLOCKED（`Integration Point Not Defined`），见 §6.3 与 `docs\stage-reports\M10_Platform_Integration_Review.md`。**

---

## 1. 目录边界

```
WENAudioBus\
├─ src\
│   └─ WenAudioBus\            ← V1 唯一活跃工程（WPF）
├─ archive\
│   ├─ Driver\                 ← FROZEN / HISTORICAL（微软 SysVAD 示例副本）
│   └─ WENAudioEngine\         ← FROZEN / HISTORICAL（原型引擎）
├─ docs\                       ← 文档边界
├─ WENAudioBus.slnx            ← 解决方案（仅包含 src 下的活跃工程）
├─ NuGet.config                ← 仓库级 NuGet 配置（自包含，不依赖机器级回退源）
└─ .gitignore
```

**规则：`archive\` 为冻结区，内容不得修改。**

## 2. 分层边界（src\WenAudioBus）

```
View (XAML)
  │  只负责呈现，不接触任何 Windows 音频 API
  ▼
ViewModel
  │  呈现逻辑；保持薄；不接触任何 Windows 音频 API
  ▼
Service            ← V1 目前为空（尚无服务实现）
  │  未来唯一允许调用 Core Audio 的层
  ▼
Core               ← V1 目前仅含 ProductInfo（产品标识）
     未来承载 Core Audio 封装
```

### 2.1 依赖方向（单向，不得反向）

`View → ViewModel → Service → Core`

- View 不得直接引用 Service / Core 之外的音频能力。
- **任何 Windows 音频 API 调用只允许出现在 Service / Core 层，且必须由 ViewModel 通过接口调用。**

### 2.2 当前实际存在的类型（M9）

| 层 | 文件 | 类型 | 职责 |
|---|---|---|---|
| Core | `Core\ProductInfo.cs` | `ProductInfo` | 产品名称 / 版本 / 阶段（唯一事实来源） |
| Core / Audio | `Core\Audio\CoreAudioInterop.cs` | COM 接口声明 | **唯一**的 Windows Core Audio 互操作层（发现 + `ISimpleAudioVolume` + **M7 `IAudioEndpointVolume` / `IAudioEndpointVolumeCallback`** + **M9 `IMMNotificationClient`**） |
| Core / Audio | `Core\Audio\AudioSessionSnapshot.cs` | `AudioSessionSnapshot` / `ProcessFacts` | Session **观察**快照（不可变）+ 进程事实解析 |
| Core / Audio | `Core\Audio\AudioSessionDiscovery.cs` | `AudioSessionDiscovery` | Session 发现 + 事件订阅 + 低频兜底 + **控制入口**（写入委托给 `SessionVolumeControl`）；M4 增加 `ReconcilePassed`（每轮兜底后必发，供时间型判定复用该 tick）；**M7 仅新增 `Enumerator` 只读属性（供端点控制器借用），既有逻辑零改动** |
| Core / Audio | `Core\Audio\SessionVolumeControl.cs` | `SessionVolumeControl` | **Session 音量的唯一写入点**：`ISimpleAudioVolume` 读写音量 / 静音，携带 WEN 自有 EventContext |
| Core / Audio | `Core\Audio\EndpointVolumeControl.cs` | `EndpointVolumeControl` | **M7**：**端点（系统主音量）音量的唯一写入点**：`IAudioEndpointVolume` 读写 + 回调订阅 + `Release` |
| Core / Audio | `Core\Audio\MasterVolumeController.cs` | `MasterVolumeController` | **M7**：跟随**当前默认输出端点**（`eRender` / `eConsole`），经 `IMMDevice::Activate` 取得端点音量，注册变更回调并 marshal 回 UI 线程，双向同步，设备不可用时安全降级。**M9**：`IMMNotificationClient` 订阅设备通知，默认输出设备变化 / 被跟随设备消失时**重取**端点控件；写入失败即降级为不可用并重取一次；**不持有 `IMMDevice`**（设备代理仅用于 `Activate`，用完即放） |
| Core / Apps | `Core\Apps\AudioAppModel.cs` | `AppState` / `VolumeControlAvailability` / `AudioAppSnapshot` / `AudioAppRegistry` | App Identity、生命周期、Active First、**§3 单 Session 控制规则**、**M4 Mixer Display Eligibility** |
| Platform | `Platform\TrayIcon.cs` | `TrayIcon` | 通知区域图标（裸 `Shell_NotifyIcon` + 隐藏消息窗口） |
| Platform | `Platform\WindowPlacement.cs` | `WindowPlacement` | 面板按物理像素定位并夹取在 Working Area 内 |
| Platform | `Platform\AppIconProvider.cs` | `AppIconProvider` | App 图标解析 + **仅内存**缓存 |
| Platform | `Platform\SingleInstance.cs` | `SingleInstance` | 单实例（Mutex + 激活事件） |
| Controls | `Controls\ClickSlider.cs` | `ClickSlider` | 音量滑块：点击定位 / 按住拖动 / 滚轮无效；**M7 增加水平形态**（主音量），垂直路径逻辑不变 |
| ViewModel | `ViewModels\AudioAppViewModel.cs` | `AudioAppViewModel` | 单行（单通道）呈现投影（**可变 + 原地更新**，音量/静音写入向上委托，持有用户拖动锁） |
| ViewModel | `ViewModels\MixerViewModel.cs` | `MixerViewModel` | **Compact 与 Full 共用的唯一视图模型**：按 Key 原地更新行、`CompactChannelLimit = 6` |
| View | `Views\CompactWindow.xaml(.cs)` | `CompactWindow` | 小型常驻 Mixer 面板（固定 520×300，`ResizeMode=NoResize`）；关闭 = 隐藏 |
| View | `Views\MixerWindow.xaml(.cs)` | `MixerWindow` | 完整 Mixer（900×640，可缩放）；关闭 = 隐藏 |
| Theme | `Themes\MixerTheme.xaml` | 资源字典 | 两窗口共用的通道模板与滑块样式（`MixerChannelTemplate`） |
| App | `App.xaml(.cs)` | `App` | 组合根：单实例、常驻生命周期、Tray 菜单、两个窗口共用同一个 ViewModel；M5 增加启动顺序（设置 → 自启 → 模型）与失焦隐藏 |
| Core / Settings | `Core\Settings\WenSettings.cs` | `WenSettings` / `AppSetting` / `WindowGeometry` | **M5**：纯数据对象（快照结构 + 清洗 + 钳制） |
| Core / Settings | `Core\Settings\SettingsStore.cs` | `SettingsStore` | **M5**：读取 / 原子写 / 合并写 / 备份 / 诊断计数（唯一设置 IO 点） |
| Core / Settings | `Core\Settings\SnapshotRestore.cs` | `SnapshotRestore` | **M5**：会话出现时的音量 / 静音一次性恢复协调 |
| Platform | `Platform\StartupRegistration.cs` | `StartupRegistration` | **M5**：用户 Startup 快捷方式（手写 `IShellLinkW` + `IPersistFile`）的建立 / 检测 / 移除 |
| ViewModel | `ViewModels\MasterVolumeViewModel.cs` | `MasterVolumeViewModel` | **M7**：主音量行（端点音量 / 静音双向绑定 + 拖动守卫），**与 App 通道行是不同的类型** |
| ViewModel | `ViewModels\IMixerDragSink.cs` | `IMixerDragSink` | **M7**：滑块拖动守卫接口；`AudioAppViewModel` 与 `MasterVolumeViewModel` 共同实现，`ClickSlider` 按接口查找 |

> 说明：M2/M3 的 Service 职责由 `Core\Audio\AudioSessionDiscovery` 承担，因此**没有**单独建立
> `Services\` 目录 —— 依「能简单解决就不要复杂解决」原则，不为目录形式而建层。
> UI 仍然不接触任何 Windows 音频 API（全部 COM 声明集中在 `Core\Audio\CoreAudioInterop.cs`）。

### 2.3 观察 / 控制分离（M3 建立）

```
观察（只读，不可变）   AudioSessionSnapshot  →  AudioAppSnapshot  →  ViewModel
控制（写入，唯一）     SessionVolumeControl  ←  AudioSessionDiscovery.TrySetSessionVolume/Mute
```

- **不得**把不可变的观察快照改造成「到处可写」的对象。
- **不得**新增第二个发现栈、第二条 COM 对象链或第二套写入路径。
- 写入必须复用发现阶段已持有的 Session 控制对象（QueryInterface 取得 `ISimpleAudioVolume`）。

### 2.4 常驻外壳与单一视图模型（M4 建立）

```
                     ┌──────────────────────────────┐
TrayIcon ──左键────► │  CompactWindow  (520×300)    │
TrayIcon ──右键───►  │        ▲ CompactChannels      │
                     │        │                      │
TrayIcon ──Exit──►   │  MixerViewModel（唯一实例）   │──► AudioAppRegistry
                     │        ▼ MixerChannels        │        │
                     │  MixerWindow   (900×640)      │        ▼
                     └──────────────────────────────┘   AudioSessionDiscovery
```

- **Compact 与 Full 共用同一个 `MixerViewModel` 实例、同一批 `AudioAppViewModel` 行对象、
  同一个 `AudioAppRegistry`、同一个 `AudioSessionDiscovery`。**
  禁止 Compact 与 Full 各建一套发现 / 模型 / 控制。
- `CompactChannels` 是 `MixerChannels` 的前 N 项（同一批对象），因此任一窗口的调整立即反映到另一窗口。
- 行对象**可变 + 按 Key 原地更新**；集合同步使用 `ObservableCollection.Move`，不整表重建，
  以保护正在拖动的 Slider。
- 窗口关闭 = 隐藏（`OnClosing` 取消并 `Hide()`）；进程只由 Tray → 退出 结束。
- **Mixer Display Eligibility** 由 `AudioAppRegistry` 计算（见 §4），
  UI 只呈现结果，不自行判断「谁该显示」。

### 2.5 Mixer Display Eligibility（M4 建立）

| 应用状态 | 是否可作为 Mixer 通道 |
|---|---|
| `Playing`（≥1 个 Active Session） | **始终可以** |
| `Inactive`（有 Session，无 Active） | 仅在最近一次「被听到」后 `MixerDisplayWindow = 60s` 内可以 |
| `Idle` / `Exited`（无存活 Session） | **永不** |

- 判定只使用 Windows 已经给出的 Session 状态与 Session 生命周期。
- **不使用 Meter、不使用 Loopback、不使用 Capture、不新增高频轮询。**
- 「时间会自己流逝」这一点由**复用既有的 10 秒兜底 tick**（`ReconcilePassed`）重新评估，
  **不新增第二个计时器**；重新评估不触碰任何音频 API，只在答案真正改变时通知 UI。
- 不可显示 ≠ 被遗忘：身份仍保留在模型中（M2 §10 不删除原则），只是不作为通道绘制。

## 3. 明确禁止（M1 建立，V1 期间有效）

- 禁止 DI 容器
- 禁止 EventBus / MessageBus
- 禁止 Plugin 系统
- 禁止 DSP Graph
- 禁止「为了未来可能需要」而预建的抽象层
- 禁止巨型类（God Class）

## 4. 未决技术点（Not Implemented / Future）

| 项 | 状态 | 说明 |
|---|---|---|
| Audio Session 发现 | **Implemented（M2）** | 只读；事件驱动 + 10s 低频兜底 |
| App Identity | **Implemented（M2，Executable Identity）** | Package / MSIX Identity 为 Future |
| App Icon | **Implemented（M4）** | `SHGetFileInfo` + **仅内存**缓存；失败时用字形兜底 |
| Per-App Volume / Mute | **Implemented（M3）** | 单 Session 情形；多 Session 不聚合（见下） |
| Tray 常驻 / Compact / Full Mixer | **Implemented（M4）** | 裸 `Shell_NotifyIcon`；两窗口共用同一 ViewModel |
| Mixer Display Eligibility | **Implemented（M4）** | 见 §2.5；不用 Meter / Loopback / Capture |
| **音量持久化 / Snapshot** | **Implemented（M5）** | `E:\WEN Audio Bus Data\settings.json`；原子写 + 合并写 + 备份；App 缺席不删设置 |
| **开机自启 / 安静启动** | **Implemented（M5）** | 用户 Startup 快捷方式；登录后只驻留托盘、不弹窗 |
| **Master（端点）音量** | **Implemented（M7）** | 官方公开接口 `IAudioEndpointVolume`，经 `IMMDevice::Activate` 取得；作用于**当前默认输出设备**（`eConsole`）；双向同步用官方回调，**未新增计时器**；见宪法 §4.3。**不进入 Snapshot（M11 建议）**。**⚠️ 运行期未验证** |
| **设备安全行为（最小）** | **Implemented（M9）** | 官方公开接口 `IMMNotificationClient`（`RegisterEndpointNotificationCallback`），只订阅默认输出设备变化与被跟随设备消失；重取端点控件；写入失败即降级并重取一次；**未新增计时器**；见宪法 §4.4。**⚠️ 运行期未验证** |
| **WEN Audio Platform 接入边界** | **Planned（M10）** | 前置：正式接口规范 + 真实实现；见宪法 §9 |
| 多 Session 聚合 / 呈现 | **Not Implemented — 需产品决策** | M3 §3 明确不在本阶段解决；`System Sounds` 在多设备机器上永远命中此限制 |
| Channel Gain 0–200% | **Not Implemented（明确禁止模拟）** | 属未来 Data Plane；V1 只提供 0–100% |
| **输出设备选择 / App 级输出路由** | **不属于 V1（用户裁决 C-4 = exclude）** | Windows 无公开受支持 API；不得使用 `IPolicyConfig` / `IAudioPolicyConfigFactory`；见宪法 §4.1.1 |
| **Meter（电平显示）** | **不属于 V1（用户裁决 C-1 = later，归 V2）** | 需 Meter / Data Plane 能力；见宪法 §4.1.1 |
| **完整设备热插拔（Device Hotplug）** | **不属于 V1（用户裁决 C-2 = defer）** | V1 只做宪法 §4.4 的最小安全行为 |
| 虚拟音频驱动 | **Not Implemented（且非默认架构）** | 见产品宪法第 5 条 |

## 5. 架构红线

- 不得把 Control Plane 与 Data Plane 合并成常驻 Audio Engine。
- 不得引入持续音频线程 / 持续 Loopback / 持续 DSP。
- 不得引入虚拟音频驱动作为 V1 基础。
- **不得新增第二个发现栈、第二条 COM 对象链或第二套写入路径（M3 建立）。**
- **不得为「未来可能需要」预建服务接口**（`IAudioService` / `IAudioVolumeService` /
  `IAudioControlManager` / `IAudioEventBus` 等一律禁止；当前唯一的控制类型是
  `SessionVolumeControl`）。
- **不得为 Compact 与 Full 各建一套 Discovery / Model / Controller（M4 建立）。**
- **不得为「谁在发声」引入 Meter / Loopback / Capture / 高频轮询（M4 建立）。**
- **不得新增第二个计时器来做时间型判定**：复用既有 10s 兜底 tick（M4 建立）。
- **不得混用端点音量与 Session 音量**（M6.5 建立）：Master Volume 走 `IAudioEndpointVolume`，App Volume 走 `ISimpleAudioVolume`，两个写入点各自独立、互不代写。
- **不得依赖未公开音频接口**（M6.5 建立）：禁止 `IPolicyConfig` / `IAudioPolicyConfigFactory` 及任何未公开路由接口。
- **不得引入 Meter / 电平采集**（M6.5 建立）：属 V2。
- **不得为 Platform 引入复杂抽象**（M6.5 建立）：无 DI / EventBus / MessageBus / Plugin Framework；Platform 代码**不进 `Core\Audio`**。
- **不得把 M9 的设备安全行为扩展成设备生命周期管理**（M9 建立）：不得引入设备列表 / 设备缓存 / 设备切换 UI / 热插拔框架；`IMMNotificationClient` 只用于「默认输出设备变了」与「被跟随的设备没了」，其余槽位保持空实现。
- **不得在 M9 路径上持有 `IMMDevice`**（M9 建立）：设备代理仅用于 `Activate`，用完即放；长期持有会与下一次解析得到的代理产生 RCW 别名，使引用计数无法归属。

## 6. WEN Audio Platform 接入边界（M6.5 建立）

> 详见 `Product Constitution.md` §9。架构层面的约束如下。

### 6.1 位置与依赖方向

```
UI → ViewModel → Core\Audio（现有，完全不动）
                     ▲
Core\Platform\       ← 仅被组合根（App）与诊断行引用；不得被 Core\Audio 引用
```

- Platform 相关代码**必须与 `Core\Audio` 解耦**，不得污染音频控制面。
- Platform **不存在时**：使用空实现（零开销），**不创建任何后台活动**。

### 6.2 硬约束

1. **Audio Bus 不得依赖 Platform 才能启动。**
2. **不得将 App Identity 映射为 Asset ID**（两个正交体系）。
3. 不得把 PID / Audio Session ID 作为长期身份（M2 已满足）。
4. Platform 缺失 / 版本不兼容 / 超时 / 数据格式异常 → **安全降级**，绝不崩溃、绝不阻塞启动。
5. 不得修改 WEN Audio Platform 或其他 WEN 产品。
6. **集成前提**：正式接口级规范 + 真实可运行实现，**两者缺一不可**；仅概念级契约不足以开展真实集成。

### 6.3 当前状态（M10 核查结论，取代 M6 结论）

**M6 结论（已失效）**：`Platform Contract Not Available` —— 仅有决策级 1.0 契约，无接口级规范 / SDK / 可运行实现。

**M10 实测结论（当前有效）**：

| 维度 | M6 | M10 实测 |
|---|---|---|
| 正式接口规范 | ❌ 无 | ✅ **有**：`docs/Spec/` 7 份 + `docs/ADR/` 10 份 + `handoff/` 3 份 |
| SDK / 可运行实现 | ❌ 无 | ✅ **有**：`src/WEN.Audio.SDK/` + `WEN.Audio.Platform.Host.exe`（已构建）+ 9 个测试工程 |
| 通信条件 | 无法判断 | ❌ **本机不可用**：管道 `\\.\pipe\WEN.Audio.Platform.v1` 与单实例互斥体 `Local\WEN.Audio.Platform.Host` 被 Platform 自身遗留的挂起测试进程（`tests\Integration` 的 `testhost.exe`）占用；新 Host 实测 `Another instance is already running`；官方 SDK 客户端实测 `Pipe is broken` |
| **Audio Bus 集成点** | 未评估 | ❌ **不存在**：`ApplicationKind`（7）/ `Capability`（15）/ 协议方法（26）/ `EventType`（19）**均无** Audio Bus 位置；全仓 `AudioBus` / `Mixer` / `音量` **零命中** |

**判定 = `Integration Point Not Defined` + `Runtime Environment Unavailable`（BLOCKED）。**

> 关键：M6 判定的两个前置条件（正式规范、真实实现）**现已满足**，但集成仍无法开展 —— 原因从「Platform 没准备好」变为「**Platform 1.0 契约中 Audio Bus 不是当事人**」。这是**产品方向问题**，须由用户裁定，**不得自行发明接口、不得 App→Asset 映射、不得以 Mock 或内部 Adapter 冒充集成**。
>
> 详见 `docs/stage-reports/M10_Platform_Integration_Review.md`。**V1 不因此阻塞**：宪法 §9.3 明确 Audio Bus 不得依赖 Platform 才能启动。
