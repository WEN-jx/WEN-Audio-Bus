# WEN Audio Bus — M9 设备相关安全行为（阶段报告）

> **Stage:** M9 — 设备相关安全行为（最小必要，非完整生命周期）
> **授权依据:** 《WEN Audio Bus — V1 连续完成施工总指令（M6.5 → M14）》§五 M9 阶段目标 + 用户 2026-10-12 六条约束之**第二条**
> **前置基线:** `b44b3a6`（M8 报告哈希回填，分支 `main`，工作区干净）
> **产出提交:** `d04a2b4`（代码） / `d55ee96`（报告） / `be73652`（哈希回填）
> **日期:** 2026-10-12
> **性质:** **静态审查 → 确认缺口 → 最小必要修复。**
> **结论:** **BUILD PASS + STATIC REVIEW PASS**。**运行期 NOT VERIFIED。**

---

## 1. 阶段目标与授权依据

M9 目标（施工单 §五）：**为默认输出设备变化、设备暂时不可用、COM 对象失效提供 V1 最低安全行为。**

用户 2026-10-12 约束第二条对此阶段的**授权边界**作了明确限定，本阶段严格照此执行：

> 「先进行静态审查，检查现有代码对默认输出设备变化、设备暂时不可用及 COM 对象失效的处理。**只有发现明确且属于 V1 最低安全要求的缺口，才允许修改。** 如果没有明确缺口，只形成审计报告，不为了完成 Stage 而新增代码。完整 Device Lifecycle 仍然延后，不得扩大范围。」

因此本阶段的执行顺序是：

1. **先静态审查**（不写任何代码）；
2. 判定是否存在**明确**且属于 **V1 最低安全要求**的缺口；
3. 只有第 2 步为「是」时才修改，且**修改范围严格限定在缺口本身**。

依据条文：产品宪法 **§4.4 设备安全行为（V1 最小范围，M6.5 明确）**。

---

## 2. 范围与边界声明

| 项 | 说明 |
|---|---|
| 本阶段做 | 静态审查既有代码的设备失效处理；修复**经确认属于 §4.4 四项保证**的缺口 |
| 本阶段**不**做 | 设备列表、设备缓存、设备切换 UI、热插拔框架、设备属性管理；不新增计时器；不改动 Session 侧任何行为 |
| 明确延后 | **完整 Device Lifecycle**（用户裁决 **C-2 = `defer`**）；见宪法 §4.1.1 排除表 |
| 不涉及 | 运行期验证（环境阻塞，见 §10）；本阶段**无**任何运行期证据 |

**范围自检**：本阶段新增的 COM 面只有 `IMMNotificationClient` 一个官方公开接口，且其 5 个槽位中**只有 3 个**有实现（`OnDefaultDeviceChanged` / `OnDeviceStateChanged` / `OnDeviceRemoved`），另外 2 个是**刻意的空实现**。没有新增第二个发现栈、第二条 COM 对象链或第二套写入路径（架构红线，`Architecture Baseline.md` §5）。

---

## 3. 前置状态核对

| 检查项 | 结果 |
|---|---|
| 分支 | `main` |
| 前置 HEAD | `b44b3a6` |
| 前置工作区 | 干净（`git status --short` 为空） |
| M8 结论 | PASS（范围收口，未新增功能代码） |
| 既有设备处理代码 | `MasterVolumeController`（M7）：`Start()` 中**一次性** `GetDefaultAudioEndpoint`，此后**不再重取** |
| 既有端点写入类型 | `EndpointVolumeControl`（M7）：`TryRead` / `TrySetVolume` / `TrySetMute` / `Release`，**读失败返回 `false` 而非 0** |

---

## 4. 静态审查方法与证据

全部为**只读检索与人工阅读**，未执行任何代码。

