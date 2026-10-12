# WEN Audio Bus — Proposals（提案 / 未决项）

> **本文件中的任何内容均未实现。**
> 每项都带有状态标记：`Proposed` / `Future` / `Not Implemented` / `Rejected`。
> **不得把本文件中的任何内容当作既成事实或已交付功能。**

> **M6.5 说明（2026-10-12）**：本文件已按用户正式裁决 **C-1 ~ C-4** 同步。
> 凡标 `Implemented in Mx` 者**已交付**并计入阶段记录；凡标 `Future` / `Rejected for V1` 者**不属于 V1**，
> 仅作为历史与 V2+ 参考保留，**不得当作当前要求或当前范围**。

---

## 状态标记定义

| 标记 | 含义 |
|---|---|
| `Proposed` | 已提出，尚未批准 |
| `Future` | 方向认可，但明确不在 V1 范围 |
| `Not Implemented` | 尚未实现 |
| `Rejected` | 已明确否决，不得实施 |

---

## P-1 · Service 层（Core Audio 封装）

| 项 | 内容 |
|---|---|
| 状态 | **Not Adopted（M1 曾列为提案；M2 / M3 实际未采用该形式）** |
| 说明 | M1 仅建立分层边界。M2 / M3 实现时**没有**创建独立 Service 接口，而是直接以 `Core\Audio\AudioSessionDiscovery`（发现）与 `Core\Audio\SessionVolumeControl`（唯一写入点）作为 Core Audio 的调用边界，`CoreAudioInterop.cs` 为唯一 COM 互操作层。 |
| 结论 | 符合「简单、小而直接」原则。**V1 不引入 Service 层抽象**，除非出现真实需求。 |
| 依赖 | 产品宪法第 4.1 条（Control Plane）、第 6 条（禁止提前抽象） |

## P-2 · App Discovery（应用发现）

