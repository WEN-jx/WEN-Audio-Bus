# WEN Audio Bus — Proposals（提案 / 未决项）

> **本文件中的任何内容均未实现。**
> 每项都带有状态标记：`Proposed` / `Future` / `Not Implemented` / `Rejected`。
> **不得把本文件中的任何内容当作既成事实或已交付功能。**

> **M6.5 说明（2026-10-12）**：本文件已按用户正式裁决 **C-1 ~ C-4** 同步。
> 凡标 `Implemented in Mx` 者**已交付**并计入阶段记录；凡标 `Future` / `Rejected for V1` 者**不属于 V1**，
> 仅作为历史与 V2+ 参考保留，**不得当作当前要求或当前范围**。

> **A-V2-1 说明（2026-10-15）**：用户正式下达 **V2 产品宪法修订案**
> （见 `Product Constitution V2 Amendment.md`）。本文件据此新增 **V-1 … V-6** 六项，
> 并把原 P-4a / P-7 / P-6 的部分内容标注为「已升格为 V2 范围」。
> **这些仍然是提案与待验证项，不是已实现功能**；其中技术可行性必须由 V2-0 审计先行验证。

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

> **V2 进展（2026-10-19，`8e0cbec`）** —— P-7 的**只读**部分已在 V2 落地，但**用途与 V1 设想的
> 「谁在出声」不同**：`IAudioMeterInformation.GetPeakValue` 只被「输出音量平衡」提示用于比较
> 各软件的实际响度，**不**用于改进 P-3a 的「是否存在音频」判定，也**不**做高频轮询
> （它挂在 discovery 已有的刷新节拍上，产品未新增计时器）。P-7 中依赖 Data Plane 的部分
> **仍未实现**。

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

## V2 提案（A-V2-1 新增，2026-10-15）

> 依 `Product Constitution V2 Amendment.md`。**全部为 `Proposed`（方向已确认、技术待验证）。**
> 每一项的「可行性」都必须先由 **V2-0 施工前审计**验证，**不得**在审计前进入实现。

### V-1 · Plugin-Driven DSP 生命周期 + 状态机

| 项 | 内容 |
|---|---|
| 状态 | **Proposed — 产品决策已确认（修宪 §10 / §11）；实现未开始** |
| 内容 | DSP 启停由插件需求驱动（不随应用运行）；五状态机 `Disabled / Ready / Active / Tail / Standby`；Bypass ≠ Disable |
| 待验证 | 尾音结束判定算法（**T-5**）—— 不得依赖固定延时或单一电平阈值 |
| 禁止 | 不得常驻；不得因「应用在播放」启动 DSP；DSP 故障不得影响 Control Plane |

### V-2 · Clock Management

| 项 | 内容 |
|---|---|
| 状态 | **Proposed — 产品决策已确认（修宪 §12）；实现未开始** |
| 内容 | Master Bus 时钟参考；统一格式 / 采样率 / 声道；SRC；异步时钟偏差检测与补偿；热插拔后时钟重建 |
| 待验证 | 异步时钟补偿算法（**T-1**）—— **本项为纯技术假设，无实测证据** |
| 核心声明 | **相同标称采样率 ≠ 时钟同步** |

### V-3 · Latency Management

| 项 | 内容 |
|---|---|
| 状态 | **Proposed — 产品决策已确认（修宪 §13）；实现未开始** |
| 内容 | 插件延迟报告；轨道累计延迟；多轨延迟补偿；六类延迟区分；绝对系统延迟测量 |
| 待验证 | 多轨补偿实现方式（**T-2**）—— 精度 / CPU / 与 SRC 的交互均未测 |
| 核心声明 | **多轨补偿只解决相对对齐，不消除绝对输出延迟** |

### V-4 · 应用音频接入（Audio Capture Path）

