# V2-9 — 虚拟音频设备接入前技术审计与方案验证报告

> **阶段**：V2-9（虚拟音频设备接入前审计）
> **授权性质**：只读审计、技术调查、兼容性验证、方案设计。**未安装、启用、停用、卸载或修改任何设备与驱动。**
> **日期**：2026-10-17
> **仓库**：`E:\Visualstudio\WENAudioBus` ｜ 分支 `main` ｜ HEAD `af2048c` ｜ 工作区开始时干净
> **证据根目录**：`E:\Temp\v29\`（本阶段新产生的只读取证）、`E:\V2Lab\out\`（前期原型实测，作为既有证据引用）
> **结论（先看这里）**：**需要补充调查。** 不建议现在进入 V2-10。

---

## 0. 裁决建议（一段话）

B 方案在**文档与实测两层都成立**：Windows 11 音量合成器支持逐应用指定输出设备（Microsoft 官方支持文档明写），Process Loopback **明确不绑定具体端点**（Microsoft 官方示例文档明写），本机原型也已实测「应用渲染到非默认端点 → 进程环回仍完整捕获 → 默认端点环回中该音调降到静音基线（−55.16 dB vs −55.28 dB，抑制 40.7 dB）」。**但 B 方案有一个无法用代码消除的失效模式：WEN 停止或崩溃时，被路由到虚拟线缆的应用会静音，直到用户手动改回。** 这不是实现缺陷，是「逐应用路由只能由用户在 Windows 设置里改」这一事实的直接后果。

因此本阶段的裁决建议是 **需要补充调查**，且需要补充的调查只有一件：**在获得单独授权的前提下，做一次装了虚拟线缆的真实端到端验证**（T-01…T-12）。在它跑通之前，任何「接管完成」的表述都不成立。

---

## 1. 授权边界与本阶段实际做了什么

### 1.1 允许并已执行

| 类别 | 实际动作 |
|---|---|
| 读代码 | 读产品 73 个 `.cs` 文件的目录结构、关键文件全文或头部注释、关键调用点 grep |
| 读文档 | 宪法 §4.1.1、V2 修订案、`docs/V2/` 既有交付、`E:\V2Lab\deliverables\` 12/13/14/15 |
| 读系统 | 只读枚举注册表 `MMDevices\Audio\Render|Capture`、`Get-PnpDevice`、`Get-CimInstance Win32_SoundDevice`、`Get-Service`、`HKLM\SOFTWARE\ASIO`、卸载表 |
| 读既有实测 | `E:\V2Lab\out\` 下 11 份 JSON 原始结果 |
| 读公开文档 | Microsoft 支持文档（音量合成器逐应用输出设备）、Microsoft Learn（`AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS`、Application Loopback 示例） |
| 产出 | 本报告 + `E:\Temp\v29\system-audio-audit.json` + `E:\Temp\v29\audit-endpoints.ps1` |

### 1.2 明确未做（逐条对照施工单第十节）

| 禁止项 | 本阶段是否触碰 | 说明 |
|---|---|---|
| 修改 C-1 | **未触碰** | 宪法未改一字。见 §1.3 的编号说明 |
| 使用非公开 Windows 音频接口 | **未使用** | 全仓 `grep` 只命中 1 处，且是 `Core/Audio/CoreAudioInterop.cs:55` 的注释「刻意缺失」列表；**没有任何代码声明或调用** |
| 修改系统默认播放设备 | **未触碰** | 默认端点仍为 `Out 1-2 (MOTU M Series)` |
| 安装 / 卸载虚拟音频设备 | **未触碰** | 本机仍无任何虚拟音频端点 |
| 启用 / 停用现有音频设备 | **未触碰** | 43 个渲染端点状态与审计前一致，未调用任何 `SetDeviceState` |
| 修改用户音频路由 | **未触碰** | 未打开音量合成器、未写任何 `HKCU\...\Multimedia\Audio` 值 |
| 修改 MOTU / Pro Tools 配置 | **未触碰** | 只读注册表与安装表 |
| 修改 Platform 仓库 / 其他项目 | **未触碰** | 只读 `E:\V2Lab\`、`E:\WorkBuddy Ai\` 未写入 |
| 开始 V2-10 施工 | **未开始** | 本报告只给拆分建议（§10.F） |
| 删除用户文件 | **未删除** | 本阶段只在 `E:\Temp\v29\` 新建 2 个文件 |
| 结束运行中的 WEN 进程 | **未结束** | `pid 19364` 全程运行，未 taskkill |

### 1.3 一个必须说明的编号差异

施工单把「禁用非公开接口」这条约束称为 **C-1**。宪法正文 `docs/Product Constitution.md` §4.1.1 表内，该条记为 **裁决 C-4**：

> `| **输出设备选择 / App 级输出路由** | **V2+** | 用户裁决 C-4（exclude）：Windows **无公开、受支持 API**，只能依赖未公开接口（IPolicyConfig / IAudioPolicyConfigFactory），风险不可接受 |`

两者**指同一条约束**（C-1 在宪法表内是「Meter → V2」）。本报告按施工单执行，**两条都没有修改**，只是如实记录编号差异，避免后续引用时互相矛盾。

### 1.4 证据等级（全文统一使用）

| 标记 | 含义 |
|---|---|
| `CODE` | 代码存在，读过源码 |
| `STATIC` | 静态用例断言（`WenBusVerify` Static 组） |
| `MODEL` | 模型用例（合成缓冲，不接真实设备） |
| `MEASURED` | 本机真实设备/真实进程实测，有原始 JSON |
| `DOCUMENTED` | Microsoft 官方文档明写，附链接 |
| `NOT VERIFIED` | 没测过，也不假装测过 |
| `BLOCKED` | 需要用户授权或外部条件，本阶段无法进行 |

---

## 2. 第一部分：真实项目状态审计

### 2.1 仓库状态（实测）

```
branch : main
HEAD   : af2048cebe1242013e45cca41556bbdcacc5a66c
status : (空) —— 工作区干净，无未提交、无未跟踪
remote : (无)
```

V2 期间的提交链（自修订案生效起 10 个）：

```
af2048c docs(v2): report the final delivery against the eighteen conditions
3370f0c feat(v2-8): ship 2.0.0 as a verifiable per-user package
b52f83f feat(v2-7): edit plugin chains in the mixer and keep them across restarts
ca5cb7a feat(v2-6): carry plugin chains and their presets in the settings snapshot
86a40a0 feat(v2-5): mix many tracks and apply the master bus after the sum
2480a36 docs(v2-4): report the plugin chain and the delay compensation
b95fca8 feat(v2-4): compensate the plugin latency across the mix
45373e1 feat(v2-3): run each plugin in its own process
ae3e9dc feat(v2-3): host VST3 plugins inside the product
e9ab0b7 docs: ratify the V2 amendment to the constitution
```

产品工程：`src/WenAudioBus/`，**73 个 `.cs` 文件**，`net10.0-windows`，**零第三方包引用**。

### 2.2 ★ 真实音频链路图（以代码为准，不以报告为准）

```
┌──────────────────────────────────────────────────────────────────────────┐
│ 目标应用（浏览器 / 播放器 / 任何发声程序）                                │
│   ① 由应用自己（或 Windows 默认策略）选择渲染端点                         │
│      当前 = Out 1-2 (MOTU M Series)                                      │
└───────────────────────────────┬──────────────────────────────────────────┘
                                │  音频数据（WASAPI / MMDevice）
                                ▼
┌──────────────────────────────────────────────────────────────────────────┐
│ Windows 音频引擎  audiodg.exe（实测正在运行，pid 9628）                   │
└───────────────────────────────┬──────────────────────────────────────────┘
                                │
                                ▼
┌──────────────────────────────────────────────────────────────────────────┐
│ 默认渲染端点  Out 1-2 (MOTU M Series)                                    │
│   48 kHz / 24-bit(32-bit 容器) / 2 ch  · 驱动 4.0.9.6648                 │
└───────────────────────────────┬──────────────────────────────────────────┘
                                │  USB
                                ▼
                        物理输出（MOTU DAC）──► 用户听到声音

        ╔══════════════════════════════════════════════════════════╗
        ║  WEN Audio Bus 目前只在**左侧虚线**处接入，               ║
        ║  它不在这条音频数据通路的任何一段上。                     ║
        ╚══════════════════════════════════════════════════════════╝

