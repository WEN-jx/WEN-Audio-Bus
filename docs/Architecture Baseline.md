# WEN Audio Bus — Architecture Baseline（架构基线）

> **Status: ESTABLISHED（M1 建立；M2 增补只读发现层；M3 增补控制层；M4 增补常驻外壳与 Mixer UI 层）**
> 基线日期：M1（2026-10-08），最近修订：M4
> 适用范围：V1（Control Plane）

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

### 2.2 当前实际存在的类型（M4）

| 层 | 文件 | 类型 | 职责 |
|---|---|---|---|
| Core | `Core\ProductInfo.cs` | `ProductInfo` | 产品名称 / 版本 / 阶段（唯一事实来源） |
| Core / Audio | `Core\Audio\CoreAudioInterop.cs` | COM 接口声明 | **唯一**的 Windows Core Audio 互操作层（发现 + `ISimpleAudioVolume`） |
| Core / Audio | `Core\Audio\AudioSessionSnapshot.cs` | `AudioSessionSnapshot` / `ProcessFacts` | Session **观察**快照（不可变）+ 进程事实解析 |
| Core / Audio | `Core\Audio\AudioSessionDiscovery.cs` | `AudioSessionDiscovery` | Session 发现 + 事件订阅 + 低频兜底 + **控制入口**（写入委托给 `SessionVolumeControl`）；M4 增加 `ReconcilePassed`（每轮兜底后必发，供时间型判定复用该 tick） |
| Core / Audio | `Core\Audio\SessionVolumeControl.cs` | `SessionVolumeControl` | **唯一的写入点**：`ISimpleAudioVolume` 读写音量 / 静音，携带 WEN 自有 EventContext |
| Core / Apps | `Core\Apps\AudioAppModel.cs` | `AppState` / `VolumeControlAvailability` / `AudioAppSnapshot` / `AudioAppRegistry` | App Identity、生命周期、Active First、**§3 单 Session 控制规则**、**M4 Mixer Display Eligibility** |
| Platform | `Platform\TrayIcon.cs` | `TrayIcon` | 通知区域图标（裸 `Shell_NotifyIcon` + 隐藏消息窗口） |
| Platform | `Platform\WindowPlacement.cs` | `WindowPlacement` | 面板按物理像素定位并夹取在 Working Area 内 |
| Platform | `Platform\AppIconProvider.cs` | `AppIconProvider` | App 图标解析 + **仅内存**缓存 |
| Platform | `Platform\SingleInstance.cs` | `SingleInstance` | 单实例（Mutex + 激活事件） |
| Controls | `Controls\ClickSlider.cs` | `ClickSlider` | 垂直音量滑块：点击定位 / 按住拖动 / 滚轮无效 |
| ViewModel | `ViewModels\AudioAppViewModel.cs` | `AudioAppViewModel` | 单行（单通道）呈现投影（**可变 + 原地更新**，音量/静音写入向上委托，持有用户拖动锁） |
| ViewModel | `ViewModels\MixerViewModel.cs` | `MixerViewModel` | **Compact 与 Full 共用的唯一视图模型**：按 Key 原地更新行、`CompactChannelLimit = 6` |
| View | `Views\CompactWindow.xaml(.cs)` | `CompactWindow` | 小型常驻 Mixer 面板（固定 520×300，`ResizeMode=NoResize`）；关闭 = 隐藏 |
| View | `Views\MixerWindow.xaml(.cs)` | `MixerWindow` | 完整 Mixer（900×640，可缩放）；关闭 = 隐藏 |
| Theme | `Themes\MixerTheme.xaml` | 资源字典 | 两窗口共用的通道模板与滑块样式（`MixerChannelTemplate`） |
| App | `App.xaml(.cs)` | `App` | 组合根：单实例、常驻生命周期、Tray 菜单、两个窗口共用同一个 ViewModel |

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
| 多 Session 聚合 / 呈现 | **Not Implemented — 需产品决策** | M3 §3 明确不在本阶段解决；`System Sounds` 在多设备机器上永远命中此限制 |
| Channel Gain 0–200% | **Not Implemented（M4 明确禁止模拟）** | 属未来 Data Plane；M4 只提供 0–100% |
| 音量持久化 / Snapshot / Profile | **Not Implemented** | M4 §16；无 SQLite、无配置文件 |
| Master（端点）音量 | **Not Implemented（明确禁止）** | M3 §17 |
| 输出设备选择 | **Not Implemented** | M3 §18 |
| Meter | **Not Implemented（明确禁止）** | M3 §19 |
| App 级输出设备切换 | **Future / 待可行性验证** | 依赖未公开接口 `IPolicyConfig` / `IAudioPolicyConfigFactory`，是 V1 唯一技术不确定点 |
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