| 检索目标 | 命令/方法 | 命中结果 |
|---|---|---|
| `GetDefaultAudioEndpoint` 调用点 | 全仓 grep | **仅 1 处**：`MasterVolumeController.cs:95`（M7 `Start()` 内） |
| 设备枚举器是否会被重建 | 阅读 `AudioSessionDiscovery` | `_enumerator` 在 `Start()` 内**只赋值一次**，仅在 `Dispose()` 中被置空；**从不重建** |
| `RegisterEndpointNotificationCallback` 声明 | 阅读 `CoreAudioInterop.cs` | M7 及以前为 **`IntPtr pClient` 占位**（L97–98），**从未被调用** |
| `IsAvailable` 的状态迁移 | 全仓 grep | **置 `true`** 仅出现在 `ApplyState`（回调路径）；**置 `false`** 仅出现在 `Start()` 的 `catch` |
| 写入失败的后果 | 阅读 `MasterVolumeController.TrySetVolume` | `control.TrySetVolume` 返回 `false` 时**直接 `return false`**，**不改变任何状态** |
| 计时器数量 | 全仓 grep `new DispatcherTimer` | **3 个**：`App._compactHideTimer` / `AudioSessionDiscovery._reconcileTimer` / `SettingsStore._timer` |

---

## 5. 审查结果（逐项缺口判定）

宪法 §4.4 列出 V1 必须保证的四项，逐项对照 M7 代码：

| # | §4.4 保证 | M7 实现情况 | 判定 |
|---|---|---|---|
| 1 | 能检查当前默认输出设备是否仍然有效 | `Start()` 时取一次；此后**无任何有效性检查** | **缺口** |
| 2 | 默认输出设备变化时，按最小必要逻辑刷新 Master Volume 控制对象 | **完全没有**：`GetDefaultAudioEndpoint` 只调用一次，之后控件永久绑定在旧端点上 | **缺口** |
| 3 | 设备暂时不可用时安全降级（不崩溃、不写入失效对象） | 启动期有 `catch`；但**运行期写入失败被静默吞掉** —— 滑块仍显示旧值，而写入实际未生效 | **缺口** |
| 4 | 恢复后重新获取必要对象，并清理失效的 COM 对象与事件订阅 | **完全没有重取路径**；失效的 COM 对象只有在整个控件 `Dispose` 时才被释放 | **缺口** |

**结论：存在明确缺口，且四项全部直接对应 V1 最低安全要求（宪法 §4.4 明文列举）。** 因此按用户约束第二条，「允许修改」的条件成立。

**缺口性质说明**：四项缺口的共同后果是——**用户切换默认输出设备后，WEN 的主音量控件会静默地作用于一个不再是默认的设备**。这不只是「功能缺失」，而是「控件指向错误对象」，属于安全性问题，而非可选增强。

---

## 6. 修改内容（逐文件）

提交 `d04a2b4`，5 文件 **+542 / −64**。

| 文件 | 改动 | 行数 |
|---|---|---|
| `Core\Audio\CoreAudioInterop.cs` | 新增 `ERole` 枚举、`PropertyKey` 结构、`IMMNotificationClient` 接口；`RegisterEndpointNotificationCallback` / `UnregisterEndpointNotificationCallback` 由 `IntPtr` 占位改为**真实接口**；`GetDefaultAudioEndpoint` 的 role 参数由 `int` 改为 `ERole`；头部注释同步 | +73 / −6 |
| `Core\Audio\MasterVolumeController.cs` | 设备通知订阅、端点重解析、失效降级与重取、诊断量 | +445 / −51 |
| `Core\ProductInfo.cs` | 版本 `0.6.0` → `0.7.0`；阶段 `M7 - Master Volume` → `M9 - Device Safety` | +2 / −2 |
| `ViewModels\MixerViewModel.cs` | 诊断文本新增一行 `master device`（被跟随的设备 id / 订阅状态 / 解析次数 / 设备变更次数） | +11 / −0 |
| `WenAudioBus.csproj` | `<Version>` 同步为 `0.7.0`；范围注释改写为 M9 表述 | +11 / −5 |