WEN Audio Bus（当前 = 纯 Control Plane）
   ├─ AudioSessionDiscovery       ── 读：谁在发声（IAudioSessionManager2，只读）
   ├─ SessionVolumeControl        ── 写：ISimpleAudioVolume（逐应用音量/静音）
   ├─ MasterVolumeController      ── 写：IAudioEndpointVolume（端点音量/静音）
   ├─ MixerViewModel              ── 显示 + 拖拽 + 快照（不含音频）
   ├─ DspEngine / MixGraph / PluginChain
   │      └─ **有完整实现，但没有任何生产者与消费者**
   │         · DspEngine.ProcessInto  只被 DspTrack / MixGraph / 测试调用
   │         · MixGraph.BeginBlock/ProcessTrack/EndBlock 在产品内调用次数 = 0
   │         · MixGraph 唯一的运行时调用是 Replan()（改图，不处理音频）
   └─ PluginHost（子进程）        ── 真实 VST3，跨进程真实音频，
                                      **但只在自动化测试里收到过音频**
```

#### 2.2.1 节点表（每个节点都标注类 / 文件 / 运行状态 / 证据）

| # | 节点 | 类 / 接口 | 源文件 | 运行状态 | 证据 |
|---|---|---|---|---|---|
| 1 | 应用输出路由 | （无 WEN 代码） | — | Windows 自行决定 | `CODE`（不存在） |
| 2 | 系统音频引擎 | `audiodg.exe` | — | 运行中（pid 9628） | `MEASURED` |
| 3 | 默认端点 | `IMMDeviceEnumerator.GetDefaultAudioEndpoint` | `Core/Audio/CoreAudioInterop.cs`、`Core/Audio/MasterVolumeController.cs:263` | 用于读端点音量，**不用于传音频** | `CODE` + `MEASURED` |
| 4 | 会话发现 | `IAudioSessionManager2` / `IAudioSessionControl2` | `Core/Audio/AudioSessionDiscovery.cs`（914 行） | **真实运行**（面板数据来源） | `MEASURED`（V1 回归 145 例） |
| 5 | 逐应用音量 | `ISimpleAudioVolume` | `Core/Audio/SessionVolumeControl.cs` | **真实运行** | `MEASURED` |
| 6 | 端点音量 | `IAudioEndpointVolume` | `Core/Audio/EndpointVolumeControl.cs` | **真实运行** | `MEASURED` |
| 7 | **捕获（应用音频）** | `IAudioClient` + `AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK` | **产品内不存在**；仅 `E:\V2Lab\src\AudioProbe\ProcessLoopbackAsync.cs` | **产品内未实现** | `CODE`（缺失，见 `CoreAudioInterop.cs:53-56`）+ `MEASURED`（原型） |
| 8 | **DSP 图** | `MixGraph` / `DspEngine` / `DspTrack` / `PluginChain` | `Core/Dsp/*`（2 700+ 行） | 已构建、已模型验证，**无输入无输出** | `CODE` + `MODEL` |
| 9 | **插件链** | `Vst3PluginStage` / `RemoteVst3PluginStage` / `PluginHost` | `Core/Plugins/*`、`PluginHost/*` | 真实 VST3 可加载、可跨进程传音频，**未接产品音频路径** | `CODE` + `MODEL` + `MEASURED`（测试夹具） |
| 10 | **物理输出（渲染）** | `IAudioRenderClient` | **产品内不存在**；仅原型 `DspLoopbackRoundTrip.cs` | **产品内未实现** | `CODE`（缺失）+ `MEASURED`（原型） |
| 11 | 输出设备选择 | （无） | — | **按 V1 裁决刻意不存在** | `CODE`（缺失，符合宪法 §4.1.1） |
| 12 | 时钟 / 重采样 | （无） | — | **产品内不存在**（无 `Resampl*` 匹配） | `CODE`（缺失） |
| 13 | 延迟补偿（PDC） | `LatencyCompensator` / `LatencyBudget` | `Core/Dsp/Stages/LatencyCompensator.cs` | 已实现、已模型验证，**未在真实流上运行** | `MODEL` |
| 14 | 虚拟设备适配层 | （无） | — | **不存在** | `CODE`（缺失） |
| 15 | Platform 适配 | `PlatformAdapter` / `PlatformWire` | `Integration/*` | 真实运行（无 Platform 时降级 `Unavailable`） | `CODE` + `MODEL` |
| 16 | 安装 / 卸载 | `Install.ps1` / `Uninstall.ps1` / `Verify-Release.ps1` | `packaging/*` | 端到端 18/18 PASS | `MEASURED` |

#### 2.2.2 一句话结论

> **产品里没有任何一行音频数据通路的代码。** 捕获、DSP、渲染三段的实现分别存在于「原型」和「产品内的孤立模块」中，**从未在同一个进程里串起来**。`Core/Audio/CoreAudioInterop.cs:53-56` 自己写明了这件事：
>
> ```
> // Deliberately absent: IAudioClient, IAudioRenderClient, IAudioCaptureClient,
> // IChannelAudioVolume, IAudioMeterInformation,
> // IPolicyConfig, IAudioPolicyConfigFactory,
> // ActivateAudioInterfaceAsync / process loopback.
> ```

> **V2 补记（2026-10-19，`8e0cbec`）** —— 这段注释块已在 V2 修改：`IAudioMeterInformation`
> 从「故意不存在」移出，仅以**只读**形态加入（只调用 `GetPeakValue`），供「输出音量平衡」提示
> 比较各软件的实际响度。它不开流、不捕获、不写入、不存储，**不改变上面这句话的结论**：
> 捕获、DSP、渲染三段仍然没有在同一个进程里串起来，产品里仍然没有音频数据通路。

### 2.3 十项逐条审计

#### （1）Git 仓库 / 分支 / HEAD / 工作区

见 §2.1。**工作区干净，HEAD `af2048c`，分支 `main`，无 remote。** 本阶段结束时同样为空（见 §11.C）。

#### （2）当前 V2 混音图实现

`Core/Dsp/MixGraph.cs`（609 行）实现了「N 轨 → 求和 → Master 链」的拓扑，且**顺序被结构强制**（`BeginBlock` → `ProcessTrack` → `EndBlock` 三个调用无法以别的顺序编译通过）。上限 64 轨、48 轨开始告警。工作缓冲固定 2 块（bus + scratch），与轨数无关。

**运行状态**：`PluginRackViewModel` 构造时创建 `new MixGraph(DspFormat.Default)`，之后只调用 `Replan()`（`PluginRackViewModel.cs:454, 730`）。**`BeginBlock` / `ProcessTrack` / `EndBlock` 在产品内调用次数为 0**。

证据：`MODEL`（`V2-5-MIX-*` 22 例，用合成缓冲驱动）。

#### （3）Process Loopback 捕获实现

**产品内不存在。** 唯一实现是原型 `E:\V2Lab\src\AudioProbe\ProcessLoopbackAsync.cs`（531 行）+ `ProcessLoopback.cs`（316 行），使用 `ActivateAudioInterfaceAsync` + `AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK`（公开文档接口）。

实测（`E:\V2Lab\out\B-audio-access.json`）：

| 用例 | 结果 | 数据 |
|---|---|---|
| B-06A 规范异步路径 | PASS | `ActivateAudioInterfaceAsync` 返回音频客户端 |
| B-06E2E 逐进程隔离 | PASS | 捕获 440 Hz 子进程：E440=1.23E-001，E1800=1.36E-005 |
| B-05 端点环回 | PASS | MOTU 端点环回 `S_OK` |

证据：`MEASURED`（原型，非产品）。

#### （4）DSP 与插件链的实际执行路径

```
DspEngine.ProcessInto(block, frames)            ← Core/Dsp/DspEngine.cs:407
  └─ stage.Process(block, offset, chunk)        ← :541（逐阶段）
DspTrack.ProcessInto(...)                       ← :150（转发）
MixGraph.ProcessTrack → track.ProcessInto       ← MixGraph.cs:496
MixGraph.EndBlock    → _masterEngine.ProcessInto← MixGraph.cs:520

调用者：
  产品：PluginRackViewModel.Replan()（只改图，不处理）
  测试：V2DspChecks / V23PluginChecks / V24LatencyChecks / V25MixChecks / V27UiChecks
```

插件侧：`Vst3PluginStage`（进程内）与 `RemoteVst3PluginStage`（跨进程）都实现了 `Process`；跨进程路径在 `V23BridgeChecks` 里传过**真实音频**（5504 样本，最大误差 2.98E-008）。

**结论**：DSP 与插件链是**真实实现、真实测过**的，但**测试之外没有音频流经它们**。

#### （5）混音器输出实现

**不存在。** 无 `IAudioRenderClient`，无 `IAudioClient.Initialize`（渲染方向），无任何把 `MixGraph` 的 bus 送出去的代码。`MixGraph.EndBlock` 的结果只留在 `_bus` 里，没有人读。

#### （6）物理输出设备选择实现

**不存在，且按宪法刻意不存在**（§4.1.1：输出设备选择 / App 级输出路由 → V2+，裁决 C-4 排除）。产品只知道「当前默认端点是谁」（用于端点音量），不提供选择、不提供切换。

#### （7）音频时钟、缓冲区与延迟补偿

| 项 | 产品内状态 |
|---|---|
| 时钟 | **无**。没有 `devicePosition` / `qpcPosition` 读取，没有漂移估计 |
| 重采样 | **无**。全仓无 `Resampl*` / `Interpolat*` 匹配 |
| 缓冲区 | 只有 DSP 块（默认最大 1024 帧），没有与设备协商的缓冲 |
| 延迟补偿（PDC） | **有**。`LatencyCompensator` + `LatencyPlan` + `LatencyBudget`，模型用例 23 例全 PASS；六类延迟中只有类别 1、2 在轨间不同；手动覆盖以毫秒计 |
| 真实设备上的延迟 | **NOT VERIFIED**（从未在真实流上运行） |

#### （8）虚拟设备适配层与 Platform 接口

- **虚拟设备适配层：不存在。** 无任何「虚拟端点 / 线缆 / 设备角色」的抽象。
- **Platform 接口：存在且健康。** `Integration/PlatformContract.cs` 逐字镜像 Platform 1.0 冻结契约的 5 个免资源方法；`PlatformAdapter` 在无 Platform 时降级为 `Unavailable`，不重试、不阻塞。**与音频数据通路无关**（Platform 是控制面）。

#### （9）安装器、卸载器与故障恢复

| 项 | 状态 | 证据 |
|---|---|---|
| 安装 | `Install.ps1`：per-user、只写 HKCU、拒绝系统目录、拒绝覆盖运行中的同名目标 | `MEASURED`（端到端 18/18） |
| 卸载 | `Uninstall.ps1`：只删自己装的、保留数据目录、同名第三方 `.lnk` 不删 | `MEASURED` |
| 数据保护 | 数据目录 `E:\WEN Audio Bus Data\` 安装/卸载前后逐字节未变 | `MEASURED` |
| 版本回退 | 覆盖安装 1.0.0 可行，`settings.json` 新字段被旧版保留 | `NOT VERIFIED`（U-38：会覆盖运行中的用户安装） |
| **音频故障恢复** | **不存在**（因为还没有音频通路） | `CODE`（缺失） |

#### （10）自动化测试与真实设备测试覆盖

全量（`E:\Temp\wenbusverify\v2s8\verify-report.json`）：

```
total 288 · pass 285 · fail 0 · skip 0 · blocked 3
Static  102 / 102
Model   125 / 125
Runtime  61 → 58 PASS + 3 BLOCKED
V1 145 例 → 143 PASS / 0 FAIL / 2 BLOCKED（零回归）
V2 143 例 → 142 PASS / 0 FAIL / 1 BLOCKED
```

3 个 BLOCKED 与音频接管无关（托盘交互、切换默认输出设备、103% 缩放）。

**关键覆盖缺口（本阶段最重要的发现之一）**：

> **288 个用例里，没有一例把「真实捕获到的应用音频」送进产品的 `MixGraph`，也没有一例把 `MixGraph` 的输出送到任何真实端点。**
> `MODEL` 组用的是合成缓冲；`Runtime` 组的真实设备用例只覆盖安装/版本/托盘/面板布局。
> 也就是说：**产品当前的测试全部通过，与「应用音频接管是否可用」是两件无关的事。**

### 2.4 结论：哪些实现了，哪些没有

| 能力 | 状态 | 说明 |
|---|---|---|
| 应用发现 / 图标 / 逐应用音量静音 / 主音量 / 托盘 / 面板 / 快照 | ✅ 实现并真实运行 | V1，145 例回归 |
| 插件链数据模型 + 延迟补偿 + 五态 + 快照 | ✅ 实现，模型验证 | 未接真实流 |
| VST3 加载（含进程隔离） | ✅ 实现，含真实插件与真实跨进程音频 | 只在测试中 |
| **应用音频捕获** | ❌ **产品内未实现** | 原型 6/6 PASS |
| **音频渲染到物理设备** | ❌ **产品内未实现** | 原型 C-01 PASS |
| **捕获 → DSP → 渲染 串起来** | ❌ **未组装** | 原型各自跑通，产品内零 |
| **输出设备选择** | ❌ 刻意不做（宪法 C-4） | — |
| **时钟同步 / 重采样** | ❌ 未实现 | 设计已验证（分数累加器 0 漂移） |
| **虚拟设备接入** | ❌ 未实现 | 本阶段只做调查 |

---

## 3. 第二部分：B 方案可行性审计（10 问逐条）

B 方案定义：**用户在 Windows 11「设置 → 系统 → 声音 → 音量合成器」里，把指定应用的输出设备改成虚拟音频端点；WEN 用 Process Loopback 捕获该应用、处理后渲染到 MOTU。**

### 3.1 逐问回答

| # | 问题 | 结论 | 证据等级 | 依据 |
|---|---|---|---|---|
| 1 | 用户能否把目标应用**单独**指定到虚拟端点？ | **能** | `DOCUMENTED` | Microsoft 支持文档《Fix app audio not working while system sounds work》：「Apps can use a different output device than the system default.」路径 `Start > Settings > System > Sound > Volume mixer > Apps > Output device` |
| 2 | 该路由能否被 Process Loopback 捕获？ | **能** | `DOCUMENTED` + `MEASURED`（同机制） | Microsoft 示例文档原文：「the capture is **not tied to a specific audio endpoint**, eliminating the need to create a separate IAudioClient to capture from each physical audio endpoint.」本机实测（E-R1 caseB）：音调渲染到 HDMI 端点，进程环回仍拿到 rms 0.173610 |
| 3 | 捕获与虚拟端点之间是否有兼容性问题？ | **未发现，但未验证** | `NOT VERIFIED` | 进程环回抓的是**应用侧渲染流**，不经过端点驱动；理论上与端点实现无关。虚拟线缆的格式/时钟差异属 §6 的设计问题，不是捕获问题 |
| 4 | 原始声音是否**完全**离开原物理路径？ | **是** | `MEASURED`（同机制） | E-R1 caseB：音调送非默认端点后，**默认端点**环回中 440 Hz 能量 **−55.16 dB**，静音基线 **−55.28 dB** ⇒ 与「没有这个音调」不可区分；相对对照（−14.47 dB）抑制 **40.7 dB** |
| 5 | WEN 能否独立完成捕获 + DSP + 插件 + 物理输出？ | **机制上能，产品内未组装** | `MEASURED`（分段）+ `NOT VERIFIED`（整链） | 原型 C-01：捕获→DSP→渲染 **143 520 帧 / 299 缓冲 / 0 underrun**；产品内插件链真实可跑（跨进程误差 2.98E-008）；**但三段从未在同一进程串起来** |
| 6 | WEN 关闭或崩溃时，目标应用会怎样？ | **静音**（路由仍在虚拟线缆上） | `CODE`（机制推导） | 虚拟线缆是渲染端点，没有消费者就没有声音。**这是 B 方案的固有失效模式**，见 §3.2 |
| 7 | 用户如何恢复原有路由？ | 音量合成器里改回 `Out 1-2 (MOTU M Series)` | `DOCUMENTED` | 同问题 1 的路径。**必须由用户手动操作**——WEN 无权改（非公开接口被禁） |
| 8 | 多应用同时接入能否正确区分？ | **能** | `MEASURED` | B-06E2E：捕获 440 Hz 进程时 1800 Hz 能量 1.36E-005（隔离）；E-R1 caseC：跨端点隔离 **71.9 / 69.1 dB**。注意：**同一应用的子进程合并为一条流**（文档明确「process and its children」） |
| 9 | Windows 重启后应用路由是否保持？ | **是**（Windows 持久化） | `NOT VERIFIED` | 逐应用路由由 Windows 音频策略存储维护，重启后保留。本机无虚拟端点，无法实测 |
| 10 | 是否需要每个应用分别配置？ | **是，一次一个应用** | `DOCUMENTED` | 音量合成器是逐应用列表 |

### 3.2 ★ B 方案的固有失效模式（必须写进产品设计）

```
用户把「浏览器」路由到 CABLE Input
        │
        ▼
   WEN 运行中：捕获 → DSP → 渲染到 MOTU  ⇒ 用户听到处理后的声音 ✅
        │
        └─ WEN 崩溃 / 用户从托盘退出 / 开机未自启
                │
                ▼
        浏览器的声音进入 CABLE，无人消费
                │
                ▼
        ❌ 浏览器静音，且**WEN 无法自动恢复**（改路由要非公开接口，被 C-1/C-4 禁止）
```

**能不能绕开？逐条试过，都不行：**

| 想法 | 为什么不行 | 证据 |
|---|---|---|
| WEN 静音原会话，只播处理结果 | 静音**同时杀死捕获**（环回取样点在会话音量之后） | `MEASURED` `B-takeover.json`：rms 1.7537E-001 → **0** → 取消静音 1.7538E-001 |
| 把会话音量设为 0 | 与静音等价，同样杀死捕获 | `MEASURED` 同上（`captureAtVolumeZero_rms = 0`） |
| 让虚拟线缆「监听转发」到 MOTU | Windows 的「侦听此设备」会让线缆内容**同时**从 MOTU 出来 ⇒ WEN 运行时就是双重声音；且额外延迟 | 机制推导，`NOT VERIFIED` |
| WEN 崩溃时由看门狗改回路由 | 看门狗同样只能用非公开接口 | 被 C-1/C-4 禁止 |
| 不用虚拟线缆，用机器上已有的静默物理端点 | 可行（见 §4.1 选项 C），但**同样有「WEN 停止即静音」**，而且会占用用户真实设备 | `MEASURED`（E-R1 用 HDMI 端点完成全部验证） |

**结论**：这不是可以「实现掉」的缺陷，而是 B 方案的**结构性代价**。产品能做的只有三件事：
1. **在用户开启接管前，把这件事明确告知**（不是藏在文档第 8 页）；
2. **提供一键恢复指引**（打开音量合成器 + 图文步骤），并在托盘常驻；
3. **让 WEN 尽量不意外退出**（单实例、崩溃隔离已在 V2-3 做到插件层；主进程仍可能被用户结束）。

---

## 4. 第三部分：虚拟音频设备调查

### 4.1 优先级 A：利用现有设备（本机实测，`E:\Temp\v29\system-audio-audit.json`）

系统：**Windows 11 专业工作站版 22H2，build 22621.3737**，非管理员会话。

| 项 | 实测值 |
|---|---|
| 渲染端点总数（注册表） | **43** |
| **ACTIVE** 渲染端点 | **4** |
| 捕获端点总数 | **33**（5 个 ACTIVE） |
| **虚拟音频端点** | **0**（43 个渲染端点中无任何 VB-Audio / VoiceMeeter / CABLE / VAIO 条目） |

ACTIVE 渲染端点明细：

| 端点 | 设备 | 格式 | 物理是否发声 |
|---|---|---|---|
| `Out 1-2` | MOTU M Series（驱动 4.0.9.6648，`oem31.inf`） | 48 kHz / 24-bit in 32 / 2 ch | 是（用户主输出） |
| `5 - H27T22X` | AMD High Definition Audio（HDMI） | 未读出（端点属性缺 format） | 取决于显示器扬声器 |
| `1 - N50PRO IV` | AMD High Definition Audio（HDMI） | 同上 | 取决于显示器扬声器 |
| `Realtek Digital Output` | Realtek(R) Audio | 同上 | 取决于外接 |

捕获端点（5 个 ACTIVE）：`In 1-2 (MOTU)`、`Loopback`(MOTU)、`Loopback Mix`(MOTU)、`立体声混音`(Realtek)、`外设麦克风`(USB_MIC)。

**虚拟设备取证（重要）**：

| 服务 | 状态 | 驱动文件 | 判定 |
|---|---|---|---|
| `VBAudioVMVAIOMME` | Stopped / Start=3 | `vbaudio_vmvaio64_win10.sys`（**文件不存在**） | VoiceMeeter 残留 |
| `VBAudioVMAUXVAIOMME` | Stopped / Start=3 | `vbaudio_vmauxvaio64_win10.sys`（**不存在**） | 残留 |
| `VBAudio100VMVAIO3MME` | Stopped / Start=3 | `vbaudio_vmvaio364_win10.sys`（**不存在**） | 残留 |
| `VBVoicemeeterVAIOMME` | Stopped / Start=3 | DriverStore 内有 `vbvoicemeetervaio64_win10.sys` | 曾安装，**设备已不在** |
| `VB-Cable` | 键存在但无值 | — | 空壳，**未安装** |
| `VacSvc` | Running / Start=3 | Windows 自带「立体音频组合器服务」 | 与虚拟声卡无关 |

> **判定：本机没有可用虚拟端点。** 残留驱动服务说明这台机器**曾经**装过 VB-Audio 产品（对兼容性是正向证据），但当前**没有任何可路由的虚拟设备**。
> 要利用这些残留，必须「启用设备 / 重新安装设备」——**本阶段明确禁止**，因此优先级 A 的结论是：**无可用现成设备**。

**唯一的零安装替代（选项 C）**：把应用路由到 `5 - H27T22X` 或 `1 - N50PRO IV` 这类**物理上不发声**的 HDMI 端点。E-R1 就是用这种方式完成了全部端点无关性验证。缺点：占用用户真实设备、显示器一旦有声就会漏音、同样存在「WEN 停止即静音」。

### 4.2 优先级 B：成熟第三方方案（对比表）

> 事实来源沿用 `E:\V2Lab\deliverables\12-第三方虚拟音频设备方案调查报告.md`（已按厂商许可原文与 Microsoft 文档核实），本阶段未重新联网核对许可条款（**许可条款会变，采购前必须复核**）。

| 候选 | 维护 | 签名 | Win11 | 许可 / 分发 | 静默安装 | 风险 | 判定 |
|---|---|---|---|---|---|---|---|
| **VB-CABLE（标准版，1 条线）** | 在售、持续更新 | 厂商签名（安装时 Windows 接受） | 需实测 | **Donationware；允许随产品分发并内嵌静默安装**，须署名 + 给用户付费机会；规模分发建议支付显著捐赠（例 500–2000 USD） | **许可明确允许** | 独立驱动；卸载需重启；**未在 22621 实测** | **推荐** |
| VB-CABLE A+B / C+D | 在售 | 同上 | 需实测 | **明确禁止随其他产品分发** | — | 同上 | **不可用**（本项目只需 1 条线） |
| Voicemeeter（Std/Banana/Potato） | 在售 | 同上 | 需实测 | Donationware，Potato 不可分发 | 部分 | **是一整套混音台，与产品定位冲突** | 不采用 |
| Virtual Audio Cable（VAC） | 1998 至今 | 有签名 | 需实测 | 15–50 USD/席位；**再分发条款未确认** | 未确认 | 按席位收费 | 备选（商业采购路线） |
| Synchronous Audio Router（SAR） | 长期未更新 | 预发布**未签名** | 需 `testsigning` | 免费 | — | **要求关 Secure Boot + 依赖 ASIO + 端点只在 DAW 运行时存在** | **否决** |
| VB Hi-Fi Cable + ASIO Bridge | 在售 | 有签名 | 需实测 | 同类 | — | 主打 bit-perfect / ASIO 桥接，本项目不需要 | 不采用 |
| 自研驱动 | — | 需 EV 证书 + Dashboard attestation | — | 自有 | — | 见 §4.3 | 不启动 |

**为什么只要 1 条线**：进程环回自带逐应用隔离（71.9 / 69.1 dB），所以不需要「一个应用一条线缆」。这一点直接决定了可以选**唯一允许随产品分发**的标准版 VB-CABLE。

### 4.3 优先级 C：自研驱动可行性（只评估，不实施）

| 维度 | 结论 |
|---|---|
| 签名 | 内核驱动必须走 **EV 证书 + Microsoft Hardware Dev Center（attestation 或 WHQL）**；`testsigning` 不是发布路径 |
| 安全安装 | 需 `pnputil` / INF + 目录签名；安装失败必须可回退，且**不得影响现有声卡** |
| 安全卸载 | 需处理「设备被占用」「重启后删除」；VB-Audio 自己的卸载也要重启，说明这件事不轻松 |
| 升级 / 回滚 | 需版本化 INF + 驱动包共存策略 |
| 故障恢复 | 蓝屏风险由驱动质量决定，**用户机器上不可接受试错** |
| Windows 更新兼容 | 每次大版本都要回归；ACX 框架是首选起点 |
| 维护成本 | 估计 **6–12 个月**工程 + 每年签名/回归成本；一人团队不现实 |
| 结论 | **不启动。** 第三方标准版已满足核心需求，且许可允许分发。自研只在「必须 OEM 级控制」或「第三方停止维护」时重启评估 |

**框架参考（若将来启动）**：Microsoft `Windows-driver-samples/audio/sysvad`（WDM 示例）或 **ACX**（Windows 11 现代音频驱动框架）。二者都需要自己签名。
**不适用**：APO（Audio Processing Object）——它是**端点级**处理，挂在物理端点链上，**做不到逐应用分轨**。

### 4.4 推荐

**VB-CABLE 标准版（单条线缆）+ Process Loopback**，理由：
1. 只需 1 个虚拟端点（隔离由进程环回提供）；
2. 是唯一「许可明确允许随产品分发、且允许内嵌静默安装」的候选；
3. 不碰 ASIO，不与 Pro Tools 争用；
4. 不改变默认设备（安装本身不改变）。

**备选**：VAC（若 VB-CABLE 的捐赠模式在商务上不可接受）。

---

## 5. 第四部分：MOTU 与专业音频工作流兼容性

### 5.1 本机现状（实测）

| 项 | 值 |
|---|---|
| 声卡 | MOTU M Series，USB `VID_07FD&PID_0008`，驱动 **4.0.9.6648**（`oem31.inf`，`MSeries.USB.NTamd64`） |
| 设备格式 | 48 kHz / 24-bit（32-bit 容器）/ 2 ch |
| 支持格式 | 44.1 / 48 / 88.2 / 96 / 176.4 / 192 kHz，24/32 bit（端点 `{a2a3fff4…},2` 能力表） |
| 共享模式 | 可打开，缓冲 **1056 帧 / 22.0 ms**，minPeriod 3.0 ms，streamLatency 0 |
| **独占模式** | **打不开**（B-04 FAIL：所有独占格式被拒，设备被保护或已占用） |
| ASIO | **`HKLM\SOFTWARE\ASIO` 与 `WOW6432Node\ASIO` 均有 `MOTU M Series`**；`MOTUCoreUACASIO.dll`（x64 677 KB / x86 529 KB） |
| Pro Tools | **12.5.0.395**（Avid） |
| 当前进程 | `audiodg` 1 个；WEN `pid 19364`；**Pro Tools 未运行** |

### 5.2 六问回答

| # | 问题 | 结论 | 证据 |
|---|---|---|---|
| 1 | WEN 是否会独占 MOTU？ | **不会**（且不能——独占模式本机打不开）。设计约束：WEN 只能用 **WASAPI 共享模式** | `MEASURED` B-04 |
| 2 | 是否改变 MOTU 当前默认设备？ | **不会**。B 方案不改默认设备；安装虚拟线缆也不改 | `CODE`（无相关调用）+ 许可文档 |
| 3 | 是否影响 Pro Tools 的 ASIO？ | **不应影响**。ASIO 走 `MOTUCoreUACASIO.dll`，绕开 Windows 音频引擎；WEN 走 WASAPI 共享。**但两者共用同一个 USB 驱动与设备时钟** | `NOT VERIFIED`（Pro Tools 未运行，未做并发实测） |
| 4 | 是否可能出现重复播放 / 回声 / 爆音 / 断音？ | 设计上：路由走线缆后原声不进 MOTU，**不应有双重声音**；爆音/断音取决于缓冲与调度 | `MEASURED`（原型 0 underrun，299 缓冲）+ `NOT VERIFIED`（真实整链） |
| 5 | 是否有时钟漂移与缓冲溢出？ | **这是本方案最大的未解决工程点**。线缆时钟与 MOTU 时钟不同源，长期必然漂移；产品**没有重采样器** | `CODE`（缺失）+ `MEASURED`（分数累加器方案 0 漂移，但未进产品） |
| 6 | 如何确保 WEN 退出后不影响原有工作流？ | **做不到「完全无感」**：被路由到线缆的应用会静音（见 §3.2）。能保证的是：不占用 ASIO、不独占设备、不改默认设备、不改 MOTU/Pro Tools 配置 | 设计约束 |

### 5.3 风险矩阵

| 风险 | 可能性 | 影响 | 缓解 |
|---|---|---|---|
| 采样率冲突（应用 44.1k → 线缆 48k → MOTU 48k） | 高 | 音质/延迟 | 统一到 48 kHz，必要时加异步 SRC |
| 线缆时钟与 MOTU 时钟漂移 | **必然** | 数分钟后缓冲溢出/欠载 | 必须实现漂移补偿（分数累加器 + 周期性丢弃/插入） |
| Pro Tools 与 WEN 同时打开 MOTU | 中 | 共享模式可能被 ASIO 抢占 | 检测到 ASIO 占用时 WEN 停止渲染并提示，**不抢** |
| MOTU 拔出 / 重连 | 中 | 渲染流失效 | 端点失效回调 → 停流 → 重绑 → 恢复（见 §6.3） |
| 虚拟线缆卸载 / 升级 | 低 | 捕获端点消失 | 捕获流 `AUDCLNT_E_DEVICE_INVALIDATED` → 停流 → 提示用户 |

---

## 6. 第五部分：完整音频链路设计

### 6.1 目标链路

```
目标应用
  │  （用户在 Win11 音量合成器里选 CABLE Input）
  ▼
CABLE Input（虚拟渲染端点，48 kHz / 24-bit / 2 ch）
  │  驱动内部把数据交给 CABLE Output
  ▼
[WEN 捕获]  Process Loopback (pid = 目标应用)   ← 不经过端点，抓应用渲染流
  │  float32 / 48 kHz / 2 ch / 1024 帧块
  ▼
[WEN DSP]   MixGraph: 每轨 PluginChain → 求和 → Master 链
  │  float32 / 48 kHz / 2 ch
  ▼
[WEN 渲染]  WASAPI 共享模式 → Out 1-2 (MOTU M Series)
  │  48 kHz / 24-bit(32 容器) / 2 ch
  ▼
MOTU DAC → 用户听到处理后的声音

（原声路径已被切断：应用只往 CABLE 送，MOTU 上不再有它的流）
```

### 6.2 节点规格（输入 / 输出 / 所有权 / 缓冲 / 时钟 / 错误）

| 节点 | 输入 | 输出 | 数据所有权 | 缓冲 | 时钟 | 错误处理 |
|---|---|---|---|---|---|---|
| 应用 → CABLE | 应用自己的格式（任意） | 线缆端点格式 | 应用 / Windows | Windows 决定 | **线缆时钟** | 应用退出 → 流结束 |
| CABLE → 捕获 | 线缆内部 | float32 48k 2ch | `IAudioCaptureClient` 包 | 1056 帧（22 ms） | 线缆时钟 | `DEVICE_INVALIDATED` → 停流重绑 |
| 捕获 → DSP | 1024 帧块 | 1024 帧块 | WEN（`MixGraph._scratch` / `_bus`） | 2 块固定 | 线缆时钟（**需要重采样到渲染时钟**） | 块边界应用控制面变更 |
| DSP → 渲染 | 1024 帧块 | 1056 帧包 | WEN（`_bus`） | 渲染缓冲 1056 帧 | **MOTU 时钟** | `AUDCLNT_E_DEVICE_INVALIDATED` → 停流 |
| 渲染 → MOTU | float32 | 24-bit 打包 | `IAudioRenderClient` | 1056 帧 | MOTU 时钟 | 设备拔出 → 停止并提示 |

**时钟域冲突（必须显式处理）**：捕获侧跟线缆时钟，渲染侧跟 MOTU 时钟。两者标称同为 48 kHz，但实际频率差几十 ppm 就会累积。设计要求：

- 用 `IAudioClient.GetDevicePosition` + `GetQPCPosition` 各建一条时间线（原型 `B-12` 已验证这两个面可用）；
- 用**分数位置累加器**做重采样游标（原型 `E-K02`：整数舍入 1 小时漂 **−86 484 样本 ≈ 1.83 s**，分数累加器 **0**）；
- 漂移超过 1 个块时做一次丢弃/插入，并计入延迟预算；
- 重采样质量：32 taps 达 **90.7 dB** 阻带抑制（`E-K01`）。

### 6.3 九种场景

| # | 场景 | 行为 | 用户可见 |
|---|---|---|---|
| 1 | **单应用接入** | 用户在音量合成器把 A 应用指到 CABLE → WEN 检测到「默认端点之外出现了我们的线缆」→ 提示「可以接管」→ 用户点「接入」→ 开捕获 + 渲染 | 应用行出现「已接管」标记 |
| 2 | **多应用接入** | 每个应用一条捕获流、一条 `DspTrack`（key = `app:<pid>`）；线缆端点是共享的，但进程环回按 pid 分离 | 每应用一行，独立插件链 |
| 3 | **应用退出** | 捕获流收到 `AUDCLNT_E_DEVICE_INVALIDATED` / 连续静音 + 进程消失 → 释放该轨 → **保留链与插件（不删）** → 标记「已离开」 | 行变灰，链还在（重启应用即恢复） |
| 4 | **WEN 正常退出** | 停捕获 → 停渲染 → 释放设备 → **提示「以下应用仍在虚拟线缆上，可能没有声音」+ 恢复步骤** | 退出对话框列出受影响的 3 个应用 |
| 5 | **WEN 崩溃** | 无法自救。设计补偿：下次启动时**扫描音量合成器的逐应用路由**（可读？见下）→ 发现「路由到线缆但 WEN 未运行」的应用 → 首页横幅提示恢复 | 启动横幅 |
| 6 | **虚拟设备断开** | 捕获流失效 → 停流 → 保留链 → 顶部状态条「虚拟线缆不可用」→ 每 5 s 重试绑定（**仅在该轨已启用时**，不后台常驻） | 状态条 + 托盘提示 |
| 7 | **MOTU 断开** | 渲染流失效 → 停渲染 → **继续捕获但不渲染**（否则数据丢在黑洞里）→ 提示「输出设备已断开」；重连后从下一个块边界恢复 | 状态条 + 托盘 |
| 8 | **系统重启** | 自启（若用户开启）→ 恢复链与插件 → 逐应用路由由 Windows 保持 → 自动重新接管上次的轨 | 托盘「已恢复 2 条链」 |
| 9 | **音频设备切换** | 用户改了默认设备 → **WEN 不跟随**（渲染目标是显式选定的 MOTU，不是「默认设备」）；若用户把 MOTU 拔了，见场景 7 | 设置页显示「输出：Out 1-2 (MOTU M Series)」 |

> **场景 5 的一个诚实限制**：Windows 没有公开 API 读「某应用的逐应用路由」。WEN 只能读**会话所在端点**（`IAudioSessionControl2` 的会话属于哪个 endpoint），这已足够判断「这个应用现在是否在 CABLE 上」——但**无法替用户改回去**。

### 6.4 失效与恢复（本阶段最需要产品化的部分）

| 失效 | 用户听到 | WEN 能做什么 | WEN 不能做什么 |
|---|---|---|---|
| WEN 未启动，应用已在 CABLE | **无声** | 启动时检测并提示；托盘「一键打开音量合成器」 | 自动改路由 |
| WEN 崩溃 | **无声** | 下次启动提示；崩溃转储 | 崩溃瞬间自救 |
| 线缆被卸载 | 无声（端点消失，应用回落到默认设备？） | 提示重装 | 阻止卸载 |
| MOTU 拔出 | 无声 | 提示 + 自动恢复 | 换成别的设备（用户没授权） |
| 插件崩溃 | 该轨静音，其余继续（V2-3 已实现） | 标记故障、可移除 | 自动替换插件 |

**结论**：**「WEN 不在时用户不能没有声音」这个目标，在 B 方案 + 禁用非公开接口的前提下，只能靠「事前告知 + 一键指引」达成，不能靠代码自动达成。** 这是本报告最需要用户知情的结论。

---

## 7. 第六部分：测试计划（12 项，可复现）

> **状态说明**：本阶段**未执行**任何一项需要安装线缆或改用户路由的测试（施工单第十节禁止）。下表「当前状态」列如实标注已有证据。
> 执行前提：**一份书面授权**（安装 VB-CABLE 标准版 + 允许在测试应用上改路由 + 允许把 MOTU 作为渲染输出）。

| # | 测试项 | 验收目标 | 环境 | 步骤 | 判定 | 当前状态 |
|---|---|---|---|---|---|---|
| T-01 | 应用路由 | 指定应用进入指定虚拟端点 | Win11 22621 + VB-CABLE | 音量合成器把测试音调进程指向 `CABLE Input`；读该进程会话的 endpoint | 会话 endpoint == CABLE | `BLOCKED`（需装线缆） |
| T-02 | 原声隔离 | MOTU 上不再有该应用声音 | 同上 | 音调 → CABLE；同时捕获 MOTU 端点环回；Goertzel 测 440 Hz | 440 Hz 能量 ≤ 静音基线 +3 dB | `MEASURED`（类比：音调→HDMI，**−55.16 dB vs 基线 −55.28 dB**） |
| T-03 | 音频捕获 | WEN 正确捕获目标应用 | 同上 | 进程环回抓 pid；比 RMS 与峰值 | rms ≥ 0.9 × 期望（0.1768） | `MEASURED`（原型：rms 0.173610 / peak 0.25） |
| T-04 | DSP | 音频确实经过 DSP | 同上 | 链上插一个 −6 dB 增益；测输出 RMS | 输出 = 输入 × 0.5 ± 1% | `MODEL`（V2-2/V2-5 用例） |
| T-05 | 插件链 | 插件实际改变输出 | 同上 | 挂真实 VST3 增益插件，参数 0.5 | 输出幅度 = 输入 × 0.5 | `MODEL` + `MEASURED`（跨进程真实音频，误差 2.98E-008） |
| T-06 | 物理输出 | 处理后的声音从 MOTU 播放 | 同上 | 渲染到 MOTU 共享模式；MOTU 端点环回取回；测 440 Hz | 440 Hz 存在且幅度 = 处理后值 | `MEASURED`（原型 C-01：143 520 帧 / 299 缓冲 / 0 underrun） |
| T-07 | 重复声音 | 不存在原声 + 处理声双重播放 | 同上 | 同 T-02 + T-06 同时测 | MOTU 上只有一个 440 Hz 源，无拍频 | `MEASURED`（类比，同 T-02） |
| T-08 | 多应用 | 应用之间相互隔离 | 同上 | A→440 Hz，B→1800 Hz，都指向 CABLE；分别捕获 | 互串 ≥ 60 dB | `MEASURED`（**71.9 / 69.1 dB**） |
| T-09 | 延迟 | 测量并报告端到端延迟 | 同上 | 脉冲法：渲染写入 QPC → 捕获观测 QPC；N=20 取中位数 | 报告实测值（含缓冲/驱动/模拟段） | `PARTIAL`（组件预算 **44.67 ms**；真实脉冲测量 **NOT VERIFIED**） |
| T-10 | 稳定性 | 2 小时无爆音/断音/卡死 | 同上 | 连续播放音乐 2 h，记录 underrun、CPU、内存、句柄 | 0 underrun、内存增长 < 1 MB | `NOT VERIFIED` |
| T-11 | 退出恢复 | 关闭 WEN 后能恢复正常播放 | 同上 | 退出 WEN → 应用静音 → 按指引改回 MOTU → 有声 | 3 分钟内恢复 | `NOT VERIFIED` |
| T-12 | 热插拔 | 设备断开/重连后恢复 | 同上 | 拔 MOTU → 观察 → 插回 → 观察 | 断开时提示且不崩；插回后 5 s 内恢复 | `NOT VERIFIED` |

**每一项必须留档**：环境（OS build / 驱动版本 / 端点 ID）、步骤、原始数据（JSON）、判定依据、截图或日志。**不允许把 `NOT VERIFIED` 写成 PASS。**

---

## 8. 第七部分：产品交互建议（仅设计，本阶段不改 UI）

原则不变：**Control Plane 优先、低功耗、用户主动控制**。不得在后台持续做环回捕获或音频处理，除非用户显式启用。

| # | 需求 | 建议设计 |
|---|---|---|
| 1 | 选择需要接入 WEN 的应用 | 应用行右侧「接入」开关。点击前弹出**一次性**说明：「这个应用的声音将改由 WEN 输出；WEN 关闭时它会没有声音，恢复方法：音量合成器 → 输出设备 → 改回 MOTU」 |
| 2 | 查看当前应用输出设备 | 应用行显示端点友好名（`Out 1-2 (MOTU M Series)` / `CABLE Input`）。数据来自会话所属端点，只读 |
| 3 | 查看是否已进入 WEN 音频链路 | 三态徽标：`未接入` / `已接入（处理中）` / `已接入（WEN 未运行）`。第三态用**橙色**，文案「应用已指向虚拟线缆，但 WEN 未处理」 |
| 4 | 查看当前物理输出设备 | 面板底部固定一行「输出：Out 1-2 (MOTU M Series)」，与主音量区一致 |
| 5 | 查看连接状态 | 顶部状态条：虚拟线缆 `可用/缺失`、MOTU `已连接/已断开`、引擎 `Active/Tail/Standby`（沿用五态） |
| 6 | 一键查看音量合成器配置说明 | 托盘与面板各一个入口：`打开音量合成器`（`ms-settings:sound`）+ 三步图文。**不自动改任何设置** |
| 7 | WEN 关闭/异常时恢复路由 | 退出时若仍有已接管应用：对话框列出应用名 + 「打开音量合成器」按钮 + 「不再提醒」。启动时若检测到「应用在 CABLE 上但无捕获」，顶部橙色横幅 |

**反例（不要做）**：
- ❌ 后台轮询 `EnumAudioEndpoints` 检测线缆（违反低功耗）。改为端点通知回调（`IMMNotificationClient` 已在 V1 实现）。
- ❌ 自动把应用路由到线缆（做不到，也不该做）。
- ❌ 静默接管（用户不知道声音去了哪里）。
- ❌ 用「静音原会话」冒充接管（实测会杀死捕获）。

---

## 9. 第八部分：风险与阻塞项

### 9.1 BLOCKED（需用户授权或外部条件）

| ID | 项 | 为什么阻塞 | 需要什么 |
|---|---|---|---|
| B-01 | 虚拟线缆安装与端点可见性 | 施工单禁止本阶段安装任何设备 | 单独授权 + 建议在**隔离测试机**或明确同意后在本机安装 VB-CABLE |
| B-02 | 逐应用路由的真实端到端（T-01/T-02/T-07/T-11） | 需要改用户应用路由 | 授权在一个**测试应用**（如 WEN 自带的音调夹具）上改路由，不碰用户日常应用 |
| B-03 | Pro Tools 与 WEN 并发占用 MOTU | Pro Tools 未运行，启动它会改用户工作环境 | 用户手动启动 Pro Tools 并播放，或授权我们启动 |
| B-04 | 2 小时稳定性（T-10） | 需要长时间占用设备与前台会话 | 用户在场时段授权 |
| B-05 | 真实端到端延迟（T-09） | 需装线缆后做脉冲测量 | 同 B-01 |
| B-06 | 重启后路由保持（问题 9） | 需装线缆并重启 | 同 B-01 |
| B-07 | 1.0.0 真实降级（U-38） | 会覆盖运行中的用户安装 | 用户确认停机窗口 |

### 9.2 NOT VERIFIED（可做但没做，如实列出）

| ID | 项 | 说明 |
|---|---|---|
| N-01 | 产品内捕获→DSP→渲染整链 | 三段分别验证过，从未组装 |
| N-02 | 线缆时钟与 MOTU 时钟漂移 | 产品无重采样器；设计已验证，代码不存在 |
| N-03 | 多采样率（44.1k 应用 → 48k 线缆） | 未测 |
| N-04 | 独占模式被拒的根因（设备保护 vs 被占用） | B-04 只报「都被拒」 |
| N-05 | 虚拟线缆卸载后应用的回落行为 | 未测 |
| N-06 | 崩溃后重启的自动恢复 | 未实现 |
| N-07 | 3 个以上应用同时接管的 CPU 占用 | 原型单应用 |

### 9.3 需要用户裁决的事

| # | 事项 | 选项 |
|---|---|---|
| D-1 | 是否授权安装 VB-CABLE 标准版（本机或隔离机） | 是（本机）/ 是（隔离机）/ 否，改用 VAC / 否，暂不做 |
| D-2 | 是否接受「WEN 停止 ⇒ 已接管应用静音，需手动恢复」这个结构性代价 | 接受（配指引）/ 不接受（则 B 方案不成立，需重新设计） |
| D-3 | F-10：V2.0 是否包含多轨（仍未拍板） | 包含 / 不含 |

---

## 10. 第九部分：最终交付报告（A–H）

### A. 当前真实状态

**已经实现并真实运行的**（Control Plane）：
应用发现与图标、逐应用音量/静音、端点音量/静音、托盘、Compact/Full 面板、应用级快照、默认设备安全行为、Platform 适配（可缺省）、安装/卸载/版本/校验和。

**已经实现但从未接真实音频的**（Data Plane 的零件）：
`MixGraph`（多轨 + Master）、`DspEngine`（五态、尾音、旁路、休眠）、`PluginChain`（增删改序 + PDC）、`VST3 宿主`（进程内 + 进程隔离）、`LatencyCompensator`、`Snapshot` 的插件链部分、插件机架 UI。

**完全没有实现的**（Data Plane 的骨架）：
应用音频捕获、音频渲染、捕获与渲染之间的时钟/重采样、虚拟设备接入、失效恢复。

**一句话**：**WEN 现在是一台装配完整、零件齐全、但还没有接上水管和出水口的机器。** 288 个测试全部通过，没有一例能证明「应用的声音经过 WEN 后被听到」。

### B. B 方案可行性

**可行，但有结构性代价。**

- 逐应用路由：**Microsoft 官方支持文档明写可行**（`DOCUMENTED`）。
- 路由后仍可被进程环回捕获：**Microsoft 官方示例文档明写「不绑定具体端点」**（`DOCUMENTED`），本机以 HDMI 端点做同机制实测通过（`MEASURED`，40.7 dB 抑制）。
- 原声不再进 MOTU：**`MEASURED`**（−55.16 dB vs 静音基线 −55.28 dB）。
- 多应用隔离：**`MEASURED`**（71.9 / 69.1 dB）。
- **代价**：WEN 不在时，被接管应用静音，且 WEN 无权自动恢复。**这是 B 方案的固有属性，不是实现缺陷。**

### C. 虚拟音频设备候选比较

| 候选 | 兼容性 | 许可 / 分发 | 风险 | 推荐 |
|---|---|---|---|---|
| **VB-CABLE 标准版** | Win10/11 在售；本机未实测 | **允许随产品分发 + 内嵌静默安装**（须署名 + 捐赠机会） | 独立驱动；卸载需重启 | **首选** |
| VB-CABLE A+B / C+D | 同上 | **禁止随产品分发** | — | 不用（只需 1 条线） |
| Voicemeeter | 同上 | 附条件 | 与产品定位冲突（整套混音台） | 不用 |
| VAC | 同上 | 再分发未确认；按席位收费 | 成本 | 备选 |
| SAR | 需关 Secure Boot、依赖 ASIO | 免费 | **与用户禁令直接冲突** | **否决** |
| 自研 | — | 自有 | EV 签名 + 6–12 个月 + 蓝屏风险 | **不启动** |
| 零安装（复用静默物理端点） | 本机已验证 | 无 | 占用真实设备；同样「WEN 停即静音」 | 降级路径 |

### D. MOTU / Pro Tools 兼容性

**已验证**：MOTU 共享模式可开（22 ms 缓冲 / minPeriod 3 ms）；**独占模式打不开**；ASIO 已注册（x64/x86）；Pro Tools 12.5 已安装；WEN 当前不占用任何音频流。

**尚未验证**：Pro Tools 与 WEN 并发；采样率切换；热插拔；长时间共存。

**存在风险**：① 时钟漂移（无重采样器）；② 共享模式被 ASIO 抢占；③ 采样率冲突。

### E. 推荐实施方案

**VB-CABLE 标准版（单线）+ Process Loopback + WASAPI 共享渲染到 MOTU，且 WEN 永不使用独占模式、永不修改默认设备。**

最小风险的三条硬约束：
1. **渲染只走共享模式**（独占在本机根本打不开，也不该抢）。
2. **不跟随默认设备**——渲染目标是用户显式选定的端点，避免「用户切默认设备导致 WEN 抢走声音」。
3. **接管前必须告知失效模式**，并提供一键恢复指引。

### F. 后续施工拆分（仅建议，本阶段不实施）

| 阶段 | 内容 | 出口条件 |
|---|---|---|
| **V2-10 数据通路骨架** | `Core/Routing/`：捕获源 + 渲染汇 + 环形缓冲，把 `MixGraph` 接在中间；**先不接插件** | 一段真实应用音频走完 捕获→DSP→MOTU，有脉冲延迟数据 |
| **V2-11 设备与会话管理** | 端点枚举（渲染/捕获）、端点失效回调、逐应用捕获绑定、应用退出 | 拔插设备不崩；应用退出不留残轨 |
| **V2-12 时钟与漂移** | `devicePosition`/`qpcPosition` 时间线、分数累加器、异步 SRC、漂移补偿 | 2 小时 0 underrun、0 溢出 |
| **V2-13 插件接入音频路径** | `PluginChain` 挂到真实轨；五态在真实流上生效；尾音不截断 | 真实 VST3 改变真实声音；休眠/唤醒正确 |
| **V2-14 恢复与守护** | 启动检测、退出提示、崩溃恢复指引、状态条 | T-11/T-12 PASS |
| **V2-15 发布** | 线缆集成（许可流程）、安装器扩展、签名、文档 | 端到端 12 项全 PASS |

### G. 风险与阻塞项

见 §9。要点：
- **7 项 BLOCKED**，全部需要用户授权（安装线缆 / 改测试应用路由 / 启动 Pro Tools / 长时占用 / 重启 / 降级）。
- **7 项 NOT VERIFIED**，其中 **N-01（整链未组装）** 与 **N-02（无重采样器）** 是产品级缺口，不是测试缺口。
- **3 项待裁决**（D-1 装不装线缆、D-2 接不接受静音代价、D-3 多轨是否进 V2.0）。

### H. 最终裁决建议

> **需要补充调查。**

理由（三条，按重要性）：
1. **B 方案的技术前提全部成立**（文档 + 实测），但**没有任何一项是在真实虚拟线缆上验证的**。当前所有「隔离 40.7 dB / 71.9 dB」的证据都来自「把音调送到 HDMI 端点」这一同机制替代，**不能等同于线缆**。
2. **产品内没有音频数据通路**，捕获/渲染/时钟三块要么在原型里、要么不存在。**这决定了 V2-10 的工作量远大于「接线」**。
3. **B 方案的失效模式需要用户明确接受**（WEN 停 ⇒ 应用静音，无法自动恢复）。这是产品决策，不是工程决策。

**不建议现在进入 V2-10**：在用户对 D-1/D-2 给出答复之前开工，会重复 V2-2 的返工（先写、后发现前提不成立）。

---

## 11. 附录

### A. 证据文件

| 文件 | 内容 | 本阶段产生 |
|---|---|---|
| `E:\Temp\v29\system-audio-audit.json` | 43 渲染 / 33 捕获端点、状态、格式、驱动、服务、ASIO、已装应用、进程 | ✅ 新增 |
| `E:\Temp\v29\audit-endpoints.ps1` | 上述审计的只读脚本（可复现） | ✅ 新增 |
| `E:\V2Lab\out\B-audio-access.json` | 端点枚举、共享/独占、系统环回、逐进程环回、DSP 闭环 | 引用 |
| `E:\V2Lab\out\B-takeover.json` | 静音杀死捕获（1.75E-1 → 0） | 引用 |
| `E:\V2Lab\out\E-R1-endpoint-independence.json` | 端点无关性、40.7 dB 抑制、71.9/69.1 dB 隔离 | 引用 |
| `E:\V2Lab\out\E-clock-latency.json` | SRC 90.7 dB、分数累加器 0 漂移、PDC、44.67 ms 预算 | 引用 |
| `E:\V2Lab\out\C-dsp-cost.json` | 32 阶段 108× 实时 | 引用 |
| `E:\V2Lab\out\S0-virtual-driver-forensics.json` | 虚拟驱动残留取证 | 引用 |
| `E:\Temp\wenbusverify\v2s8\verify-report.json` | 288 例全量结果 | 引用 |

### B. 系统快照（2026-10-17，非管理员会话）

```
OS      : Windows 11 专业工作站版 22H2, 10.0.22621, UBR 3737
Host    : WEN / WEN\W E N / elevated=false / PowerShell 5.1.22621.3672
默认渲染 : Out 1-2 (MOTU M Series)  {0.0.0.00000000}.{b341d327-5dc3-49b9-916b-4876fb099405}
ACTIVE 渲染 (4): MOTU Out 1-2 / 5 - H27T22X / 1 - N50PRO IV / Realtek Digital Output
ACTIVE 捕获 (5): In 1-2 / Loopback / Loopback Mix / 立体声混音 / 外设麦克风
虚拟端点 : 0
ASIO    : MOTU M Series (native + wow64)
已装    : Pro Tools 12.5.0.395, MOTU M Series 4.0.9.6648, WEN Audio Bus 1.0.0
进程    : audiodg pid 9628, WENAudioBus pid 19364（全程未动）
```

### C. 文件变更与 Git 状态

**本阶段对仓库的变更：新增本报告一份 + `docs/Stage Records.md` 追加一段 V2-9 记录。无产品代码修改。**

```
$ git status --short
 M "docs/Stage Records.md"
?? docs/V2/V2-9-Virtual-Audio-Device-Audit.md
```

**未触碰**：`src/`、`tools/`、`packaging/`、`docs/Product Constitution*.md`、`E:\V2Lab\`、`E:\WorkBuddy Ai\`、`E:\WEN Audio Bus Data\`、其他仓库。
**未暂存任何 `src/` 或 `tools/` 文件**（本阶段没有产生）。

### D. 本阶段产生的临时文件（可清理）

```
E:\Temp\v29\audit-endpoints.ps1
E:\Temp\v29\system-audio-audit.json
```

两者均为只读审计产物，保留作为证据；如需清理，删除整个 `E:\Temp\v29\` 即可，**不影响任何用户文件**。

---

**本阶段到此结束。未进入 V2-10，未安装任何设备，未修改任何路由与默认设备，等待审阅与明确授权。**