| 项 | 内容 |
|---|---|
| 状态 | **Proposed — 技术方案未定（T-3）** |
| 候选 | WASAPI Shared / Exclusive、Process Loopback、虚拟音频端点 / 驱动 |
| 待验证 | 原始声音是否仍直出、是否存在重复播放风险、MOTU M Series 兼容性、ASIO / Pro Tools 工作流 |
| 禁止 | 不得在未验证前声称「已接入」；**虚拟驱动仅在审计证明公开 API 不可行时才允许提出** |

### V-5 · VST3 插件宿主

| 项 | 内容 |
|---|---|
| 状态 | **Proposed — 技术方案未定（T-4）** |
| 范围 | **VST3 优先正式支持；VST2 仅研究兼容性；AAX 不纳入 V2** |
| 待验证 | SDK 许可、插件扫描、实例管理、GUI、参数 / 预设、崩溃隔离、实时线程安全 |
| 禁止 | 不得演变为通用插件市场或任意拓扑 DSP 图 |

### V-6 · 实时 Meter（可选）

| 项 | 内容 |
|---|---|
| 状态 | **Proposed — 源自 V1 裁决 C-1（later → V2）** |
| 内容 | 主输出电平 / 单应用电平 / 左右声道 / 峰值保持 / 衰减动画；**默认不运行，用户启用才启动采集** |
| 禁止 | 不得把音量滑块百分比冒充实时电平；不得引入持续 Loopback |

---

## 明确否决（Rejected）

| 提案 | 状态 | 否决依据 |
|---|---|---|
| 以虚拟音频驱动（SysVAD 路线）作为 V1 基础 | **Rejected** | 产品宪法第 5 条 |
| 常驻 Audio Engine / 持续 Loopback / 持续 DSP | **Rejected** | 产品宪法第 3、4 条；A-V2-1 §0.3 仅开受约束例外 |
| Control Plane 与 Data Plane 合并 | **Rejected** | 产品宪法第 4.2 条；A-V2-1 §15.1 第 7 项 |
| 预建 DI / EventBus / MessageBus | **Rejected（V2 仍禁止）** | 产品宪法第 6 条；A-V2-1 §0.4 |
| V1 引入 EQ / VST3 / APO / ASIO / 路由矩阵 / Patchbay | **Rejected** | 产品宪法第 7 条 |
| **Meter 进入 V1** | **Rejected（V1）** | 用户裁决 C-1（归 V2）；产品宪法 §4.1.1。**V2 已升格（见 V-6）** |
| **完整设备热插拔系统进入 V1** | **Rejected（V1）** | 用户裁决 C-2（defer）；只保留基本安全行为。**V2 已升格** |
| **App 级输出设备切换 / 输出路由进入 V1** | **Rejected（V1）** | 用户裁决 C-4（exclude）；仅存在未公开接口 |
| **App 级输出设备路由进入 V2** | **Rejected（V2）** | A-V2-1 §15.1 第 4 项明确「不纳入 Per-App Routing」—— 沿用 C-4 |
| **多设备同步输出进入 V2** | **Rejected（V2）** | A-V2-1 §15.1 第 5 项明确排除 |
| **把 Audio Bus 做成 DAW / 录音工作站 / 路由矩阵** | **Rejected（V2 仍禁止）** | A-V2-1 §15.2 |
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

---

## O · 开源同类项目调研（2026-11-03）

> **本节全部为 `Proposed`，一行代码都没有实现。**
> 调研的筛选口径由用户给出：**能用**（真能落地到本产品，不是看着好但装不上）、**好用**、
> **免费**。因此下面每一项都注明「许可」与「为什么能落到我们的代码里」，
> 以及**为什么有些看着更诱人的功能这里没有提**（见 §O-7）。

### O-1 · 独占模式与被接管检测

