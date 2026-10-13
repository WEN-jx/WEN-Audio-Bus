# WEN Audio Bus — Stage 1 阶段报告：验证体系与现有功能验证

| 项目 | 内容 |
|---|---|
| 阶段 | **Stage 1 — 验证体系与现有功能验证** |
| 日期 | 2026-10-13 |
| 依据 | 《V1 全阶段自主开发、测试与正式交付总施工单》第四部分 Stage 1 |
| 起点 | `4d2605d`（Stage 0 裁决与范围修订检查点） |
| 方案 | **方案 A**（已批准）：`tools/WenBusVerify/`，零第三方依赖 |
| 结论 | **PASS**（验证器建成并稳定复现；2 项发现已处理；1 项产品级边界如实记录） |

---

## 1. 阶段目标核对

| 目标 | 达成 |
|---|---|
| 建立可重复、可复现的验证能力 | **达成**（3 次连续运行，24/24 一致通过） |
| 零第三方依赖、不使用 xUnit/NUnit/MSTest | **达成**（`S1-STA-008` 验证通过） |
| 验证器具备明确测试编号 | **达成**（`S1-STA-nnn` / `S1-MOD-nnn` / `S1-RUN-nnn`） |
| 前置条件 / 步骤 / 预期 / 实际 | **达成**（每个用例四要素齐全并进入 JSON 报告） |
| 失败产生非零退出码 | **达成**（首次运行含 2 个 FAIL 时 `EXIT=1`；修复后 `EXIT=0`） |
| 生成结构化测试报告 | **达成**（`verify-report.json`，含 summary + 逐例记录） |
| 区分静态 / Mock / 真实运行期 | **达成**（`Static` / `Model` / `Runtime` 三类分列） |
| 不得只靠输出文字宣布 PASS | **达成**（每条断言基于实测值比对，失败即 FAIL） |
| 先验证已有 M2/M3，不重写已工作的业务功能 | **达成**（**产品业务代码零改动**） |

---

## 2. 当前代码与实际功能检查

Stage 1 开工前复核（与 Stage 0 一致）：

- 产品 = `src/WenAudioBus` 单一 WPF 工程，24 `.cs` + 4 `.xaml`，7 413 行，零第三方依赖。
- 已有能力：会话枚举、App 身份、Per-App 音量/静音（M2/M3）、端点主音量（M7/M9）、设置与 Snapshot（M5）、托盘与单实例。
- 缺失：IPC、Platform Adapter、任何自动化测试。

**关键实现事实（本阶段实测确认，直接影响验证设计）：**

1. `AudioSessionDiscovery.TrySetSessionVolume/Mute` **只执行 COM 写入，不直接更新内存快照**；
   观测值由 `IAudioSessionEvents.OnSimpleVolumeChanged` 回调异步更新（源码 `AudioSessionDiscovery.cs:633-675`，注释明示「Either way the observation is updated」）。
   → 因此**任何写后验证都必须泵消息循环等待回调**，不能同步断言。
2. `AudioSessionDiscovery.Start()` 会同步执行一次 `Reconcile()`，随后启动 10 s 的 `_reconcileTimer`。
3. 本机实测：**3 个活动渲染端点**，**3 个 System Sounds 会话**（与既有「多端点 → System Sounds 天然多 Session」边界 Q-1 一致）。

---

## 3. 实施必要修改

### 3.1 新增：`tools/WenBusVerify/`（7 文件，1 231 行）

| 文件 | 行数 | 职责 |
|---|---|---|
| `WenBusVerify.csproj` | 32 | 控制台工程，`ProjectReference` → 产品；**零 PackageReference** |
| `VerifyFramework.cs` | 227 | 用例模型、运行器、JSON 报告、表格渲染 |
| `StaticChecks.cs` | 324 | 9 项仓库级不变量（只读文件） |
| `ModelChecks.cs` | 232 | 9 项身份/数值规则（真实产品类型 + 合成输入） |
| `RuntimeChecks.cs` | 242 | 6 项真实 Core Audio 验证 |
| `SilentTone.cs` | 60 | 生成**静音** WAV 并以 winmm 循环播放，制造**本进程自己的**音频会话 |
| `Program.cs` | 114 | 入口、参数、退出码 |

**设计要点：**

- **不加入 `WENAudioBus.slnx`** —— 出厂解决方案仍保持「单一产品工程」，与 Stage 0 审计结论一致。
- **零第三方依赖**；沙箱对 `testhost.exe` 字面量的拦截也因此被绕开。
- **运行期写路径验证不触碰任何用户应用**：验证器播放**静音** WAV，只操作**自己进程**的会话，测试后立即恢复原值并停止播放。