### 6.1 `MasterVolumeController` 的新增行为

| 行为 | 实现 | 对应 §4.4 |
|---|---|---|
| 订阅设备通知 | `Start()` 先 `TryRegisterNotifications()` 再首次解析；失败**不致命**（端点仍可用，仅失去自动跟随） | 1 |
| 默认设备变化 | `DeviceNotificationSink.OnDefaultDeviceChanged` **仅在 `flow == eRender && role == eConsole` 时**通知 | 2 |
| 被跟随设备消失 | `OnDeviceStateChanged` / `OnDeviceRemoved` 仅在 id **等于被跟随设备**时通知 | 2 |
| 重解析 | `Refresh()` → `ResolveDefaultEndpoint(initial: false)`：重新 `GetDefaultAudioEndpoint`，**同设备则保留既有控件与订阅**（只重读），**不同设备才重建** | 2 |
| 安全降级 | `SetUnavailable()` 使 UI 显示 `--`；`DropEndpoint()` 释放控件并**注销端点回调** | 3 |
| 写入失败 | `TrySetVolume` / `TrySetMute` 失败 → `RecoverAfterWriteFailure()`：标记不可用 + 释放失效对象 + **重取一次** | 3 |
| 恢复后重取 | `BindEndpoint()` 重新 `Activate` 端点音量并重新订阅 | 4 |
| 清理 | `DropEndpoint()` 注销端点回调并释放；`Dispose()` **先 `UnregisterNotifications()` 再 `DropEndpoint()`** | 4 |
| 线程 | 两个回调均经 `Dispatch()` marshal 回 WPF UI（STA）线程，模型层**无锁** | — |
| 计时器 | **新增 0 个**。全仓仍为 3 个 | — |

### 6.2 一项设计决定：不再持有 `IMMDevice`

M7 版本把 `GetDefaultAudioEndpoint` 返回的 `IMMDevice` 长期保存在 `_device` 字段中。M9 改为**不持有**：

- 设备代理只用于一次 `IMMDevice::Activate`；`Activate` 返回的 `IAudioEndpointVolume` **自带独立 COM 引用**；
- 因此代理在每次解析结束时**立即释放**（`finally { SafeRelease(device); }`）；
- 理由：CLR 对同一 COM 身份**复用同一个 RCW**。长期持有 `_device` 时，下一次 `GetDefaultAudioEndpoint` 可能返回**同一个 RCW 实例**，此时「释放新代理」与「持有旧代理」指向同一引用计数，**无法归属**——轻则泄漏，重则把仍在使用中的对象释放掉。

这一决定同时使「同设备不重建」路径无需做任何 `ReferenceEquals` 特判，逻辑更短。

---

## 7. 与产品宪法 §4.4 的对应

宪法 §4.4 的**禁止**项，逐条确认未触碰：

| §4.4 禁止 | 本阶段情况 |
|---|---|
| 完整热插拔框架 | **未引入**。无 `WM_DEVICECHANGE` 处理、无设备到达/移除的状态机 |
| 复杂设备列表管理器 | **未引入**。不缓存任何设备集合，不保存设备列表 |
| 独立设备切换 UI | **未引入**。`MixerWindow.xaml` 零改动，无任何设备选择控件 |
| 与 V1 无关的设备属性管理 | **未引入**。`OnPropertyValueChanged` 为**刻意的空实现** |

`OnDeviceAdded` 同样为**刻意的空实现**——「新增设备不会因此成为默认设备」，故无可跟随对象。

---

## 8. 验证与证据（严格分级）

| 等级 | 结果 | 证据 |
|---|---|---|
| **BUILD PASS** | ✅ | 见 §8.1 |
| **STATIC REVIEW PASS** | ✅ | 见 §4 / §5 / §7 |
| **TEST PASS** | **NOT APPLICABLE** | 本项目 V1 无自动化测试工程 |
| **RUNTIME PASS** | ❌ **NOT VERIFIED** | 环境阻塞，见 §10 |
| **FUNCTIONAL PASS** | ❌ **NOT VERIFIED** | 同上 |
| **REAL AUDIO PASS** | ❌ **NOT VERIFIED** | 同上 |

