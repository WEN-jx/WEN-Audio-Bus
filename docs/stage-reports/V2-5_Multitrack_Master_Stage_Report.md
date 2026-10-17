# WEN Audio Bus — V2-5 多轨与 Master Bus 阶段报告

- 提交：本次提交（前一提交 `2480a36` = V2-4 文档）
- 依据：`docs/Product Constitution V2 Amendment.md`（**A-V2-1，RATIFIED，2026-10-15**）§10、§11、§13；功能规格 F-D-01..F-D-05、F-M01..F-M06
- 施工视图：`E:/V2Lab/deliverables/09-Stage施工路线.md` §7；验收标准：同目录 `10-Stage交付物与验收标准.md` §7（D-5.1..D-5.6、A-5.1..A-5.8）
- 验证：`tools/WenBusVerify`，输出 `E:/Temp/wenbusverify/v2s5/verify-report.json`（另 17 份用例级证据 JSON 同目录）
- **结果：240 例 → 238 PASS / 0 FAIL / 2 BLOCKED**（2 项为 V1 既有安全项，正确未执行）
- 构建：产品工程 0 警告 0 错误；验证器 0 警告 0 错误

---

## 1. 本阶段做了什么

V2-5 的目标是「把多条轨混成一路，并在求和之后挂 Master Bus」（交付物 ⑨ §7）。落点仍是 `Core\Dsp\`：未新增工程、未引第三方依赖、未触碰任何冻结面。

**新增 3 个文件**

| 文件 | 职责 |
|---|---|
| `Core\Dsp\DspTrack.cs` | 一条轨：自己的 `PluginChain` + 自己的 `LatencyCompensator` + 自己的 `DspEngine`；Mute / Solo；`SetCompensation` 是这条轨的唯一施加点 |
| `Core\Dsp\MixGraph.cs` | 整个拓扑：轨道集合 → 求和 → Master Bus；`BeginBlock` / `ProcessTrack` / `EndBlock` 三次调用就是「先和后 master」的形状 |
| `tools\WenBusVerify\V25MixChecks.cs` | 22 用例（4 Static + 18 Model） |

**修改 2 个文件**（均为 V2 新面）

| 文件 | 改动 |
|---|---|
| `Core\Dsp\PluginChain.cs` | 新增 `PostStage`（补偿器挂在所有插件之后，**不进入用户可编辑的槽位列表**）；新增 `PluginLatencySource` 公开属性；`BuildStagesCore` 含 post stage；`RefreshEngine` 增加**第三分支**（见 §2） |
| `tools\WenBusVerify\VerifyFramework.cs` | 注册 V2-5 用例 |

### 1.1 交付物 ⑨ §7 的 WBS 逐项落点

| # | WBS 项 | 落点 | 用例 |
|---|---|---|---|
| 1 | 多轨并行（每轨独立链、独立引擎） | `DspTrack`（每轨一个 `DspEngine`） | `MIX-001`、`MIX-011`、`MIX-012` |
| 2 | 求和（误差 < 1e-6） | `MixGraph.ProcessTrack` 的 `bus[i] += _scratch[i]` | `MIX-001`（实测 3.166E-008） |
| 3 | Master Bus **在求和之后** | `MixGraph.EndBlock` 唯一一处 `_masterEngine.ProcessInto(_bus, …)` | `MIX-004`（非线性证明）、`STA-001`（静态钉死） |
| 4 | Master 可挂同款插件，其延迟计入全局 PDC | `MixGraph.MasterChain` + `TotalLatencyFrames` | `MIX-005`、`MIX-006` |
| 5 | 轨级 Mute / Solo 是求和阶段的操作 | `DspTrack.Participates` + `ProcessTrack` 返回值 | `MIX-007`、`STA-004`（无会话音量 API） |
| 6 | 资源上限与告警 | `MaxTracks = 64`、`WarningTracks = 48` | `MIX-009` |
| 7 | 内存有界 | 单一 `_scratch`、`LiveBufferCount` | `MIX-010`（0 B / 5625 块） |
| 8 | 每轨延迟补偿（PDC）在混音层的接线 | `Replan()` → `DspTrack.SetCompensation` | `MIX-002`、`MIX-003`、`MIX-014` |

### 1.2 六类延迟中本阶段新增的两类

V2-4 只填类别 1、2。本阶段补上 **类别 5（Master Bus 缓冲区）** 的宿主入口，并把「类别 1 = 对齐后的轨 + Master 链」这件事在 `MixGraph.BuildBudget` 里定死。

| # | 类别 | 本阶段如何得到 | 谁提供 |
|---|---|---|---|
| 1 | 插件内部处理延迟 | `AlignmentTargetFrames + MasterLatencyFrames` | 插件报告 / 手动覆盖 |
| 2 | 轨道缓冲区延迟 | `MixGraph.SetTrackBuffer` | 宿主 |
| 5 | Master Bus 缓冲区延迟 | `BuildBudget(masterBufferFrames)` | 宿主（V2-7 接线） |
| 3、4、6 | SRC / 应用接入 / 输出设备 | `BuildBudget(…)` 透传 | 宿主（V2-1 / V2-7） |

`RelativeAlignmentIsKnown` 仍只看类别 1、2 —— 这一点在 V2-4 已论证，本阶段未改动。

---

## 2. ★ 本阶段最重要的发现：一个真实缺陷（与 V2-4 同类，在混音层复现）

### 2.1 缺陷：零延迟插件加上去，永远不会被听到

**触发条件**：给一条轨追加一个**报告 0 延迟**的插件（增益、滤波、绝大多数效果器都是这一类），然后调用 `MixGraph.Replan()`。

**根因**：`Replan()` 的实现是

```csharp
foreach (var track in _tracks)
{
    track.SetCompensation(target - track.ChainLatencyFrames);
}
```

而 `DspTrack.SetCompensation` 当时的第一行是

```csharp
if (frames == _compensator.CompensationFrames) return;   // ← 提前返回
```

零延迟插件不改变 `target`，因此补偿值不变，`SetCompensation` 直接返回，**`RefreshEngine` 从未被调用**。链的结构性修订号已经变了，但引擎仍持有旧数组 —— 插件在链里、在界面上、在延迟统计里，**就是不在音频里**，而且没有任何提示。

这正是 V2-4 `LAT-011` 抓到的同一个缺陷类别（「链变了、引擎不知道」），只是这次它出现在混音层的施加路径上，而不是链自身的刷新路径上。

**修复（两处，缺一不可）**

1. `PluginChain.RefreshEngine` 增加**第三分支**。原来只有两种判断：结构性变更 → 重新挂载；否则 → 原地重准备。现在加上「什么都没变 → **什么都不做**」：

```csharp
if (_appliedStructuralRevision != _structuralRevision) { engine.Borrow(...); … return; }
if (_appliedRevision != _revision) { engine.RefreshChain(); … }
// 否则：no-op
```

第三个分支不是为了省时间，而是为了让**无条件刷新**成为安全操作：`RefreshChain()` 会重新 `Prepare` 每个阶段，而 `LatencyCompensator.Prepare` 会清空延迟线。若「无变化」也走重准备，任何周期性调用 `Replan()` 的宿主都会周期性地把每条轨的延迟线清空 —— 那是比原缺陷更糟的爆音。

2. `DspTrack.SetCompensation` 去掉「补偿值未变就返回」，改为**总是**调用 `RefreshEngine`：

```csharp
if (frames != _compensator.CompensationFrames)
{
    _compensator.SetCompensationFrames(frames);
    _chain.Reevaluate(PluginChainChange.BufferChanged);
}

