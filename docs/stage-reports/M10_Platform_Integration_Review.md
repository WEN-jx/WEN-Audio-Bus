# WEN Audio Bus — M10 WEN Audio Platform 集成前置核查（阶段报告）

> **Stage:** M10 — WEN Audio Platform 集成（前置核查）
> **授权依据:** 《WEN Audio Bus — V1 连续完成施工总指令（M6.5 → M14）》§六 M10 阶段目标 + 用户 2026-10-12 六条约束之**第三条**
> **前置基线:** `cb5b008`（M9 收尾，分支 `main`，工作区干净）
> **产出提交:** 仅文档 `c8f93de`（见 §12）
> **日期:** 2026-10-12
> **性质:** **前置核查。未修改 Platform 项目，未向 Audio Bus 添加任何集成代码。**
> **结论:** **BLOCKED** —— 双重原因：**`Integration Point Not Defined`**（契约层面）与 **`Runtime Environment Unavailable`**（运行层面）。

---

## 1. 阶段目标与授权依据

M10 目标（施工单 §六）：**核查 WEN Audio Platform 是否已具备开展真实集成的前置条件。**

用户 2026-10-12 约束第三条对本阶段规定了明确的**行为边界**：

> 「优先核查 WEN Audio Platform 的正式接口规范、SDK、可运行服务及真实通信条件。**不得自行发明协议、JSON-RPC 方法或数据字段。不得修改 Platform 项目。** 如果缺少正式接口或实际运行环境，明确标记 BLOCKED，**不得以 Mock 或内部 Adapter 冒充真实集成。**」

因此本阶段要回答四个问题：

| # | 核查项 | 依据条文 |
|---|---|---|
| Q1 | 是否存在**正式接口规范**？ | 宪法 §9.4 前提 1 |
| Q2 | 是否存在 **SDK** 与**可运行服务**？ | 宪法 §9.4 前提 2 |
| Q3 | 是否具备**真实通信条件**？ | 用户约束第三条 |
| Q4 | 该规范中是否存在 **WEN Audio Bus 的集成点**？ | 宪法 §9.1 / §9.2（职责与身份域分离） |

**Q4 是本阶段真正决定性的问题。** 前三个问题回答「Platform 准备好了没有」，第四个问题回答「Platform 有没有给 Audio Bus 留位置」——两者不可互相替代。

---

## 2. 范围与边界声明

| 项 | 说明 |
|---|---|
| 本阶段做 | 只读核查 Platform 的规范 / SDK / 服务 / 通信条件；**只读**探测本机运行环境；形成结论与决策请求 |
| 本阶段**不**做 | 不修改 Platform 项目；不新增 Audio Bus 集成代码；不发明协议、方法、字段或事件；不以 Mock / 内部 Adapter 冒充集成 |
| 不涉及 | Audio Bus 自身的构建与运行期验证（本阶段未改动 Audio Bus 代码） |
| 停止点 | 集成点不存在属**产品方向**问题，按总指令「遇产品方向 / 缺正式接口时**必须停下报告**」处理 |

---

## 3. 前置状态核对

| 检查项 | 结果 |
|---|---|
| 分支 | `main` |
| 前置 HEAD | `cb5b008` |
| 前置工作区 | 干净 |
| M6 审计结论（`docs/Architecture Baseline.md` §6.3） | `Platform Contract Not Available` —— 仅有**决策级**契约，无接口级规范 / SDK / 可运行实现 |
| 本次实测 | **该结论已失效**（见 §5–§7） |

> **重要**：M6 的结论在本阶段开工时**已经不再成立**。Platform 项目在 M6 之后发生了实质推进。本报告据实更新，不沿用旧结论。

---

## 4. 核查方法与证据

全部为**只读**操作：

| 方法 | 用途 |
|---|---|
| 目录遍历（排除 `bin` / `obj`） | 摸清 Platform 现有文件构成 |
| 文档阅读 | `README.md`、`handoff/*`、`docs/Spec/*`、`docs/ADR/*`、`docs/Architecture/*` |
| 源码阅读 | `Contracts\Enums.cs`、`Protocol\Framing.cs`、`Protocol\PipeServer.cs`、`Protocol\PipeConnection.cs`、`Platform\Program.cs` |
| 全仓关键词检索 | `AudioBus` / `Audio Bus` / `WENAudioBus` / `Mixer` / `Volume` / `音量` / `AppIdentity` |
| **隔离探针**（本机实测） | 在项目外临时数据目录启动 Host；用真实命名管道做 JSON-RPC 通信；随后关闭并清理 |
| **官方参考客户端**（本机实测） | 运行 Platform 自带的 `tools\ThirdPartyClient`（构建于官方 `WEN.Audio.SDK`） |
| Win32 只读探测 | `GetNamedPipeServerProcessId` 确认管道服务端进程；`CreateMutexW` + `GetLastError` 确认单实例互斥体归属 |

