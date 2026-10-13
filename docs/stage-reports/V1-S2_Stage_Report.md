# WEN Audio Bus — Stage 2 阶段报告：Core Audio 核心能力完善

| 项目 | 内容 |
|---|---|
| 阶段 | **Stage 2 — Core Audio 核心能力完善** |
| 日期 | 2026-10-13 |
| 起点 | `d9e49ba`（Stage 1 验证体系检查点） |
| 结论 | **PASS**（35/35，3 次复现一致；**产品业务代码零改动**） |

---

## 1. 阶段目标核对

| 目标 | 达成 |
|---|---|
| 应用音频会话发现 | **验证通过**（`S2-RUN-001` 事件驱动发现） |
| 应用身份与进程映射 | **验证通过**（`S2-MOD-002/005`） |
| 音量控制 | **验证通过**（`S2-RUN-003/004`，真实会话） |
| 静音控制 | **验证通过**（`S1-RUN-005` 往返） |
| 主音量控制 | **部分验证**（`S2-RUN-006` 只读；**写路径见 §7**） |
| 音量状态读取 | **验证通过** |
| Session 创建和销毁 | **验证通过**（`S2-RUN-001/002`） |
| 应用退出后的状态清理 | **验证通过**（`S2-RUN-002`、`S2-MOD-003`） |
| COM 资源生命周期 | **验证通过**（`S2-RUN-005`，句柄增长 0） |
| 外部音量修改的同步处理 | **验证通过**（`S2-RUN-003`，`external +2, self +0`） |
| 优先复用现有实现，不重写 | **达成**（见 §3） |

---

## 2. 当前代码与实际功能检查

Stage 1 已确认的实现事实（本阶段继续沿用）：

- `TrySetSessionVolume/Mute` **只写 COM**，观测由 `OnSimpleVolumeChanged` **回调异步**更新 → 写后验证必须泵消息循环。
- `AudioAppRegistry.Sync(IReadOnlyList<AudioSessionSnapshot>)` 为**公开**方法 → 可用合成会话集**确定性**驱动分组/生命周期/资格规则，无需音频设备。
- `MasterVolumeController(Dispatcher, IMMDeviceEnumerator?)` **借用** discovery 的 enumerator → Dispose 顺序必须先 master 后 discovery。
- 本机 3 个活动渲染端点、3 个 System Sounds 会话。

---

## 3. 实施必要修改

**产品代码：零改动。**

本阶段仅**扩展验证器**（`tools/WenBusVerify/`，+1 文件 / 改 2 文件）：

| 文件 | 变更 | 说明 |
|---|---|---|
| `Stage2Checks.cs` | **新增**（约 430 行） | 5 个 Model 用例 + 6 个 Runtime 用例；含 `HelperProcess`（自有测试子进程）与 `RawSessionVolume`（**独立最小枚举**，用于以「非 WEN」方式写会话音量） |
| `VerifyFramework.cs` | +1 行 | 把 Stage 2 用例加入发现列表 |
| `Program.cs` | +12 行 | 新增 `--audio-helper <秒>` 助手模式：播放静音循环，供父进程观测真实应用会话的创建与退出 |

**为何产品代码无需改动**：Stage 2 要求的全部能力在 M2/M3/M7/M9 中**已实现且正确**。
施工单明确「优先复用现有可靠实现、不重写没有问题的代码、不为架构整洁制造无价值抽象」——
本阶段因此**以证据取代改动**。这是本阶段的**主要结论**，不是偷懒。

---

## 4. 构建验证

```
dotnet build tools/WenBusVerify/WenBusVerify.csproj -c Release -o E:\Temp\wenbusverify\bin

已成功生成。
    0 个警告
    0 个错误
```

→ **BUILD PASS**（输出到项目外目录，未触碰运行实例锁定的 `bin\Release`）。

---

## 5. 对应测试（本阶段新增 11 用例）

### 5.1 Model（5）—— 确定性，无音频设备

| ID | 断言 | 实测 |
|---|---|---|
| S2-MOD-001 | 同一应用的两个 Session **绝不聚合** | `1 identity, SessionCount=2, MultipleSessions` |
| S2-MOD-002 | 同名不同路径进程**不错误合并** | `2 identities: ...\alpha\player.exe \| ...\beta\player.exe` |
| S2-MOD-003 | Session 消失后**身份保留** | `identity kept, state=Exited, NoLiveSession` |
| S2-MOD-004 | Mixer 资格仅随会话活动变化 | `playing=True, no-live-session=False` |
| S2-MOD-005 | **应用重启**识别为同一身份 | `stable key across restart: exe:c:\apps\alpha\player.exe` |

> `S2-MOD-003/005` 直接覆盖施工单「应用重启后能够重新识别」「应用关闭后正确处理会话」两条要求。

### 5.2 Runtime（6）—— 真实 Core Audio + 自有测试子进程

