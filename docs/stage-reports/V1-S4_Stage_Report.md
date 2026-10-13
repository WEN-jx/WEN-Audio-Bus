# WEN Audio Bus — Stage 4 阶段报告：默认设备变化与 Session 生命周期

| 项目 | 内容 |
|---|---|
| 阶段 | **Stage 4 — 默认设备变化与 Session 生命周期** |
| 日期 | 2026-10-13 |
| 起点 | `8f054e7`（Stage 3 检查点） |
| 结论 | **PASS**（70/72；2 项如实标 **BLOCKED**；**产品业务代码零改动**） |

---

## 1. 阶段目标核对

| 目标 | 达成 |
|---|---|
| 默认设备变化**安全处理** | **静态验证通过**（`S4-STA-001/002/003/004`）+ **运行期**（`S4-RUN-001/002`）；**真实切换设备见 §7** |
| 外部修改同步 | **Stage 2 已证**（`S2-RUN-003`，`external +2, self +0`） |
| Session 创建 | **Stage 2 已证**（`S2-RUN-001`）+ **Stage 4**（`S4-RUN-003`） |
| Session 销毁 | **Stage 2 已证**（`S2-RUN-002`） |
| Session **异常消失** | **运行期验证通过**（`S4-RUN-003`，`Kill` 强杀） |
| UI 状态恢复 | **模型级验证通过**（`S4-MOD-002/004`） |
| 不可用状态清晰提示 | **模型级验证通过**（`S4-MOD-003`，三种不可用条件互相区分） |
| **不**扩展为完整热插拔 | **静态验证通过**（`S4-STA-002/003`：无设备列表、无计时器） |
| **不**新增设备选择 UI | **静态验证通过**（`S4-STA-002`：`MasterVolumeController` 零 `EnumAudioEndpoints`） |
| **不**实现应用级输出路由 | **静态验证通过**（`S4-STA-008`：端点/会话控制接口完全分离） |
| 不破坏真实音频设备配置 | **达成**：全程未修改任何系统设置（见 §7） |

---

## 2. 当前代码与实际功能检查

本阶段通读的实现（**只读**）：

- `Core/Audio/MasterVolumeController.cs`（678 行，M9 重写）—— 唯一跟默认端点的主音量控制器。
  - `ResolveDefaultEndpoint(initial)`：`GetDefaultAudioEndpoint(eRender, **eConsole**)`；同设备且已绑定 → 只 `ReadState()`（**不churn COM**）；`finally { SafeRelease(device); }` **唯一**负责释放 `IMMDevice`；**从不持有** `IMMDevice`。
  - `DeviceNotificationSink : IMMNotificationClient` —— **仅** `OnDeviceStateChanged`（限被跟踪设备）、`OnDeviceRemoved`（限被跟踪设备）、`OnDefaultDeviceChanged`（**仅 `flow==eRender && role==eConsole`**）触发 `NotifyFromDevice()`；`OnDeviceAdded` / `OnPropertyValueChanged` **刻意空操作**。
  - `TrySetVolume/TrySetMute` 写失败 → `RecoverAfterWriteFailure()`：`SetUnavailable()` → `DropEndpoint()` → `ResolveDefaultEndpoint(initial:false)`（**重取一次**）。
  - `ReadState()` 读失败 → `LastError="endpoint volume could not be read"` + `SetUnavailable()` —— **读不到 ≠ 0**。
  - 重新解析只可能来自 `Start()` / `Refresh()` / `RecoverAfterWriteFailure()` —— **零计时器**。
- `Core/Audio/EndpointVolumeControl.cs`（233 行）—— 端点写入类型，`IAudioEndpointVolume`；`TryRead` 非有限值 → `volume = 1f; return false;`（**不谎报 0**）；`Release()` 先 `UnregisterControlChangeNotify` 再释放。
- `Core/Audio/AudioSessionDiscovery.cs` —— `OnSessionStateChangedFromCom` 收到 `Expired` → `RemoveSession(instanceId)`；`OnSessionDisconnectedFromCom` → `_sessions.Remove(instanceId)`；`ReadSession` 遇 `Expired` 直接 `return null`。
- `Core/Apps/AudioAppModel.cs`（570 行）—— **`_apps` 无任何 `Remove`/`Clear`** → 身份**永不删除**（不删除原则）。

**关键结论**：Stage 4 要求的能力在 **M9** 中已实现且与宪法 §4.4 一致（**最小设备安全行为**，**不是**设备生命周期管理器）。

---

## 3. 实施必要修改

**产品代码：零改动。**

