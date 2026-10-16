# WEN Audio Bus — V2-4 插件链与延迟补偿 阶段报告

- 提交：`b95fca8`（前一提交 `45373e1` = V2-3）
- 依据：`docs/Product Constitution V2 Amendment.md`（**A-V2-1，RATIFIED，2026-10-15**）§13、§10.3、§11.1、§14.1、§14.2
- 施工视图：`E:/V2Lab/deliverables/09-Stage施工路线.md` §6；验收标准：同目录 `10-Stage交付物与验收标准.md`
- 验证：`tools/WenBusVerify`，输出 `E:/V2Lab/out/verify-v2-4/verify-report.json`
- **结果：218 例 → 216 PASS / 0 FAIL / 2 BLOCKED**（2 项为 V1 既有安全项，正确未执行）
- 构建：产品工程 0 警告 0 错误；验证器 0 警告 0 错误

---

## 1. 本阶段做了什么

V2-4 的目标是「串联多个插件并保证样本级对齐」（交付物 ⑨ §6）。落点是 `Core\Dsp\`，未新增工程、未引第三方依赖、未触碰任何冻结面。

**新增 8 个文件**

| 文件 | 职责 |
|---|---|
| `Core\Dsp\LatencyClass.cs` | §13.1.6 六类延迟的枚举 + `LatencySource`（报告 / 手动覆盖 / 未知）+ `LatencyConverter`（帧↔毫秒换算，E-L05） |
| `Core\Dsp\LatencyBudget.cs` | 六类按类记账；区分**相对对齐**与**绝对系统延迟**；§13.1.9「补偿能力受限」判定 |
| `Core\Dsp\LatencyPlan.cs` | PDC 规划：目标 = 最慢轨，补偿 = 目标 − 自身 |
| `Core\Dsp\Stages\LatencyCompensator.cs` | 补偿缓冲：按帧精确延迟的 `IDspStage`，音频路径零分配 |
| `Core\Dsp\PluginChainChange.cs` | §13.1.5 七类触发事件 |
| `Core\Dsp\PluginChain.cs` | 插件链：顺序、插入/移除/重排、启用/旁路、手动覆盖、延迟重评估、交给引擎 |
| `Core\Dsp\IBypassableStage.cs` | 可旁路阶段的窄接口（§10.3 旁路保留实例与延迟报告） |
| `tools\WenBusVerify\V24LatencyChecks.cs` | 23 用例（6 Static + 17 Model） |

**修改 6 个文件**（全部为 V2 新面，非 V1 冻结面）

| 文件 | 改动 |
|---|---|
| `Core\Dsp\IDspStage.cs` | `DspStage` 引入毫秒制手动覆盖；`LatencySamples` 收为**非虚**，插件自身报告移到 `ReportedLatencySamples` |
| `Core\Dsp\DspEngine.cs` | 新增 `Borrow`（借用语义）；`Configure` 保留所有权语义；`_ownsStages` 显式化 |
| `Core\Plugins\Vst3PluginStage.cs` | 改报告 `ReportedLatencySamples`；`Prepare` 调用 `base.Prepare`；实现 `IBypassableStage` |
| `Core\Plugins\Bridge\RemoteVst3PluginStage.cs` | 同上（跨进程侧） |
| `tools\WenBusVerify\V2DspChecks.cs` | `LatencyProbeStage` 跟随改名（**未改任何断言**，见 §4.1） |
| `tools\WenBusVerify\VerifyFramework.cs` | 注册 V2-4 用例 |

### 1.1 交付物 ⑨ §6 的 WBS 逐项落点

| # | WBS 项 | 落点 | 用例 |
|---|---|---|---|
| 1 | 插件链（顺序、启用/旁路） | `PluginChain` / `PluginChainSlot` / `IBypassableStage` | `V2-4-LAT-010`、`LAT-011` |
| 2 | 延迟读取 `getLatencySamples`(6) / `getTailSamples`(10) | V2-3 已实现；本阶段**钉死槽位号**并绑定到链 | `V2-4-STA-006` |
| 3 | 补偿到最慢轨；串联链按总延迟一次补偿 | `LatencyPlan.For` + `LatencyCompensator` | `LAT-005`、`LAT-006`、`LAT-007`、`LAT-012` |
| 4 | 手动延迟覆盖（应对插件谎报 0，F-5） | `DspStage.LatencyOverrideMs`（**毫秒制**） | `LAT-003`、`LAT-013` |
| 5 | 采样率变更时重新换算（E-L05） | `LatencyConverter` + `PluginChain.SetFormat` | `LAT-004` |

### 1.2 六类延迟（§13.1.6）与本阶段的答案

| # | 类别 | 本阶段如何得到 | 谁提供 |
|---|---|---|---|
| 1 | 插件内部处理延迟 | 链上各阶段求和（`PluginChain.PluginLatencyFrames`） | 插件自身报告，或用户手动覆盖 |
| 2 | 轨道缓冲区延迟 | `PluginChain.SetTrackBuffer` | 宿主 |
| 3 | 采样率转换延迟 | `BuildSystemBudget(src)` | 宿主（V2-5/V2-7） |
| 4 | 应用音频接入延迟 | `BuildSystemBudget(capture)` | 宿主（V2-1/V2-7） |
| 5 | Master Bus 缓冲区延迟 | `BuildSystemBudget(master)` | 宿主（V2-5） |
| 6 | 最终输出设备延迟 | `BuildSystemBudget(device)` | 宿主（V2-5/V2-7） |

**类别 1、2 是唯一在轨之间不同的两类**，因此 `RelativeAlignmentIsKnown` 只看这两类。这一点是 §13.1.7 的直接实现：类别 3–6 对每条轨一视同仁地推迟，永远不会让轨与轨之间错位；把它们当作补偿的阻塞条件，会让一条本来完全可以对齐的链被判定为「无法对齐」。

---

## 2. ★ 本阶段最重要的发现：一个真实产品缺陷

### 2.1 缺陷：链的集合变了，但引擎仍在处理旧的链

**现象（`V2-4-LAT-011` 首跑失败）**：链的总延迟正确地从 320 → 352 变化，**引擎仍报 320**。

```
FAIL V2-4-LAT-011
  after inserting 32 at the head: engine=320, expected 352;
  after moving it to the tail:     engine=320, expected 352;
  after removing the 64-frame stage: engine=320, expected 288
