# WEN Audio Bus — M9–M11 阶段汇总（M12 之前停止点）

> **依据:** 用户 2026-10-12 六条约束之**第六条**
> **停止点:** **M12 之前** —— 按指令未执行 M12 / M13 / M14
> **汇总区间:** M9（设备安全行为）→ M10（Platform 集成前置核查）→ M11（Snapshot / 主音量审查）
> **起点基线:** `b44b3a6`（M8 收尾）　**终点 HEAD:** `48db94a`
> **产品版本:** `0.6.0`（M7）→ **`0.7.0`**（M9 起）
> **日期:** 2026-10-12

---

## 1. 交付物一览

| 阶段 | 性质 | 代码提交 | 文档提交 | 报告 |
|---|---|---|---|---|
| **M9** | 静态审查 → 最小必要修复 | **`d04a2b4`**（5 文件 +542/−64） | `d55ee96`、`be73652`、`cb5b008` | `M9_Device_Safety.md`（13 节） |
| **M10** | 前置核查（**无代码**） | **无** | `c8f93de`（3 文件 +525/−7） | `M10_Platform_Integration_Review.md`（13 节） |
| **M11** | 审查 + 决策建议（**无代码**） | **无** | `48db94a`（3 文件 +351/−5） | `M11_Snapshot_Master_Volume_Review.md`（13 节） |

**期间代码改动合计：5 文件 +542/−64（全部在 M9）。**

---

## 2. 已经实现的功能（有代码 + 构建证据）

### 2.1 M9 — 设备相关安全行为（最小必要）

| 已实现 | 说明 |
|---|---|
| 设备通知订阅 | `IMMNotificationClient`（官方公开接口，GUID `7991EEC9-7E89-4D85-8390-6C703CEC60C0`）经 `RegisterEndpointNotificationCallback` 订阅；**5 槽位中仅 3 个有实现** |
| 默认输出设备跟随 | `OnDefaultDeviceChanged` **仅在 `flow == eRender && role == eConsole`** 时生效；重解析默认端点 |
| 被跟随设备失效检测 | `OnDeviceStateChanged` / `OnDeviceRemoved` 仅在设备 id **等于被跟随设备**时触发重解析 |
| 安全降级 | 端点不可用时 `IsAvailable = false`，UI 显示 `--`；`DropEndpoint()` 释放控件并**注销端点回调** |
| 写入失败恢复 | `TrySetVolume` / `TrySetMute` 失败 → `RecoverAfterWriteFailure()`：标记不可用 + 释放失效对象 + **重取一次**（不再静默失败） |
| 不持有设备代理 | 设备代理仅用于一次 `Activate`，用完即放（避免 RCW 别名导致引用计数无法归属） |
| 诊断量 | `DeviceId` / `NotificationsSubscribed` / `ResolveCount` / `DefaultDeviceChanges`，并在完整 Mixer 的诊断区新增一行 `master device` |
| 版本 | `0.6.0` → **`0.7.0`**；阶段 `M7 - Master Volume` → `M9 - Device Safety` |

**未引入**（宪法 §4.4 禁止项）：完整热插拔框架、设备列表管理器、独立设备切换 UI、设备属性管理。**新增计时器 0 个**（全仓仍为 3 个）。

### 2.2 M10 / M11 — 无功能实现

M10 与 M11 均为**审查性质**，按约束第三条 / 第四条**未产生任何 Audio Bus 代码**。

---

## 3. 只完成静态审查的部分

| 项 | 阶段 | 完成度 |
|---|---|---|
| M9 缺口识别（对照宪法 §4.4 四项保证） | M9 | ✅ 静态审查完成，四项缺口全部定位 |
| M9 实现代码的正确性 | M9 | ✅ 静态审查完成（含自审修复 2 处缺陷，见 §3.1） |
| Platform 正式接口规范 / SDK / 可运行服务存在性 | M10 | ✅ 静态核查完成 |
| Platform 契约中是否存在 Audio Bus 集成点 | M10 | ✅ 静态核查完成（结论：不存在） |
| M5 Snapshot 与 M7 Master Volume 的现有关系 | M11 | ✅ 静态审查完成（结论：零耦合） |
| 主音量恢复规则 | M11 | ✅ 审查完成（结论：**规则不明确**） |

### 3.1 M9 自审中发现并已修复的两处缺陷（未进入提交）

1. **RCW 双重释放**：初稿在「同设备」分支内释放后又由 `finally` 再次释放 → 已改为交由 `finally` 统一释放。
2. **RCW 别名**：沿用 M7 的「长期持有 `IMMDevice`」写法，在重解析路径下与新代理指向同一 RCW，使引用计数无法归属 → 已改为**不持有设备代理**。

