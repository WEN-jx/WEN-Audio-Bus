# WEN Audio Bus — Stage 3 阶段报告：Tray 与 Compact Panel

| 项目 | 内容 |
|---|---|
| 阶段 | **Stage 3 — Tray 与 Compact Panel** |
| 日期 | 2026-10-13 |
| 起点 | `ff50a1d`（Stage 2 检查点） |
| 结论 | **PASS**（55/56；1 项如实标 **BLOCKED**；**产品业务代码零改动**） |

---

## 1. 阶段目标核对

| 目标 | 达成 |
|---|---|
| 托盘启动 | **静态验证通过**（`S3-STA-001/002`）；真实启动见 §7 |
| 托盘单击 / 右键 | **静态验证通过**（`S3-STA-010`，事件接线）；真实点击见 §7 |
| 面板打开 / 关闭 | **静态验证通过**（`S3-STA-003/010`）；真实交互见 §7 |
| 隐藏后进程仍按设计运行 | **静态验证通过**（`S3-STA-003`）；真实存活见 §7 |
| 托盘退出真正释放资源 | **静态验证通过**（`S3-STA-011`）；真实退出见 §7 |
| 多次操作不产生重复实例 | **运行期验证通过**（`S3-RUN-001`，针对**真实驻留实例**） |
| UI 状态与 Core Audio 状态同步 | **模型级验证通过**（`S3-MOD-002/004/005`）+ Stage 2 已证 Core→模型 |
| UI 不因 Session 消失崩溃 | **模型级验证通过**（`S3-MOD-004`） |
| 面板永不越界 | **运行期验证通过**（`S3-RUN-002`） |
| 简洁专业、无动画、不持续刷新 | **静态验证通过**（`S3-STA-005/006`） |

---

## 2. 当前代码与实际功能检查

本阶段通读的相关实现（**只读**）：

- `Platform/TrayIcon.cs`（327 行）— 裸 `Shell_NotifyIcon` + 隐藏 `HwndSource`（`WS_EX_TOOLWINDOW`）；
  事件 `LeftClick`（`WM_LBUTTONUP` / `WM_LBUTTONDBLCLK`）、`RightClick`（`WM_RBUTTONUP`）、
  `PointerDown`（`WM_*BUTTONDOWN`）；处理 `TaskbarCreated` 重注册；`Dispose` 删图标 + `RemoveHook` + 释放 `HwndSource`。
- `Platform/SingleInstance.cs`（133 行）— `Local\WENAudioBus.SingleInstance`（Mutex）+ `Local\WENAudioBus.Activate`（`EventWaitHandle`）；
  第二实例 `SignalPrimary()` 后立即 `Shutdown()`，**不创建第二套 discovery / 托盘 / 控制器**。
- `App.xaml.cs`（475 行，组合根）— `ShutdownMode.OnExplicitShutdown`；启动顺序
  SingleInstance → `SettingsStore.Load` → 自启登记 → `MixerViewModel.Start()` → 建两窗 → 120 ms 隐藏 timer → 托盘 → `Activated` → `Flush`。
- `Views/CompactWindow.xaml(.cs)` / `Views/MixerWindow.xaml(.cs)` — `OnClosing` 在 `!App.IsShuttingDown` 时 `e.Cancel = true; Hide()`。
- `ViewModels/MixerViewModel.cs`（419 行）— `CompactChannelLimit = 6`；`CompactChannels` 是
  `MixerChannels.Take(6)` 的**同一批对象**；`SyncCollection` 用 `Move/Insert/RemoveAt` **就地**同步；
  `_userInteracting` 门控重排。
- `ViewModels/AudioAppViewModel.cs`（397 行）— `Apply()` 就地更新；`_userDraggingVolume` 冻结模型覆盖；
  `VolumeText` 不可用时读 `--`；`DescribeUnavailability` 给出多 Session 提示。
- `Controls/ClickSlider.cs`（205 行）— 点击定位 / 按住拖动 / **滚轮无效**；经 `DataContext as IMixerDragSink` 通知拖拽开始结束。
- `Platform/WindowPlacement.cs`（266 行）— 物理像素 `SetWindowPos` + 显示器 `rcWork` 钳制。
- `Themes/MixerTheme.xaml`（311 行）— 通道模板 `MixerChannelTemplate`（宽 70，图标→名称→百分比→竖滑块→静音）。

**关键结论**：Stage 3 要求的界面与托盘行为在 M4 中**已实现**，且实现与产品宪法一致（无动画、无轮询、单一共享 ViewModel）。

---

## 3. 实施必要修改

**产品代码：零改动。**

本阶段仅**扩展验证器**（`tools/WenBusVerify/`，+1 文件 / 改 1 文件）：