```

**根因**：`DspEngine.RefreshChain()` 只重跑 `BuildOrDisable`，它重新评估的是引擎**当前持有的** `_stages` 数组——而 `PluginChain.Insert/Remove/Move` 改的是**链的**数组。两者之间没有任何东西把它们重新连起来。

**为什么这是产品缺陷而不是测试缺陷**：用户新加一个插件后，引擎会**继续处理上一个链**。插件永远不会被听到，而**音频本身不会给出任何提示**——没有报错、没有静音、没有失真，只是少了一个插件。这类缺陷在听感验收中几乎不可能被发现。

**修复**：链跟踪一个**结构性修订号**，`RefreshEngine` 自己判断该做哪件事——

```csharp
public void RefreshEngine(DspEngine engine)
{
    lock (_gate)
    {
        if (_appliedStructuralRevision != _structuralRevision)
        {
            engine.Borrow(BuildStagesCore(), _format);   // 集合/格式变了：重新挂载
            _appliedStructuralRevision = _structuralRevision;
            return;
        }

        engine.RefreshChain();                            // 只是标志变了：原地重准备
    }
}
```

- **结构性变更**（`Inserted` / `Removed` / `Reordered` / `Cleared` / `BufferChanged` / `FormatChanged`）→ 重新挂载。
  `BufferChanged` / `FormatChanged` 之所以算结构性：格式正是引擎重新 `Prepare` 每个阶段所用的东西，而插件报告的是**「在它被配置的那个采样率下」**的帧数——只刷新不重挂，插件会继续按旧速率配置，延迟数字会**静默错误**而不只是陈旧。
- **标志性变更**（`EnabledChanged` / `BypassChanged` / `OverrideChanged`）→ 原地重准备即可。

**判据教训**：这条缺陷只有在「链的总数」与「引擎的总数」**同时断言**时才会暴露。V2-4-LAT-011 因此对每一步都断言两者相等，而不是只断言链。

### 2.2 一处文档表述被修正（非缺陷，记录在案）

`IBypassableStage` 初稿写着「旁路切换后链的总延迟不变」。这与 V2-3 已确立并已被 `V2-3-MOD-005` 断言过的语义**不符**：`Vst3PluginStage.Enabled => !_bypass`，所以被旁路的阶段**不在**链的延迟和中。

正确表述（已改正，并被 `V2-4-LAT-010` 断言）：
- **消失的是**：该阶段对链总延迟的贡献（旁路后不在处理路径上，因此不在和中）；
- **保留下来的是**：插件**自身**的报告（实例还在，仍声明自己的延迟），因此取消旁路无需重新询问插件。

两半都必须断言：只断言前者，一个「旁路时把实例也丢掉」的实现会通过；只断言后者，一个「旁路后仍把延迟计入总和」的实现会通过——后者会让用户只是想听干声的动作，变成一次时间上的移动。

---

## 3. 延迟补偿的设计

### 3.1 补偿环的长度就是延迟长度

补偿器的环形缓冲**恰好**是补偿帧数 × 声道数。这样做有三个后果，都是想要的：

1. **对任意块长都精确**：第 k 帧读出的正是 k−N 帧前写进去的样本。块长不进入算式，因此引擎对超长块的分块（`MaxBlockFrames`）**不可能**改变对齐。
2. **无需每块暂存缓冲**：`Process` 就地完成，不分配、不加锁、不做 I/O（§14.1）。
3. **延迟 0 就不分配**：`LatencyCompensator(0)` 的 `BufferCount == 0`，`IsDelaying == false`，逐位透传。一条已经对齐的计划是**零成本**的——这是 §13.1.10「不得为了延迟补偿而无限增加缓冲区」的最直接答案。

### 3.2 补偿器自身报告 0 延迟

`LatencyCompensator.ReportedLatencySamples => 0`。

这不是遗漏。补偿器**就是**补偿：它的延迟是「被推导出来的量」，不是链的贡献。若它把自己算进链的总延迟，那么每一次重新规划都会让链的总数变大一点，下一次规划再变大一点——**规划会追自己的尾巴**。`V2-4-LAT-014` 连续规划两次并断言链的总数恒为 256 帧，就是在钉这条。

### 3.3 规划规则

目标 = 各轨自身延迟的最大值；补偿 = 目标 − 自身。没有任何东西能**提前**到达（延迟不能为负），所以唯一可达的共同时刻就是最晚的那一刻。

`V2-4-LAT-005` 是 E-L01 的完整复现：四轨 `{0, 64, 1024, 997}` → 目标 1024，补偿 `{1024, 960, 0, 27}`，把四轨输出**求和**后**只有一帧带能量**（第 1024 帧），幅度**恰好 4.0**。
`V2-4-LAT-006` 是它的对照：同样的四轨，补偿全为 0 → 能量落在 `[0, 64, 997, 1024]` 四帧上。**对照组的存在证明 LAT-005 有区分度**——只测补偿后的结果，无法区分「补偿正确」与「补偿什么也没做」。

### 3.4 手动覆盖用毫秒，不用帧

F-5 要应对的是「插件谎报 0」。用户给出的修正值是**一个他测出来的时长**，而时长在采样率变化下是不变的；帧数不是。

`LatencyConverter.FramesToMilliseconds` / `MillisecondsToFrames` 用**四舍五入到最近帧**（`MidpointRounding.AwayFromZero`）。E-L05 的往返被逐点断言：

```
1024 帧 @48k = 21.3333333 ms
  → 48 000 Hz : 1024 帧
  → 44 100 Hz :  941 帧   （截断会得到 940，差一个样本）
  → 96 000 Hz : 2048 帧
  → 192 000 Hz: 4096 帧