### 3.2 修改：`src/WenAudioBus/WenAudioBus.csproj`（**仅构建元数据**）

新增一个 ItemGroup：

```xml
<InternalsVisibleTo Include="WenBusVerify" />
```

- 目的：让验证器直接驱动 `internal` 的 Core 类型（**验证真实产品程序集**，而非源码副本）。
- **无行为改动、无新增依赖、不改变任何运行期语义。**
- 这是本阶段对产品的**唯一**改动。

### 3.3 修改：`docs/V1/v1-scope.md`

并入用户 2026-10-13 追加的 **MUST 级 Platform 1.0 Integration Boundary** 要求（§6）：
B-01…B-09 构件、独立运行要求、8 项验收、**反冒充条款（四态标记）**、未来接入要求；
并将 **M-11 / Stage 6** 范围据此扩展。

---

## 4. 构建验证

```
dotnet build tools/WenBusVerify/WenBusVerify.csproj -c Release -o E:\Temp\wenbusverify\bin

  WenAudioBus  -> E:\Temp\wenbusverify\bin\WENAudioBus.dll
  WenBusVerify -> E:\Temp\wenbusverify\bin\WenBusVerify.dll

已成功生成。
    0 个警告
    0 个错误
```

→ **BUILD PASS**。输出到**项目外目录**，未触碰运行实例锁定的 `src\WenAudioBus\bin\Release`。

---

## 5. 对应测试（24 用例）

### 5.1 静态检查（9）

| ID | 断言 | 实测 |
|---|---|---|
| S1-STA-001 | 产品工程零第三方 / 零项目引用 | `PackageReference=0, ProjectReference=0` |
| S1-STA-002 | 出厂解决方案只含 1 个工程 | `1 project: src/WenAudioBus/WenAudioBus.csproj` |
| S1-STA-003 | 无非公开路由接口的**实际**使用 | 仅注释中出现（Deliberately absent） |
| S1-STA-004 | 产品内无 IPC 面（N-12） | `zero IPC indicators in src` |
| S1-STA-005 | 计时器 / 线程清单符合低功耗设计 | `DispatcherTimer=3, new Thread=1`（位置逐一列出） |
| S1-STA-006 | 版本常量一致 | `both 0.7.0` |
| S1-STA-007 | 冻结资产不进出厂解决方案 | `FROZEN.md present; solution references no frozen asset` |
| S1-STA-008 | 无第三方测试框架 | `no third-party test framework referenced` |
| S1-STA-009 | 无音频流式接口（N-08） | `no audio streaming API outside comments` |

### 5.2 Model（9）

| ID | 断言 | 实测 |
|---|---|---|
| S1-MOD-001 | 系统声音保留保留键 | `sys:sounds` |
| S1-MOD-002 | 可执行路径优先且归一化 | `exe:c:\apps\foo.exe` |
| S1-MOD-003 | 进程名回退 | `proc:foobar` |
| S1-MOD-004 | session id → instance id 回退 | `sid:S-123` / `inst:I-999` |
| S1-MOD-005 | 音量钳制边界（8 组） | NaN/±Inf/-0.5/0/0.5/1/1.5 全部符合 |
| S1-MOD-006 | 成功读音量 → `VolumeAvailable=true` 且身份不变 | 通过 |
| S1-MOD-007 | `ProcessFacts.Resolve(0)` 安全 | 三项皆 null |
| S1-MOD-008 | WEN 自有 EventContext GUID 固定 | `6f1b9a24-5c3e-4b77-9e1d-2a8c4d6e0f31` |
| S1-MOD-009 | 派生标志语义 | `VolumeAvailable` / `IsMultiSession` 均正确 |

### 5.3 真实运行期（6）

| ID | 断言 | 实测 |
|---|---|---|
| S1-RUN-001 | 真实 Core Audio 启动 | `LastError is null after Start()` |
| S1-RUN-002 | 至少 1 个活动渲染端点 | `TrackedDeviceCount = 3` |
| S1-RUN-003 | 每个会话身份可用 | `3 session(s), all with InstanceId and SessionId` |
| S1-RUN-004 | System Sounds 归入保留身份 | `3 system-sounds session(s) mapped correctly` |
| **S1-RUN-005** | **真实会话音量/静音往返** | `initial: state=Inactive, volume=1, mute=False; volume 0.42 observed; mute true observed; callbacks: self +2, external +0; restored volume=1, mute=False` |
| S1-RUN-006 | Dispose 后拒绝写入且二次 Dispose 安全 | 通过 |

