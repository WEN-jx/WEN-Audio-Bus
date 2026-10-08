# WEN Audio Bus — Architecture Baseline（架构基线）

> **Status: ESTABLISHED（M1 建立；M2 增补只读发现层；M3 增补控制层）**
> 基线日期：M1（2026-10-08），最近修订：M3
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

### 2.2 当前实际存在的类型（M3）

| 层 | 文件 | 类型 | 职责 |
|---|---|---|---|
| Core | `Core\ProductInfo.cs` | `ProductInfo` | 产品名称 / 版本 / 阶段（唯一事实来源） |
| Core / Audio | `Core\Audio\CoreAudioInterop.cs` | COM 接口声明 | **唯一**的 Windows Core Audio 互操作层（发现 + `ISimpleAudioVolume`） |
| Core / Audio | `Core\Audio\AudioSessionSnapshot.cs` | `AudioSessionSnapshot` / `ProcessFacts` | Session **观察**快照（不可变）+ 进程事实解析 |
| Core / Audio | `Core\Audio\AudioSessionDiscovery.cs` | `AudioSessionDiscovery` | Session 发现 + 事件订阅 + 低频兜底 + **控制入口**（写入委托给 `SessionVolumeControl`） |
| Core / Audio | `Core\Audio\SessionVolumeControl.cs` | `SessionVolumeControl` | **唯一的写入点**：`ISimpleAudioVolume` 读写音量 / 静音，携带 WEN 自有 EventContext |
| Core / Apps | `Core\Apps\AudioAppModel.cs` | `AppState` / `VolumeControlAvailability` / `AudioAppSnapshot` / `AudioAppRegistry` | App Identity、生命周期、Active First、**§3 单 Session 控制规则** |
| ViewModel | `ViewModels\AudioAppViewModel.cs` | `AudioAppViewModel` | 单行呈现投影（**可变 + 原地更新**，音量/静音写入向上委托） |
| ViewModel | `ViewModels\MainWindowViewModel.cs` | `MainWindowViewModel` | 连接模型与窗口；**按 Key 原地更新行**，不整表重建 |
| View | `MainWindow.xaml(.cs)` | `MainWindow` | 窗口呈现，标题 `WEN Audio Bus` |
| App | `App.xaml(.cs)` | `App` | 应用入口 |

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
| App Icon | **Not Implemented** | 辅助信息，M2 有意未做 |
| Per-App Volume / Mute | **Implemented（M3）** | 单 Session 情形；多 Session 不聚合（见下） |
| 多 Session 聚合 / 呈现 | **Not Implemented — 需产品决策** | M3 §3 明确不在本阶段解决；`System Sounds` 在多设备机器上永远命中此限制 |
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
