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
| 状态 | **Implemented in M2（只读部分）** |
| 已实现 | Audio Session 枚举、App Identity、生命周期（Playing / Inactive / Idle / Exited）、Active First、事件驱动发现 |
| 未实现 | **Icon 获取**（辅助信息，M2 未做）、**Package / MSIX Identity**（当前使用 Executable Identity，未来可扩展） |
| 备注 | 完全重新实现，未引用冻结资产 `archive\WENAudioEngine\`。 |

## P-3 · Tray + Compact/Full Panel

| 项 | 内容 |
|---|---|
| 状态 | **Not Implemented**（计划 M4） |
| 说明 | 托盘图标 + 紧凑 / 完整面板切换。 |
| 备注 | Stage 0 曾把本项列为 M3；实际施工单把 M3 改为 App Volume & Mute，本项顺延为 M4。 |

## P-4 · Per-App Volume / Mute

| 项 | 内容 |
|---|---|
| 状态 | **Implemented in M3（单 Session 情形）** |
| 已实现 | `ISimpleAudioVolume` 读写、UI Slider + Mute Button、双向同步、自有 EventContext 区分自身/外部改动、应用退出与重启的绑定管理 |
| 未实现 | **多 Session 聚合**（M3 §3 明确排除，需产品决策）、**音量持久化**（M3 §16 明确排除） |
| 备注 | 唯一写入类型为 `SessionVolumeControl`；未新建服务接口。 |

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