| 项 | 内容 |
|---|---|
| 状态 | **Implemented in M2（只读部分）；M4 补齐 Icon** |
| 已实现 | Audio Session 枚举、App Identity、生命周期（Playing / Inactive / Idle / Exited）、Active First、事件驱动发现；**App Icon（M4）** |
| 未实现 | **Package / MSIX Identity**（当前使用 Executable Identity，未来可扩展） |
| 备注 | 完全重新实现，未引用冻结资产 `archive\WENAudioEngine\`。 |

## P-3 · Tray + Compact/Full Panel

| 项 | 内容 |
|---|---|
| 状态 | **Implemented in M4** |
| 已实现 | 通知区域图标（裸 `Shell_NotifyIcon`）、左键显示 Compact、右键菜单（打开面板 / 打开完整 Mixer / 退出）、X = 隐藏、单实例、面板按物理像素夹取在 Working Area 内、高 DPI（PerMonitorV2） |
| 未实现 | ~~**开机自启**~~（→ **Implemented in M5**，见 P-6）、**面板自由 Resize**（Compact 为固定尺寸，Full 可缩放）、**多显示器 DPI 混合的逐显示器重排**（当前按光标所在显示器一次定位） |
| 备注 | Compact 与 Full 共用同一个 `MixerViewModel` 与同一批行对象；Tray 菜单不堆设置项。 |

## P-3a · Mixer Display Eligibility（谁该出现在 Mixer 里）

| 项 | 内容 |
|---|---|
| 状态 | **Implemented in M4** |
| 已实现 | Playing 恒可显示；Inactive 在最近被听到 60s 内可显示；Idle / Exited 永不显示。只用 Session 状态与生命周期，无 Meter / Loopback / Capture / 新增计时器。 |
| 未实现 | **「当前是否真的有有效音频输出」的实时判定**（例如一个正在播放但输出为静音的 App 仍会被判为 Playing）。这需要 Meter 或 Data Plane，M4 §10 明确不强行实现。 |
| 备注 | 这是 M4 有意留下的边界，不是缺陷；详见 M4 报告中的边界说明。 |

## P-4 · Per-App Volume / Mute

| 项 | 内容 |
|---|---|
| 状态 | **Implemented in M3（单 Session 情形）** |
| 已实现 | `ISimpleAudioVolume` 读写、UI Slider + Mute Button、双向同步、自有 EventContext 区分自身/外部改动、应用退出与重启的绑定管理 |
| 未实现 | **多 Session 聚合**（M3 §3 明确排除，需产品决策）、~~**音量持久化**~~（→ **Implemented in M5**，见 P-6） |
| 备注 | 唯一写入类型为 `SessionVolumeControl`；未新建服务接口。 |

## P-4a · Channel Gain 0–200%

| 项 | 内容 |
|---|---|
| 状态 | **Future / 属 Data Plane**（M4 §24 明确不在 M4 实现，也不得用其他方式模拟）；**不属于 V1** |
| 说明 | 真正的 100%→200% 需要音频流处理（DSP / 采样 / Buffer / Latency / Clipping / Audio Clock，可能需要 Process Loopback 或虚拟路由），与 Control Plane 不是同一条路。 |
| 现状 | UI **不显示**任何没有实际功能的 Gain 控件；`ISimpleAudioVolume` 只提供 0–100%。 |

## P-5 · Output Routing（App 级输出设备切换）

| 项 | 内容 |
|---|---|
| 状态 | **Rejected for V1（用户裁决 C-4 = exclude，2026-10-12）** |
| 说明 | **V1 不提供** App 级输出设备切换，也不提供 App 级输出路由。 |
| 依据 | 该能力只能依赖**未公开**接口 `IPolicyConfig` / `IAudioPolicyConfigFactory`，与产品宪法「优先使用 Windows 原生 Core Audio 的**公开、受支持**接口」相冲突。 |
| 禁止 | 不得以实验性代码、隐藏开关、默认关闭、「预留接口」或未公开 COM 声明等形式，把该能力偷偷纳入 V1。 |
| 归属 | 保留为 **V2+ 历史提案**；重新评估的前提是出现公开且受支持的接口。 |
| 现状核对 | M6 审计确认 `CoreAudioInterop.cs` **未声明** `IPolicyConfig` / `IAudioPolicyConfigFactory`，代码中无相关残留（见 M8 范围收口）。 |

## P-6 · Snapshot / Startup / Hotplug / 低功耗

| 项 | 内容 |
|---|---|
| 状态 | **部分实现（M5）+ 部分延后（C-2）** |
| 已实现 | **Snapshot（M5）**：`WenSettings` / `SettingsStore`（原子写 + 合并写）/ `SnapshotRestore`（按 session instance id 一次性恢复）；**开机自启（M5）**：`Platform\StartupRegistration.cs`；**低功耗**：M4 已实测 30 分钟 CPU 390.6 ms（0.022% 单核）、句柄净 −6，M5 未引入新的轮询或计时器。 |
| 延后 | **完整设备热插拔（C-2 = defer）**：V1 **不建设**复杂的热插拔管理系统，只保留既有功能必须具备的**基本安全行为**（见宪法 §4.4，由 M9 落实）。 |
| 禁止 | 不得因本项存在就提前建设设备列表管理器、独立设备切换 UI、设备属性管理或常驻设备监听框架。 |

## P-7 · Meter（实时电平 / 「是否真的在出声」）

| 项 | 内容 |
|---|---|
| 状态 | **Future / 归 V2（用户裁决 C-1 = later，2026-10-12）** |
| 说明 | Meter **不进入 V1**。V1 的「谁在发声」判定继续只使用 Session State + 生命周期（见 P-3a）。 |
| 依赖 | 需要 `IAudioMeterInformation` 或 Data Plane 能力，属与 Control Plane 不同的路线。 |
| 禁止 | 不得为了补齐 P-3a 已记录的边界而在 V1 引入 Meter / Loopback / 高频轮询。 |

## P-8 · WEN Audio Platform 接入边界

| 项 | 内容 |
|---|---|
| 状态 | **Proposed / 方向已批准（用户裁决 C-3 = integrate）**；接口层 **BLOCKED（Platform Contract Not Available）** |
| 说明 | V1 **允许**接入 WEN Audio Platform，但只允许**最小内部 Adapter 边界**；不得建设复杂 Platform 抽象。 |
| 前提 | 必须**同时**存在**接口级规范**与**可运行的真实实现**；仅有概念级契约（决策级）不足以开展集成。 |
| 现状 | Platform 仓库当前仅脚手架：无接口级规范 / 无 SDK / 无 API Schema / 无可运行服务。 |
| 硬约束 | 不自行猜测 Platform API；不自行发明 JSON-RPC 方法 / 参数 / 消息结构 / 事件名称；不用 Mock 冒充真实集成；不修改 Platform 项目；不宣称真实集成 PASS；**Platform 不可用时 Audio Bus 必须仍能独立启动**。 |
| 详见 | 产品宪法 §9；`Architecture Baseline.md` §6。 |

---

## 明确否决（Rejected）

| 提案 | 状态 | 否决依据 |
|---|---|---|
| 以虚拟音频驱动（SysVAD 路线）作为 V1 基础 | **Rejected** | 产品宪法第 5 条 |
| 常驻 Audio Engine / 持续 Loopback / 持续 DSP | **Rejected** | 产品宪法第 3、4 条 |
| Control Plane 与 Data Plane 合并 | **Rejected** | 产品宪法第 4.2 条 |
| 预建 DI / EventBus / MessageBus / Plugin / DSP Graph | **Rejected** | 产品宪法第 6 条 |
| V1 引入 EQ / VST3 / APO / ASIO / 路由矩阵 / Patchbay | **Rejected** | 产品宪法第 7 条 |
| **Meter 进入 V1** | **Rejected（V1）** | 用户裁决 C-1（归 V2）；产品宪法 §4.1.1 |
| **完整设备热插拔系统进入 V1** | **Rejected（V1）** | 用户裁决 C-2（defer）；只保留基本安全行为 |
| **App 级输出设备切换 / 输出路由进入 V1** | **Rejected（V1）** | 用户裁决 C-4（exclude）；仅存在未公开接口 |
| **以 Mock、自造协议或猜测的 JSON-RPC 方法冒充 Platform 集成** | **Rejected** | 用户裁决 C-3 约束；产品宪法 §9.5 |
| **把 App Identity 映射为 Platform Asset ID** | **Rejected** | 产品宪法 §9.2（身份域正交） |

---

## 记录项（Recorded，非提案）

### R-1 · `.gitignore` 扩展名规则过宽（M1-7 观察）

| 项 | 内容 |
|---|---|
| 状态 | **Recorded — 未修改** |
| 观察 | `.gitignore` 中的 `*.inf` / `*.sys` / `*.dll` / `*.exe` 规则范围较宽。 |
| 当前影响 | **零。** 经核实，`archive\` 内当前**不存在任何** `.inf` / `.sys` / `.dll` / `.exe` 文件；驱动 INX 源文件为 `.inx`（已追踪），`x64/Debug` 下的 `.cat` / `.cer` 参考文件**不在忽略名单内**（已追踪）。 |
| 风险 | 仅当未来 WDK 构建产出真实的 `.inf` / `.sys` 且希望纳入版本管理时才会显现。 |
| 处置 | **本阶段不修改**（禁止机会性优化）。留待出现真实需求时再评估。 |

### R-2 · `Driver\brand_and_minimize.py` 缺陷

| 项 | 内容 |
|---|---|
| 状态 | **Recorded — 不修复**（资产已冻结） |
| 观察 | 端点裁剪因空格数不匹配而静默失败。 |
| 处置 | 资产已冻结，不修复。记录于 `docs\Frozen Assets.md`。 |

### R-3 · 根目录残留空目录 `Engine\`

| 项 | 内容 |
|---|---|
| 状态 | **Recorded — 未删除** |
| 观察 | 项目根存在空目录 `Engine\`（0 文件），为历史遗留。Git 不追踪空目录，故不影响仓库。 |
| 处置 | 依「不确定 = 不删除」原则保留，仅记录。 |