本阶段仅**扩展验证器**（`tools/WenBusVerify/`，+1 文件 / 改 1 文件）：

| 文件 | 变更 | 说明 |
|---|---|---|
| `Stage4Checks.cs` | **新增**（约 560 行） | 8 个 Static 用例 + 4 个 Model 用例 + 4 个 Runtime 用例 |
| `VerifyFramework.cs` | +1 行 | 把 Stage 4 用例加入发现列表 |

**为何产品代码无需改动**：默认设备安全处理、外部修改同步、Session 生命周期与不可用提示
**全部已存在且正确**。施工单要求「优先复用现有可靠实现」——本阶段继续**以证据取代改动**。

> 本阶段**未新增**任何计时器 / 线程 / 动画；`S1-STA-005`（3 计时器 + 1 线程）继续通过。

---

## 4. 构建验证

```
dotnet build tools/WenBusVerify/WenBusVerify.csproj -c Release -o E:\Temp\wenbusverify\bin

已成功生成。
    0 个警告
    0 个错误
```

→ **BUILD PASS**（输出到项目外目录）。

---

## 5. 对应测试（本阶段新增 16 用例）

### 5.1 Static（8）—— 设备安全与生命周期接线

| ID | 断言 | 实测 |
|---|---|---|
| S4-STA-001 | 设备通知**只**对默认渲染控制台设备生效 | `eRender + eConsole gate present; exactly 3 of the 5 slots react` |
| S4-STA-002 | 只跟默认端点，**从不建设备列表** | `follows the default render/console endpoint; no device enumeration` |
| S4-STA-003 | 重取只来自启动/通知/写失败，**无计时器** | `1 definition + 3 call sites; no timer drives re-acquisition` |
| S4-STA-004 | 写失败 → 降级不可用 + **重取一次** | 4 个标记齐全（`SetUnavailable` / `DropEndpoint` / `ResolveDefaultEndpoint(initial: false)`） |
| S4-STA-005 | 端点读不到 → 报不可用，**绝不报 0** | `if (!float.IsFinite(volume))` / `volume = 1f;` / `return false;` 齐全 |
| S4-STA-006 | 过期与断开**都**移除 Session | `state == Expired` / `newState == Expired` / `RemoveSession` / `_sessions.Remove` 齐全 |
| S4-STA-007 | 应用身份**永不删除** | `no identity is ever removed from the registry` |
| S4-STA-008 | 端点控制与会话控制**接口完全分离** | `endpoint control and session control use disjoint interfaces` |

### 5.2 Model（4）—— 生命周期与 UI 恢复

| ID | 断言 | 实测 |
|---|---|---|
| S4-MOD-001 | 端点音量钳制边界 | `-0.5 -> 0, 0 -> 0, 0.42 -> 0.42, 1 -> 1, 3.5 -> 1` |
| **S4-MOD-002** | **身份跨丢失/回归保持，且可再次控制** | `identity kept (exe:c:\apps\alpha\player.exe), absent -> NoLiveSession, back at 0.7` |
| S4-MOD-003 | 三种不可用条件互相区分且都不可控 | `SessionHasNoVolume \| MultipleSessions \| NoLiveSession, all not controllable` |
| **S4-MOD-004** | **行呈现随应用来去而恢复** | `row 40% -> -- (with a note) -> 70%` |

> `S4-MOD-002/004` 直接覆盖施工单「UI 状态恢复」「不可用状态清晰提示」两条要求。

### 5.3 Runtime（4）—— 真实端点与真实丢失

| ID | 断言 | 实测 |
|---|---|---|
| **S4-RUN-001** | 主音量**跟随系统默认渲染控制台端点** | `control follows {0.0.0.00000000}.{b341d327-...}, matching the independent resolution` |
| **S4-RUN-002** | 同设备重复刷新**不churn、不计设备变化** | `3 refreshes: resolves 1 -> 4, device changes 0 -> 0, subscription kept, device unchanged` |
| **S4-RUN-003** | 进程**被强杀**后会话离开集合 | `session of pid 24532 left the set after an abnormal termination` |
| S4-RUN-004 | 真实切换默认输出设备 | **BLOCKED**（见 §7） |

**S4-RUN-001 的方法**：验证器用**独立解析**（`enumerator.GetDefaultAudioEndpoint(eRender, eConsole)`）
先取得系统默认端点 id **并立即释放**，再启动产品控制器，比对 `master.DeviceId` —— 二者一致。
→ 证明产品**确实跟随系统默认端点**（而非任意设备），且与 Stage 2 的 `S2-RUN-006` 报告同一设备 id（**前后一致**）。