| ID | 断言 | 实测 |
|---|---|---|
| S2-RUN-001 | 新会话**由事件**发现（非重扫） | `helper pid 4324 discovered as a volume-capable session` |
| S2-RUN-002 | 应用退出后会话**被移除** | `session of pid 6236 removed after exit` |
| **S2-RUN-003** | **外部修改被正确分类** | `external +2, self +0` |
| S2-RUN-004 | 快速连续写入**收敛到最后值** | `settled at 0.5 after 5 rapid writes` |
| **S2-RUN-005** | **COM 资源纪律** | `handles 392 -> 392 (growth 0)` |
| S2-RUN-006 | 主音量绑定默认渲染端点（只读） | `device={0.0.0.00000000}.{b341d327-...}, volume=1, mute=False, notifications subscribed` |

**S2-RUN-003 的方法**：验证器用**自己的最小枚举**（`RawSessionVolume`）拿到会话的 `ISimpleAudioVolume`，
以**外来 EventContext GUID**（`A1B2C3D4-...-FF`）写入 0.37 —— 即**模拟 Windows 音量合成器或第三方程序**的行为。
产品正确计入 `ExternalVolumeChanges`（+2）且 `SelfOriginatedChanges` 不变（+0）。
→ 证明「区分自身回显与外部变化」机制在真实栈上成立。

**测试隔离**：所有运行期写入均作用于**验证器自己启动的助手进程**（`--audio-helper`）或**验证器自身进程**的会话；
**从未写入任何用户应用的会话**，也未修改系统默认设备或端点音量。

---

## 6. 回归测试（可复现性）

| 运行 | 结果 | 退出码 |
|---|---|---|
| s2run1 | pass=35 fail=0 skip=0 blocked=0 | 0 |
| s2run2 | pass=35 fail=0 skip=0 blocked=0 | 0 |
| s2run3 | pass=35 fail=0 skip=0 blocked=0 | 0 |

→ **105 次用例执行全部一致通过；Stage 1 的 24 项同时回归通过（无退化）。**

---

## 7. 未做与未验证（NOT VERIFIED，如实声明）

| 项 | 说明 |
|---|---|
| **主音量写路径** | Stage 2 的「必须测试」清单**未要求**写端点主音量；写入会**改变用户系统音量**（可听）。按「最小扰动」原则，本阶段只做**只读**验证；写路径随 Stage 3/4（UI 就绪、用户在场）一并验证 |
| **Windows 默认设备变化** | 需切换用户默认播放设备（系统级可见变更）。施工单将其列为 **Stage 4** 重点，本阶段**不执行**，Stage 4 覆盖 |
| 「多个同时播放的应用」 | 已由 `S2-MOD-001`（同应用多会话）与 `S2-RUN-001`（真实会话创建）覆盖其**规则**层面；**多真实应用同时播放**的端到端观察属 Stage 3（UI 呈现） |
| 产品 UI 层行为 | 受 **C-6** 阻塞（pid 20020 未授权结束） |
| `System Sounds` 多端点 → 不可控 | 既有边界 **Q-1**，本阶段再次确认（3 个会话）。**未擅自改变 M3 硬规则**——属产品决策，须用户裁决 |

---

## 8. 测试产物清理

| 产物 | 位置 | 处置 |
|---|---|---|
| `verify-silence.wav`（父进程） | `E:\Temp\wenbusverify\s2run*\` | **已删除** |
| `verify-silence.wav`（助手进程） | `%TEMP%\wenbusverify-helper\` | **已删除** |
| `verify-report.json` ×3 | `E:\Temp\wenbusverify\s2run*\` | **保留**为证据（仓库外） |
| 助手进程 | — | 全部由 `HelperProcess.Stop` 收尾；**无残留** |

**仓库内无任何测试产物。** 未触碰用户数据、未清空回收站、未结束任何用户进程。

---

## 9. 阶段结论与 Git 检查点

**Stage 2：PASS。**

- **BUILD PASS**：0 警告 0 错误。
- **VERIFY PASS**：35/35（Stage 1 的 24 项 + Stage 2 的 11 项），3 次复现一致。
- **RUNTIME PASS（会话级）**：会话创建/销毁、事件发现、音量/静音读写、外部变化分类、COM 资源纪律均已实测。
- **产品业务代码零改动**。
- **未触碰** PID 20020。

**下一阶段目标（Stage 3 — Tray 与 Compact Panel）**：完成日常可用操作界面并验证
托盘启动/单击/右键、面板打开关闭、隐藏后进程仍按设计运行、托盘退出真正释放资源、
多次操作不产生重复实例、UI 状态与 Core Audio 状态同步。
**注意**：Stage 3 的 UI 运行期验证需要**实际启动产品**，受 **C-6** 约束 ——
若 pid 20020 未正常退出，相关用例将如实标 **BLOCKED**，其余静态与模型级工作继续推进。
