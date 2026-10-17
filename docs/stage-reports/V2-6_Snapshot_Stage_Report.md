# WEN Audio Bus — V2-6 Snapshot 扩展 阶段报告

- 提交：本次提交（前一提交 `86a40a0` = V2-5）
- 依据：`docs/Product Constitution V2 Amendment.md`（**A-V2-1，RATIFIED，2026-10-15**）§14.1、§10.3；功能规格 F-9；工单 **C-3（主音量不入 Snapshot）**
- 施工视图：`E:/V2Lab/deliverables/09-Stage施工路线.md` §8；验收标准：同目录 `10-Stage交付物与验收标准.md`
- 验证：`tools/WenBusVerify`，输出 `E:/Temp/wenbusverify/v2s6/verify-report.json`（另 12 份用例级证据 JSON 同目录）
- **结果：256 例 → 254 PASS / 0 FAIL / 2 BLOCKED**（2 项为 V1 既有安全项，正确未执行）
- 构建：产品工程 0 警告 0 错误；验证器 0 警告 0 错误

---

## 1. 本阶段做了什么

V2-6 的目标是「把插件链与插件状态纳入 Snapshot」（交付物 ⑨ §8）。落点按 WBS 要求在 `Core\Settings\`（**只做增量扩展**），另在 `Core\Plugins\` 加一层捕获/施加服务，使 Settings 不必知道什么是 VST3。

**新增 4 个文件**

| 文件 | 职责 |
|---|---|
| `Core\Settings\PluginSnapshot.cs` | 快照数据模型（链 / 槽位）+ 五项上限 + 清洗器（`Sanitize` / base64 编解码 / 内联成本估算） |
| `Core\Settings\PluginStateBlob.cs` | 侧车文件 `pluginstate.bin`：长度前缀列表、原子写、逐条目容错读 |
| `Core\Plugins\PluginSnapshotService.cs` | 从 `MixGraph` 捕获、向 `MixGraph` 施加；逐插件独立降级；决定内联还是拆分 |
| `Core\Dsp\IPluginStateStage.cs` | 插件状态的**窄接口**（`CaptureState` / `RestoreState` / 二进制路径 / class id） |
| `tools\WenBusVerify\V26SnapshotChecks.cs` | 16 用例（4 Static + 12 Model） |

**修改 5 个文件**

| 文件 | 改动 |
|---|---|
| `Core\Settings\WenSettings.cs` | `CurrentVersion` **1 → 2**；新增 `Chains` / `StateBlob` / `LoadedVersion` / `LoadedStateBlob`；`Sanitize` 增加链清洗 |
| `Core\Settings\SettingsStore.cs` | 读取时复制 `Chains` / `StateBlob` 并加载侧车；V1 文件标记为「需回写」；新增 `StateBlobPath` 与 `NoteChanged()` |
| `Core\Plugins\Vst3PluginStage.cs` | 实现 `IPluginStateStage`（委托给 `Vst3ProcessorInstance`） |
| `Core\Plugins\Bridge\RemoteVst3PluginStage.cs` | 同上（委托给 `PluginBridgeClient`） |
| `Core\Plugins\Bridge\PluginBridgeClient.cs` | 记录 `LoadedBinaryPath` / `LoadedClassIndex`（快照要记的是子进程**实际加载**的二进制） |

### 1.1 WBS 逐项落点

| # | WBS 项 | 落点 | 用例 |
|---|---|---|---|
| 1 | `SettingsVersion` 1 → 2，V1 文件自动迁移 | `WenSettings.CurrentVersion` + `SettingsStore.Read` 的 `needsWrite` | `SNAP-001` |
| 2 | `chains[]`：链结构 + 插件状态（Base64） | `PluginChainSnapshot` / `PluginSlotSnapshot` / `StateBase64` | `SNAP-003`、`SNAP-006` |
| 3 | 单插件上限 1 MiB，超出截断并告警 | `PluginSnapshotCaps.MaxStateBytesPerPlugin` + `StateTruncated` + 告警条目 | `SNAP-004` |
| 4 | 总量超阈值（16 MiB）拆分 `pluginstate.bin` | `PluginSnapshotCaps.MaxInlineStateBytes` + `MoveStatesToSidecar` | `SNAP-005`、`SNAP-009` |
| 5 | 逐插件独立降级 | `PluginSnapshotService.ApplySlot` 的四个计数 | `SNAP-007`、`SNAP-008`、`SNAP-010` |
| 6 | 延续 V1 原子写（`.tmp` → `File.Replace` → Copy+Delete；UTF-8 无 BOM） | `SettingsStore.TryWrite` **未改动**；侧车用同一套 | `STA-003` |
| 7 | 延续版本保护（`Version > CurrentVersion` → `CanSave = false`） | `SettingsStore.TryRead` **未改动该分支** | `SNAP-002` |

### 1.2 一处落点调整（需要用户知悉）

WBS 把「总量超阈值拆分」放在 `SettingsStore` 内。本实现把**拆分决策放在 `PluginSnapshotService`**，理由是：只有捕获的那一瞬间同时持有全部载荷。放在存储层意味着每次保存都要重新读取、重新编码全部插件状态 —— 包括只改了一个音量滑块的保存。

代价是：侧车由服务写、`settings.json` 由存储写，两个文件不在同一次原子操作里。这一点在 §5 明确说明，并有专门的容错用例（`SNAP-009`）。

---

## 2. 设计要点

### 2.1 迁移是「重新保存」，不是「重写值」

V1 文件没有 `Chains` 字段，读进来自然得到空列表，`Apps` 的每一项原样保留。因此迁移**不需要转换任何值**，只需要在内存里把版本号置为 2，并标记「需回写」，由既有的合并写入把文件写成 V2。

> 一个会重写既有值的迁移，就是一个可能丢掉既有值的迁移。

`SNAP-001` 逐项比对了 `StartupEnabled` / `LastUiMode` / `FullWindow` 的四个坐标 / 两个应用的 `Volume` 与 `Mute`，并断言回写后的文件里 `"Version": 2` 且 `app:one` 仍在。

### 2.2 匹配按 key，绝不按位置

链按 `TrackKey` 匹配，槽位按 `InstanceKey` 匹配。按索引匹配会在用户删掉一条轨之后把**另一个应用**的插件链交给这条轨，而音频里没有任何东西会说出来。

同理，侧车里每个槽位记的是**显式索引** `StateIndex`，不是「第几个有状态的插件」。位置式方案在链被重排后会把一个插件的预置交给另一个。

### 2.3 两级上限回答两个不同问题

| 上限 | 回答的问题 | 手段 |
|---|---|---|
| `MaxStateBytesPerPlugin` = 1 MiB | **一个**插件行为异常（例如把整段脉冲响应塞进预置） | **截断**并逐条告警 |
| `MaxInlineStateBytes` = 16 MiB | **文件整体**过大 | 载荷移出 JSON，**不截断任何东西** |

这两件事必须分开：若只有总量上限，一个巨大的插件会挤掉其他所有插件的预置；若只有单插件上限，13 个正常的大插件就能让 `settings.json` 变成一个 20 MB 的、无法原子替换的文件。

### 2.4 侧车格式只有三件事要做

载荷本身是不透明的，容器只需要：说明有几条、每条多长、不要读过文件尾。

```
"WENPSB01" | int32 count | (int32 length | bytes)*
```

读的时候**逐条容错**：一条短读就返回 null，其余条目照常返回。`SNAP-009` 把侧车砍掉 2.5 条（约 2.6 MB）后，前 10 条完整恢复，后 3 条报「不可用」，文件本身仍然可读。

### 2.5 恢复是逐插件的，捕获是逐插件的

| 方向 | 失败粒度 | 允许的行为 |
|---|---|---|
| 捕获 | 每个插件 | 截断（并告警）、无状态（正常）、侧车写失败（整体降级为无预置并告警） |
| 恢复 | 每个插件 | 链不存在 / 槽位不存在 / 插件不可序列化 / 载荷不可用 / 插件拒绝 —— **五种情况各自计数，其余插件照常恢复** |

`SNAP-007` 把三种情况放在同一个快照里：一个插件已从链上移除、一个拒绝预置、一个正常。结果 `missing=1 / rejected=1 / restored=1`，正常那个回到 0.3，拒绝那个**没有被改动**（值仍是 0.99）。

### 2.6 快照里没有「运行态」

`PluginSlotSnapshot` 只记结构、旁路、手动延迟修正和预置。**不记**：延迟帧数、尾音块数、会话实例 id、进程 id。这些都是运行的结果，一个还没启动的进程无从知道；而延迟是插件被重新加载时自己报的，那一刻才是唯一真实的时刻。`SNAP-012` 静态扫描钉死这一点。

---

## 3. 与宪法 / 用户要求的逐条对照

| 要求 | 落点 | 证据 |
|---|---|---|
| **C-3** 主音量不入 Snapshot | `WenSettings` / `PluginSnapshot` / `PluginSnapshotService` 均无主音量字段 | `STA-002` |
| V1 `apps[]` 结构与恢复语义不变 | `SnapshotRestore.cs` **一行未改**；`Apps` 复制路径未改 | `SNAP-001`、V1 145 例全绿 |
| §14.1 实时线程禁 I/O | 捕获/施加全部是控制面；音频路径未新增任何调用 | `STA-002`（V2-5）＋本阶段未改 `Process` |
| §10.3 旁路保留实例 | 快照记录 `Bypassed` 并原样恢复 | `SNAP-003` |
| 原子写 + UTF-8 无 BOM | `TryWrite` 未改动；侧车用同一套 | `STA-003` |
| 版本保护 | `Version > CurrentVersion` 分支未改动 | `SNAP-002`（`CanSave=false`、文件字节不变） |
| 零第三方依赖（G-5） | 未新增包引用 | 构建 0 警告 0 错误 |
| 冻结面未动（G-4） | 未触碰 `Core/Audio`、`Integration`、`Platform` | V1 全量用例全绿 |

---

## 4. 验证结果

### 4.1 全量分布

| 类别 | 例数 | PASS | FAIL | BLOCKED |
|---|---|---|---|---|
| Static | 89 | 89 | 0 | 0 |
| Model | 110 | 110 | 0 | 0 |
| Runtime | 57 | 55 | 0 | 2 |
| **合计** | **256** | **254** | **0** | **2** |

2 个 BLOCKED 为 V1 既有安全项，本阶段未改变其状态：`S3-RUN-003`（需手工驱动运行中的产品进程，受 C-6 保护）、`S4-RUN-004`（会切换用户真实默认输出设备，Stage 4 禁止）。

### 4.2 V2-6 用例（16）

| ID | 结果 | 实测 |
|---|---|---|
| `V2-6-STA-001` | PASS | 版本 2；`Chains` 与 `StateBlob` 已声明 |
| `V2-6-STA-002` | PASS | 设置与快照均无主音量 |
| `V2-6-STA-003` | PASS | 临时文件 → 原子替换 → Copy 回退 → UTF-8 无 BOM，四者俱在 |
| `V2-6-STA-004` | PASS | 1 MiB / 16 MiB / 64 / 64，侧车 `pluginstate.bin` |
| `V2-6-SNAP-001` | PASS | V1 每一项值不变，`Chains` 为空，回写后 `"Version": 2` |
| `V2-6-SNAP-002` | PASS | `CanSave=false`、`NewerVersion`、文件**字节不变** |
| `V2-6-SNAP-003` | PASS | **0.5 → 0.9 → 0.5**（跨一次保存与一次重新加载） |
| `V2-6-SNAP-004` | PASS | 2 MiB 预置截到 **1048576** 字节并告警 |
| `V2-6-SNAP-005` | PASS | JSON **7415 B** / 侧车 **13,631,552 B** / 13 个预置全部恢复 |
| `V2-6-SNAP-006` | PASS | 小预置留在内联，**不产生侧车**（JSON 852 B） |
| `V2-6-SNAP-007` | PASS | 缺失 1 / 拒绝 1 / 恢复 1；拒绝者的值未被改动 |
| `V2-6-SNAP-008` | PASS | 删掉侧车后 **14 条链完好**、13 个预置报不可用、无异常 |
| `V2-6-SNAP-009` | PASS | 砍掉 2.5 条后 **10 恢复 / 3 不可用**，文件仍可读 |
| `V2-6-SNAP-010` | PASS | 不可序列化的阶段仍记录槽位，无预置 |
| `V2-6-SNAP-011` | PASS | 重复链键 / 空键 / 谎报长度 / 80 个槽位 → 1 链、64 槽、谎报者丢弃 |
| `V2-6-SNAP-012` | PASS | 快照中无延迟帧数、尾音块数、会话 id、进程 id |

### 4.3 V1 与 V2-2..V2-5 回归

V1 全部用例、V2-2（23）、V2-3（27）、V2-4（23）、V2-5（22）**全绿**，**无一例期望值被改动**。

---

## 5. 两个文件，不是一次原子操作（需要用户知悉）

侧车由 `PluginSnapshotService` 写、`settings.json` 由 `SettingsStore` 写。二者不在同一次原子替换里，因此存在一个窗口：`settings.json` 已经指向新侧车，而侧车还是旧的（或反过来）。

处理方式是**让这个窗口的后果只落到预置上，不落到结构上**：

- 每个槽位记 `StateBytes`，与读到的载荷长度不符即视为不可用 —— **逐条**判定，不是整文件判定；
- 侧车读失败返回「前 N 条 + 其余 null」；
- 链结构（哪些轨、哪些插件、顺序、旁路、手动延迟修正）全部在 `settings.json` 里，与侧车无关。

因此最坏情况是：结构完好、部分预置丢失、每一处丢失都有条目说明。`SNAP-008` / `SNAP-009` 就是这两个窗口的用例。

**如果要彻底消除这个窗口**，需要把两个文件合成一个容器（例如 JSON 头 + 二进制段），代价是 `settings.json` 不再能用文本编辑器直接看 —— 而这是 V1 刻意保留的性质。本轮选择保留可读性，并在报告里如实记录这个取舍。

---

## 6. 未覆盖 / 未验证（诚实清单）

| 编号 | 事项 | 状态 | 原因 |
|---|---|---|---|
| U-27 | **真实 VST3 插件的预置往返**（经侧车、跨进程桥接） | **NOT VERIFIED** | 本阶段用四字节与 1 MiB 的合成载荷验证了簿记；真实插件需要 V2-3 的桥接与真实 DLL，归入人工验收 |
| U-28 | 插件的 **component state**（`IComponent::getState`） | **已知限制** | 现有 `CaptureControllerState` 取的是 `IEditController::getState`，恢复时**同时**推给 controller 与 component。对 controller 即预置的插件这是正确的；对把状态放在 component 里的插件会丢失那部分。改动它要动桥接协议，风险大于收益，故本轮不动并如实记录 |
| U-29 | 从快照**重建**插件链（加载 DLL、实例化） | **未接线** | `PluginSnapshotService.Apply` 假设链已存在，按 key 匹配；重建需要插件管理器，属 V2-7 的接线范围。快照已记录 `BinaryPath` / `ClassId` 供其使用 |
| U-30 | 快照与真实应用的联动（应用退出后其轨被移除，快照是否保留） | **NOT VERIFIED** | 需 V2-7 的轨生命周期 |
| U-31 | 侧车在杀进程/断电瞬间的一致性 | **NOT VERIFIED** | 需真实断电或强制终止，不在自动化范围内；§5 的逐条容错是设计上的兜底，不是实测结论 |

---

## 7. 回滚

V2-6 的落点是 **4 个新文件 + 5 处增量修改**，与 V1 冻结面零耦合。

- 删除 `PluginSnapshot.cs`、`PluginStateBlob.cs`、`PluginSnapshotService.cs`、`IPluginStateStage.cs`、`V26SnapshotChecks.cs`，撤销 `VerifyFramework` 一行注册 → 回到 V2-5 状态。
- `WenSettings.CurrentVersion` 退回 1，并删除 `Chains` / `StateBlob` 两个属性 → V1 文件格式原样恢复。
- **注意**：已经写成 V2 的文件在退回 V1 后会被判为「更新版本」而拒绝写入（`CanSave=false`）。这是既有版本保护的正常表现，不是回滚缺陷；退版前应把 `"Version"` 手工改回 1，或删掉 `settings.json` 让其重建。
- `Vst3PluginStage` / `RemoteVst3PluginStage` / `PluginBridgeClient` 的三处改动**不应一并回滚**：它们只是实现了接口与记录了一个路径，不改变任何既有行为。

---

## 8. 已知设计取舍（需要用户知悉）

1. **迁移靠重新保存，不靠改写值。** 见 §2.1。
2. **匹配按 key 不按位置。** 见 §2.2。
3. **两级上限分工。** 见 §2.3。
4. **拆分决策在服务层而非存储层。** 见 §1.2、§5。
5. **侧车与设置文件不是一次原子操作。** 见 §5。
6. **不重建插件链。** `Apply` 只把状态推给已存在的槽位，缺链缺槽位都如实计数。重建属于 V2-7。
7. **component state 未捕获。** 见 U-28，属已知限制而非疏漏。
8. **`NoteChanged()` 会替调用方检查 `CanSave`。** 直接改设置对象的调用者没有别的地方能做这个检查，交给它是更安全的一侧。

---

## 9. 下一步

`V2-7 UI 集成`：把轨道、插件链、延迟报告与快照接上界面，并完成 `PluginSnapshotService.Apply` 所需的链重建（加载 DLL、实例化、按 `BinaryPath` / `ClassId` 匹配）。**不得使用假数据、静态 Meter 或只在 Demo 中工作的按钮。**