| 项 | 内容 |
|---|---|
| 状态 | **Proposed**（优先级：高） |
| 来源 | `jeffreytse/winsoftvol`（MIT，Rust，8★，2026-06）。该项目的核心不是音量，而是**承认音量控制会失效并解释原因**。 |
| 问题 | 被 Pin 的 App 一旦转入 WASAPI 独占，会话仍在、状态仍 `Active`，但捕获端拿到的永远是静音。用户看到的是"这条轨没声"，而产品**一句解释都没有**。同类工具（含 Splitwave 文档、多个 Windows 路由器）都把这条列为头号限制，但几乎没人告诉用户。 |
| 可用性 | **高。** 不需要驱动、不需要新 API 面。核实结果比预想的还好：`AudioSessionDiscovery.ReadSessionPeaks()`（第 148 行）与 `Meter.TryReadPeak` **已经存在**，10 秒一次的 `Reconcile()` 定时器（第 206 行）**也已经存在**。所以本项省掉了两个前提工作，只剩判定条件与呈现。判据：会话 `Active` + 进程存活 + 峰值恒为 0 + 未 Mute。 |
| 落点 | `Core\Audio\AudioSessionDiscovery`（判定，复用现有 Reconcile 节奏）→ 轨道状态位 → `MixerViewModel` 上一行人类语言提示 |
| 成本 | 小。无新依赖，无格式变更。 |
| 风险 | 假阳性：真静音的素材会被误报。用「持续 N 秒」+「未 Mute」双条件压制，宁可漏报不可误报。 |

### O-2 · 全局热键

| 项 | 内容 |
|---|---|
| 状态 | **Proposed**（优先级：中高） |
| 来源 | `File-New-Project/EarTrumpet`（MIT + 三条排除实体条款，对本案无影响；C#/WPF，11.5k★，2026-11-01 仍活跃）。同语言、同框架、同 Core Audio 用法，是**唯一可以直接读实现**的参考。 |
| 现状 | 全仓 `RegisterHotKey` / `HotKey` 命中 **0 处**。托盘有了（`Platform\TrayIcon.cs`），但用户要调音量必须先把窗口叫出来。 |
| 价值 | 这是"小而直接"里性价比最高的一项：不新增任何音频路径，只加一个输入通道。 |
| 落点 | 新增 `Platform\GlobalHotkeys.cs`；`SettingsStore` 加一组绑定项（按现有 version 递增规则） |
| 成本 | 中小。真正的成本不在注册，而在**冲突处理**：热键被别人占用必须能说出来，不能静默失败。 |
| 备注 | 不含"每 App 一个热键"（`Volumey` 有，但那是 GPL，且会让设置界面失控）。只做全局主音量 ±、当前选中轨静音、显示/隐藏。 |

### O-3 · 插件拒绝布局时降级为立体声对

| 项 | 内容 |
|---|---|
| 状态 | **Proposed**（优先级：中） |
| 来源 | `Horuse/Splitwave`（MIT，Rust，88★，2026-11-01）。其做法：先按节点全通道数请求；插件不接，则按立体声对拆成多个实例，参数改动广播到所有实例。 |
| 现状 | `Vst3ProcessorInstance.Configure` 只用 `setBusArrangements` 请求 `ArrangementStereo`（≥2 通道时），失败就认了；`setupProcessing` 拒绝时置 `ConfigureFailure` 后**直接返回 false**，没有第二条路。 |
| 价值 | 把"插件挂上去什么也没发生"从**静默失败**变成**有结果的降级**。这类插件（只吃 mono、或只吃 stereo 的多通道效果器）不在少数。 |
| 落点 | `Core\Plugins\Vst3ProcessorInstance` + `PluginChain` 的实例编排 |
| 成本 | 中。要改的是实例与链的对应关系（1 实例 ↔ 1 链 变成 N 实例 ↔ 1 链），参数同步是主要工作量。 |
| 风险 | 参数广播的一致性；旁通与延迟上报（`ChainLatencyFrames`）要按实例数重算。**必须先在 `WenPluginDiag` 里做出可比对的离线证据再动。** |

### O-4 · 缓冲水位监测