> **本阶段不得被读作「设备安全行为已通过功能验收」。** 已验证的只有：编译通过、代码静态正确、范围未越界。**运行时是否真的能在切换默认输出设备后正确跟随，尚未被观察到。**

### 8.1 可复现证据

构建命令（输出到**项目外**目录，规避运行实例对 `bin\Release` 的写锁）：

```
"C:\Program Files\dotnet\dotnet.exe" build src/WenAudioBus/WenAudioBus.csproj \
  -c Release -o "E:\WorkBuddy Ai\2026-10-07-22-45-20\m9build"
```

输出：

```
WenAudioBus -> E:\WorkBuddy Ai\2026-10-07-22-45-20\m9build\WENAudioBus.dll

已成功生成。
    0 个警告
    0 个错误
```

**本阶段全部证据均来自该独立目录构建**（`m9build\`），未使用标准 `bin\Release` 输出。

### 8.2 自审中发现并已修复的两处缺陷

按项目纪律，如实记录本阶段**自己发现并修掉**的问题：

1. **RCW 双重释放**：初稿在「同设备」分支内先 `SafeRelease(device)` 再 `return`，而 `finally` 会再次释放同一变量 → 引用计数被多减一次。**已改为交由 `finally` 统一释放。**
2. **RCW 别名导致引用计数无法归属**：见 §6.2。初稿沿用 M7 的「长期持有 `IMMDevice`」写法，在重解析路径下会与新代理指向同一 RCW。**已改为不持有设备代理。**

两处均在本阶段内发现并修正，**未进入提交**。

---

## 9. NOT VERIFIED 清单

以下项目**没有**任何运行期证据，一律标记 **NOT VERIFIED**：

1. `IMMNotificationClient` 是否真的被 Windows 回调（订阅是否成功）。
2. 切换默认输出设备后，主音量控件是否真的跟随到新设备。
3. 被跟随设备被拔出后，控件是否真的降级为不可用（UI 显示 `--`）并释放失效对象。
4. 设备恢复后是否真的重新绑定成功。
5. 写入失败路径（`RecoverAfterWriteFailure`）是否真的能在真实失效场景下触发并恢复。
6. COM 对象是否无泄漏（M9 新增的订阅与重取路径的句柄/引用计数走向）。
7. 是否存在**重入或递归**：`RecoverAfterWriteFailure` 内部会调用 `ResolveDefaultEndpoint`，而后者又可能触发 `ReadState` → `Changed`。代码上无递归（重取不会再次写入），但**未被运行验证**。
8. 诊断行 `master device` 的实际输出内容。
9. 版本号 `0.7.0` 是否在窗口/托盘/程序集属性中正确呈现。

---

## 10. 环境阻塞（当前仍然有效）

用户 2026-10-12 六条约束之**第一条**要求：PID 21860 保持不动。本阶段**严格遵守**：

| 约束 | 本阶段执行情况 |
|---|---|
| 不得结束该进程 | ✅ 未结束 |
| 不得修改或删除 Windows 登录启动项 | ✅ 未触碰 `Startup\WEN Audio Bus.lnk` |
| 不得替换该进程正在使用的程序文件 | ✅ 未向 `bin\Release` 写入任何文件 |
| 不得通过其他方式间接影响当前运行实例 | ✅ 仅做只读探测（见下） |

**本阶段开工前与收尾时的只读核实**（`OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + 只读写权限探测，均**不修改任何文件**）：

- `OpenProcess(21860)` 成功 → 进程存活；映像路径 `E:\Visualstudio\WENAudioBus\src\WenAudioBus\bin\Release\net10.0-windows\WENAudioBus.exe`。
- 对同一 exe 的写权限探测 → **`Permission denied`** → **写锁仍然存在**。

