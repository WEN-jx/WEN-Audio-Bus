# WEN Audio Bus — V1 Stage 6 阶段报告

| 项目 | 内容 |
|---|---|
| 日期 | 2026-10-13 |
| 阶段 | **Stage 6 — 低功耗与 Frozen Engine / WEN Audio Platform 1.0 接入边界** |
| 对应范围 | `docs/V1/v1-scope.md` **M-09**（低功耗实测）、**M-10**（Engine / Driver 边界）、**M-11**（Platform Adapter 骨架）与 **§6.1 B-01 … B-09** |
| 权威依据 | 正式产品宪法 `docs/Product Constitution.md`（§9）、`docs/V1/v1-scope.md`（§6）、`docs/V1/scope-decisions.md`（C-1…C-6）、**WEN Audio Platform 1.0 实际仓库** |
| 起始提交 | `834d8ff`（Stage 5 验证） |
| 验证器 | `tools/WenBusVerify`（零第三方依赖，故意不入 `WENAudioBus.slnx`） |

---

## 1. 阶段目标核对

用户下达 Stage 6 为**两个工作包**：

| # | 工作包 | 要求 | 本阶段结论 |
|---|---|---|---|
| 1 | 低功耗与 Frozen Engine | 实测空闲 CPU / 内存 / 线程；检查 `DispatcherTimer` 与后台线程；确认无未授权音频处理线程 / Loopback / DSP；确认 Core Audio 控制平面保持轻量；持续运行稳定性测试；**提供原始测量数据** | 已完成，见 §6、§10 |
| 2 | Platform Adapter | 必须**对照 Platform 1.0 实际仓库**，不得凭历史报告猜测接口；完成 Adapter / 契约兼容层 / 独立 App Identity / Capability 适配 / 连接状态与错误处理 / 超时·断连·离线降级 / Mock 实际通信测试 / 身份隔离测试 / Platform 不可用时核心功能正常 | 已完成，见 §4、§6、§10 |

**用户明令的六项验收**：Low Power Verified / Frozen Engine Verified / Adapter Prepared / Contract Compatible / Mock Verified / **Real Platform Integration Pending**（真实联调留在 Stage 8）。逐项证据见 §10。

---

## 2. 前置安全核查（A 部分：用户设置文件）

> 用户要求：① 只读检查；② **不得删除、修改或覆盖任何用户真实设置**；③ **不得通过结束 PID 20020 或任何强制手段解决问题**；④ 说明磁盘状态、已知内存状态与无法确认部分；⑤ 后续测试必须隔离真实用户设置目录。

### 2.1 核查时（施工前，只读，零写入）

| 文件 | 大小 | 修改时间 | SHA-256 |
|---|---|---|---|
| `E:\WEN Audio Bus Data\settings.json` | 1278 B | 2026-10-13 19:16:39.527 +0800 | `901bb284dd5547f657d1c12166ac593f81136e3fc49a5ab5af32b02064c32ac3` |
| `E:\WEN Audio Bus Data\settings.backup.json` | 1278 B | 2026-10-13 19:16:29.025 +0800 | `65252c73a3b4cf3a96326acc9a8c0f1f49a29e7db9b7d23b0ecea02c5343e5c1` |

核查时刻：`2026-10-13 19:23:26 +0800`。内容：`Version 1`、`StartupEnabled true`、`LastUiMode "Full"`、`FullWindow {816,390,928,660}`、`Apps[]` 共 **7 条** = 用户原有 6 条（Telegram Desktop / DoubaoImeSettings / Steam ×2 / Nine_Ball_Roulette / PotPlayer）+ **1 条 Stage 5 遗留的测试助手记录**（`exe:e:\temp\wenbusverify\bin\wenbusverify.exe`）。

**未做任何写入、删除或覆盖；未结束 PID 20020**（进程枚举确认仅 `(20020, WENAudioBus.exe)` 在运行，持有单实例互斥体）。

### 2.2 磁盘状态（施工后复核）

| 文件 | 大小 | 修改时间 | SHA-256 |
|---|---|---|---|
| `settings.json` | 1920 B | 2026-10-13 20:24:06.417 +0800 | `e02fc036a70f76d941ef8802f7a0fd1f4840177f8128457587e948cacc16ab71` |
| `settings.backup.json` | 1920 B | 2026-10-13 20:22:32.743 +0800 | `f172084e78285c9a56750950263453de241f586dcf323a51d3bb66e4a254b55b` |

**文件在测试期间被改写**，但改写者是**用户驻留实例（PID 20020）自身**，不是本阶段测试进程 —— 详见 §11 发现 **F-2**。逐项比对确认：

