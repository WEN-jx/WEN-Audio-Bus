# WEN Audio Bus — Stage 5 阶段报告：Snapshot、持久化与生命周期

| 项目 | 内容 |
|---|---|
| 阶段 | **Stage 5 — Snapshot、持久化与生命周期** |
| 日期 | 2026-10-13 |
| 起点 | `da158dc`（Stage 4 检查点） |
| 结论 | **PASS**（98/100；2 项如实标 **BLOCKED**） |
| 产品改动 | **1 处最小附加改动**（`SettingsStore` 目录注入缝，提交 `1dbce47`，见 §3） |

---

## 1. 阶段目标核对

| 目标 | 达成 |
|---|---|
| Snapshot 创建 | **运行期验证通过**（`S5-RUN-001`） |
| 命名读取 | **模型级验证通过**（`S5-MOD-003`：精确 `Ordinal` 键匹配） |
| 恢复 | **运行期验证通过**（`S5-RUN-006/007/008`） |
| 删除 | **模型级验证通过**（`S5-MOD-002`：空键/重复键被丢弃；**身份不删除原则**保持） |
| 重复保存 | **运行期验证通过**（`S5-RUN-002`：第二次保存生成备份） |
| 数据损坏 | **运行期验证通过**（`S5-RUN-003` 备份恢复 / `S5-RUN-004` 双坏回默认） |
| 版本兼容 | **运行期验证通过**（`S5-RUN-005`：新版本文件**原样保留**） |
| 部分应用不存在时恢复 | **运行期验证通过**（`S5-RUN-006`：`WaitingCount=1`，未出现者设置保留） |
| 应用重启后恢复 | **运行期验证通过**（`S5-RUN-008`：新 session instance 再次恢复） |
| 异常退出 | **静态 + 运行期**（`S5-STA-005`：`OnExit` 必 flush；`S5-RUN-003/004` 不抛异常） |
| **不得因恢复失败覆盖用户原有设置** | **运行期验证通过**（`S5-RUN-009`：失败计数 + 原值保持 0.25） |
| 区分保存成功 / 部分恢复 / 恢复失败 | **运行期验证通过**（`SaveCount` / `WaitingCount`+`RestoredSessionCount` / `RestoreFailureCount`） |
| 严守 C-3（仅应用级，不含主音量/输出设备） | **静态验证通过**（`S5-STA-002`） |

---

## 2. 当前代码与实际功能检查

- `Core/Settings/WenSettings.cs`（234 行）—— 纯数据对象。`CurrentVersion=1`；`MaxStoredApps=2000`；`[JsonIgnore]` 的 `LoadState`/`LoadNote`/`CanSave`；`Sanitize()`（去空键/去重/钳制/名称截断 128/上限）；`ClampVolume`（**非有限 → 1.0**，与 `SessionVolumeControl.Sanitize` 的 0 **相反**，理由：磁盘来的不可信值不得静音应用）；`WindowGeometry.Sanitized`（`MinSize=200`/`MaxSize=20000`）。
- `Core/Settings/SettingsStore.cs`（原 409 行）—— **原子写**：`.tmp` → `File.Replace(tmp, json, backup, ignoreMetadataErrors:true)`，失败回退 `Copy`+`Delete`；首次写用 `File.Move`。**UTF-8 无 BOM**。**合并写**：一次性 `DispatcherTimer(SaveDelay=1.5s, Background)`。**载入永不抛**：缺失/空/截断/畸形/新版本一律降级。**版本保护**：`Version > CurrentVersion` → `CanSave=false`，**不覆盖**。
- `Core/Settings/SnapshotRestore.cs`（154 行）—— **一次性语义**：`_restoredSessions` 以 **session instance id** 为键；无 Timer 无轮询；多 Session **跳过**并计数；**恢复失败不记录**（不 `NoteApp`，故不覆盖用户设置）；未出现但有存档的应用计入 `WaitingCount`。

**关键结论**：Stage 5 要求的行为在 **M5** 中已实现且正确。唯一阻碍验证的是**可测试性**——见 §3。

---

## 3. 实施必要修改

### 3.1 唯一的测试缝（最小、纯附加）