**后果**：任何新构建都会在启动时被单实例互斥体挡下，**因此 M9 无法取得任何运行期证据**。这与 M7 的判定一致，未发生变化。

---

## 11. Git 检查点

| 项 | 值 |
|---|---|
| 前置 HEAD | `b44b3a6` |
| 代码提交 | **`d04a2b4`** — `M9: follow the default output device`（5 文件 +542/−64） |
| 报告提交 | **`d55ee96`** — `docs: add M9 stage report`（3 文件 +350/−9） |
| 哈希回填提交 | **`be73652`** — `docs: record M9 commit hashes`（2 文件 +6/−5） |
| 提交后工作区 | **为空**（见 §12） |

**提交纪律核对**：全程使用**显式路径** `git add`，提交前以 `git diff --cached --name-only` 核对暂存清单，**未使用** `git add .` / `git add -A` / `git commit -am`。

**未纳入本次提交**：`docs\Architecture Baseline.md`（文档改动，与报告同批提交，以保持「代码」与「文档」的提交边界）。

---

## 12. 工程卫生检查

| 检查项 | 结果 |
|---|---|
| 构建产物 | 全部落在**项目外** `m9build\`，未污染仓库 |
| 仓库内临时文件 | 无 |
| `bin\` / `obj\` | 未新增未忽略文件（`.gitignore` 覆盖） |
| 冻结资产 `archive\Driver` / `archive\WENAudioEngine` | **未触碰** |
| 其他 WEN 项目（`WEN-Audio-Platform` / `SoundCleaner`） | **未触碰** |
| 用户数据（`E:\WEN Audio Bus Data\`） | **未触碰** |
| 回收站 | **未触碰** |
| 新增计时器 | **0 个** |
| 新增第三方依赖 | **0 个** |
| `git status --short`（收尾） | **为空**（哈希回填提交完成后） |

---

## 13. 风险与下一阶段前置条件

### 13.1 本阶段遗留风险

| 风险 | 等级 | 说明 |
|---|---|---|
| 运行期完全未验证 | **高** | §9 全部 9 项。设备安全行为的**核心价值**正是运行期行为，静态审查无法替代 |
| 通知订阅可能静默失败 | 中 | `TryRegisterNotifications` 失败时端点仍可用，仅失去自动跟随。诊断行会显示 `not subscribed`，但**是否真的会显示，未验证** |
| `Refresh()` 触发频率 | 低 | 每次设备状态变化都会重新 `GetDefaultAudioEndpoint`。属事件驱动而非轮询，但**频率未被实测** |
| 阻塞 V1 封版 | **高** | 见 13.2 |

### 13.2 对 V1 封版的影响（沿用 M7 §10 判定，未变化）

| 阶段 | 是否受阻 | 原因 |
|---|---|---|
| M10 | 部分 | Platform 侧缺正式接口（`Platform Contract Not Available`），与运行实例无关 |
| M11 | **运行期受阻** | Snapshot ↔ Master Volume 的恢复行为需真实运行才能验证 |
| M12 | **根本性受阻** | V1 验收矩阵必须运行 |
| M13 | **根本性受阻** | 发布/首启/升级/卸载必须真实启动 |
| M14 | **根本性受阻** | 终审要求全部达标 |

> **结论：只要 PID 21860 不被授权处理，V1 无法封版。** 这不是 M9 引入的问题，M9 也未使其恶化。

### 13.3 下一阶段（M10）前置条件

1. 用户约束第三条要求**优先核查 WEN Audio Platform 的正式接口规范 / SDK / 可运行服务 / 真实通信条件**；
2. 若缺失，**必须明确标记 BLOCKED**，不得以 Mock 或内部 Adapter 冒充真实集成；
3. **不得修改 Platform 项目**。

---

**报告状态**：M9 完成。**BUILD PASS + STATIC REVIEW PASS；运行期 NOT VERIFIED。**