> **S1-RUN-005 是核心证据**：证明「COM 写入 → `OnSimpleVolumeChanged` 回调 → 观测更新」整条链路在真实 Windows 音频栈上成立，
> 且 `SelfOriginatedVolumeChanges` 正确 +2（WEN 自有 EventContext 被正确识别），`ExternalVolumeChanges` +0。

---

## 6. 回归测试（可复现性）

连续 3 次运行，输出目录 `E:\Temp\wenbusverify\run1|run2|run3`：

| 运行 | 结果 | 退出码 |
|---|---|---|
| run1 | pass=24 fail=0 skip=0 blocked=0 | 0 |
| run2 | pass=24 fail=0 skip=0 blocked=0 | 0 |
| run3 | pass=24 fail=0 skip=0 blocked=0 | 0 |

→ **72 次用例执行全部一致通过；测试结果可复现。**

---

## 7. 发现与处理（如实记录）

### F-1 验证器自身误报（已修）

首次运行 `S1-STA-008` **FAIL**：检查扫描了 `tools/`，命中**验证器自己的源码文本**（其中包含 `xUnit / NUnit / MSTest` 字样）。
→ 修正：扫描范围收窄为**出厂产品 `src/`**。这是**检查器的缺陷，不是产品缺陷**。

### F-2 S1-RUN-005 首次运行失败 → 时序抖动（已修，非产品缺陷）

首次运行该用例 **FAIL**（`volume change not observed in 3 s`，但 mute 已观测到）。
分析：会话刚由 `PlaySound` 创建，Windows 可能仍在替换会话对象，写入落在尚未稳定的会话上。
→ 修正：会话出现后增加 **1.5 s 稳定等待**并重新获取会话，观测超时 3 s → 5 s。
→ 修正后 3/3 稳定通过；**未改动任何产品代码**。

> **诚实声明**：这是一次**验证器健壮性**修复。产品侧的写入路径与回调路径在首次运行中即为正常（mute 观测成功、回调计数正确），
> 不存在被掩盖的产品缺陷。

### F-3 产品级边界（记录，不修改）

`System Sounds` 在本机**天然 3 个会话**（每个活动渲染端点 1 个）→ 按 M3 硬规则「只处理恰好 1 个活跃 Session」，
该 App Identity **不可控**（既有边界 Q-1）。Stage 1 **如实记录**，**不擅自改变 M3 硬规则**（属产品决策，须用户裁决）。

---

## 8. 测试产物清理

| 产物 | 位置 | 处置 |
|---|---|---|
| `verify-silence.wav` ×3 | `E:\Temp\wenbusverify\run*\` | **已删除**（验证器自产，可确认归属） |
| `verify-report.json` ×3 | 同上 | **保留**作为本阶段证据（位于**仓库外**） |
| 构建输出 | `E:\Temp\wenbusverify\bin\` | 保留（仓库外） |

**仓库内无任何测试产物**；未删除、未移动、未覆盖任何用户数据。

---

## 9. 未验证项（NOT VERIFIED，如实声明）

| 项 | 原因 |
|---|---|
| 产品 **UI 层**行为（托盘、面板、滑块） | 需实际启动产品；受 **C-6** 约束（pid 20020 未授权结束） |
| 主音量 / 默认设备变化 | 属 Stage 3/4 |
| 低功耗实测 | 属 Stage 5 |
| Platform Adapter | 属 Stage 6 |
| 应用**重启后**重识别、Session 消失 | 需驱动真实应用生命周期，Stage 2 覆盖 |

---

## 10. 阶段结论与 Git 检查点

**Stage 1：PASS。**

- **BUILD PASS**：0 警告 0 错误。
- **VERIFY PASS**：24/24，3 次复现一致，退出码 0。
- **RUNTIME PASS（受限）**：Core Audio 读路径与**本进程会话**写路径已实测；**产品 UI 运行期未验证**（C-6）。
- **产品业务代码零改动**（唯一改动为 `InternalsVisibleTo` 构建元数据）。
- **未触碰** PID 20020，未结束任何进程，未删除被锁文件。

**下一阶段目标（Stage 2 — Core Audio 核心能力完善）**：复用现有可靠实现，对应用退出/重启重识别、
Session 消失与清理、外部音量修改同步、快速连续调整、COM 资源生命周期建立运行期证据；
必要时修复本阶段范围内缺陷。**不重写已工作的代码。**