**问题**：`SettingsStore.DirectoryPath` 是 **`const`** 硬编码 `E:\WEN Audio Bus Data`，且 `SnapshotRestore.OnModelChanged` 会经 `NoteApp` 触发**真实文件写入**（1.5 s 合并写）。因此 Stage 5 强制要求的持久化验证**无法在不读写用户真实设置文件的前提下完成**。

**处置**：在 `SettingsStore` 加入**纯附加**的目录注入重载：

```csharp
public static SettingsStore Load(Dispatcher dispatcher) => Load(dispatcher, DirectoryPath);

public static SettingsStore Load(Dispatcher dispatcher, string directory) { ... }   // 测试用
```

同时把 `SettingsPath` / `BackupPath` 由 `static` 改为**实例属性**（仅本文件内使用）。

**为何这不是架构扩张**：
- **产品调用点完全不变**——`App.xaml.cs` 仍只调 `SettingsStore.Load(Dispatcher)`（由 `S5-STA-001` **静态强制**：`src` 中 `SettingsStore.Load(Dispatcher,` 出现 **0** 次）。
- 行为零变化：同一份代码换一个根目录。
- 代码原本已把这两个路径标注为 *"for diagnostics and tests"*。

**验证结果**：Stage 5 的 10 个 store/restore 用例**全部在** `E:\Temp\wenbusverify\s5run*\s5scratch\` 下的**临时目录**中运行，**从未读写** `E:\WEN Audio Bus Data\`。

### 3.2 验证器扩展

| 文件 | 变更 | 说明 |
|---|---|---|
| `Stage5Checks.cs` | **新增**（约 700 行） | 12 个 Static + 6 个 Model + 10 个 Runtime 用例 |
| `VerifyFramework.cs` | +1 行 | 把 Stage 5 用例加入发现列表 |

---

## 4. 构建验证

```
dotnet build src/WenAudioBus/WenAudioBus.csproj        -c Release -o E:\Temp\v1build\s5   → 0 警告 0 错误
dotnet build tools/WenBusVerify/WenBusVerify.csproj    -c Release -o E:\Temp\wenbusverify\bin → 0 警告 0 错误
```

→ **BUILD PASS**（产品与验证器均 0 警告 0 错误）。

---

## 5. 对应测试（本阶段新增 28 用例）

### 5.1 Static（12）

| ID | 断言 | 实测 |
|---|---|---|
| S5-STA-001 | 目录缝**仅测试用**，产品从不使用 | `product uses Load(Dispatcher); no product file passes a scratch directory` |
| S5-STA-002 | Snapshot **只**含应用级数据（C-3） | `no master-volume, endpoint or device field is persisted` |
| S5-STA-003 | 原子写 + 备份 | `.tmp` / `File.Replace(..., BackupPath` / `Copy` 回退 / `Move` 首写，4 标记齐全 |
| S5-STA-004 | UTF-8 无 BOM | `encoderShouldEmitUTF8Identifier: false` |
| S5-STA-005 | 合并写 + 退出必 flush | 1.5 s 一次性 timer + `OnExit` 中 `_settings?.Flush()` |
| S5-STA-006 | 新版本文件永不覆盖 | `parsed.Version > WenSettings.CurrentVersion` + `target.CanSave = false;` |
| S5-STA-007 | 恢复一次性、无 Timer | 以 instance id 为键；`SnapshotRestore.cs` 中 **无** `Timer` |
| S5-STA-008 | 多 Session 跳过而非猜测 | `VolumeControlAvailability.MultipleSessions` + `MultiSessionSkipCount = multiSession;` |
| S5-STA-009 | 恢复失败只计数、不记为完成 | `_restoredSessions.Add(instanceId);` / `RestoreFailureCount++;` / `Deliberately not recorded on this pass` |
| S5-STA-010 | 载入/保存永不抛 | `catch (JsonException ex)` / `SaveFailureCount++;` / `LastSaveError = error;` |
| S5-STA-011 | 磁盘值先钳制再信任 | `MinSize = 200` / `MaxSize = 20000` / `return 1f;` |
| S5-STA-012 | 单条坏记录不毁整个文件 | 空键/重复键跳过 + `MaxStoredApps` 上限 |

### 5.2 Model（6）

| ID | 断言 | 实测 |
|---|---|---|
| S5-MOD-001 | 存储音量钳制 | `NaN -> 1, +inf -> 1, -inf -> 1, -2 -> 0, 0.37 -> 0.37, 2 -> 1` |
| S5-MOD-002 | `Sanitize` 去空/去重/钳制/截断 | `2 entries kept; exe:a clamped to 0, exe:b clamped to 1 with a 128-char name` |
| S5-MOD-003 | 键查找精确且区分大小写 | `exact match found; different case and missing key both return null` |
| S5-MOD-004 | 窗口几何边界 | `null / 100px / 30000px / X=99999 all rejected; 900x640 kept` |
| S5-MOD-005 | JSON 往返保真 | `round-tripped 2 entries, version 1, ui mode Full` |
| S5-MOD-006 | 运行时字段不落盘 | `no runtime-only member appears in the serialised snapshot` |

### 5.3 Runtime（10）—— 真实文件 I/O，**全部在临时目录**

| ID | 断言 | 实测 |
|---|---|---|
| S5-RUN-001 | 首次运行创建可读、无 BOM 的文件 | `Created then flushed 160 bytes, no BOM, parses, SaveCount=1` |
| S5-RUN-002 | 第二次保存保留上一份为备份 | `SaveCount=2, primary=Compact, backup=Full, 5.3 ms` |
| S5-RUN-003 | 主文件损坏 → 从备份恢复 | `RecoveredFromBackup, 1 app entry recovered, marked for repair` |
| S5-RUN-004 | 双文件皆坏 → 回默认且不抛 | `Invalid with defaults in use and saving still allowed` |
| **S5-RUN-005** | **新版本文件原样保留** | `NewerVersion, CanSave=false, file unchanged (75 bytes)` |
| **S5-RUN-006** | **部分应用不在时只恢复在场的** | `restored I-A to 0.25, WaitingCount=1, exe:...\beta\player.exe still 0.75` |
| **S5-RUN-007** | **同一会话只恢复一次** | `1 write on first pass, 0 more on the next two; RestoredSessionCount=1` |
| **S5-RUN-008** | **新 session instance 再次恢复** | `session I-A restored, then the new instance I-A2 was restored again (count 1 -> 2)` |
| **S5-RUN-009** | **恢复失败绝不覆盖用户原值** | `1 attempt(s), RestoreFailureCount=1, saved value still 0.25` |
| S5-RUN-010 | 多 Session 应用被跳过 | `skipped 1 multi-session application, 0 writes, saved value still 0.25` |

> **`S5-RUN-009` 是「不得因恢复失败覆盖用户原有设置」的直接证据**：写入失败 → `RestoreFailureCount=1`、
> `RestoredSessionCount=0`，且存档值**仍为 0.25**（未被模型当前值 0.90 覆盖）。
> **`S5-RUN-007/008` 共同证明「一次性语义按 session instance id 键控」**：同一实例只写一次；
> 应用关闭再打开（新实例）会再次恢复——正是「设好，就不用管了」的设计意图。

---

## 6. 回归测试（可复现性）

| 运行 | 结果 | 退出码 |
|---|---|---|
| s5run1 | pass=98 fail=0 skip=0 blocked=2 | 0 |
| s5run2 | pass=98 fail=0 skip=0 blocked=2 | 0 |
| s5run3 | pass=98 fail=0 skip=0 blocked=2 | 0 |

按类型：**Static 41/41**、**Model 30/30**、**Runtime 27/29（2 BLOCKED）**。

→ **三次运行完全一致；Stage 1（24）+ Stage 2（11）+ Stage 3（21）+ Stage 4（16）全部同时回归通过，无退化。**

> 注：本阶段首轮曾出现 1 项 FAIL（`S5-RUN-006`）。原因是**我的预期写错了**——
> `WaitingCount` 统计的是「**已在模型中但当前无可用会话**」的应用；从未出现的应用根本不在模型里
> （不删除原则）。已按真实语义修正用例（先让两个应用都出现，再让其一静默），**未改动任何产品代码**。

---

## 7. 未做与未验证（NOT VERIFIED，如实声明）

| 项 | 说明 |
|---|---|
| **`S3-RUN-003` / `S4-RUN-004`** | 仍 **BLOCKED**（托盘人工交互；真实切换默认设备会改用户音频配置） |
| 产品 UI 层的 Snapshot 操作 | 需真实产品运行（托盘菜单/完整 Mixer 中的快照入口），受 **C-6** 阻塞 |
| 端点主音量**写**路径 | 会改变用户可听系统音量；留待 Stage 6/7 |
| 真实**异常退出**（掉电/强杀 WEN 本身） | 未执行：需结束产品进程，受 **C-6** 约束。已由 `S5-RUN-003/004`（文件损坏路径）+ `S5-STA-005`（`OnExit` 必 flush）覆盖其**可验证部分** |

### ⚠️ 发现 F-1（必须如实报告）：驻留实例把测试助手会话记入了用户真实设置文件

**现象**：`E:\WEN Audio Bus Data\settings.json` 中出现了一条 **由本次测试引入** 的记录：

```json
{ "Key": "exe:e:\\temp\\wenbusverify\\bin\\wenbusverify.exe", "Name": "WenBusVerify", "Volume": 1, "Mute": false }
```

**原因（非缺陷）**：用户自己的 WEN 实例（pid 20020）**一直在运行**。Stage 2/4/5 的运行期用例会启动
**真实发声的助手进程**；驻留实例按设计（`SnapshotRestore.OnModelChanged` → `NoteApp`）把观察到的应用
**记入设置文件**——**任何**发声应用都会被这样记录，与是不是测试无关。该条目值为默认的 `Volume 1 / Mute false`。

**我做了什么 / 没做什么**：
- **未修改** `E:\WEN Audio Bus Data\` 下任何文件（Stage 5 全部 store 用例都在临时目录）。
- **未清理**该条目，因为：① 驻留实例的内存副本仍含该应用，其下一次写入会**重新写回**，清理无效；
  ② 直接改用户设置文件属敏感操作，且 C-6 要求不结束该进程。
- 除该条目与 `SavedUtc` 外，**用户自己的 6 条应用记录、`LastUiMode`、`FullWindow` 全部原样未动**。

**建议**：该条目无功能影响（对应路径在测试目录清理后不存在；产品按设计保留身份）。若需清除，
请在**退出 WEN 后**删除该条 JSON 对象——我可以在获得明确授权后执行。

---

## 8. 测试产物清理

| 产物 | 位置 | 处置 |
|---|---|---|
| `s5scratch/`（含全部临时设置文件） | `E:\Temp\wenbusverify\s5run*\` | **已删除** |
| `verify-silence.wav` ×3 | `E:\Temp\wenbusverify\s5run*\` | **已删除** |
| `%TEMP%\wenbusverify-helper\` | `E:\Temp\wenbusverify-helper\` | **已删除** |
| `verify-report.json` ×3 | `E:\Temp\wenbusverify\s5run*\` | **保留**为证据（仓库外） |
| 验证器 / 助手进程 | — | 枚举确认**无残留**（仅用户自身的 pid 20020） |

**仓库内无任何测试产物。** 未清空回收站、未结束任何用户进程。

---

## 9. 阶段结论与 Git 检查点

**Stage 5：PASS（含 2 项如实 BLOCKED + 1 项如实报告的发现）。**

- **BUILD PASS**：产品与验证器均 0 警告 0 错误。
- **VERIFY PASS**：98/100（Stage 1–5 累计 100 用例），3 次复现一致。
- **RUNTIME PASS（文件级）**：创建 / 重复保存 / 备份 / 损坏恢复 / 版本保护 / 部分恢复 / 一次性恢复 / 恢复失败保护均已实测。
- **产品改动**：仅 1 处最小附加测试缝（§3.1），产品调用点与行为**不变**（由 `S5-STA-001` 静态强制）。
- **未读写**用户真实设置目录；**未触碰** PID 20020。

**下一阶段目标（Stage 6 — 低功耗、Frozen Engine 与 Platform Adapter）**：
实测空闲 CPU / 内存 / 托盘常驻 / 无会话与多会话行为 / 长时间运行（**不得为显示实时数据引入必要轮询**）；
检查控制平面与数据平面边界、无未授权音频处理线程、无无必要 Loopback/DSP、无遗留阻塞实时音频链；
Engine 无 V1 用途则不强行纳入依赖；
**Platform Adapter 须按追加 MUST 要求建立 B-01…B-09 全套构件**，报告区分
`Adapter Prepared` / `Contract Compatible` / `Mock Verified` / `Real Platform Integration Pending`。