探针脚本与日志留档于 `E:\Temp\m10probe\`（仓库外，见 §12）。

---

## 5. Q1 — 正式接口规范：**已具备** ✅

Platform 现已具备**接口级**规范，与 M6 时的「仅决策级」相比是实质变化：

| 类别 | 数量 | 文件 |
|---|---|---|
| 正式规范 `docs/Spec/` | **7** | `api-reference.md`、`data-model.md`、`event-protocol.md`、`task-protocol.md`、`error-codes.md`、`state-machines.md`、`schema.md` |
| 架构决策记录 `docs/ADR/` | **10** | ADR-001 … ADR-010 |
| 架构文档 `docs/Architecture/` | 3 | `architecture.md`、`stage0-environment-audit.md`、`stage1-industry-research.md` |
| 接入文档 `handoff/` | 3 | `DeepSeek_Cleaner_Integration_SOP.md`、`Step5_Library_Integration_Spec.md`、`ThirdParty_Integration_Guide.md` |

已确认的**协议要素**（读自 `docs/Spec/` 与源码）：

| 要素 | 值 | 证据 |
|---|---|---|
| 传输 | Windows Named Pipe | ADR-004 |
| 管道名 | `WEN.Audio.Platform.v1` | `PipeConnection.cs` `PipeNames.V1` |
| 单实例互斥体 | `Local\WEN.Audio.Platform.Host` | `PipeConnection.cs` `PipeNames.HostMutex` |
| 编码 | JSON-RPC 2.0 | `docs/Spec/api-reference.md` |
| 帧格式 | **单行 UTF-8 JSON + `\n`** | `Framing.cs` `WriteFrameAsync` / `ReadFrameAsync` |
| 单帧上限 | 16 MiB | `Framing.MaxFrameBytes` |
| 身份 | Asset ID = UUIDv7；Content ID = `sha256:` | ADR-006 |
| 错误码 | `-32700..-32603` 标准 + `-32001..-32050` 平台 | `docs/Spec/error-codes.md` |

> **结论 Q1 = 具备。** 宪法 §9.4 前提 1 已满足。

---

## 6. Q2 — SDK 与可运行服务：**已具备** ✅

| 项 | 状态 | 证据 |
|---|---|---|
| 源码工程 | **8 个** | `Contracts` / `Storage` / `Security` / `Events` / `Tasks` / `Protocol` / `Platform` / `SDK` |
| C# 参考 SDK | **存在** | `src\WEN.Audio.SDK\`：`PipeTransport.cs`、`PlatformClient.cs`、`SdkOptions.cs` |
| 可运行 Host | **存在（已构建）** | `src\WEN.Audio.Platform\bin\Debug\net10.0-windows\WEN.Audio.Platform.Host.exe`（162,304 字节，2026-10-12 22:44） |
| Host 入口 | `Main` + `--data-dir` / `--idle-minutes` / `--verbose` | `src\WEN.Audio.Platform\Program.cs` |
| 测试工程 | 9 个 | `Unit` / `Contract` / `Compatibility` / `Concurrency` / `Integration` / `Migration` / `Performance` / `Recovery` / `Security` |
| 互操作工具链 | 5 个 | `MockLibrary` / `MockCleaner` / `ThirdPartyClient` / `EventSimulator` / `TestRunner` |

> **结论 Q2 = 具备。** 宪法 §9.4 前提 2 已满足。

### 6.1 顺带发现的文档不一致（如实记录，未修改）

`docs/Spec/api-reference.md` 的分节标题对**任务域**标为「（7）」，而其表格实际列出 **8** 个方法（`CreateTask` / `AcceptTask` / `UpdateTaskStatus` / `FailTask` / `CompleteTask` / `GetTaskResult` / `ListPendingTasks` / `CancelTask`）。按表格计数，全协议方法总数为 **26**（5 连接 + 10 资产 + 2 事件 + 8 任务 + 1 操作），与 `README.md`「26 个协议方法」一致，但与同文件「25 API」及分节标题之和（25）不一致。

**仅记录，不修改**（约束第三条禁止修改 Platform 项目）。

---

## 7. Q3 — 真实通信条件：**当前环境不可用** ❌（实测）

### 7.1 现象

本机当前**无法建立可用的 Platform 连接**。三条独立证据：

**证据 A —— 新 Host 无法启动**

在项目外临时数据目录启动官方 Host：

```
WEN.Audio.Platform.Host.exe --data-dir=E:\Temp\wen-platform-m10-probe --verbose
```

Host 立即退出（returncode 0），日志唯一内容为：

```
[Host] Another instance is already running. Exiting.
```

**证据 B —— 官方参考 SDK 客户端失败**

运行 Platform 自带的参考客户端（构建于官方 `WEN.Audio.SDK`）：

```
ThirdPartyClient.exe --search=door
```

结果 `returncode = 1`，堆栈为：

```
System.IO.IOException: Pipe is broken.
   at WEN.Audio.SDK.PipeTransport.SendAsync(...)          PipeTransport.cs:109
   at WEN.Audio.SDK.PipeTransport.CallAsync(...)          PipeTransport.cs:89
   at WEN.Audio.SDK.PlatformClient.CallAsync[T](...)      PlatformClient.cs:275
   at WEN.Audio.SDK.PlatformClient.ConnectAsync(...)      PlatformClient.cs:49
   at ThirdPartyClient.Program.Main(...)                  Program.cs:37