- 用户原有 **6 条应用记录全部原样保留**（Key / Name / Volume=1 / Mute=false 均未变）；
- `Version 1`、`StartupEnabled true`、`LastUiMode "Full"`、`FullWindow {816,390,928,660}` **全部未变**；
- 仅 `SavedUtc` 更新，`Apps[]` 由 7 条增至 11 条：新增 4 条 = 用户本次会话自己启动的 3 个应用（Chrome / Antigravity / Weixin）+ **1 条 Stage 6 测试助手记录**（`exe:e:\temp\v1build\s6\wenbusverify.exe`）。

**未删除、未修改、未清理该文件中的任何条目**（C-6 与 A 部分第 2 条约束）。清理建议见 §11 F-2。

### 2.3 已知内存状态与无法确认部分

- **已知**：驻留实例 PID 20020 为 Stage 5 时期二进制（早于本阶段新增的 Adapter），持有单实例互斥体 `Local\WENAudioBus.SingleInstance`，其内存中的 App Identity 集合已包含上述测试助手条目，并会周期性（1.5 s 合并写）回写磁盘。
- **无法确认**：该实例内部 `AudioAppRegistry` 的实时条目顺序与 `LastSeen` 时间戳无法在不侵入进程的前提下读取；本报告只对**磁盘落盘结果**作断言。
- **隔离结论**：Stage 6 的全部用例**不读写** `E:\WEN Audio Bus Data\`。验证器输出目录为 `E:\Temp\wenbusverify\s6run*`；Stage 5 的 store 用例继续只在 `s6run*/s5scratch/` 临时目录运行。**测试隔离要求已满足**；2.2 的文件变化是驻留实例对测试助手音频会话的正常观测结果，不是测试进程写盘。

---

## 3. 当前代码与实际功能检查

### 3.1 Bus 侧

- 起始工作区干净，HEAD = `834d8ff`。
- `src/WenAudioBus/Platform/` 现有 5 个文件全部是 **Windows 外壳集成**（托盘 / 单实例 / 窗口定位 / 自启 / 图标），与 WEN Audio Platform **无关**；产品内**不存在任何** Platform 接入代码、IPC 或协议面。
- 产品源码中 `new DispatcherTimer` 实测 **3 处**（`App.xaml.cs:117`、`AudioSessionDiscovery.cs:124`、`SettingsStore.cs:66`），`CoreAudioInterop.cs` 声明的 COM 接口实测 **12 个**，全部属控制平面。

### 3.2 Platform 1.0 侧（**实际仓库，逐字读取**）

路径 `E:\WorkBuddy Ai\2026-10-12-21-01-52\WEN-Audio-Platform`。本阶段**实际读取**（非历史报告）：

| 类别 | 文件 |
|---|---|
| 契约层（9/9） | `Enums.cs`、`Ids.cs`、`PlatformModel.cs`、`AssetModel.cs`、`EventsModel.cs`、`TasksModel.cs`、`MetadataModel.cs`、`JsonRpcModel.cs`、`IdConverters.cs` |
| 协议层 | `Framing.cs`、`PipeConnection.cs`、`PipeServer.cs`、`ProtocolHandler.cs` |
| 客户端 | `WEN.Audio.SDK/PlatformClient.cs`、`PipeTransport.cs`、`SdkOptions.cs` |
| 安全 / 授权 | `WEN.Audio.Security/Security.cs`（`ApplicationRegistry` / `AuthorizationService` / `PipeSecurityConfig`） |
| Host | `WEN.Audio.Platform/Program.cs`、`HostApplication.cs` |
| 规范 | `docs/Spec/api-reference.md`、`handoff/ThirdParty_Integration_Guide.md` |

**实测确认的公开契约（本 Adapter 只用到前 5 个方法）**：

| 项 | 实测值 |
|---|---|
| 管道名 | `WEN.Audio.Platform.v1`（`PipeNames.V1`） |
| 帧 | 单行 UTF-8 JSON + `\n`，上限 `16 * 1024 * 1024` |
| 协议 | JSON-RPC 2.0，camelCase，枚举字符串，null 省略 |
| 方法总数 | **26**（冻结） |
| 免令牌方法 | `Ping` / `RegisterApplication` / `GetPlatformInfo` / `CheckCompatibility` |
| 注册返回 | `RegistrationResult { token, platform: PlatformInfo }` |
| 能力枚举 | `Capability` **15 值**，全部为音频**资产**操作 |
| `ApplicationKind` | 7 值（`SoundCleaner`…`Tool = 6`） |
| `ConnectionState` | 5 值（`Disconnected`…`Unavailable`） |
| 错误码 | 标准区间 + `-32001…-32050` 自定义区间 |
| **Host 可执行文件** | `src/WEN.Audio.Platform/bin/Debug/net10.0-windows/WEN.Audio.Platform.Host.exe` **已构建存在** |

> ⚠️ Host 可执行文件的存在意味着宪法 §9.4 的「真实可运行实现」条件**已具备**。本阶段**未运行该 Host**：真实联调属 Stage 8，且运行它会写入 Platform 自己的 SQLite 数据目录（§9.5 禁止修改 Platform 项目）。该发现记录为 Stage 8 的解锁信息。

---

## 4. 实施修改

### 4.1 产品新增：`src/WenAudioBus/Integration/`（3 文件，全部新增）

| 文件 | 行数 | 职责 | 对应构件 |
|---|---|---|---|
| `PlatformContract.cs` | 305 | 契约镜像：管道名 / 帧上限 / 5 个方法名 / 12 个错误码 / `ConnectionState` / 5 个 DTO / JSON 策略 / **Bus 自身身份** | B-02、B-03、B-04、B-06 |
| `PlatformConnection.cs` | 340 | 真实 `NamedPipeClientStream` + 真实帧读写 + 请求/响应按 id 匹配 + 有界超时 + 断连通知；**失败即数据，不抛异常** | B-05、B-08 |
| `PlatformAdapter.cs` | 330 | 边界本体：三步握手（注册 → 兼容性 → 身份回读）、状态机、降级、方法白名单漏斗 | B-01、B-05、B-07、B-08 |

**设计要点（为什么不是"占位"）**：

- **真实调用路径**：`PlatformConnection` 使用真实内核命名管道，真实写帧/读帧；Mock 测试中确实发生 3 帧出、3 帧入的真实 IPC（见 S6-RUN-001）。
- **不是空接口**：`Integration/` 内**零 `interface` 声明**（S6-STA-008 强制），`PlatformAdapter` 是具体类，无 DI 容器、无 EventBus、无插件框架（宪法 §9.5）。
- **不是永远成功的 Mock**：Mock 具备 6 种**失败**模式（不兼容 / 注册被拒 / 静默 / 握手后断连 / 能力门控 / 跨进程被杀），且**没有"永远成功"模式**。
- **零第三方依赖、零跨仓引用**：产品 `.csproj` 不含任何 `PackageReference` / `ProjectReference` / `WEN.Audio` 引用（S6-STA-007 强制）。
- **方法白名单**：唯一出站漏斗 `CallAsync` 拒绝任何不在 `Methods.Allowed` 中的方法名，**在写帧之前**拒绝（S6-STA-010 强制）—— 从结构上杜绝「发明协议」。

**Bus 自身身份（B-03 / B-04）**：

```
applicationId = "wen.audio-bus"
displayName   = "WEN Audio Bus"
version       = 0.7.0（取自 ProductInfo.Version）
kind          = "Tool"            // ApplicationKind.Tool = 6
capabilities  = []                // 空集是正确申报，不是遗漏
```

`Capability` 枚举的 15 个值全部描述**音频资产**操作（Scan / Organize / Move / Rename / Restore / Hash / Search / Preview / Tag / Publish / AssetManagement / Resolve / ImportPlace / TimelineRead / TimelineWrite）。Audio Bus 控制的是**正在运行的 Windows 应用**，不管理任何音频资产，因此**空能力集是唯一诚实的申报**。由此，Adapter 的契约允许面就是：4 个免令牌方法 + 1 个仅需令牌的 `GetApplicationCapabilities`；资产域、任务域、操作域**按契约不适用**（B-07）。

### 4.2 产品修改：`src/WenAudioBus/App.xaml.cs`（+1 using，+6 行）

```csharp
// 7. WEN Audio Platform boundary (docs/V1/v1-scope.md §6.1, B-01 … B-09).
_platform = new PlatformAdapter();
_ = _platform.ConnectAsync();
```

- **单次、有界、不重试、不 await、不启动 Host 进程**：`ConnectAsync` 内部捕获全部异常并返回 `bool`，最长阻塞 1.5 s（连接）+ 3×3 s（调用），全程在后台线程；**不可能**阻塞 UI 或音频路径。
- `OnExit` 中 `_platform?.Dispose();` 关闭管道，**不等待 Host**。
- 这是产品中**唯一**提及 Platform 的位置（组合根，非核心逻辑）。

### 4.3 验证器新增：`tools/WenBusVerify/PlatformMock.cs` + `Stage6Checks.cs`

- `PlatformMock.cs`（约 430 行）：**Mock Platform**，真实 `NamedPipeServerStream` 服务端，实现真实帧协议、真实 JSON-RPC 2.0、真实方法名/载荷形状/错误码；6 种可配置失败模式；记录收到的每一帧供断言。管道名恒为测试作用域（`WenBusVerify.PlatformMock.<tag>.<guid>`），**绝不可能触及生产管道**。
- `Stage6Checks.cs`（约 1050 行）：**30 个用例**（11 Static / 6 Model / 13 Runtime）。
- `Program.cs`：新增 `--platform-mock <pipe> <mode> <seconds>` 子进程模式（跨进程 Mock Host）。
- `VerifyFramework.cs`：`Discover` 注册 `Stage6Checks`。

### 4.4 验证器修改：`StaticChecks.cs` → `S1-STA-004` **范围修订**（非产品缺陷）

Stage 1 的 `S1-STA-004` 断言「src 中**零** IPC 指示符」，其 Expected 原文即为 *"Zero matches: V1 has no IPC and no Platform adapter **yet**"*。Stage 6（M-11）经用户授权引入 Platform Adapter，该前提被后续授权阶段取代。修订为**限定而非缺失**：

> 所有 IPC 指示符（`NamedPipe` / `PipeStream` / `MemoryMapped` / `JsonRpc` / `JSON-RPC` / `WEN.Audio.Platform` / `System.Net.Sockets` / `CreateFileW`）必须**全部落在 `Integration/` 内**；音频、设置、视图模型、托盘代码不得成为 IPC 客户端。

这是**测试范围随授权范围同步**，不是放宽产品约束 —— 修订后的检查比原来更能反映真实不变量。修订前后实测：5 个命中（`PlatformConnection.cs`×2、`PlatformContract.cs`×3），**全部**在 `Integration/` 内。

---

## 5. 构建验证

```
dotnet build tools/WenBusVerify/WenBusVerify.csproj -c Release -o E:\Temp\v1build\s6
  WenAudioBus -> E:\Temp\v1build\s6\WENAudioBus.dll
  WenBusVerify -> E:\Temp\v1build\s6\WenBusVerify.dll
