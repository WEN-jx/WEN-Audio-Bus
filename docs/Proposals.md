# WEN Audio Bus — Proposals（提案 / 未决项）

> **本文件中的任何内容均未实现。**
> 每项都带有状态标记：`Proposed` / `Future` / `Not Implemented` / `Rejected`。
> **不得把本文件中的任何内容当作既成事实或已交付功能。**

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
| 状态 | **Not Implemented** |
| 说明 | M1 仅建立分层边界，未创建任何服务实现。未来唯一的 Core Audio 调用点。 |
| 依赖 | 产品宪法第 4.1 条（Control Plane） |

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
| 未实现 | **开机自启**、**面板自由 Resize**（Compact 为固定尺寸，Full 可缩放）、**多显示器 DPI 混合的逐显示器重排**（当前按光标所在显示器一次定位） |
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
| 未实现 | **多 Session 聚合**（M3 §3 明确排除，需产品决策）、**音量持久化**（M3 §16 明确排除） |
| 备注 | 唯一写入类型为 `SessionVolumeControl`；未新建服务接口。 |

## P-4a · Channel Gain 0–200%

| 项 | 内容 |
|---|---|
| 状态 | **Future / 属 Data Plane**（M4 §24 明确不在 M4 实现，也不得用其他方式模拟） |
| 说明 | 真正的 100%→200% 需要音频流处理（DSP / 采样 / Buffer / Latency / Clipping / Audio Clock，可能需要 Process Loopback 或虚拟路由），与 Control Plane 不是同一条路。 |
| M4 现状 | UI **不显示**任何没有实际功能的 Gain 控件；`ISimpleAudioVolume` 只提供 0–100%。 |

## P-5 · Output Routing（App 级输出设备切换）

| 项 | 内容 |
|---|---|
| 状态 | **Future / 待可行性验证**（计划 M5，先验证后实现） |
| 说明 | **V1 唯一技术不确定点。** 依赖未公开接口 `IPolicyConfig` / `IAudioPolicyConfigFactory`，存在兼容性与稳定性风险。 |
| 前置 | 必须先做**独立可行性验证**，通过后才进入实现。 |

## P-6 · Snapshot / Hotplug / 低功耗

| 项 | 内容 |
|---|---|
| 状态 | **Not Implemented**（计划 M6） |
| 说明 | 配置快照、设备热插拔响应、低功耗实测。 |

---

## 明确否决（Rejected）

| 提案 | 状态 | 否决依据 |
|---|---|---|
| 以虚拟音频驱动（SysVAD 路线）作为 V1 基础 | **Rejected** | 产品宪法第 5 条 |
| 常驻 Audio Engine / 持续 Loopback / 持续 DSP | **Rejected** | 产品宪法第 3、4 条 |
| Control Plane 与 Data Plane 合并 | **Rejected** | 产品宪法第 4.2 条 |
| 预建 DI / EventBus / MessageBus / Plugin / DSP Graph | **Rejected** | 产品宪法第 6 条 |
| V1 引入 EQ / VST3 / APO / ASIO / 路由矩阵 / Patchbay | **Rejected** | 产品宪法第 7 条 |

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