```

同一断言走两条路径：直接换算，以及**通过一个真实的阶段**（把它 `Prepare` 在四个速率下，读 `LatencySamples`）。

---

## 4. 与宪法 / 用户要求的逐条对照

| 条款 | 要求 | 落点 / 证据 |
|---|---|---|
| §13.1.1 | 必须获取并记录插件报告的处理延迟 | V2-3 槽位 6；`V2-4-STA-006` 钉死槽位号 |
| §13.1.2 | 必须计算每条轨插件链的累计延迟 | `PluginChain.PluginLatencyFrames`；`LAT-007`（128+256+64=448，链与引擎一致） |
| §13.1.3 | 必须具备多轨延迟补偿设计 | `LatencyPlan` + `LatencyCompensator`；`LAT-005`/`LAT-012` |
| §13.1.4 | 必须使进入 Master Bus 的各轨在时间上正确对齐 | `LAT-005`（求和后单帧、幅度 4.0）；Master Bus 本体属 V2-5 |
| §13.1.5 | 插入/移除/启用/禁用/旁路/排序/缓冲区变化时重新评估延迟 | 七类触发全部有名字（`V2-4-STA-002`），全部有事件（`LAT-010`：13 次编辑 → 13 次事件） |
| §13.1.6 | 必须区分六类延迟 | `LatencyClass`；`V2-4-STA-001`（恰好六个、顺序一致） |
| §13.1.7 | 多轨补偿解决相对对齐，不代表系统无绝对延迟 | `RelativeAlignmentIsKnown` 只看类别 1、2；`LAT-001` 断言「只有系统四类」时**不能**声称对齐，「只有轨道两类」时可以而系统数字仍不完整 |
| §13.1.8 | 必须能测量并报告系统整体输入→输出延迟 | `LatencyBudget.TotalFrames` / `TotalMilliseconds` / `Describe()`；`LAT-014`（992 帧 = 20.667 ms） |
| §13.1.9 | 插件未提供准确延迟时标记「补偿能力受限」，不得虚报 | `CompensationIsLimited`；`LAT-013`（未知 → 受限 → 修正 → 已知） |
| §13.1.10 | 不得为补偿无限增加缓冲区 | 补偿环 = 延迟长度；延迟 0 时 0 缓冲；`LAT-015` |
| §13.2 | 未报延迟不得静默假定 0；UI/日志须标注 | `LatencySource`；预算默认六类**全未知**（`LAT-002`），未被记账的类**不是已知的零** |
| §10.3 | Bypass ≠ Disable，对资源可释放性答案相反 | `IBypassableStage`（只翻标志，从不释放）vs 管理器销毁实例；`LAT-010` 断言旁路后插件自身报告仍在 |
| §11.1 | 五态封闭 | `LAT-009` 断言故障后状态仍是五态之一 |
| §14.1 | 实时线程禁磁盘 I/O / GUI / 不可控分配 / 无界阻塞 | 补偿器 `Process` 零分配；`LAT-016`（60 s、5625 块、托管堆增量 **0 B**） |
| §14.2.6 | 插件崩溃/超时/异常须隔离与恢复 | `LAT-009`：链中间阶段抛异常 → 被隔离并命名、其余阶段继续、幸存阶段合计 320 帧、两轨仍对齐 |

### 4.1 关于 `DspStage` 契约的一处**收紧**（需要用户知悉）

**改动**：`DspStage.LatencySamples` 由 `public virtual` 改为**非虚**；插件自身报告移到新的 `protected virtual int ReportedLatencySamples`。`IDspStage` 接口**未改动**。

**理由**：手动覆盖必须**无法被绕过**。若 `LatencySamples` 仍可被阶段覆写，任何一个阶段都可以悄悄忽略宿主的修正，而由此产生的错位在代码里**看不见**。收为非虚后，覆盖在基类里对所有阶段一次生效。

**代价**：三个实现了旧成员的类需要跟随改名（`Vst3PluginStage`、`RemoteVst3PluginStage`、`V2DspChecks.LatencyProbeStage`）。同时 `Vst3PluginStage.Prepare` / `RemoteVst3PluginStage.Prepare` 补上了 `base.Prepare(format)` 调用——原先未调用会让 `Format` 停留在默认 48 kHz，使毫秒制覆盖在任何非 48 kHz 设备上被解析成错误的帧数。**这是一个此前潜伏的真实缺陷**，由「覆盖用毫秒」这个决定暴露出来。

**★ 关于 `V2DspChecks.cs` 的改动，明确声明**：

`V2-2-DSP-020` 的 `LatencyProbeStage` 从覆写 `LatencySamples` / `LatencyIsKnown` 改为覆写 `ReportedLatencySamples` / `ReportedLatencyIsKnown`。**该用例的断言、期望值、通过条件一个字都没有改**；改的只是「跟随被改名的那两个成员」。这**不是**「修改断言以制造 PASS」。

**证据**：`V2-2-DSP-020` 在改动后仍报 `0 + 64 + 1024 = 1088; an unreported latency sets AllLatencyKnown=false; disabled stages do not count`——与 V2-2 阶段报告中的原始数据逐字一致。V2-2 全部 23 例、V2-3 全部 27 例在本轮全量运行中全部 PASS，无一例的期望值被改动。

### 4.2 关于 `DspEngine` 所有权的一处**显式化**（需要用户知悉）

**改动**：新增 `DspEngine.Borrow(stages, format)`；`Configure` 语义不变（拥有并处置旧集合）；`Unload`/`Dispose` 按 `_ownsStages` 决定是否处置。

**理由**：链编辑的目的是**保住**插件实例。若重新挂载时引擎把旧集合处置掉，被销毁的正是这次编辑想保住的东西。所有权因此必须显式：`Configure` 拥有，`Borrow` 借用、生命周期留在调用方。

**证据**：`V2-4-LAT-017` 用计数阶段断言——`Configure` 两次 → 第一个被处置 1 次；`Borrow` 两次 + `Unload` → 一个都没被处置；链自己 `Dispose` 时处置自己的阶段恰好 1 次；同一条链 `ApplyTo` 两次 → 阶段未被处置。

### 4.3 落点与交付物 ⑨ 的一处**偏差**（需要用户知悉）

交付物 ⑨ §6 建议补偿缓冲落在 `Core\Routing\`。本阶段落在 **`Core\Dsp\Stages\`**，理由是：补偿器是一个 `IDspStage`，它与 `GainStage` / `MuteStage` / `BalanceStage` 是同一类东西，放在 `Core\Dsp\` 之外会让「链上有哪些阶段」这件事分散在两个目录里；而 `Core\Routing\` 是为 V2-1 的虚拟设备接入与路由预留的目录（**当前尚不存在**，本阶段也未创建）。六类延迟模型与链同属引擎侧，一并留在 `Core\Dsp\`。

若用户认为该偏差不可接受，回滚成本为一次文件移动 + 命名空间调整。

---

## 5. 验证结果

### 5.1 全量分布

| 分组 | 例数 | PASS | FAIL | BLOCKED |
|---|---|---|---|---|
| Static（S1–S7 + V2-2 + V2-3 + **V2-4**） | 81 | 81 | 0 | 0 |
| Model（V1 模型 + V2-2 + V2-3 + **V2-4**） | 80 | 80 | 0 | 0 |
| Runtime（S2–S7 + V2-3） | 57 | 55 | 0 | 2 |
| **合计** | **218** | **216** | **0** | **2** |

2 个 BLOCKED 为 V1 既有安全项，**正确未执行**：

- `S3-RUN-003` — 需要手工驱动运行中的产品进程；常驻实例受工单 C-6 保护，未关闭。
- `S4-RUN-004` — 切换系统默认输出设备会改变用户真实音频配置，Stage 4 明令禁止，未执行。

### 5.2 V2-4 用例（23）

**Static（6）**：`STA-001` 六类恰好六个且顺序一致 · `STA-002` §13.1.5 七类触发齐备 · `STA-003` `LatencySamples` 非虚且产品内无覆写 · `STA-004` 冻结面无引用 · `STA-005` 补偿器就是阶段（基类/命名空间/契约/自身 0 延迟） · `STA-006` 延迟取自槽位 6、尾音取自槽位 10

**Model（17）**：

| 用例 | 实测结果 |
|---|---|
| `LAT-001` 六类分开、系统总数不能代替对齐 | `full=896 frames (18.667 ms)`；只有系统四类时**不能**声称对齐；只有轨道两类时可以而系统数字仍不完整 |
| `LAT-002` 未记账的类不是已知的零 | 新预算六类**全未知**；报表明示 `plugin=unknown, track=unknown, src=unknown, capture=unknown, master=unknown, device=0, total=0` |
| `LAT-003` 手动修正（F-5） | `0 frames reported -> corrected to 96 frames and labelled ManualOverride -> restored to the report`；NaN / 负数被拒绝而非存为「已知的零」 |
| `LAT-004` E-L05 采样率换算 | `21.3333 ms -> 1024/941/2048/4096 frames at 48/44.1/96/192 kHz`，两条路径一致 |
| `LAT-005` **E-L01** 四轨对齐 | 目标 1024，补偿 `[1024, 960, 0, 27]`，求和后**单帧**带能量、幅度 **4.0** |
| `LAT-006` **E-L02 对照** | 不补偿时能量落在 `[0, 64, 997, 1024]`，证明 LAT-005 有区分度 |
| `LAT-007` **E-L03** 串联总延迟 | `128 + 256 + 64 = 448`，链、引擎、实际音频到达位置三者一致 |
| `LAT-008` **E-L04** 边界延迟 | `0->0, 1->1, 512->512, 513->513, 2000->2000`（跨块、跨分块边界，全部精确） |
| `LAT-009` 链中间故障 | `'Throwing' isolated (state Active)`；幸存阶段合计 320 帧；两轨仍同落第 512 帧 |
| `LAT-010` §13.1.5 全触发 | `13 edits, 8 distinct reason(s), revision 0 -> 13`；旁路后链总数重算而插件自身报告保留 |
| `LAT-011` 结构性编辑 | `320 -> 352 -> 352 -> 288`，链与引擎每一步一致（**本条抓到了 §2.1 的缺陷**） |
| `LAT-012` 编辑后重新规划 | 编辑前两轨同落第 256 帧，编辑后同落第 576 帧 |
| `LAT-013` §13.1.9 补偿受限 | 未知 → 受限；手动修正 → 已知；计划记录 best-effort |
| `LAT-014` 补偿器自身 0 延迟 | 链 256 帧；系统 992 帧（20.667 ms）；连续两次规划**什么都不变** |
| `LAT-015` §13.1.10 缓冲 | 延迟 0：**0 缓冲**且逐位透传；延迟 1024：1 缓冲；已对齐的计划是 no-op |
| `LAT-016` 音频路径零分配 | `5625 blocks / 60 s, heap delta 0 B`；重置后脉冲仍精确落在第 997 帧 |
| `LAT-017` 所有权契约 | `Configure` 拥有并处置；`Borrow` 从不处置；链处置自己的阶段恰好一次 |

### 5.3 V1 回归

V1 全部用例（S1–S7）在本轮全量运行中**全部 PASS**，无一 FAIL。交付物 ⑨ §6 的验收项「V1 的 145 个用例全部仍通过」成立（本轮 V1 用例数与 V2-3 阶段一致，未增未减）。

---

## 6. 未覆盖 / 未验证（诚实清单）

| # | 事项 | 状态 | 为何现在无法完成 |
|---|---|---|---|
| U-18 | 3 个插件串联在 MOTU 端点上，确认听感无相位问题 | `NOT VERIFIED` | 需要真实设备 + 人工听感；属交付物 ⑪ 人工验收清单 |
| U-19 | 跨进程插件（V2-3 桥接）在真实延迟抖动下的补偿表现 | `NOT VERIFIED` | 补偿器本身在进程内，跨进程的只有插件；算术相同，但**抖动分布未实测**（另见 U-14） |
| U-20 | 多轨（例如 16 轨）同时补偿的 CPU 与内存开销 | `NOT VERIFIED` | 属 V2-5；本阶段只在 4 轨模型上验证了算术 |
| U-21 | 类别 3–6（SRC / 接入 / Master / 设备）的**实测**数值 | `NOT VERIFIED` | 宿主尚不存在；本阶段只实现并验证了记账与报告，四个数字由调用方提供（V2-5/V2-7） |
| U-22 | 手动延迟覆盖的用户交互（如何让用户测出并输入这个值） | `NOT VERIFIED` | 属 V2-7 UI 集成 |
| U-23 | 补偿在**链中途故障后**的自动重新规划（本阶段只验证了手工重规划后仍对齐） | `NOT VERIFIED` | 需要一个「链变化 → 自动重规划」的宿主；属 V2-5 |

**未实测项一律不标 VERIFIED。** 本阶段没有任何一项被标为 PASS 而实际未运行。

---

## 7. 回滚

**最小回滚**（只去掉 V2-4）：

1. 删除 `Core\Dsp\LatencyClass.cs`、`LatencyBudget.cs`、`LatencyPlan.cs`、`PluginChainChange.cs`、`PluginChain.cs`、`IBypassableStage.cs`、`Stages\LatencyCompensator.cs`；
2. 删除 `tools\WenBusVerify\V24LatencyChecks.cs`，并移除 `VerifyFramework.cs` 中的注册行；
3. 还原 `Core\Dsp\IDspStage.cs`、`Core\Dsp\DspEngine.cs`、`Core\Plugins\Vst3PluginStage.cs`、`Core\Plugins\Bridge\RemoteVst3PluginStage.cs`、`tools\WenBusVerify\V2DspChecks.cs`。

**★ 必须一并回滚的连带项**：第 3 步中 `Vst3PluginStage` / `RemoteVst3PluginStage` 的 `ReportedLatencySamples` 改名与 `V2DspChecks.LatencyProbeStage` 的改名是**同一处契约变更的两端**，不能只回滚一侧——只回滚一侧会编译失败。

**★ 不应一并回滚的**：`Vst3PluginStage.Prepare` 中新增的 `base.Prepare(format)` 调用。它修正的是「`Format` 停留在默认 48 kHz」这个**独立于 V2-4 的缺陷**；若回滚时把它一起删掉，任何依赖 `Format` 的阶段（含 `BalanceStage`）在非 48 kHz 下会再次出错。

回滚后 V1 与 V2-2/V2-3 的行为应完全回到 `45373e1`。

---

## 8. 已知设计取舍（需要用户知悉）

1. **`LatencySamples` 非虚**（§4.1）。代价：V2-2 引入的 `DspStage` 契约被收紧，三个类跟随改名。收益：手动覆盖无法被任何阶段绕过。
2. **手动覆盖用毫秒**。代价：每次读取都要做一次换算（控制面，非音频路径）。收益：采样率变化时不需要「记得重新换算」，E-L05 从「需要小心」变成「不可能错」。
3. **`Borrow` vs `Configure`**（§4.2）。代价：多一个入口，调用方要选对。收益：链编辑不会销毁它想保住的实例。
4. **旁路阶段不计入链的延迟和**（保持 V2-3 语义，未改）。代价：切换旁路会让对齐点移动。收益：不改动 `V2-3-MOD-005` 已断言的语义；且 §13.1.5 把 Bypass 列为重评估触发，正是因为**它有话可说**。
5. **补偿器自身报告 0 延迟**。代价：单看「链的总延迟」无法看出是否已补偿。收益：规划幂等，不会自我追逐；且 §13.1.7 要求的两个数字（相对对齐 / 绝对延迟）在 `LatencyBudget` 里各自独立。
6. **预算默认六类全未知**。代价：宿主必须显式记账，否则永远报「补偿受限」。收益：§13.2 的「不得静默假定 0」在默认值层面就成立，而不是靠每个调用点自觉。
7. **`CompensationIsLimited` 只看类别 1、2**。代价：输出设备未测量时仍会声称对齐。收益：这正是 §13.1.7 的原话——对齐与绝对延迟是两件事；把二者混为一谈同样是不实陈述。
8. **补偿缓冲落在 `Core\Dsp\Stages\`**（§4.3）。代价：与交付物 ⑨ 的建议路径不一致。收益：链上的阶段集中在一处，`Core\Routing\` 留给 V2-1。

---

## 9. 下一步

**V2-5 多轨与 Master Bus**（交付物 ⑨ §7，视 F-10）。本阶段已为其铺好地基：

- `LatencyPlan` 已是 N 轨的（`LAT-005` 用 4 轨验证），V2-5 需要的是「N 条轨 → N 个引擎 → N 个补偿器」的宿主与求和；
- 类别 5（Master Bus 缓冲区）的记账位已在 `LatencyBudget` 中，且 `BuildSystemBudget` 已接受该参数；
- 类别 3、4、6 同理；
- V2-5 还需要处理 U-20（多轨开销）与 U-23（链变化后自动重规划）。

**关键路径**：`V2-2 ✅ → V2-3 ✅ → V2-4 ✅ → V2-7 UI 集成 → V2-8 打包发布`。

**V2-1 仍为「待命」**：接管机制已由 E-R1 实测打通（6/6 PASS，原声抑制 40.7 dB），待 VB-CABLE 实际安装或零安装降级确认。这属于「必须由用户提供的外部条件」，按授权归入交付时一次性提供的人工验收清单。