| 项 | 内容 |
|---|---|
| 状态 | **Proposed**（优先级：中） |
| 来源 | 工程通识，非某一项目独有；`HEnquist/camilladsp`（GPL）里是成熟的配置化实现，但**代码不可取**，只借概念。 |
| 问题 | 本产品的捕获时钟与渲染时钟不是同一个时钟。短时无事，长跑必然累积偏差，表现为"用了一小时开始偶尔咔一下"。这与已修复的**阶跃型**爆音是两种病：那个是块边界不连续，这个是缓冲被慢慢抽干或灌满。 |
| 可用性 | **先做监测，不做补偿。** 补偿（重采样比例微调）属于多设备同步范畴，见 §O-7 已否决项；而"当前水位偏离多少毫秒"是只读的，可以立刻做。 |
| 落点 | `Core\Audio\AudioEngine` 的块循环里记录 push/pop 差值，暴露为只读指标 |
| 成本 | 小（仅监测）。**这是本轮最便宜的"先有数据再决定要不要修"的一步。** |

### O-5 · 每轨响度（LUFS-S + True Peak）

| 项 | 内容 |
|---|---|
| 状态 | **Proposed**（优先级：中低） |
| 来源 | `libebur128`（MIT）。纯计量库，无运行时依赖，可静态编译。 |
| 现状 | 全仓 `Lufs` / `Loudness` 命中 **0 处**，只有峰值。峰值回答"会不会削"，不回答"两条轨听起来一样响吗"——而那才是用户拖推子时真正在问的问题。 |
| 前置 | Meter 在 V1 被否决、归 V2 且**已升格**（V-6）。本项是 V-6 的计量口径补充，不是新范围。 |
| 成本 | 中。 |

### O-6 · 虚拟线输入路径的降噪

| 项 | 内容 |
|---|---|
| 状态 | **Proposed — 暂缓**（优先级：低） |
| 来源 | `xiph/rnnoise`（BSD-3-Clause，C，5.9k★，模型体积小、10 ms 帧、48 kHz）。许可干净，可静态链接。 |
| 为什么暂缓 | 只在 B 档（虚拟线输入，麦克风方向）才有意义。当前 B 档尚未接设置页，**做了也没处用**。这正是用户说的"好用但没法用"，所以不排进本轮。 |

### O-7 · 明确不采用（含理由）

> 这一节比上面五节更重要。以下每一项都**看着比上面更好用**，但对本产品**是错的**。

| 候选 | 许可 | 不采用的理由 |
|---|---|---|
| `G-Stas/Volumey` | **GPL-3.0** | 代码一行都不能进本仓库（传染性）。思路（单应用音量上限、OSD、滑块内嵌电平表）可借鉴，但都属已覆盖或 O-5 范畴。 |
| `HEnquist/camilladsp` | **GPL-3.0** | 同上。IIR/FIR 引擎、AutoEQ 导入的思路可看，代码不可用。 |
| `JuanJFarina/audio-router` | **无许可** | 无 LICENSE = 保留所有权利，**不可参考实现**。且 0★、2026-04 后停更，技术叙述不可作为依据。 |
| 多设备 fan-out + 逐输出漂移补偿 | — | **产品宪法已否决**（App 级设备路由 / 多设备同步输出）。O-4 只取"监测"，不取"补偿"，即为此。 |
| 节点图 / Patchbay / 可视化信号流 | — | **产品宪法第 7 条已否决**（路由矩阵）。这类界面确实漂亮，但它会把产品变成另一个东西。 |
| 录音 / 导出 / DAW 化 | — | 同上（§15.2）。 |

### O-8 · 一条现状纠正

调研中一度准备提"按 exe 名记住每条轨的推子与链路"，核实后发现**已经有了**：
`Core\Settings\WenSettings.cs` 的 `Chains` 字段（文件版本 2）+ `MaxStoredApps = 2000`，
按 App Identity 持久化。**不提案，避免重复造。**