**S4-RUN-002 的意义**：三次 `Refresh()` 后 `resolves 1 → 4`（每次刷新确实重解析）而
`device changes 0 → 0`（**没有虚报设备变化**），`NotificationsSubscribed` 仍为 true、`DeviceId` 不变
→ 证明 M9「同设备不churn COM、不误报设备变化」的**幂等设计**成立。

**S4-RUN-003 的方法**：助手进程播放静音循环后，验证器用 `Kill(entireProcessTree: true)`
**强杀**（非优雅退出），观测其会话在 20 s 内离开发现集合
→ 证明「Session 异常消失」被正确处理。**只作用于验证器自产子进程**。

---

## 6. 回归测试（可复现性）

| 运行 | 结果 | 退出码 |
|---|---|---|
| s4run1 | pass=70 fail=0 skip=0 blocked=2 | 0 |
| s4run2 | pass=70 fail=0 skip=0 blocked=2 | 0 |
| s4run3 | pass=70 fail=0 skip=0 blocked=2 | 0 |

按类型：**Static 29/29**、**Model 24/24**、**Runtime 17/19（2 BLOCKED）**。

→ **三次运行完全一致；Stage 1（24）+ Stage 2（11）+ Stage 3（21）全部同时回归通过，无退化。**

---

## 7. 未做与未验证（NOT VERIFIED，如实声明）

| 项 | 说明 |
|---|---|
| **`S4-RUN-004` 真实切换默认输出设备** | 会**改变用户真实的音频配置**（系统级可见、可能影响正在播放的音频）。Stage 4 自身明确要求「**不能因测试破坏当前真实音频设备配置**」，故**不执行**，如实标 **BLOCKED**。安全处理逻辑改由 `S4-STA-001/002/003/004` + `S4-RUN-002` 覆盖 |
| 多端点下 `eConsole` vs `eMultimedia` 差异 | 本机默认端点对两者相同，**无法区分**角色；只验证了「跟随默认渲染控制台端点」。角色门控由 `S4-STA-001` 静态覆盖 |
| 端点**写**路径 | 同 Stage 2/3：写入会**改变用户系统音量**（可听）。本阶段未要求，继续留待 Stage 5/7（用户在场）验证 |
| 托盘真实交互 | `S3-RUN-003` 仍 **BLOCKED**（受 C-6） |
| `System Sounds` 多端点 → 不可控 | 既有边界 **Q-1**，再次确认。**未擅自改变 M3 硬规则** |
| 产品 UI 运行期行为 | 需真实产品运行 → 受 **C-6** 阻塞 |

---

## 8. 测试产物清理

| 产物 | 位置 | 处置 |
|---|---|---|
| `verify-silence.wav` ×3 | `E:\Temp\wenbusverify\s4run*\` | **已删除** |
| `%TEMP%\wenbusverify-helper\` | `E:\Temp\wenbusverify-helper\` | **已删除** |
| `verify-report.json` ×3 | `E:\Temp\wenbusverify\s4run*\` | **保留**为证据（仓库外） |
| 验证器 / 助手进程 | — | 枚举确认**无残留**（仅用户自身的 pid 20020） |

**仓库内无任何测试产物。** 未触碰用户数据、未修改任何音频设备配置、未清空回收站、未结束任何用户进程。

---

## 9. 阶段结论与 Git 检查点

**Stage 4：PASS（含 2 项如实 BLOCKED）。**

- **BUILD PASS**：0 警告 0 错误。
- **VERIFY PASS**：70/72（Stage 1–4 累计），3 次复现一致。
- **RUNTIME PASS（非破坏性部分）**：默认端点跟随、同设备刷新幂等、异常终止后会话清除均已实测。
- **产品业务代码零改动**；未新增计时器 / 线程 / 动画。
- **未修改任何系统音频设置**；**未触碰** PID 20020。

**未决项**：`S4-RUN-004`（真实切换默认设备）、`S3-RUN-003`（托盘真实交互）—— 均需用户配合。

**下一阶段目标（Stage 5 — Snapshot、持久化与生命周期）**：严守已裁决范围（**仅应用级**，
**不含主音量 / 输出设备**）；验证 Snapshot 创建 / 命名读取 / 恢复 / 删除 / 重复保存 / 数据损坏 /
版本兼容 / 部分应用不存在时恢复 / 应用重启后恢复 / 异常退出；
**不得因恢复失败覆盖用户原有设置**；区分保存成功 / 部分恢复 / 恢复失败。