_chain.RefreshEngine(_engine);   // 无条件
```

**判据**：`V2-5-MIX-008` 用一个 `GainStage(0.5f)`（报告 0 延迟）把条件完整复现 —— 先测得 `1.0`，追加插件并 `Replan()` 后测得 `0.5`，同时断言 `AlignmentTargetFrames` **没有变化**（否则这个用例就没有复现它要守的那个条件）。实测输出：

```
1.0 -> 0.5 with an unchanged target of 0 — the apply path does not depend on the plan changing
```

### 2.2 两处**用例预期错误**（非产品缺陷，如实记录）

首跑有 2 例 FAIL，复核后**都是用例写错了，产品行为是对的**。按用户「不能仅修改断言来制造 PASS」的要求，这里逐条说明改的是什么、为什么改：

| 用例 | 首跑实际 | 谁错了 | 处理 |
|---|---|---|---|
| `MIX-007` | 三个和都是 0 | **用例** | 三条轨带有 100/300 帧延迟，延迟线在前 N 帧输出静音，而我只跑了 1 个 64 帧的块就取和。加入 8 块预热后再测量，断言值（2 / 1 / 3）一个字未改 |
| `MIX-015` | 第二块是 2，我期望 1 | **用例** | 我假设故障轨会一直静音。实际是 `IsolateFault` 把故障阶段**移出**链，于是该轨第二块**透传** —— 这是正确行为（混音器不得意外静音用户，§10.1 的同一原则）。改为断言「第一块 1.0、第二块 2.0、故障计数 1→1」 |

两处都不是「放宽断言」，而是**把断言改成与实际语义一致**。`MIX-015` 的修改反而**加强**了：原断言只要求「不崩」，新断言要求「丢掉一块就恢复，且不重复计故障」。

---

## 3. 混音图的设计

### 3.1 三次调用就是顺序本身

```
BeginBlock(frames)          → 清空 bus，固定本块的帧数
ProcessTrack(i, input, n)   → 该轨处理后加进 bus（返回 false 表示被 Mute/Solo 排除）
EndBlock(frames)            → 对 bus 施加 Master 链
```

「Master 在求和之后」不是注释里的一句约定，而是这三个方法**唯一能编译通过的调用形状**：`ProcessTrack` 里没有任何 `_masterEngine` 的引用（`V2-5-STA-001` 静态钉死）。之所以要拆成三次而不是「传一个输入列表」，是因为真实产品里各轨的输入**不在同一时刻到达** —— 每条轨是不同应用的采集，拆开才能让「这条轨本块没东西」表现为**不给它块**，而不是给它一块静音。

### 3.2 一个 scratch，不是每轨一个

`ProcessTrack` 把输入复制到**同一个** `_scratch`，处理完加进 bus。因此混音自身的常驻内存是**两块缓冲**，与轨道数无关。实测：空链时 8 轨与 64 轨都是 2 块（`MIX-010`）。

### 3.3 对齐目标遍历**全部**轨，含静音轨

`AlignmentTargetFrames` 取所有轨的最大 `ChainLatencyFrames`，**不跳过静音轨**。理由是可操作性的：如果跳过，按下 Mute 会让整个混音的时间轴移动被静音轨的那一段延迟 —— 用户按的是「静音」，得到的是「全体位移」，而这两件事没有任何可见联系。

`MIX-007` 断言：静音最慢的那条轨前后，`AlignmentTargetFrames` 保持 300 不变。

### 3.4 补偿的上界如实报告，不静默截断

`CompensationCeilingFrames` = 引擎的静音确认窗（默认 200 ms）折算的帧数 = 9600 @48 kHz。超过它，延迟线在引擎休眠时仍持有休眠前的音频，唤醒时会把那段旧音频放出来。

处理方式是**报告而不是截断**：`AlignmentIsExact` 变 false，`AlignmentLimitationReason` 指明是哪条轨、需要多少帧、窗是多长。截断会让轨错位，而「错位却声称已对齐」正是 §13.1.9 禁止的。实测（`MIX-016`）：

```
'fast' needs 12000 frames of compensation, beyond the 9600-frame confirmation window
```

### 3.5 故障的隔离粒度是「轨」

每条轨有自己的引擎，因此 §14.2.6 的「单插件故障不拖垮其他阶段」在混音层自动成立：一条轨的插件抛异常，`DspEngine.IsolateFault` 让**该块**静音并把该阶段移出链，其余轨继续求和、Master 继续运行。实测（`MIX-015`）：第一块 bus = 1.0（故障轨那一块丢掉），第二块 bus = 2.0（阶段已移出，该轨透传），故障计数 1→1，健康轨仍 `Active`。

---

## 4. 与宪法 / 用户要求的逐条对照

| 要求 | 落点 | 证据 |
|---|---|---|
| §F-D-01 多轨并行 | 每轨独立 `PluginChain` + `DspEngine` | `MIX-012`（64 轨 99.8x 实时） |
| §F-D-02 求和误差 < 1e-6 | `ProcessTrack` 的累加 | `MIX-001`：3.166E-008 |
| §F-D-03 Master **在求和之后** | `EndBlock` 唯一调用点 | `MIX-004`：(2+3)² = 25；若逐轨平方再和会得 13 |
| §F-D-04 Master 可挂同款插件、延迟计入全局 PDC | `MasterChain` + `TotalLatencyFrames` | `MIX-005`：target 300 + master 50 = 350 |
| §F-D-05 Mute/Solo 是求和操作，非会话音量 | `Participates` + 无会话音量 API | `MIX-007`、`STA-004`（16 文件扫描） |
| §13.1.3/4 多轨 PDC、使各轨对齐 | `Replan()` | `MIX-002`（四轨落同一帧、幅度 4.0） |
| §13.1.5 变更后重新评估延迟 | `Replan()` 调用 `SetCompensation`（现已无条件刷新） | `MIX-008`、`MIX-014` |
| §13.1.7 相对对齐 ≠ 系统无绝对延迟 | `TotalLatencyFrames = target + master` | `MIX-005` |
| §13.1.9 补偿能力受限须明确标记 | `AlignmentIsExact` / `AlignmentLimitationReason` | `MIX-016`、`MIX-017` |
| §13.1.10 不得为补偿无限增加缓冲 | 环长 = 延迟长度；零延迟 0 缓冲 | `MIX-010`、V2-4 `LAT-015` |
| §14.1 实时线程禁 I/O / GUI / 无界阻塞 | 三次调用零分配、无锁、无 I/O | `MIX-010`（60 s / 0 B）、`STA-002` |
| §14.2.6 单点故障不扩散 | 每轨一引擎 | `MIX-015` |
| §A-5.7 64 轨实时倍率 > 50x | — | `MIX-012`：**99.8x** |
| 零第三方依赖（G-5） | 未新增任何包引用 | 构建 0 警告 0 错误 |
| 冻结面未动（G-4） | `Core/Audio`、`Integration`、`Platform` 无引用 | `STA-003`（14 文件扫描） |

### 4.1 关于 `WarningTracks = 48` 的取值（需要用户知悉）

64 轨上限来自验收标准 A-5.7 的测试规模，是**产品声明**而非实测天花板。告警点定在 48（上限的 75%）：在到达上限**之前**就提示，才叫告警；到了上限才提示只是事后通知。若用户希望不同数值，这是一个常量。

### 4.2 关于「Master 链的延迟不参与补偿目标」（需要用户知悉）

`MasterLatencyFrames` **不计入** `AlignmentTargetFrames`。这是正确的：Master 在求和之后，它对**每一条轨**推迟同样的量，因此不影响轨间相对对齐。若把它算进目标，所有轨会一起再被补偿一次，等于把绝对延迟翻倍 —— `MIX-006` 断言追加 Master 插件后**每条轨的补偿值一个都不变**，只有系统总量增长 50。

---

## 5. 验证结果

### 5.1 全量分布

| 类别 | 例数 | PASS | FAIL | BLOCKED |
|---|---|---|---|---|
| Static | 85 | 85 | 0 | 0 |
| Model | 98 | 98 | 0 | 0 |
| Runtime | 57 | 55 | 0 | 2 |
| **合计** | **240** | **238** | **0** | **2** |

2 个 BLOCKED 为 V1 既有安全项，本阶段未改变其状态：

- `S3-RUN-003` 需要手工驱动**正在运行的产品进程**（受工单 C-6 保护，未关闭）；
- `S4-RUN-004` 会切换用户真实默认输出设备（Stage 4 明令禁止）。

### 5.2 V2-5 用例（22）

| ID | 结果 | 实测 |
|---|---|---|
| `V2-5-STA-001` | PASS | Master 只从 `EndBlock` 调用，且作用于求和后的 bus |
| `V2-5-STA-002` | PASS | 全部轨共用一个 scratch；每块路径零分配 |
| `V2-5-STA-003` | PASS | 14 个冻结文件扫描，无一引用混音图 |
| `V2-5-STA-004` | PASS | 16 个 `Core/Dsp` 文件扫描，无会话音量 API |
| `V2-5-MIX-001` | PASS | 5 轨求和最大偏差 **3.166E-008**（上限 1e-6） |
| `V2-5-MIX-002` | PASS | 自延迟 `0,64,1024,997` → 补偿 `1024,960,0,27`，脉冲落 **1024**，幅度 **4.0** |
| `V2-5-MIX-003` | PASS | 对照组：能量落在 `[0,64,997,1024]` 四个不同帧，各幅度 1.0 |
| `V2-5-MIX-004` | PASS | 平方 Master：(2+3)² = **25**；旁路时 **5**；逐轨平方会得 13 |
| `V2-5-MIX-005` | PASS | target 300 + master 50 = **350**；补偿 200 / 0 |
| `V2-5-MIX-006` | PASS | 加 Master 插件后补偿 `[200,0]` 不变，总量 300 → 350 |
| `V2-5-MIX-007` | PASS | 静音和 2.0、独奏和 1.0、全开和 3.0；目标始终 300 |
| `V2-5-MIX-008` | PASS | 零延迟插件：1.0 → **0.5**，目标未变（§2 的缺陷守门） |
| `V2-5-MIX-009` | PASS | 2 轨告警、5 轨拒绝并给出理由、`AddTrack` 抛出 |
| `V2-5-MIX-010` | PASS | 8 轨与 64 轨均 **2 块缓冲**；60 s（5625 块）分配 **0 B** |
| `V2-5-MIX-011` | PASS | 块长 64/128/256/512/1024/1920 → **730x / 769x / 806x / 825x / 840x / 771x** |
| `V2-5-MIX-012` | PASS | 64 轨 **99.8x** 实时（5 s 音频用 50 ms，3.26 ns/轨帧） |
| `V2-5-MIX-013` | PASS | 每轨帧成本 2.98 ns（8 轨）→ 3.22 ns（64 轨），比值 **1.08x** |
| `V2-5-MIX-014` | PASS | 重规划幂等；加入 500 帧轨后 `[200,0]` → `[400,200,0]`，各增 200 |
| `V2-5-MIX-015` | PASS | 故障块 1.0 → 恢复块 2.0，故障 1 次、被移出阶段 1 个 |
| `V2-5-MIX-016` | PASS | 12000 帧补偿 > 9600 帧窗，报告「不精确」并说明原因 |
| `V2-5-MIX-017` | PASS | 类别 1 = 128、类别 2 = 64；相对对齐在两种情况下都已知 |
| `V2-5-MIX-018` | PASS | 21.3333 ms = **1024** 帧 @48k、**941** @44.1k（截断会得 940） |

### 5.3 V1 与 V2-2/V2-3/V2-4 回归

V1 全部用例、V2-2 全部 23 例、V2-3 全部 27 例、V2-4 全部 23 例**全绿**，**无一例期望值被改动**。`V2-2-DSP-020` 仍报 `0 + 64 + 1024 = 1088`，逐字未变。

---

## 6. 未覆盖 / 未验证（诚实清单）

| 编号 | 事项 | 状态 | 原因 |
|---|---|---|---|
| U-20 | **真实 VST3 插件链下的 64 轨开销** | **NOT VERIFIED** | 本阶段测的是合成阶段（每轨一个 64 帧延迟）。真实插件每轨的 CPU 取决于插件本身，MOTU 上的实测归入人工验收清单 |
| U-24 | 64 轨在 MOTU 上的实际听感与爆音 | **NOT VERIFIED** | 需真实设备与真实应用音频，属人工验收 |
| U-25 | 轨数从 1 增到 64 的**渐变**过程中是否出现音频断点 | **NOT VERIFIED** | 需在真实采集回调中增删轨，属 V2-7 接线后 |
| U-26 | 轨级 Mute/Solo 的 UI 语义（独奏时被静音轨的表现） | **NOT VERIFIED** | UI 属 V2-7 |
| U-21 | 类别 3–6 的实测数值 | **NOT VERIFIED** | 宿主尚未把采集与输出接上（V2-1 / V2-7） |
| — | F-10 决策：V2.0 是否包含多轨 | **待用户拍板** | 本阶段按「包含」实现（交付物 ⑩ §7 已给出 A-5.1..A-5.8 全套验收标准）。若最终决定不含多轨，本阶段代码可整体回滚（见 §7） |

---

## 7. 回滚

V2-5 的全部落点是**三个新文件 + 两处 V2 新面修改**，与 V1 冻结面零耦合。

- 删除 `Core\Dsp\DspTrack.cs`、`Core\Dsp\MixGraph.cs`、`tools\WenBusVerify\V25MixChecks.cs`，撤销 `VerifyFramework` 的一行注册 → 回到 V2-4 状态。
- `PluginChain` 的两处改动**不应一并回滚**：
  - `RefreshEngine` 的第三分支修的是 §2 的真实缺陷，回滚它会让 V2-4 `LAT-011` 那类问题重新具备发生条件；
  - `PostStage` 在无人设置时恒为 null，`BuildStagesCore` 的行为与 V2-4 完全一致。
- 本阶段**未改动**任何 V1 文件、任何冻结目录、任何 `V2-2` / `V2-3` / `V2-4` 的既有断言。

---

## 8. 已知设计取舍（需要用户知悉）

1. **每轨一个引擎，而不是全混音一个引擎。** 代价是每轨各有一份生命周期状态与故障计数；收益是 §11.1 的五态成为**每条链自己的陈述**，一条轨安静下来可以单独休眠而不带动其他轨，故障也被限制在该轨内。全混音共用一个引擎会让「这条轨休眠」变成「整个混音休眠」。
2. **补偿器通过 `PostStage` 挂在链尾，不进槽位列表。** 用户不能重排或删除它 —— 它不是插件。代价是 `PluginChain` 多了一个 `DspStage?` 字段；收益是「引擎只从链配置」这条不变量仍然成立，不需要第二条挂载路径。
3. **`Replan()` 是显式调用，不是自动订阅 `Changed` 事件。** 自动订阅会在编辑线程上重挂引擎，可能与音频线程并发。控制面变更必须在块边界施加，这一点写进了 `MixGraph` 的类型注释。
4. **`WarningTracks = 48`。** 见 §4.1。
5. **静音轨仍参与对齐目标。** 见 §3.3。
6. **补偿上界报告而不截断。** 见 §3.4。
7. **`AddTrack` 会立即 `Replan()`。** 新轨在被告知「等多久」之前是提前的；不 replan 会让「加一条轨」变成「整个混音位移」。
8. **故障轨在故障块之后透传，而不是保持静音。** 这是 §10.1 同一原则的延伸：混音器不得因内部错误而意外静音用户。

---

## 9. 下一步

`V2-6 Snapshot 扩展`（把轨级插件链、补偿与 Master 状态纳入快照，且**仍不含主音量**，C-3）→ `V2-7 UI 集成`（把轨道、插件链、延迟报告接上界面，**不得使用假数据或静态 Meter**）→ `V2-8 安装包与发布系统`。