已成功生成。  0 个警告  0 个错误
```

- 构建输出在**项目外目录** `E:\Temp\v1build\s6`，仓库零污染。
- 产品工程保持 `net10.0-windows` / `UseWPF` / `AssemblyName WENAudioBus` / `Version 0.7.0` / **零 `PackageReference`**。

---

## 6. 用例明细（Stage 6 = 30 项）

### 6.1 Static（11 项，全部 PASS）

| ID | 名称 | 实测 |
|---|---|---|
| S6-STA-001 | 边界不新增计时器与轮询循环 | 全产品 `DispatcherTimer` 仍 **3 处**，`Integration/` **0 处** |
| S6-STA-002 | 产品不存在任何音频处理面 | `CoreAudioInterop.cs` 声明接口**恰为 12 个控制平面接口**；`IAudioClient`/`IAudioRenderClient`/`IAudioCaptureClient`/`IChannelAudioVolume`/`IAudioMeterInformation`/`IPolicyConfig`/`IAudioPolicyConfigFactory`/`ActivateAudioInterfaceAsync`/`AUDCLNT_`/`avrt`/`WasapiLoopbackCapture` **代码中 0 命中**（仅存在于"Deliberately absent"注释块） |
| S6-STA-003 | Frozen Engine 边界成立 | 无 `PackageReference`、无 `archive/` 引用、`WENAudioBus.slnx` **恰 1 个工程** |
| S6-STA-004 | 镜像的传输 / 方法名 / 错误码与 Platform 源码逐字一致 | 管道名、`16 * 1024 * 1024` 帧上限、**5 个方法名**、**12 个错误码**全部匹配 |
| S6-STA-005 | 镜像的载荷形状与枚举与 Platform 源码逐字一致 | `ApplicationRegistration` / `RegistrationResult` / `PlatformInfo` / `CompatibilityResult` 成员名、`ConnectionState` 5 值、`ApplicationKind.Tool = 6`、camelCase + `JsonStringEnumConverter` 全部匹配 |
| S6-STA-006 | App Identity 与 Asset Identity 严格分离 | 产品源码中 `AssetId` / `ContentId` / `sha256:` **0 命中**；申报身份为 `wen.audio-bus` + 空能力集 |
| S6-STA-007 | 产品不对 Platform 建立构建依赖 | 无 `WEN.Audio` 引用、无 `PackageReference`、无 `ProjectReference` |
| S6-STA-008 | 边界是具体类，非接口 / 占位 | `Integration/` **3 个具体文件**，零 `interface I`、零 `NotImplementedException`、零 `TODO`、零 `abstract` |

> **V2 补记（2026-10-19，`8e0cbec`）** —— 上表是 S6 当时的实测结果。V2 之后：
> `S6-STA-001` 仍为 **3 处** `DispatcherTimer`（未新增）；`S6-STA-002` 的允许集变为
> 「控制平面接口 + **只读** `IAudioMeterInformation`」，并且该检查新增了一条更精确的断言：
> 该接口必须声明 `GetPeakValue` 且**不得出现任何 `Set`**。`IAudioClient` / Render / Capture /
> `IChannelAudioVolume` / Loopback / `IPolicyConfig` 等仍为 **代码中 0 命中**。
| S6-STA-009 | 启动接线不可阻塞 / 不可抛出 / 不可被 await | 单次丢弃式 `ConnectAsync()`，`await _platform` **0 命中**，`OnExit` 有 `Dispose` |
| S6-STA-010 | 所有出站方法经过冻结白名单 | 唯一漏斗含 `Allowed.Contains(method, StringComparer.Ordinal)` 前置拒绝 |
| S6-STA-011 | 验证器仍零依赖 | 无 `PackageReference` |

### 6.2 Model（6 项，全部 PASS）

| ID | 名称 | 实测输出 |
|---|---|---|
| S6-MOD-001 | 注册请求序列化为契约的精确形状 | `{"applicationId":"wen.audio-bus","displayName":"WEN Audio Bus","version":"9.9.9","kind":"Tool","capabilities":[]}` |
| S6-MOD-002 | 请求信封为 JSON-RPC 2.0 且省略 null | `{"jsonrpc":"2.0","id":7,"method":"Ping"}`（无 `params`/`result`/`error`） |
| S6-MOD-003 | 注册结果按 Platform 真实形状解析 | 从 `{token, platform:{...}}` 读回 token 与 `platform.protocolVersion` |
| S6-MOD-004 | 兼容性结果按真实形状解析 | `compatible=true`、`reason=null`、两个版本号均读回 |
| S6-MOD-005 | 平台错误是数据且携带平台错误码 | 失败回复 `IsSuccess=false` 且码为 `-32003`；`result=null` 仍判为成功 |
| S6-MOD-006 | 申报身份不含资产身份、不含能力 | `applicationId=wen.audio-bus kind=Tool capabilities=[]` |

### 6.3 Runtime（13 项，全部 PASS）

| ID | 名称 | 原始实测 |
|---|---|---|
| S6-RUN-001 | 真实命名管道上的完整握手 | `Connected`，3 步握手完成，**3 帧出 / 3 帧入**，Host 接受 1 条连接 |
| S6-RUN-002 | 线上不携带任何资产形状与应用键 | 3 帧，仅应用身份；无 `assetId`/`contentId`/`sha256`/`exe:`/`proc:`/`sys:sounds`/`sessionId`/`processId` |
| S6-RUN-003 | 无 Host 时快速、有界、安静地失败 | `false`，**707 ms**（上限 700 ms + 余量），`Unavailable`，记录了原因，`ConnectAttempts=1`，未抛异常 |
| S6-RUN-004 | 协议不兼容被拒绝而非半用 | 拒绝，码 **-32040**，`Unavailable` |
| S6-RUN-005 | 注册被拒时透出平台自身错误码 | 拒绝，码 **-32003** |
| S6-RUN-006 | 握手中的平台错误绝不被伪装为成功 | 拒绝，码 **-32003**，Host 原文 `caller lacks the required capability` 被保留 |
| S6-RUN-007 | 真实跨进程 Host 可用；其死亡只降级不崩溃 | 跨进程握手成功（3 帧读入）→ 杀子进程 → `Unavailable`，原因 `platform connection lost: the Platform host closed the pipe` |
| S6-RUN-008 | 空闲时 Core Audio 控制平面为空转 | settle 3 s（丢弃）后 **0 ms / 6 s**；sessions=7；master available=True |
| S6-RUN-009 | 已连接平台无后台流量、无可测负载 | settle 3 s（丢弃）后 **0 ms / 6 s**；握手后**额外帧 = 0** |
| S6-RUN-010 | 驻留产品实例空闲（只读测量） | pid=20020，**CPU 增量 0 ms / 6 s**；工作集 **146.6 MiB**；私有字节 **145.3 MiB**；线程 **13**；句柄 **1650**；uptime 06:39:30 |
| S6-RUN-011 | 运行期音频面仍只有控制平面 | pid=20020，modules=**144**，`MMDevApi=True`、`AUDIOSES=True`、**`avrt=False`**，`WEN.Audio.*` 在产品=0 / 在验证器=0 |
| S6-RUN-012 | 持续运行不增长 | settle 10 s（丢弃）后 4×10 s：CPU **0 / 0 / 0 / 0 ms**；ws 120.2→119.3 MiB；threads 32→26；handles 695→693；**增长 ws −0.8 MiB / threads −8 / handles −2** |
| S6-RUN-013 | Platform 不可用时本地状态与控制照常工作 | 适配器 `Unavailable`；注册表仍正确给出身份、多 Session 判定与逐应用音量（alpha multi=True，beta volume=0.7） |

---

## 7. 回归测试

| 运行 | 输出目录 | 总计 | PASS | FAIL | BLOCKED |
|---|---|---|---|---|---|
| 首次（暴露缺陷） | `E:\Temp\wenbusverify\s6run1` | 130 | 123 | **5** | 2 |
| 第 2 次 | `E:\Temp\wenbusverify\s6run2` | 130 | **128** | **0** | 2 |
| 第 3 次 | `E:\Temp\wenbusverify\s6run3` | 130 | **128** | **0** | 2 |
| 第 4 次 | `E:\Temp\wenbusverify\s6run4` | 130 | **128** | **0** | 2 |

**按类型（稳定运行）**：Static **52/52**、Model **36/36**、Runtime **40/42**（2 项 BLOCKED）。

**前序阶段全部同时回归通过、零退化**：Stage 1（24）、Stage 2（11）、Stage 3（21）、Stage 4（16）、Stage 5（28）合计 **100 项**全部 PASS。

**两项 BLOCKED（如实标注，非 PASS）**：

- `S3-RUN-003` 托盘真实交互与退出释放 —— 需人工在真实实例上操作，受 C-6 保护（不结束驻留实例）。
- `S4-RUN-004` 真实切换默认输出设备 —— 会改变用户真实音频配置，Stage 4 明令禁止。

**首次运行暴露的 5 个 FAIL 及处理**（全部修复后复现 0 FAIL）：

| FAIL | 性质 | 处理 |
|---|---|---|
| `S1-STA-004` | **真实回归**：Stage 1 的「零 IPC」断言被 Stage 6 合法引入的边界打破 | 将断言修订为**限定**（见 §4.4），不删除、不放宽 |
| `S6-RUN-008` | 测量方法学缺陷：把启动期 JIT 计入了空闲窗口 | 增加 3 s settle 并丢弃，之后 6 s 归零 |
| `S6-RUN-009` | 同上 | 同上 |
| `S6-RUN-011` | **判据用错主体**：对验证器进程判 `avrt`（验证器为自身原因加载 WPF/winmm，连带 `avrt`） | 改为对**产品进程**判定；实测产品 `avrt=False` |
| `S6-RUN-012` | 测量方法学缺陷：首个采样区间含冷启动 | 增加 10 s settle 并丢弃 |

---

## 8. 未做与未验证

| 项 | 状态 | 原因 |
|---|---|---|
| **真实 Platform 双向联调** | **未做**（`Real Platform Integration Pending`） | 用户明令留在 Stage 8；且运行真实 Host 会写入 Platform 的 SQLite 数据目录，属 §9.5 禁止的「修改 Platform」 |
| 真实 Host 进程启动 | 未做 | 同上 |
| 资产域 / 任务域 / 操作域方法 | 未实现、**按契约不适用** | Bus 无资产能力（§9.2），B-07 要求「仅实现正式契约支持的能力」 |
| `SubscribeEvents` 事件订阅 | 未实现、**按契约不适用** | 平台事件全部是资产 / 任务 / 操作事件，与音量控制无关；订阅它们会制造无意义的后台活动（§9.3） |
| 托盘真实交互与退出释放 | BLOCKED | `S3-RUN-003` |
| 真实切换默认输出设备 | BLOCKED | `S4-RUN-004` |
| 主音量**写**路径验证 | 未做 | 会改变用户可听系统音量，需用户授权时机 |
| 安装包 / 卸载 / 升级 | 未做 | Stage 7 |

---

## 9. 测试产物清理

| 对象 | 处理 |
|---|---|
| `E:\Temp\wenbusverify-helper\`（本次运行创建的静音夹具目录） | **已删除** |
| `E:\Temp\wenbusverify\s6run{1..4}\verify-silence.wav` | **已删除** |
| `E:\Temp\wenbusverify\s6run{1..4}\s5scratch\`（空目录） | **已删除** |
| `E:\Temp\wenbusverify\s6run{1..4}\verify-report.json` | **保留**（仓库外证据） |
| `E:\Temp\v1build\s6\` | **保留**（仓库外构建输出） |
| Mock 管道与 `--platform-mock` 子进程 | 随用例结束自动关闭；复核**无残留进程** |
| `E:\Temp\p0probe\modules6.py`（本次取证脚本） | 保留（仓库外） |
| 用户数据 / 回收站 | **未触碰** |

---

## 10. 六项验收结论

### 10.1 Low Power Verified ✅

| 证据 | 实测 |
|---|---|
| 驻留产品实例 CPU（只读） | **0 ms / 6 s**（pid 20020） |
| 控制平面（discovery + master + 7 个真实会话） | **0 ms / 6 s**（settle 后） |
| 已连接平台适配器 | **0 ms / 6 s**，额外帧 **0** |
| 持续运行 40 s（settle 10 s 后） | 4 个区间全 **0 ms**；工作集 **−0.8 MiB**；线程 **−8**；句柄 **−2**（净下降，非增长） |
| 计时器 | 全产品仍 **3 个** `DispatcherTimer`（120 ms 一次性 / 10 s reconcile / 1.5 s 合并写），Adapter **零新增** |
| 后台线程 | 全产品仍 **1 个**阻塞 `Thread`（`SingleInstance`）；Adapter 的读循环随连接存在、随 `Dispose` 结束 |

### 10.2 Frozen Engine Verified ✅

| 证据 | 实测 |
|---|---|
| 构建 | 零 `PackageReference`；`WENAudioBus.slnx` 恰 1 个工程；无 `archive/` 引用 |
| 声明的 COM 接口 | **恰 12 个**，全部控制平面 |
| 代码中的音频处理令牌 | `IAudioClient`/`IAudioRenderClient`/`IAudioCaptureClient`/`IChannelAudioVolume`/`IAudioMeterInformation`/`IPolicyConfig`/`IAudioPolicyConfigFactory`/`ActivateAudioInterfaceAsync`/`AUDCLNT_`/`avrt`/`WasapiLoopbackCapture` **0 命中** |
| 运行期模块（产品进程 pid 20020，144 模块） | `MMDevApi.dll` **已加载**、`AUDIOSES.DLL` **已加载**、`avrt.dll` **未加载**、`WEN.Audio.*` **0** |
| Loopback / DSP | 无捕获、无环路、无 DSP、无驱动 |

### 10.3 Adapter Prepared ✅

`src/WenAudioBus/Integration/` 3 个具体文件（305 + 340 + 330 行）覆盖 **B-01…B-09 全部九项构件**：独立模块边界（B-01）、契约兼容层（B-02）、独立 App Identity（B-03）、身份映射边界（B-04）、连接管理接口（B-05）、Capability 查询与声明（B-06）、事件/任务适配边界（B-07）、错误·超时·断连·降级（B-08）、Mock 测试环境（B-09）。组合根单点接线（§4.2）。零接口、零占位、零 DI/EventBus（S6-STA-008 强制）。

### 10.4 Contract Compatible ✅

**方法学**：契约镜像的每一个常量、成员名与枚举值，均由验证器**逐字比对 Platform 1.0 实际仓库源码**（`PipeConnection.cs` / `Framing.cs` / `JsonRpcModel.cs` / `PlatformModel.cs` / `Enums.cs`）。Platform 仓库不存在时该用例报 **BLOCKED 而非 PASS**（S6-STA-004/005）。

**已比对通过**：管道名、`16 MiB` 帧上限、5 个方法名、12 个错误码、`ConnectionState` 5 值、`ApplicationKind.Tool = 6`、`ApplicationRegistration` 5 成员、`RegistrationResult` 2 成员、`PlatformInfo` 8 成员、`CompatibilityResult` 4 成员、camelCase + 字符串枚举策略。

**⚠️ 发现的规范漂移（Platform 侧文档缺陷，本工程不修改）**：

| # | `docs/Spec/api-reference.md` / `handoff/ThirdParty_Integration_Guide.md` 记载 | 实际源码 | 
|---|---|---|
| 1 | `Ping` 返回 `{ pong, serverTime }` | `ProtocolHandler.cs` 返回 `{ ok = true, serverTime }` |
| 2 | `RegisterApplication` 返回 `{ token, protocolVersion, serverTime }` | 返回 `{ token, platform: PlatformInfo }` |
| 3 | `CheckCompatibility` 返回 `{ compatible, minSupported, serverProtocolVersion, reason? }` | 返回 `{ compatible, reason, protocolVersion, minClientProtocolVersion }` |
| 4 | `GetAsset`/`ResolveAsset`/`GetAssetLocation`/`GetAssetRelationships` 需 `Search`；任务域需 `Organize` | `AuthorizationService.Requirements` 只对 **8 个方法**设能力门控，上述只读方法实际**只需有效令牌** |
| 5 | `ReportOperation` 能力集 `Scan/Organize/Move/Rename/Delete/Restore` | 实际 `Organize/AssetManagement/Scan/Hash/Move/Rename/Restore` |

按宪法 §9.4「**以 Platform 实际公共契约为准**」，本 Adapter **一律以源码为准**；该漂移如实上报，因 §9.5 禁止修改 Platform，不在本工程内修正。

### 10.5 Mock Verified ✅

- Mock 是**真实命名管道服务端**（真实内核 IPC、真实帧协议、真实 JSON-RPC 2.0、真实错误码），**不是内存桩**。
- **实际通信已发生**：`S6-RUN-001` 记录 3 帧出 / 3 帧入；`S6-RUN-007` 为**跨进程** Host（独立子进程），握手成功后杀死子进程并观测降级。
- **不存在"永远成功"路径**：6 种失败模式全部有对应用例，且全部**如实失败**（-32040 / -32003 / 静默超时 / 断连 / 能力门控 / 进程消失）。
- 管道名恒为测试作用域，**不可能**误连生产管道。

### 10.6 Real Platform Integration Pending ⏳（当前状态，不得标记为完成）

- 真实 Host 可执行文件**已存在**（`WEN.Audio.Platform.Host.exe`，宪法 §9.4 条件二已具备），且正式规范存在（条件一已具备）。
- 但本阶段**未运行真实 Host、未做真实双向联调**（用户明令留在 Stage 8）。
- 因此状态**严格为 `Real Platform Integration Pending`**，**不主张** `Real Platform Integration Complete`。
- 需要真实双向通信**并通过恢复测试**后，方可改标 Complete（`docs/V1/v1-scope.md` §6.4）。

---

## 11. 发现

### F-2（重要）：驻留实例把测试助手的会话写入了用户设置文件

- **现象**：`E:\WEN Audio Bus Data\settings.json` 由 1278 B 增至 1920 B，`Apps[]` 由 7 条增至 11 条，其中 **1 条**为本次 Stage 6 测试助手（`exe:e:\temp\v1build\s6\wenbusverify.exe`）。
- **原因**：Stage 2/4 的运行期用例会启动 `--audio-helper` 子进程播放静音 WAV，从而创建**真实音频会话**；用户驻留实例（PID 20020）按设计观测到该会话，并按「App Identity 永不删除」原则记入已知应用集合，随后由 1.5 s 合并写落盘。
- **性质**：**产品既定行为，非数据损坏**。用户原有 6 条应用记录与全部界面 / 几何 / 自启设置**逐项未变**。
- **为何测试隔离无法消除**：写盘者是**驻留实例**，不是测试进程；测试进程本身对 `E:\WEN Audio Bus Data\` **零读写**。
- **本阶段处理**：**未修改、未清理**（C-6 禁结束 PID 20020；改用户设置属敏感操作）。
- **建议（需用户明确授权）**：退出 WEN 后，删除 `Apps[]` 中两条指向 `e:\temp\...\wenbusverify.exe` 的条目即可；其余条目均对应用户真实应用，建议保留。

### F-3：`S1-STA-004` 的范围修订

见 §4.4。属**测试范围随授权范围同步**，非产品缺陷；修订后断言更严格地表达了真实不变量（IPC 必须限定在单一目录内）。

### F-4：`avrt.dll` 判据只对**产品进程**成立

验证器进程为自身原因加载 WPF 与 `winmm`，连带加载 `avrt.dll`；对验证器进程套用该判据会**误判**。实测产品进程（pid 20020，144 模块）`avrt.dll` **未加载**。已修正判据主体（S6-RUN-011）。

### F-5：Platform 规范与实现存在 5 处漂移

见 §10.4。建议（Stage 8 或 Platform 侧）以源码为准更新 `docs/Spec/api-reference.md` 与 `handoff/ThirdParty_Integration_Guide.md`。

### F-6：Platform 1.0 已具备真实可运行实现

`WEN.Audio.Platform.Host.exe` 已构建存在，宪法 §9.4 两个条件**均已具备**。Stage 8 的真实联调**技术上已解锁**（但仍需用户授权，且需避免污染 Platform 数据目录 —— 建议以 `--data-dir <临时目录>` 启动）。

---

## 12. 结论与下一阶段

### 12.1 本阶段结论

- **Stage 6 完成**：工作包 1（低功耗与 Frozen Engine）与工作包 2（Platform Adapter）**全部完成**。
- 构建 **0 警告 0 错误**；完整套件 **130 项：128 PASS / 0 FAIL / 2 BLOCKED**，**连续 3 次可复现**；前序 100 项零退化。
- 六项验收：**Low Power Verified ✅ / Frozen Engine Verified ✅ / Adapter Prepared ✅ / Contract Compatible ✅ / Mock Verified ✅ / Real Platform Integration Pending ⏳**。
- **未伪造任何 PASS**：2 项 BLOCKED 与 1 项 Pending 如实标注；首次运行的 5 个 FAIL 全部如实记录成因与修复方式。

### 12.2 下一阶段目标：Stage 7 — 全量回归、性能与封板

按 `docs/V1/v1-scope.md` §5 封板门槛与 M-14：

1. M-01…M-14 逐项记录（测试编号 / 功能名称 / 条件 / 步骤 / 预期 / 实际 / 证据 / PASS-FAIL-BLOCKED）；
2. 异常与稳定性测试；性能实际测量值；
3. Release x64 构建、正式安装包、卸载方案、配置与 Snapshot 数据保护说明、版本号、Release Notes、V1 用户使用说明、已知限制清单、V2 需求清单。

### 12.3 需用户裁定 / 配合的遗留项（累积）

| # | 事项 | 需要 |
|---|---|---|
| 1 | F-2：设置文件中 2 条测试助手条目 | 退出 WEN 后清理的明确授权 |
| 2 | `S3-RUN-003` 托盘真实交互与退出释放 | 用户人工操作 |
| 3 | `S4-RUN-004` 真实切换默认输出设备 | 用户授权（会改真实音频配置） |
| 4 | 主音量**写**路径验证时机 | 用户授权（会改可听系统音量） |
| 5 | Q-1：多端点 `System Sounds` 不可控 | 是否调整 M3 硬规则 |
| 6 | F-5：Platform 规范漂移 | Platform 侧修正（本工程不改） |
| 7 | P0 阻塞（Platform 仓库无版本控制） | 就地 `git init` / 指向其他仓库 / 维持现状 |

---

*本报告所述全部结论均基于 2026-10-13 的实测输出；原始数据见 `E:\Temp\wenbusverify\s6run2\verify-report.json`（第 3、4 次为 `s6run3` / `s6run4`）。*