```

即：**官方 SDK 自己连不上本机的 Platform**，且失败点在 `ConnectAsync`。

**证据 C —— 自建客户端可连接但收不到任何响应**

按源码确认的帧格式（单行 UTF-8 JSON + `\n`）写入 `Ping` 后，25 秒内**未收到任何字节**：

```
control  nonexistent pipe openable: False      ← 对照实验，证明探测方法有效
control  nonexistent pipe openable: False
target   real pipe openable     : True         ← 管道确实存在
Ping on live pipe: thread alive after 25s : True ; bytes received : None
```

对照实验很关键：不存在的管道名会被正确判为不可连接，因此「可连接」不是误报。

### 7.2 根因：管道与互斥体被一个遗留的 Platform 测试进程占用

用 `GetNamedPipeServerProcessId` 直接问内核「谁在服务这个管道」：

```
pipe server pid: 27436
  image: E:\WorkBuddy Ai\2026-10-12-21-01-52\WEN-Audio-Platform\tests\Integration\bin\Debug\net10.0-windows\testhost.exe
```

并用 `CreateMutexW` 验证单实例互斥体：

```
CreateMutexW GetLastError = 183 (ERROR_ALREADY_EXISTS)  ->  HELD BY SOMEONE
```

即：**Platform 自己的集成测试进程（`tests\Integration`）正在内存中托管一个 Host**，它：

1. 持有 `Local\WEN.Audio.Platform.Host` 互斥体 → **任何新 Host 都会被拒绝启动**；
2. 拥有 `\\.\pipe\WEN.Audio.Platform.v1` → 管道可连接但**不响应**。

该目录下存在 `TestResults\...\testhost_23004_20261012T222428_hangdump.dmp` —— **一个挂起转储**，与「管道可连但不响应」的现象一致。核查过程中该进程的 PID 发生过变化（7616 → 27436），说明相关测试活动仍在反复启动新的 Host 实例。

> **结论 Q3 = 当前环境不可用。** 这不是 Platform 的设计缺陷判断，而是**本机此刻的实测状态**：其自身的测试残留占用了单实例资源。**恢复条件**：该测试进程结束（PID 曾自行消失过一次，管道随后短暂恢复为空闲）。

### 7.3 本阶段对此采取的行动

**未采取任何处置。** 理由：

- 该进程**不是**本项目的产物，也**不属于**用户授权范围；
- 用户约束第一条只保护 PID 21860，**并未**授权结束任何其他进程；
- 按项目纪律「不改其他 WEN 项目、不结束来源不确定的进程」，**如实报告、不擅自处理**。

---

## 8. Q4 — Audio Bus 集成点：**不存在** ❌（决定性）

### 8.1 全仓关键词检索：零命中

在 Platform 全仓（源码 + 文档，排除 `bin` / `obj` / `.git`）检索：

| 关键词 | 命中 |
|---|---|
| `AudioBus` | **0** |
| `Audio Bus` | **0** |
| `WENAudioBus` | **0** |
| `Mixer` | **0** |
| `音量` | **0** |
| `AppIdentity` / `Application Identity` | **0** |
| `Volume` / `volume` | 有命中，但语义为**存储卷**（`LocationState.OfflineVolume`、`VolumeId`），**非音频音量** |

`README.md` 明示首批与规划接入方：

> 首批接入：WEN Sound Cleaner、WEN Sound Library；未来：AAX 插件、Pro Tools/DAW、剪映、第三方。

**WEN Audio Bus 未出现在任何一处。**

### 8.2 契约的四个维度逐项核对

**(a) `ApplicationKind`（应用种类）—— 7 个值，无 Audio Bus**

```
SoundCleaner / SoundLibrary / Daw / Plugin / VideoEditor / ThirdParty / Tool
```

**(b) `Capability`（能力）—— 15 个值，全部面向文件资产**

```
Scan / Organize / Move / Rename / Restore / Hash / Search / Preview / Tag /
Publish / AssetManagement / Resolve / ImportPlace / TimelineRead / TimelineWrite
```

无任何与「运行中的应用」「音频会话」「音量」「静音」相关的能力。

**(c) 协议方法 —— 26 个，全部面向资产 / 事件 / 任务 / 操作**

| 域 | 数量 | 方法 |
|---|---|---|
| 连接与发现 | 5 | `Ping` `RegisterApplication` `GetPlatformInfo` `CheckCompatibility` `GetApplicationCapabilities` |
| 资产域 | 10 | `GetAsset` `ResolveAsset` `SearchAssets` `GetAssetLocation` `GetAssetRelationships` `CreateAsset` `UpdateMetadata` `CreateAssetVersion` `PublishAsset` `UpdateAssetLocation` |
| 事件域 | 2 | `SubscribeEvents` `AcknowledgeEvent` |
| 任务域 | 8 | `CreateTask` `AcceptTask` `UpdateTaskStatus` `FailTask` `CompleteTask` `GetTaskResult` `ListPendingTasks` `CancelTask` |
| 操作域 | 1 | `ReportOperation` |

**(d) `EventType`（事件）—— 19 个，全部面向资产 / 目录 / 库 / 操作 / 任务**

```
AssetCreated / AssetMoved / AssetRenamed / AssetDeleted / AssetRestored /
AssetMetadataChanged / AssetHashUpdated / AssetVersionCreated /
AssetRelationshipCreated / FolderChanged / LibraryChanged /
OperationStarted / OperationCompleted / OperationFailed /
TaskCreated / TaskAccepted / TaskCompleted / TaskFailed / TaskCancelled
```

无任何与「应用开始/停止发声」「会话出现/消失」相关的事件。

### 8.3 判定

**Platform 1.0 的整个契约域是「音频资产（文件）」。WEN Audio Bus 的域是「正在运行的应用程序及其音量」。二者正交。**

这正是宪法 §9.2 早已写明的关系：

| | Platform | Audio Bus |
|---|---|---|
| 身份对象 | 音频**资产**（文件 / 内容） | 正在运行的**应用** |
| 代表标识 | Asset ID（UUIDv7）、Content ID（`sha256:`） | 稳定 App Key（`exe:` / `proc:` / `sid:` / `inst:` / `sys:sounds`） |

契约中**没有** `ApplicationKind`、**没有** `Capability`、**没有** 方法、**没有** 事件可以承载 Audio Bus 的职责。因此：

> **结论 Q4 = 集成点不存在。** 这不是「规范还没写完」，而是「**1.0 契约中 Audio Bus 不是一个当事人**」。

---

## 9. 阶段结论：BLOCKED（双重原因）

| 原因代码 | 层面 | 说明 |
|---|---|---|
| **`Integration Point Not Defined`** | 契约 | Platform 1.0 的 `ApplicationKind` / `Capability` / 方法 / 事件中**均无** Audio Bus 的位置（§8） |
| **`Runtime Environment Unavailable`** | 运行 | 本机管道与单实例互斥体被 Platform 自身遗留的挂起测试进程占用；新 Host 无法启动；官方 SDK 客户端实测 `Pipe is broken`（§7） |

**与 M6 结论的关系（必须讲清）**：

| | M6 审计 | M10 实测 |
|---|---|---|
| 正式接口规范 | ❌ 无（仅决策级） | ✅ **有**（7 份 Spec + 10 份 ADR） |
| SDK / 可运行实现 | ❌ 无 | ✅ **有**（SDK + Host.exe + 9 测试工程） |
| 通信条件 | 无法判断 | ❌ **本机不可用**（被自身测试残留占用） |
| Audio Bus 集成点 | 未评估 | ❌ **不存在** |

也就是说：**M6 判定的两个「前置条件缺失」现在都已满足，但集成仍然无法开展** —— 原因从「Platform 没准备好」变成了「Platform 没有给 Audio Bus 留位置」。**这是一个产品方向问题，不是工程问题。**

### 9.1 按约束必须明确声明的三件事

1. **未发明任何协议要素**：本阶段未定义、未假设、未编码任何 JSON-RPC 方法、参数、字段或事件名。
2. **未以 Mock 或内部 Adapter 冒充集成**：未创建任何 `Core\Platform\` 适配层、未创建任何假 Platform 客户端。
3. **未修改 Platform 项目**：对 `E:\WorkBuddy Ai\2026-10-12-21-01-52\WEN-Audio-Platform\` **零写入**。探针的数据目录位于 `E:\Temp\`，且在探针退出前已删除。

---

## 10. 未做的事（约束合规逐条核对）

| 用户约束（第三条） | 本阶段执行情况 |
|---|---|
| 优先核查正式接口规范 | ✅ 完成（§5） |
| 优先核查 SDK | ✅ 完成（§6） |
| 优先核查可运行服务 | ✅ 完成（§6 + §7 实测） |
| 优先核查真实通信条件 | ✅ 完成（§7 实测，结论：当前不可用） |
| 不得自行发明协议 / JSON-RPC 方法 / 数据字段 | ✅ **零发明** |
| 不得修改 Platform 项目 | ✅ **零写入** |
| 缺正式接口或运行环境 → 明确标 BLOCKED | ✅ 标记 **BLOCKED**（§9，双重原因） |
| 不得以 Mock 或内部 Adapter 冒充真实集成 | ✅ **未创建任何 Adapter / Mock** |

另按约束第一条（PID 21860 保护）：

| 约束 | 执行情况 |
|---|---|
| 不得结束该进程 | ✅ 未结束；实测其仍存活 |
| 不得修改或删除登录启动项 | ✅ 未触碰 |
| 不得替换其程序文件 | ✅ 未向 `bin\Release` 写入 |
| 不得间接影响该运行实例 | ✅ 未触碰 |

**本阶段亦未结束任何非本项目进程**（包括占用 Platform 资源的 `testhost.exe`）。

---

## 11. 验证分级与证据

| 等级 | 结果 | 说明 |
|---|---|---|
| **BUILD PASS** | **NOT APPLICABLE** | 本阶段未改动 Audio Bus 代码，无构建对象 |
| **STATIC REVIEW PASS** | ✅ | 规范 / SDK / 契约域核查（§5、§6、§8） |
| **RUNTIME PASS** | ❌ **未达成** | 实测结果为**失败**（§7）：无可用 Platform 服务 |
| **FUNCTIONAL PASS** | ❌ **NOT VERIFIED** | 无集成点，无功能可验证 |
| **Platform 集成** | ❌ **BLOCKED** | 双重原因见 §9 |

> **本阶段不得被读作「Platform 集成已完成前置核查并通过」。** 核查**已执行**，结论是 **BLOCKED**，且 BLOCKED 的原因被精确定位到两个可独立验证的事实。

### 11.1 可复现证据清单

| 证据 | 位置 / 命令 |
|---|---|
| 隔离探针脚本 | `E:\Temp\m10probe\probe.py` |
| 探针 Host 日志 | `E:\Temp\m10probe\host.log` |
| 占用者定位脚本 | `E:\Temp\m10probe\whoowns.py` |
| 官方参考客户端 | `...\WEN-Audio-Platform\tools\ThirdPartyClient\bin\Debug\net10.0\ThirdPartyClient.exe --search=door` |
| 规范文档 | `...\WEN-Audio-Platform\docs\Spec\*.md`（7 份）、`docs\ADR\*.md`（10 份） |
| 契约枚举 | `...\WEN-Audio-Platform\src\WEN.Audio.Contracts\Enums.cs` |
| 帧协议实现 | `...\WEN-Audio-Platform\src\WEN.Audio.Protocol\Framing.cs` |

---

## 12. Git 检查点与工程卫生

| 项 | 值 |
|---|---|
| 前置 HEAD | `cb5b008` |
| 代码提交 | **无**（本阶段不产生 Audio Bus 代码改动） |
| 文档提交 | **`c8f93de`** — `docs: add M10 platform integration review`（3 文件 +525/−7） |
| 提交后 `git status --short` | **为空** |

**工程卫生**：

| 检查项 | 结果 |
|---|---|
| Platform 项目是否被修改 | **否（零写入）** |
| Audio Bus 仓库内是否残留临时文件 | **无** |
| 探针产物位置 | `E:\Temp\m10probe\`（**仓库外**，保留作为可复现证据） |
| 探针数据目录 | `E:\Temp\wen-platform-m10-probe\` —— **已在探针退出前删除** |
| 是否结束任何进程 | **否** |
| 是否触碰用户数据 / 回收站 / 冻结资产 | **否** |
| 是否新增计时器 / 第三方依赖 | **否** |

---

## 13. 决策请求与下一阶段前置条件

### 13.1 需要用户裁定的问题（本阶段在此停止）

**问题：WEN Audio Bus 是否应接入 WEN Audio Platform 1.0？**

事实基础：

- Platform 1.0 已具备正式规范、SDK 与可运行实现（§5、§6）；
- 但 Platform 1.0 的契约**完全没有** Audio Bus 的位置（§8）；
- 宪法 §9.2 已规定两者身份域正交，且**严禁**把 App Identity 映射为 Asset ID。

可选项（**本阶段不选，等用户裁定**）：

| 选项 | 内容 | 后果 |
|---|---|---|
| **A. 不接入（推荐作为最小方案）** | V1 保持「Platform 接入边界已定义、当前无集成点、暂不接入」。`Core\Platform\` 不建立 | 零风险；符合宪法 §9.3「Audio Bus 不得依赖 Platform」；但 V1 范围表中的「Platform 接入边界」项需改写为「边界已定义，无集成点」 |
| **B. 由 Platform 侧新增集成点** | 在 Platform 1.0 契约中新增 `ApplicationKind.AudioBus` + 相应能力 / 方法 / 事件 | **属 Platform 侧变更**，超出 Audio Bus 项目权限；需用户（同时是 Platform 所有者）另行决策；且必须先有**接口级**规范再实现 |
| **C. 以「资产消费者」身份只读接入** | Audio Bus 仅用 `SearchAssets` / `Preview` 等 | **不建议**：音量混合器浏览音效库无产品依据，且会把两个正交身份域搅在一起，与宪法 §9.2 精神相悖 |

### 13.2 无论选择哪项，都不应做的事

- 不得自行发明 Platform 的方法 / 字段 / 事件来「凑」出一个集成点；
- 不得把 App Identity 映射为 Asset ID；
- 不得以 Mock 或内部 Adapter 冒充真实集成；
- 不得修改 Platform 项目。

### 13.3 对 V1 封版的影响

| 项 | 影响 |
|---|---|
| V1 功能范围 | **无影响**。宪法 §9.3 明确「Audio Bus 不得依赖 Platform 才能启动」，故 Platform 集成缺失**不阻塞**产品运行 |
| V1 封版 | Platform 集成项保持 **BLOCKED** 并如实记录即可；**不构成封版的额外阻塞**（封版的既有阻塞仍是运行期实例占用，见 M7 §10 / M9 §10） |
| 范围表措辞 | `Architecture Baseline.md` §6.3 与 `Stage Records.md` 的 V1 范围条目需按本报告更新为「契约已具备，但无集成点」 |

### 13.4 下一阶段（M11）前置条件

M11 为 **Snapshot / Startup / UI 整合**，与 Platform 无关，**不受本阶段 BLOCKED 影响**，可继续。其待决问题为：

1. Master Volume 是否应进入 M5 Snapshot；
2. 保存的是「系统主音量」还是「特定设备的音量」；
3. 默认输出设备变化后如何恢复；
4. 是否会覆盖用户刚在 Windows 中修改的音量；
5. 紧凑面板是否增加主音量入口。

按约束第四条：**恢复规则不明确时先形成决策建议并暂停相关实现，不得自行假设。**

---

**报告状态**：M10 完成（前置核查）。**结论 = BLOCKED（`Integration Point Not Defined` + `Runtime Environment Unavailable`）。**