| 文件 | 变更 | 说明 |
|---|---|---|
| `Stage3Checks.cs` | **新增**（约 600 行） | 12 个 Static 用例 + 6 个 Model 用例 + 3 个 Runtime 用例 |
| `VerifyFramework.cs` | +1 行 | 把 Stage 3 用例加入发现列表 |

**为何产品代码无需改动**：托盘、单实例、面板切换、失焦隐藏、行呈现规则、通道上限与就地同步
**全部已存在且行为正确**。施工单要求「优先复用现有可靠实现、不为架构整洁制造无价值抽象」——
本阶段因此**以证据取代改动**。

> **本阶段未新增任何 `DispatcherTimer` / `Thread` / 动画**；`S1-STA-005`（3 计时器 + 1 线程）继续通过。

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

## 5. 对应测试（本阶段新增 21 用例）

### 5.1 Static（12）—— 出厂接线（只读源码，不执行产品）

| ID | 断言 | 实测 |
|---|---|---|
| S3-STA-001 | 托盘基于 `Shell_NotifyIcon`，无 WinForms / 第三方托盘库 | `Shell_NotifyIcon used; no WinForms or third-party tray dependency` |
| S3-STA-002 | Explorer 重启后重注册图标 | `TaskbarCreated` + `RegisterWindowMessage` 均存在 |
| S3-STA-003 | 关窗只隐藏；仅托盘退出结束进程 | 两窗 `App.IsShuttingDown` + `e.Cancel=true` + `Hide()`；`ShutdownMode.OnExplicitShutdown` |
| S3-STA-004 | **UI 层不直接触碰 Core Audio COM** | Views/ViewModels/Controls 中 COM 类型引用 **0** |
| S3-STA-005 | 无动画 / 无持续重绘 / 无媒体播放 | `Storyboard`/`Animation`/`CompositionTarget`/`MediaElement`/`MediaPlayer` **0 命中** |
| S3-STA-006 | 紧凑面板固定尺寸不可缩放 + 通道上限 | `ResizeMode="NoResize"`、`520×300`、`CompactChannelLimit = 6` |
| S3-STA-007 | 定位用物理像素 + 工作区钳制 | `SetWindowPos` + `rcWork` + `Math.Clamp` |
| S3-STA-008 | 单实例用 `Local\` 命名空间 | 两个名字均以 `Local\` 开头 |
| S3-STA-009 | 托盘菜单提供「退出」，退出先置 `IsShuttingDown` | 3 个标记齐全 |
| S3-STA-010 | 面板切换 + 延迟失焦隐藏接线 | `ToggleCompact` / `IsVisible` / `CompactHideDelayMilliseconds` / `PointerDown += CancelPendingCompactHide` |
| S3-STA-011 | 退出释放托盘 / VM / 设置 / 单实例 | 4 个 `Dispose()` 调用齐全 |
| S3-STA-012 | 两窗共享同一 ViewModel；紧凑列表是前 N 个且就地同步 | `Take(CompactChannelLimit)` + `target.Move` 存在；`MixerChannels/CompactChannels/OtherApps` 的 `Clear()` **0 命中** |

### 5.2 Model（6）—— 呈现规则（合成输入，无音频设备）

| ID | 断言 | 实测 |
|---|---|---|
| S3-MOD-001 | 紧凑面板上限为 6 | `CompactChannelLimit = 6` |
| **S3-MOD-002** | **模型更新移动行，且不回写 Windows** | `row 0.30 -> 0.80, VolumeText=80%, writes to Windows=0` |
| S3-MOD-003 | 无可用会话不臆造百分比 | `VolumeAvailable=false, VolumeText=--, note="该 Session 未提供音量控制"` |
| S3-MOD-004 | **Session 消失后行完好且明确不可用** | `state=Exited, VolumeText=--, note="无活动 Session"` |
| **S3-MOD-005** | **拖拽期间模型不抢值，松开后追上** | `held 0.2 during drag, caught up to 0.9; drag states [True,False]` |
| S3-MOD-006 | 多 Session 显示为不可用，绝不合并 | `note="多 Session（2）· 本阶段不支持控制（待产品确认聚合规则）", VolumeText=--` |

> `S3-MOD-002` 的 `writes to Windows=0` 是**双向同步正确性**的直接证据：
> 模型→视图方向**不会**反向触发一次音量写入，因此不会出现「回调→写入→回调」的循环。
> `S3-MOD-005` 的 `drag states [True,False]` 证明 `ClickSlider` 与行的拖拽契约两端都工作。

### 5.3 Runtime（3）—— 不干扰用户的真实属性

| ID | 断言 | 实测 |
|---|---|---|
| **S3-RUN-001** | **第二次启动不被认作主实例** | `second acquisition reported IsPrimary=false while a resident instance holds the mutex` |
| S3-RUN-002 | 面板定位始终落在工作区内 | `placed rectangle 536x309 at (748,696) lies inside the working area` |
| S3-RUN-003 | 托盘交互 / 隐藏后存活 / 退出释放 | **BLOCKED**（见 §7） |

**S3-RUN-001 的方法与意义**：验证器在**用户真实驻留实例仍在运行**时再次 `Acquire()` 单实例守卫，
得到 `IsPrimary = false`。这正是 `App.OnStartup` 第一分支的判据 ——
→ 证明「重复启动不会产生第二套 discovery / 托盘图标 / 音频控制器」在真实进程竞争下成立。
**本用例刻意不调用 `SignalPrimary()`**，因此**没有弹出用户的面板**，属**非干扰**验证。

**S3-RUN-002 的意义**：验证器在**未显示**的窗口上执行 `PlaceNearCursor` 后测得
`536×309 @ (748,696)` —— 正是 **520×300 在 103% 显示缩放下的物理像素尺寸**（520×1.03 ≈ 536），
且完整落在显示器工作区内 → 证明**物理像素 + 工作区钳制**路径在真实多显示器 / 非 100% 缩放下正确。
窗口**从未 `Show()`**，因此对用户**不可见**。

---

## 6. 回归测试（可复现性）

| 运行 | 结果 | 退出码 |
|---|---|---|
| s3run1 | pass=55 fail=0 skip=0 blocked=1 | 0 |
| s3run2 | pass=55 fail=0 skip=0 blocked=1 | 0 |
| s3run3 | pass=55 fail=0 skip=0 blocked=1 | 0 |

按类型：**Static 21/21**、**Model 20/20**、**Runtime 14/15（1 BLOCKED）**。

→ **三次运行完全一致；Stage 1（24 项）与 Stage 2（11 项）全部同时回归通过，无退化。**

---

## 7. 未做与未验证（NOT VERIFIED，如实声明）

| 项 | 说明 |
|---|---|
| **`S3-RUN-003` 托盘真实交互** | 单击 / 右键菜单 / 面板打开关闭 / 隐藏后进程存活 / 托盘退出释放资源 —— **全部需要人工操作一个真实运行的 WEN 进程**。用户驻留实例（pid 20020）受施工单 **C-6** 保护，**未结束**，故本项如实标 **BLOCKED**。解除方式见 §9 |
| **验证器不安装真实托盘图标** | 刻意**不做**：`TrayIcon.Install()` 会向用户通知区**添加一个可见图标**（与驻留实例同名），属**干扰用户**。按「最小扰动」原则省略，改以静态接线证据（`S3-STA-001/002/010`）覆盖 |
| **主音量写路径** | 同 Stage 2：写入会**改变用户系统音量**（可听）。Stage 3 未要求，继续留待 Stage 4/5（用户在场）验证 |
| **Windows 默认设备变化** | 属 **Stage 4** 范围，本阶段不执行 |
| 多真实应用同时播放的 UI 端到端 | 需真实产品 UI 运行 → 同 `S3-RUN-003`，受 **C-6** 阻塞 |
| `System Sounds` 多端点 → 不可控 | 既有边界 **Q-1**，再次确认。**未擅自改变 M3 硬规则** —— 属产品决策，须用户裁决 |

---

## 8. 测试产物清理

| 产物 | 位置 | 处置 |
|---|---|---|
| `verify-silence.wav` ×3（Stage 2 助手用例产生） | `E:\Temp\wenbusverify\s3run*\` | **已删除** |
| `%TEMP%\wenbusverify-helper\` | `E:\Temp\wenbusverify-helper\` | **已删除** |
| `verify-report.json` ×3 | `E:\Temp\wenbusverify\s3run*\` | **保留**为证据（仓库外） |
| 验证器 / 助手进程 | — | 枚举确认**无残留**（仅用户自身的 pid 20020） |

**仓库内无任何测试产物。** 未触碰用户数据、未清空回收站、未结束任何用户进程。

---

## 9. 阶段结论与 Git 检查点

**Stage 3：PASS（含 1 项如实 BLOCKED）。**

- **BUILD PASS**：0 警告 0 错误。
- **VERIFY PASS**：55/56（Stage 1 的 24 项 + Stage 2 的 11 项 + Stage 3 的 21 项），3 次复现一致。
- **RUNTIME PASS（非干扰部分）**：单实例仲裁、物理像素定位与工作区钳制已实测。
- **产品业务代码零改动**；未新增计时器 / 线程 / 动画。
- **未触碰** PID 20020。

**唯一未决项**：`S3-RUN-003` 托盘真实交互与退出释放 —— 需**人工**在一个真实运行的实例上操作。

**下一阶段目标（Stage 4 — 默认设备变化与 Session 生命周期）**：只完善默认设备变化安全处理、
外部修改同步、Session 创建/销毁/异常消失、UI 状态恢复与不可用状态提示。
**不得**扩展为完整热插拔、**不得**新增设备选择 UI、**不得**实现应用级输出路由；
不能因测试破坏当前真实音频设备配置。