---

## 4. 独立目录构建证据

| 阶段 | 输出目录 | 结果 |
|---|---|---|
| M7 | `E:\WorkBuddy Ai\2026-10-07-22-45-20\m7build\` | 0 警告 0 错误 |
| **M9** | **`E:\WorkBuddy Ai\2026-10-07-22-45-20\m9build\`** | **0 警告 0 错误**（`WENAudioBus.dll` 419,328 字节；`WENAudioBus.exe` 468,480 字节，2026-10-12 23:07） |

构建命令：

```
"C:\Program Files\dotnet\dotnet.exe" build src/WenAudioBus/WenAudioBus.csproj \
  -c Release -o "E:\WorkBuddy Ai\2026-10-07-22-45-20\m9build"
```

**为什么必须用项目外目录**：dev 实例（PID 21860）持有 `src\WenAudioBus\bin\Release\net10.0-windows\WENAudioBus.exe` 的**写锁**，标准构建在复制 apphost 阶段失败（MSB3027 / MSB3021）。构建输出因此落在仓库外，**未污染仓库**。

**M10 / M11 无构建**（无代码改动）。

---

## 5. 运行期未验证清单

### 5.1 阻塞条件（当前仍然有效）

| 项 | 状态 |
|---|---|
| PID 21860 | **存活**，映像 `...\WENAudioBus\src\WenAudioBus\bin\Release\net10.0-windows\WENAudioBus.exe` |
| 该 exe 写权限探测 | **`Permission denied`**（写锁仍存在） |
| 后果 | 任何新构建**启动即被单实例互斥体挡下** → 无法取得任何运行期证据 |
| 用户裁决 | 「保持不动，只做静态验收」（本汇总期间严格遵守约束第一条，未结束该进程、未改登录启动项、未替换其程序文件） |

### 5.2 M9 运行期未验证项（9 项，全部 **NOT VERIFIED**）

1. `IMMNotificationClient` 是否真的被 Windows 回调（订阅是否成功）。
2. 切换默认输出设备后主音量控件是否真的跟随到新设备。
3. 被跟随设备被拔出后是否真的降级为不可用（UI 显示 `--`）并释放失效对象。
4. 设备恢复后是否真的重新绑定成功。
5. 写入失败路径（`RecoverAfterWriteFailure`）是否真能在真实失效场景触发并恢复。
6. M9 新增订阅与重取路径的 COM 引用计数 / 句柄走向（是否无泄漏）。
7. `RecoverAfterWriteFailure` → `ResolveDefaultEndpoint` → `ReadState` → `Changed` 是否存在重入（代码上无递归，未运行验证）。
8. 诊断行 `master device` 的实际输出内容。
9. 版本号 `0.7.0` 是否在窗口 / 托盘 / 程序集属性中正确呈现。

### 5.3 M11 运行期未验证项

- 主音量恢复相关的一切（本阶段未实现）。
- 「Windows 自身是否按端点持久化音量」—— **尝试用只读注册表核实，未能定位到音量电平**，标记 **NOT VERIFIED**，**未作为任何结论的论据**。

### 5.4 验证等级总表

| 等级 | M9 | M10 | M11 |
|---|---|---|---|
| BUILD PASS | ✅ | N/A | N/A |
| STATIC REVIEW PASS | ✅ | ✅ | ✅ |
| TEST PASS | N/A（无测试工程） | N/A | N/A |
| RUNTIME PASS | ❌ NOT VERIFIED | ❌ 实测**失败** | ❌ NOT VERIFIED |
| FUNCTIONAL PASS | ❌ NOT VERIFIED | ❌ NOT VERIFIED | ❌ NOT VERIFIED |

> **M9 不得被读作「设备安全行为已通过功能验收」。** 已验证的只有编译通过、代码静态正确、范围未越界。

---

## 6. Platform 是否具备真实集成条件

### 6.1 结论：**不具备**（BLOCKED，双重原因）

| 原因代码 | 层面 | 说明 |
|---|---|---|
| **`Integration Point Not Defined`** | 契约 | Platform 1.0 的 `ApplicationKind`（7）/ `Capability`（15）/ 协议方法（26）/ `EventType`（19）**均无** Audio Bus 的位置 |
| **`Runtime Environment Unavailable`** | 运行 | 本机管道与单实例互斥体被 Platform **自身遗留的挂起集成测试进程**占用；新 Host 实测 `Another instance is already running`；官方 SDK 客户端实测 `Pipe is broken` |

### 6.2 与 M6 结论的差异（重要）

| 维度 | M6 审计 | M10 实测 |
|---|---|---|
| 正式接口规范 | ❌ 无（仅决策级） | ✅ **有**：`docs/Spec/` 7 份 + `docs/ADR/` 10 份 + `handoff/` 3 份 |
| SDK / 可运行实现 | ❌ 无 | ✅ **有**：`WEN.Audio.SDK` + `WEN.Audio.Platform.Host.exe` + 9 测试工程 + 5 工具 |
| 通信条件 | 无法判断 | ❌ 本机不可用（被自身测试残留占用） |
| Audio Bus 集成点 | 未评估 | ❌ **不存在** |

> **关键**：M6 判定的两个前置条件**现已满足**，但集成仍无法开展 —— 原因从「Platform 没准备好」变成「**Platform 1.0 契约中 Audio Bus 不是当事人**」。**属产品方向问题，须用户裁定。**

### 6.3 已严格遵守的禁令

未发明任何协议 / 方法 / 字段 / 事件；未修改 Platform 项目（**零写入**）；**未创建任何 Mock 或内部 Adapter** 冒充集成；未结束任何进程（含占用 Platform 资源的 `testhost.exe`）。

---

## 7. 当前阻塞 V1 封版的问题

### 7.1 根本性阻塞（1 项）

| # | 阻塞 | 影响阶段 | 性质 |
|---|---|---|---|
| **B-1** | **PID 21860 持有 exe 写锁与单实例互斥体**，任何新构建启动即退出 | **M12 / M13 / M14 全部根本性受阻** | 需用户授权处理（结束进程 / 关闭登录自启 / 其他方式） |

**只要 B-1 不解除，V1 无法封版。** 这不是 M9–M11 引入的问题，期间也未使其恶化。

### 7.2 契约性阻塞（1 项，不阻塞封版）

| # | 阻塞 | 影响 | 性质 |
|---|---|---|---|
| **B-2** | Platform 1.0 无 Audio Bus 集成点 | V1 范围中「Platform 接入边界」项**无可实施内容** | **不阻塞封版**：宪法 §9.3 明确 Audio Bus 不得依赖 Platform 才能启动 |

### 7.3 决策性阻塞（5 项，不阻塞封版）

| # | 待裁定 | 建议 |
|---|---|---|
| **D-1** | Master Volume 是否进入 V1 Snapshot | **不进入** |
| **D-2** | 若进入，存系统主音量还是设备音量 | 两者都不可安全保存；若必须则只能 per-device（需新身份域） |
| **D-3** | 默认设备变化后的恢复规则 | **R3（永不恢复）= 等价于不进入** |
| **D-4** | 是否覆盖用户刚修改的音量 | **会** —— 知情后裁定 |
| **D-5** | 紧凑面板是否加主音量入口 | **不加** |

> D-1 与 D-3 高度耦合，建议**先裁定 D-1**。

### 7.4 阻塞解除后的建议顺序

1. 用户裁定 **B-1** 的处理方式（这是封版的唯一硬前提）；
2. 用户裁定 **D-1**（连带解决 D-2/D-3/D-4）与 **D-5**；
3. 用户裁定 **B-2**（Platform 是否接入、以何身份）；
4. 三者明确后方可进入 M12（V1 全面回归测试）。

---

## 8. 工作区与仓库状态（收尾核对）

| 检查项 | 结果 |
|---|---|
| 分支 | `main` |
| HEAD | `48db94a` |
| `git status --short` | **为空**（干净） |
| 提交纪律 | 全程**显式路径** `git add`，提交前以 `git diff --cached --name-only` 核对；**未使用** `git add .` / `-A` / `commit -am` |
| 冻结资产 `archive\Driver` / `archive\WENAudioEngine` | **未触碰** |
| 其他 WEN 项目（`WEN-Audio-Platform` / `SoundCleaner`） | **未修改**（Platform 零写入） |
| 用户数据（`E:\WEN Audio Bus Data\`） | **未触碰** |
| 回收站 | **未触碰** |
| 仓库内临时文件 | **无** |
| 仓库外证据目录 | `m7build\` / `m9build\`（构建输出）；`E:\Temp\m10probe\` / `E:\Temp\m11probe\`（审查脚本） |
| 新增第三方依赖 | **0** |
| 新增计时器 | **0** |

---

## 9. 明确未执行

按约束第六条，以下**未执行**：

- ❌ **M12**（V1 全面回归测试）
- ❌ **M13**（V1 发布准备）
- ❌ **M14**（V1 最终验收与封版）

并且本汇总期间**未**通过降低验收标准来换取进度：M9 有 9 项运行期项如实标记 NOT VERIFIED；M10 如实标记 BLOCKED 而非以 Mock 冒充；M11 如实暂停实现而非自行假设恢复规则。

---

**汇总状态**：M9 / M10 / M11 完成。**停止于 M12 之前，等待用户裁定。**
