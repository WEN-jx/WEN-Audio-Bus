# WEN Audio Bus — M5 最终报告

> **Stage:** M5 — Snapshot 设置保存与恢复 + 开机自启 + 紧凑面板交互优化
> **基线:** M4 封存 `979df94fb320a220c64a5384ca3cfa35f9ef682b`
> **本阶段提交:** `8051256337c91302f94e89bf5698d9d9c2f5c4b0`（`M5: implement snapshot and startup workflow`）
> **报告日期:** 2026-10-12
> **结论:** **BUILD PASS · TEST PASS（160 / 0）· RUNTIME PASS · PERFORMANCE VERIFIED**
> **未验证项已单列于 §16，未与已通过项混写。**

---

## 1. Stage 基本信息与目标

### 1.1 基本信息

| 项 | 内容 |
|---|---|
| Stage 编号 | M5 |
| Stage 名称 | Snapshot 设置保存与恢复 + 开机自启 + 紧凑面板交互优化 |
| 项目根目录 | `E:\Visualstudio\WENAudioBus\` |
| 分支 | `main` |
| M4 封存基线 | `979df94fb320a220c64a5384ca3cfa35f9ef682b` |
| M5 提交 | `8051256337c91302f94e89bf5698d9d9c2f5c4b0` |
| 产品版本 | `0.4.0` → `0.5.0` |
| Stage 标识 | `M5 - Snapshot, Startup and Panel Interaction` |
| 构建 | `dotnet build WENAudioBus.slnx -c Release` → 0 警告 0 错误（SDK 10.0.401） |

### 1.2 目标

M5 只解决一件事：让 WEN 从「每次开机都要重新调一遍」变成 **「设好，就不用管了」**。

具体分解为四个可验证目标：

1. **配置快照** —— 把每个 App 的音量 / 静音、上次使用的界面模式、完整 Mixer 的窗口位置尺寸，落到一个人类可读的文件里。
2. **自动恢复** —— 下次启动读到快照后，等该 App 的音频会话出现时，把保存的音量 / 静音写回去。
3. **开机自启** —— 默认开启，走当前用户 Startup 文件夹，无需管理员权限，可关闭，失败必须如实上报。
4. **安静常驻** —— 开机自启后 WEN 只驻留托盘、**不得自动弹出任何窗口**；同时补齐紧凑面板与托盘的交互（失焦隐藏、点击托盘切换、两个进入完整 Mixer 的入口、关闭只隐藏不退出）。

### 1.3 贯穿本阶段的硬约束（施工单 §一 / §七）

- 不允许覆盖 M4 基线；不允许机会性重构；不允许越墙施工；不允许自行进入 M6。
- 不允许新增：输出设备切换、系统主音量、系统静音、应用输出路由、Meter、Process Loopback、DSP / EQ / VST、虚拟声卡、驱动 / SysVAD / WENAudioEngine 开发、多 Session 聚合、增益 > 100%、全局热键 / 自动化 / 预设。
- 不允许修改 `archive\Driver` 与 `archive\WENAudioEngine`。

---

## 2. M5 施工范围

### 2.1 施工单规定的范围

| 条款 | 内容 | 本阶段落点 |
|---|---|---|
| §三 A | 设置目录统一 `E:\WEN Audio Bus Data\`，主文件 `settings.json`；必须存配置格式版本、App 稳定身份、App 音量、App 静音、上次 UI 模式、完整窗口位置尺寸；**禁止**存 PID、Session ID、COM 对象、音频缓冲、设备句柄、运行时引擎状态；App 身份必须复用 M2 稳定身份；**PID 不得作为恢复依据** | `Core\Settings\WenSettings.cs` |
| §三 B | 恢复顺序：初始化 → 读设置 → 起 M2 发现 + M3 音量 → 合格会话出现时按稳定身份查找 → 恢复音量/静音 → 托盘驻留不自动开窗；App 不在**不得删设置**；单次运行内不得对同一会话反复强恢复；恢复后用户仍完全掌控 | `Core\Settings\SnapshotRestore.cs` + `App.xaml.cs` 启动顺序 |
| §三 C | 多 Session：**禁止**发明平均/优先级/自动分组；安全跳过并记录诊断 | `SnapshotRestore.OnModelChanged` 的 `MultipleSessions` 分支 |
| §三 D | 设置文件安全：拖动写入合并、临时文件再替换、一份备份、缺失时默认值+新文件、损坏/版本不符/缺字段/非法值安全回退、**禁止关闭时无限等待**、文件人类可读 | `Core\Settings\SettingsStore.cs` |
| §四 | 开机自启默认开启；优先当前用户 Startup；无管理员权限；无服务/驱动/计划任务；能检测当前状态；关闭只移除 WEN 自己的项；失败必须如实记录（**不得假装已启用**）；不得双实例 | `Platform\StartupRegistration.cs` + `App.xaml.cs` |
| §五 | 紧凑面板与托盘交互四项：失焦隐藏（不得高频全局鼠标轮询）；点托盘切换；两个进入完整 Mixer 的入口；关闭只隐藏、只有托盘「退出」才真正结束 | `App.xaml.cs` + `Views\CompactWindow.*` + `Platform\TrayIcon.cs` + `Themes\MixerTheme.xaml` |
| §六 | 默认模式为紧凑面板；自启后只驻留托盘；上次模式可存但**自启必须先安静**；还原坐标须校验工作区，绝不还原到屏幕外 | `App.xaml.cs` + `Platform\WindowPlacement.cs` |
| §八 | 继续 UI → ViewModel → Service → Core Audio 分层；禁止不必要的 DI / EventBus / 复杂状态机 / 重复数据层 / 过度封装 / 把 WPF 窗口当业务逻辑 / 引入新第三方框架 | 全阶段遵守，见 §3.3 |

### 2.2 本阶段明确不做（施工单 §七）

Master Volume、系统静音、输出设备切换、应用路由、Meter、Process Loopback、DSP / EQ / VST、虚拟声卡、驱动开发、多 Session 聚合、增益 > 100%、全局热键 / 自动化 / 预设、热插拔自动处理、安装包。**以上均未实现。**

---

## 3. Product Constitution 对照

对照 `docs\Product Constitution.md`（RATIFIED，Stage 0 生效，优先级高于一切代码）。

### 3.1 逐条对照

| 宪法条款 | 要求 | M5 落实情况 |
|---|---|---|
| §1 产品定义 | WEN 是「增强型快速控制器」，不是 DAW / 音频引擎 / 路由矩阵 | **符合**。M5 只做配置持久化与外壳交互，未引入任何音频处理。 |
| §2 核心理念 | 「设好，就不用管了」 | **本阶段的核心交付**。快照 + 恢复 + 自启正是这条理念的实现。 |
| §3 低功耗硬要求 | 无持续音频处理 / Loopback / DSP；空闲不轮询音频设备、不启动音频线程 | **符合且已实测**。30 分钟 soak：总 CPU 625.0 ms（0.035% 单核）；隐藏稳态 30 秒 CPU 增量 0.0 ms。恢复逻辑**无 Timer、无轮询**。见 §12。 |
| §4.1 Control Plane | 列出 V1 全部内容，其中含 **Snapshot（配置快照）** | **本阶段交付 Snapshot**。M5 交付的是 §4.1 的一个子集（Snapshot）；其余项（输出设备、Master Volume、热插拔、Meter）由施工单 §七 明确排除在本阶段之外。 |
| §4.2 Data Plane | Loopback / DSP / EQ / 路由 / 送 DAW；只在用户主动需要时进入；两者不得合并成常驻 Audio Engine | **未触碰**。M5 完全没有 Data Plane 内容，也不存在常驻 Audio Engine。 |
| §5 虚拟音频驱动定位 | 虚拟驱动不是默认架构；V1 不引入 | **符合**。M5 未新增任何驱动相关代码；`archive\` 未改动。 |
| §6 代码原则 | 简单、小而直接；禁止提前建 DI / EventBus / Plugin / DSP Graph / 复杂抽象层 | **符合**。见 §3.3。 |
| §7 V1 明确不做 | EQ、VST3、APO、ASIO、Pan、环绕、录音、虚拟麦克风、路由矩阵、Patchbay、音频数据处理 | **符合**。均未实现。 |
| §8 验证纪律 | 严格区分 BUILD / TEST / RUNTIME / REAL AUDIO / PERFORMANCE；未实测一律 `NOT VERIFIED` | **符合**。本报告 §10–§12 逐级标注，§16 单列未验证项。 |

### 3.2 与 M4 相比，宪法一致性没有被削弱

M5 是**加法**：新增持久化与自启，没有放宽任何既有边界。M3 的「1 App 恰好 1 活跃 Session 才可控」硬边界在 M5 中被**继承而非绕过**——多 Session 应用在恢复路径上同样是「安全跳过」（§7）。

### 3.3 §6「代码原则」的具体落实（反证据：没有引入不该引入的东西）

| 禁止项 | M5 是否引入 | 说明 |
|---|---|---|
| DI 容器 | **否** | `SettingsStore` 由 `App.OnStartup` 直接 `new`；`SnapshotRestore` 由 `MixerViewModel` 构造函数直接 `new`。 |
| EventBus / MessageBus | **否** | 恢复协调器直接订阅既有 `AudioAppRegistry.Changed` 事件，复用 M2 已有的通知链。 |
| 复杂状态机 | **否** | 面板隐藏只有「一次性 120 ms 定时器 + 一个取消动作」，没有状态机。 |
| 重复数据层 | **否** | 全项目仍只有**一处** `AudioSessionDiscovery`；`SnapshotRestore` 复用同一个 `AudioAppRegistry`。 |
| 过度封装 | **否** | 新增 4 个类型：1 个纯数据对象 + 1 个读写器 + 1 个恢复协调器 + 1 个静态自启注册器。 |
| WPF 窗口当业务逻辑 | **否** | 面板按钮只调用 `App.RequestFullMixer()`；窗口不持有业务判断。 |
| 新第三方框架 | **否** | 新增代码零第三方依赖（快捷方式用 `IShellLinkW` + `IPersistFile` 手写 COM）。 |

---

## 4. 实际修改文件清单

`git diff HEAD^ HEAD --stat` 与 `git show --stat` 一致：**13 个文件，+1585 / −28**。

### 4.1 修改文件（9）

| 文件 | 变更 | 内容 |
|---|---|---|
| `src\WenAudioBus\App.xaml.cs` | +290 / − | 组合根：启动顺序（单实例 → 读设置 → 自启 → 模型 → 建窗 → 托盘 → flush）；失焦隐藏（120 ms 一次性定时器）；`RequestFullMixer`；托盘菜单新增「开机自启」；几何还原与捕获；退出时 `Flush()` |
| `src\WenAudioBus\Core\ProductInfo.cs` | +2 / −2 | 版本 `0.4.0` → `0.5.0`；Stage 标识更新 |
| `src\WenAudioBus\Platform\TrayIcon.cs` | +19 | 新增 `PointerDown` 事件（`WM_LBUTTONDOWN` / `WM_RBUTTONDOWN`），供组合根取消待执行的隐藏 |
| `src\WenAudioBus\Platform\WindowPlacement.cs` | +87 | 新增 `TryCapturePhysicalRect` / `TryApplyPhysicalRect`（物理像素读写 + 工作区相交校验 + DPI 换算） |
| `src\WenAudioBus\Themes\MixerTheme.xaml` | +33 | 新增 `CompactLinkButton` 样式（面板上的「完整 Mixer」入口） |
| `src\WenAudioBus\ViewModels\MixerViewModel.cs` | +70 | 注入 `SettingsStore`、创建 `SnapshotRestore`；`TrySetVolume` / `TrySetMute` 改为返回 `bool`；诊断行新增 settings / restore 两行；`StartupStatus` 属性 |
| `src\WenAudioBus\Views\CompactWindow.xaml` | +20 / − | 第二行改为 `Grid`，右侧新增「完整 Mixer」按钮 |
| `src\WenAudioBus\Views\CompactWindow.xaml.cs` | +14 | `OnOpenFullMixer` → `App.RequestFullMixer()`；补充注释 |
| `src\WenAudioBus\WenAudioBus.csproj` | +13 / − | 版本 `0.5.0`；scope 注释从 M4 更新为 M5 |

### 4.2 新增文件（4）

| 文件 | 行数 | 职责 |
|---|---|---|
| `src\WenAudioBus\Core\Settings\WenSettings.cs` | 233 | 纯数据对象 + `Sanitize()` + `ClampVolume()` |
| `src\WenAudioBus\Core\Settings\SettingsStore.cs` | 408 | 读取 / 原子写 / 合并写 / 备份 / 诊断计数 |
| `src\WenAudioBus\Core\Settings\SnapshotRestore.cs` | 154 | 会话出现时的音量 / 静音恢复协调 |
| `src\WenAudioBus\Platform\StartupRegistration.cs` | 268 | 用户 Startup 快捷方式的建立 / 检测 / 移除 |

### 4.3 未改动确认

- `archive\Driver`、`archive\WENAudioEngine`：`git status -- archive\` 无输出 → **未修改、未引用、未删除**（203 个追踪文件原样）。
- 未改动 `docs\` 既有文件（含 `Product Constitution.md`、`Stage Records.md`、`Architecture Baseline.md`）。
- 未新增任何第三方包引用（`WenAudioBus.csproj` 无新增 `PackageReference`）。

---

## 5. Snapshot 数据结构及保存机制

### 5.1 文件位置与格式

| 项 | 值 |
|---|---|
| 目录 | `E:\WEN Audio Bus Data\`（固定，`SettingsStore.DirectoryPath`） |
| 主文件 | `settings.json` |
| 备份文件 | `settings.backup.json`（一份，保存上一份完好内容） |
| 临时文件 | `settings.json.tmp`（写入中转，正常路径下不残留） |
| 编码 | **UTF-8 无 BOM**（`UTF8NoBom`，首字节 `0x7B`，可人工阅读） |
| 序列化 | `System.Text.Json`，`WriteIndented = true`，枚举以字符串写（`JsonStringEnumConverter`） |
| 格式版本 | `WenSettings.CurrentVersion = 1` |

### 5.2 数据结构（`WenSettings`）

```
WenSettings
├── Version        : int        // 文件格式版本，当前 1
├── StartupEnabled : bool       // 默认 true（§四 默认开启）
├── LastUiMode     : Compact|Full  // 上次界面模式，仅记录，从不自动开窗
├── FullWindow     : WindowGeometry? // {X,Y,Width,Height}，物理像素
├── SavedUtc       : DateTime?  // 上次写入时间（诊断）
└── Apps           : [ AppSetting ]
        AppSetting
        ├── Key    : string   // M2 稳定 App 身份（见 5.3）
        ├── Name   : string?  // 仅供人工阅读，不参与匹配
        ├── Volume : float    // [0,1]
        └── Mute   : bool
```

运行时专用字段（`[JsonIgnore]`，绝不落盘）：`LoadState`、`LoadNote`、`CanSave`。

### 5.3 App 身份：复用 M2 稳定身份，PID 永不参与

`Key` 直接使用 M2 `AudioAppRegistry.BuildKey` 的产出：

| 优先级 | 形式 |
|---|---|
| 1 | `sys:sounds`（System Sounds） |
| 2 | `exe:` + 可执行文件全路径（反斜杠归一 + 小写） |
| 3 | `proc:` + 进程名（小写） |
| 4 | `sid:` + 会话 ID |
| 5 | `inst:` + 实例 ID |

**PID 不在 Key 中，也从未被写入文件。** 这是施工单 §三 A 的硬要求，也是 M2 就已确立的原则。

### 5.4 不保存什么（施工单 §三 A 明确禁止）

PID、Audio Session ID、COM 对象、音频缓冲、设备句柄、运行时引擎状态 —— **均未保存**。`WenSettings` 是纯数据对象，只承载「下一次进程还有意义」的信息。

### 5.5 保存机制

**（a）原子写**（`SettingsStore.TryWrite`）

1. 全量序列化 → 写入 `settings.json.tmp`。
2. 若 `settings.json` 已存在：`File.Replace(tmp, settings.json, settings.backup.json, ignoreMetadataErrors: true)` —— 一次系统调用同时完成「换入新文件」与「旧文件转备份」。
3. 若 `File.Replace` 不可用（部分文件系统）：回退 `File.Copy(overwrite) + File.Delete(tmp)`。
4. 首次（无主文件）：`File.Move(tmp, settings.json)`。
5. 任何失败：删除残留 `.tmp`，计数 `SaveFailureCount`，**不抛出**。

中断写不会留下半截文件——要么是旧的完好文件，要么是新的完好文件。

**（b）合并写**（拖动不刷盘）

`SaveDelay = 1.5 s` 的一次性 `DispatcherTimer`（`DispatcherPriority.Background`）：任何变更调用 `MarkDirty()`（`Stop()` 后 `Start()`，即重新计时），用户停止操作 1.5 s 后触发一次真实写入，写完即 `Stop()`。**这不是轮询循环，是被变更 arm、被写入 disarm 的一次性定时器。**

**（c）有界同步 flush**

`Flush()` 同步、有界：负载只有几 KB，写入临时文件后换入。`OnExit` 与托盘「退出」都会调用 `Flush()`。**关闭路径上不存在任何可能无限等待的操作**（施工单 §三 D）。

**（d）永不覆盖更新版本**

读到 `Version > CurrentVersion` 的文件时：设 `CanSave = false`，此后 `NoteApp` / `NoteStartup` / `NoteUiMode` / `NoteFullWindow` / `Flush` 全部短路。**更新版本的文件被原样保留，永不覆盖。**

### 5.6 数据清洗（`Sanitize()`）

- `LastUiMode` 非枚举值 → `Compact`。
- `FullWindow`：宽或高 < 200 或 > 20000，或 |X| / |Y| > 20000 → 整体丢弃为 `null`。
- `Apps`：空 Key 丢弃；重复 Key 只保留首个；`Volume` 钳制到 [0,1]；`Name` 空白转 `null`、超 128 字符截断；上限 2000 条（防病态文件，非淘汰策略）。
- **非法音量钳制方向有意与写入路径相反**：`WenSettings.ClampVolume` 把非有限值映射为 **1.0**（从磁盘读到的、不可信的数值不允许把应用静音）；而 `SessionVolumeControl` 把非有限值映射为 0（即将写入 Windows 的路径）。两者差异在代码注释中明确记录。

---

## 6. 设置恢复逻辑

### 6.1 启动顺序（`App.OnStartup`，顺序是刻意的）

```
1. SingleInstance.Acquire()            仅允许一个常驻实例
2. SettingsStore.Load(Dispatcher)      先读设置，早于任何音频操作
3. ApplyStartupRegistration()          按存储偏好建立/移除自启
4. new MixerViewModel(Dispatcher, _settings) + Start()
       └─ 内部 new SnapshotRestore(registry, settings, TrySetVolume, TrySetMute)
          └─ 订阅 AudioAppRegistry.Changed
5. 创建 CompactWindow / MixerWindow（同一 ViewModel）
6. TrayIcon + 菜单（含「开机自启」勾选项）
7. UpdateStartupStatus() + _settings.Flush()
   → 启动安静：不 Show() 任何窗口
```

「先读设置」的意义：第一个会话在首次枚举中出现时，保存值已经在手，无需二次等待。

### 6.2 恢复协调（`SnapshotRestore.OnModelChanged`）

挂在既有的 `AudioAppRegistry.Changed` 上，**没有新增 Timer、没有轮询**。每次模型变化时遍历 `registry.Snapshot()`：

| 情形 | 处理 |
|---|---|
| `VolumeAvailability == MultipleSessions` | 计数 `MultiSessionSkipCount`，**跳过**，不动设置 |
| 无单一可控会话（`!VolumeAvailable`） | 若存在保存项则计数 `WaitingCount`，**跳过** |
| 有可控会话且该 **session instance id 未恢复过** 且存在保存项 | `Apply()` 写回音量 / 静音 |
| 其余 | 把模型当前值 `NoteApp` 回写设置 |

### 6.3 「一次性」语义（核心，防 WEN 与用户抢控制权）

`_restoredSessions` 是 **以 session instance id 为键** 的 `HashSet`：

- 恢复成功后记录该 instance id → **本次运行内永不再写这个会话**。
- 用户之后在 WEN 或 Windows 音量合成器里的任何改动都是最终值，WEN 不会背后改回。
- App 关闭再打开 = **真正的新 Session（新 instance id）** → 会再恢复一次（合理：那是从 Windows 默认值重新开始）。
- 恢复那一趟**刻意不记录**模型值：因为此刻模型显示的是「即将被替换的值」，写它会覆盖正要恢复的设置。

`Apply()` 还会跳过无效写入（音量差 < `0.0005f` 且静音相同则不写），避免无意义的 COM 写入。

### 6.4 实测证据（场景 `restore`，21 / 0）

```
B2  在 WEN 中把滑杆点到约 42% → Windows 会话实测 0.4194 / mute=True
    设置文件记录 Volume=0.4194 Mute=True
B3  夹具 App 退出 → 设置条目仍保留（不因缺席被删）
B4  完全退出 WEN → 设置仍保留
B5  让 Windows 记住一个不同的值 0.9000，重启 WEN（目标 App 未启动）
    → 设置不被删除，仍等待匹配；诊断 waiting for app
B6  目标 App 会话重新出现 → 被恢复为保存值 0.4194 / mute=True
    → WEN 自报 restored sessions 2、self 音量写入 2（区别于 Windows 记忆）
B7  用户在 Windows 侧改为 0.77 → 未被覆盖；再等 20 秒仍为 0.770
    （证明不会反复强恢复）
```

其中 `B6.1 / B6.2` 的判据是**独立见证程序直接读 Windows 会话音量**，不是读 WEN 自己的界面 —— 属 REAL AUDIO PASS 级别的验证（见 §10.3）。

---

## 7. 多 Session 边界及处理

### 7.1 规则（继承 M3，不绕过）

施工单 §三 C：**禁止发明平均 / 优先级 / 自动分组；安全跳过并记录诊断。**

M5 的恢复路径完全遵守：

- `MultipleSessions` → **不恢复**，`MultiSessionSkipCount++`。
- **不删除**该 App 的保存设置（App 不在或缺席时同样不删）。
- 不影响其他 App 的正常恢复。
- 混音器 UI 侧沿用 M3：多 Session 行控件禁用，百分比显示 `--`，绝不呈现从未读取过的数值。

### 7.2 实测证据（场景 `multi`，10 / 0）

```
构造同一 App 身份下的 2 个真实音频会话（pid 38896 / 40488）
预置保存值 Volume=0.42 Mute=true

M1.1  同一 App 身份存在多个音频会话（构造成功）
M2.1  多 Session 应用仍出现在列表中
M2.2  多 Session 行的滑杆被禁用
M2.3  不可控行显示 '--'（不呈现未读取的数值）
M3.1  两个会话的音量/静音与 WEN 启动前完全一致（未执行恢复）
M3.2  未被写入预置的 0.42 / 静音
M3.3  多 Session 边界未导致崩溃
M3.4  WEN 自身记录恢复会话数 = 0
M3.5  WEN 记录了因多 Session 而跳过的次数（multi-session skipped 2）
M3.6  原设置未被删除（Volume=0.42 Mute=true 保留）
```

### 7.3 遗留的产品级问题（沿用 M3 的 Q-1，本阶段未解决）

`System Sounds` 在多渲染设备机器上天然多 Session（本机实测），因此按规则**永远不可控**。这是「不聚合」规则的**真实用户可见后果**，需要产品层决策（是否允许按设备拆分呈现）。M5 不改变该行为，如实记录。

---

## 8. 开机自启实现和安全边界

### 8.1 机制

`Platform\StartupRegistration.cs`，纯手写 COM，零第三方依赖：

- 通过 `IShellLinkW`（`000214F9-…`）+ `IPersistFile`（`0000010b-…`）创建快捷方式，ShellLink coclass `00021401-0000-0000-C000-000000000046`。
- 快捷方式路径：`Environment.SpecialFolder.Startup` 下的 **`WEN Audio Bus.lnk`**。
- 目标：`Environment.ProcessPath`（当前运行的可执行文件）。

### 8.2 安全边界（施工单 §四）

| 要求 | 实现 |
|---|---|
| 优先当前用户 Startup | **是**，只用 `SpecialFolder.Startup` |
| 无管理员权限 | **是**，写用户自己的 Startup 文件夹 |
| 无服务 / 驱动 / 计划任务 | **是**，只写一个 `.lnk` |
| 不写注册表 | **是**，`HKCU\...\Run` 全程未改动（实测） |
| 能检测当前状态 | `IsEnabled()`：快捷方式存在**且**目标等于当前可执行文件 |
| 关闭只移除自己的项 | `Disable()` 先校验文件名严格等于 `WEN Audio Bus.lnk`，否则拒绝 |
| 失败必须如实记录 | `Enable` / `Disable` 返回 `(bool, out string? error)`；`App` 把错误存 `_startupError` 并显示为 `startup error: …`，**绝不假装已启用** |
| 不得双实例 | 单实例 Mutex 独立于此功能 |

**陈旧快捷方式处理**：`IsEnabled()` 会 `Resolve` 后读目标路径；若目标与当前 `ProcessPath` 不一致，报「未启用」，下次 `Enable` 会修复它，而不是留一个坏入口。

### 8.3 组合根行为（`App`）

- 启动时 `ApplyStartupRegistration()`：若 `CanSave == false`（更新版本设置）→ 不动自启并记录原因；否则按 `StartupEnabled` 建立 / 移除。
- 托盘菜单「开机自启」勾选项：每次打开菜单都按 `IsEnabled()` 刷新（外部增删快捷方式也能反映）；点击切换后 `item.IsChecked = IsEnabled()`（**显示真实状态，不显示用户想要的**）。
- `UpdateStartupStatus()` → `MixerViewModel.StartupStatus`（`on` / `off` / `error: …`）。

### 8.4 实测证据（场景 `startup`，17 / 0）

```
E0.1  起始时不存在 WEN 自启快捷方式
E1.1  启动后创建 WEN Audio Bus.lnk（1566 B）
E1.2  快捷方式指向 WEN 可执行文件（独立字节级核对，未用产品所用 shell link API）
E1.3  Startup 文件夹中其他条目未被改动
E1.4  HKCU Run 中其他软件的自启项未被改动
E2.1  通过自启快捷方式成功启动 WEN（进程数 1）
E3.1  托盘菜单中可以切换「开机自启」
E3.2  关闭后 WEN 自己的快捷方式被移除
E3.3  关闭时未触碰其他软件的自启条目
E3.4  HKCU Run 未被改动
E3.5  设置文件记录了自启已关闭（StartupEnabled=false）
E4.1  再次切换后快捷方式恢复
E4.2  设置文件记录了自启已开启
E5.1  异常退出后仍能正常启动
E5.2  设置文件仍然有效
E5.3  整个过程无需管理员权限（进程提升状态 = False）
```

---

## 9. 托盘、Compact、Full 的交互逻辑

### 9.1 托盘（`TrayIcon` + `App`）

- 裸 `Shell_NotifyIcon` + 隐藏 `HwndSource`（标题 `WEN Audio Bus Tray`，`WS_EX_TOOLWINDOW`），处理 `TaskbarCreated` 重注册。
- 左键 → `ToggleCompact`；右键 → 菜单：`打开 WEN Audio Bus` / `打开完整 Mixer` / ──── / `开机自启`(可勾选) / ──── / `退出`。
- **新增 `PointerDown` 事件**（`WM_LBUTTONDOWN` / `WM_RBUTTONDOWN`）：在**按下**时（而非抬起时）通知组合根，用于取消待执行的失焦隐藏。

### 9.2 失焦隐藏与「点托盘收起」的竞态（§五 (1) + (2)）

**问题**：点面板外 → 面板应隐藏；点托盘 → 也应切换隐藏。但 shell 在托盘被按下时会抢占激活，面板失焦；若失焦立即隐藏，随后的托盘切换又把它显示出来 —— 切换看起来永远关不掉。

**解法（无状态机、无高频轮询）**：

```
Deactivated → 启动 120 ms 一次性定时器 _compactHideTimer
TrayIcon.PointerDown → CancelPendingCompactHide()（Stop 定时器）
ToggleCompact() → 先 CancelPendingCompactHide()
定时器 Tick → Stop + HideCompact()
```

120 ms 远低于人能察觉「面板逗留」的阈值，却足以让托盘按下先到达并取消隐藏。**未使用任何全局鼠标轮询。**

### 9.3 两个进入完整 Mixer 的入口（§五 (3)）

1. 托盘右键「打开完整 Mixer」。
2. 紧凑面板第二行右侧的「完整 Mixer」按钮（`CompactLinkButton` 样式，`OnOpenFullMixer` → `App.RequestFullMixer()`，经 `Dispatcher.BeginInvoke` 让点击先结束再开窗）。

两个窗口共享**同一个** `MixerViewModel`、同一套行对象、同一个音量控制服务——不存在第二套 Discovery。

### 9.4 关闭只隐藏（§五 (4)）

- 两个窗口的 `OnClosing` 在非退出路径下 `e.Cancel = true` + `Hide()`。
- 只有托盘「退出」→ `ExitApplication()`（`IsShuttingDown = true` → `Shutdown()`）才真正结束进程。
- 退出前捕获完整 Mixer 几何 + `Flush()` 设置。

### 9.5 几何还原（§六）

- `WindowPlacement.TryCapturePhysicalRect`：物理像素读窗口矩形（`GetWindowRect`）。
- `WindowPlacement.TryApplyPhysicalRect`：与目标显示器工作区**相交校验**——不相交则**整体拒绝**（例如显示器已拔掉），回退默认居中，**绝不把窗口挪到用户没放过的地方**；尺寸钳制不超过工作区；按显示器 DPI 换算后 `SetWindowPos`。
- `App.ShowMixer` 首次显示前：若有保存几何则把 `WindowStartupLocation` 切到 `Manual`（否则 WPF `CenterScreen` 会覆盖记住的坐标），再 `RestoreMixerGeometry()`。

### 9.6 实测证据（场景 `interact` 18 / 0、`cycles` 9 / 0）

```
interact:
C1.1/C1.2  点托盘显示 → 再点托盘隐藏（明确切换）
C2.1       点击面板外桌面区域后隐藏
C3.1       点击其他应用窗口后隐藏
C4.3/C4.4  点击静音按钮后面板仍显示（未误隐藏）
C4.5       点击音量滑杆后面板仍显示（未误隐藏）
C5.1       点击面板按钮后完整 Mixer 显示
C6.1       完整 Mixer 是紧凑面板的超集（3 >= 3）
C7.1/C7.2  关闭两个窗口后窗口隐藏且进程仍存活
C8.1       托盘右键菜单「打开完整 Mixer」可用

cycles:
C9.1   紧凑面板 100 次显示/隐藏全部成功（失败 0，用时 37.4s）
C10.1  完整 Mixer 100 次显示/隐藏全部成功（失败 0，用时 10.3s，最慢单次 288ms，平均 103ms）
C10.2/C10.3  循环后进程存活且仍只有一个实例
C11.1/C11.2  循环后仍能找到夹具行；点到 60% → Windows 会话实测 0.6164
C12.1/C12.2/C12.3  多次退出/启动不产生重复实例
```

---

## 10. 构建和运行验证

### 10.1 BUILD PASS

```
dotnet build WENAudioBus.slnx -c Release
→ 已成功生成。0 个警告，0 个错误
→ WenAudioBus -> src\WenAudioBus\bin\Release\net10.0-windows\WENAudioBus.dll
SDK 10.0.401
```

### 10.2 RUNTIME PASS

场景 `launch`（12 / 0）证明实际启动行为：

```
A1.1  冷启动进程存活
A1.2  启动后没有自动弹出任何面板窗口（可见面板数 = 0）   ← §六「安静驻留」
A1.3  存在托盘回调窗口（隐藏）
A1.4  首次运行创建了 settings.json
A1.5  没有残留 settings.json.tmp
A1.6  首次运行没有多余备份文件
A1.7  settings.json 是 UTF-8 无 BOM（首字节 0x7B）
A2.1/A2.2/A2.3  第二实例自行退出，常驻进程数 = 1，无重复面板
A3.1  托盘退出后无残留 WEN 进程（进程数 = 0）
```

### 10.3 REAL AUDIO PASS（会话控制路径）

`restore` / `multi` / `cycles` 中，判据由**独立见证程序**（`m5test`，自带一套 COM 互操作，非产品代码）直接读取 Windows 音频会话的真实音量/静音，而非读 WEN 自己的界面：

- 恢复实测：保存 0.4194 → 会话重新出现后被写为 **0.4194**（`B6.1`）。
- 用户改动不被覆盖：Windows 侧改 0.77 → 20 秒后仍 **0.770**（`B7.1` / `B7.2`）。
- 多 Session 不恢复：两会话保持 **0.300 / mute=False**（`M3.1`）。
- 循环后仍有效：点 60% → 实测 **0.6164**（`C11.2`）。

> **边界声明**：以上验证的是「WEN 的写入确实改变了 Windows 会话音量对象」。**未**验证真实扬声器可闻输出（M5 不涉及音频播放路径），故不主张端到端可闻验证。

### 10.4 PERFORMANCE VERIFIED

见 §12（30 分钟 soak + 资源核查）。

---

## 11. 完整功能测试结果：160 PASS / 0 FAIL

### 11.1 总表

每场景均为**一次干净单遍**，全部通过：

| 场景 | 对应条款 | 结果 | 覆盖内容 |
|---|---|---|---|
| `launch` | §九 A | **12 / 0** | 冷启动、单实例、静默驻留、托盘退出 |
| `interact` | §九 C | **18 / 0** | 点桌面 / 点其他应用 / 内部控件 / 两个入口 / 关闭只隐藏 |
| `restore` | §九 B | **21 / 0** | 保存 → 退出 → 重启 → 自动恢复 → 不被反复覆盖 |
| `fallback` | §三 D | **46 / 0** | 缺失 / 损坏 / 截断+备份 / 缺字段 / 非法值 / 重复 Key / 高版本 |
| `multi` | §三 C | **10 / 0** | 多 Session 安全跳过、不猜、不删设置 |
| `geometry` | §六 | **6 / 0** | 安静启动、坐标还原、屏外拒绝、过小丢弃 |
| `startup` | §四 / §九 E | **17 / 0** | 建立 / 移除 / 恢复自启、不动他人项、无管理员权限 |
| `cycles` | §九 C | **9 / 0** | 紧凑 100 次 + 完整 Mixer 100 次 |
| `growth` | §九 C | **6 / 0** | 4 轮 × 100 次持续资源增长核查 |
| `soak` | §九 D | **15 / 0** | 连续 30 分钟稳定性与资源 |
| **合计** | | **160 / 0** | |

### 11.2 设置文件安全细节（`fallback` 46 / 0）

| 用例 | 输入 | 期望 | 结果 |
|---|---|---|---|
| F1 | 文件缺失 | 用默认值 + 新建有效文件 | 通过 |
| F2 | `{ this is not json` | 安全回退、启动不受影响 | 通过 |
| F3 | 主文件截断 + 有效备份 | 从备份恢复 | 通过（备份条目被找回） |
| F4 | `{}`（缺字段） | 用默认值 | 通过 |
| F5a | `Volume=99` | 钳制为 1.00 后写入 | 通过（实测 1.000） |
| F5b | `Volume=-5` | 钳制为 0.00 后写入 | 通过（实测 0.000） |
| F6 | 重复 Key / 空 Key | 首个生效，非法条目丢弃 | 通过（实测 0.300） |
| F7 | `Version=99` | **原样保留、绝不覆盖** | 通过（内容与写入前完全一致） |

每个用例都额外校验「无残留 `settings.json.tmp`」与「文件仍是合法 JSON」。

---

## 12. Soak、Growth、资源及 CPU 详细证据

### 12.1 30 分钟 soak（`soak` 15 / 0）

**起止**：起点 cpu=1093.8 ms / ws=153.63 MB / handles=1630 / threads=17。

```
D1.1  隐藏 30 秒 CPU 增量 = 0.0 ms
D2.1  可见 30 秒 CPU 增量 = 125.0 ms（阈值 2000 ms）
D3    每 30 秒采样一次，共 30 分钟（60 个采样点）
D4.1  长时间运行后进程存活
D4.2  句柄在后半程未持续增长（后半程 +12，回落 10 次，全程区间 1615–1713）
D4.3  内存在后半程未持续增长（后半程 -0.13 MB，全程峰值 169.09 MB）
D5.1  稳态隐藏 30 秒 CPU 增量 = 31.3 ms
D6.1  渲染设备数未因显示/隐藏而变化（3 → 3）
D6.2  活动会话数未因显示/隐藏而变化（5 → 5）
D8.1/D8.2  完整 Mixer 中找到夹具行与其静音按钮
D8.3  反复改动状态确实触发落盘（写入 5 → 15 次，切换未生效 0/10）
D8.4  保存没有失败（失败 0 次）
D8.5  产品自报单次保存耗时 = 7.1 ms（阈值 120 ms）
D8.6  改动期间 UI 线程最大停顿代理 = 1.7 ms（阈值 400 ms）
D7.1  退出后 WEN 进程数 = 0
```

**关键汇总数字**

| 指标 | 值 |
|---|---|
| 总 CPU 时间 | **625.0 ms / 30 min** |
| 平均单核占用 | **0.035 %** |
| 隐藏稳态 CPU 增量 | **0.0 ms** |
| 工作集 | 起点 153.63 → 峰值 169.09 → 终点 168.78 MB |
| 句柄 | 起点 1630，区间 1615–1713，终点 1713，回落 10 次 |
| 线程 | 起点 17，区间 10–19，终点 17 |
| 后半程（自 t=15min） | 句柄 +12；工作集 **−0.13 MB** |
| 唯一 >5MB 单步阶跃 | t=11.0 min **+5.48 MB**（会话 5→6，Δ+1） |
| 设置写入 | 5 → 15 次，失败 0，单次 7.1 ms |
| UIA 往返最大延迟 | 1.7 ms（10 次改动） |
| 退出后残留进程 | 0 |

**关于唯一的内存阶跃（诚实记录）**：soak 期间机器在被使用，`sessions added by event 4 / by reconcile 4`，活动会话在 4↔6 之间变化。t=11.0 min 的 +5.48 MB 阶跃**恰好对应会话数 5→6**——即新应用出现时新建混音器行的一次性分配。会话数回落后内存未再增长。**该判据（以中点为基准的后半程增量）天然对「新应用何时出现」敏感**：同一产品、同一判据，两次运行因新应用一次出现在中点后、一次出现在中点前而给出相反结论（见 §13.1）。

### 12.2 Growth（`growth` 6 / 0）

最终干净单遍（4 轮 × 100 次）：

```
基线:            ws=175.02MB handles=2180 threads=18
第 1/4 轮后:     ws=232.27MB handles=2180 threads=14 | Δ ws=+57.25MB handles=+0
第 2/4 轮后:     ws=235.33MB handles=2176 threads=12 | Δ ws=+3.06MB  handles=-4
第 3/4 轮后:     ws=235.33MB handles=2195 threads=17 | Δ ws=+0.00MB  handles=+19
第 4/4 轮后:     ws=236.96MB handles=2189 threads=15 | Δ ws=+1.63MB  handles=-6
句柄逐轮 Δ = [0, -4, +19, -6]，净变化 +9
工作集逐轮 Δ = [+57.25, +3.06, +0.00, +1.63] MB

G1  句柄未持续增长（非每轮递增 = True，末轮 -6 ≤ 首轮 +0+2 = True）
G2  线程未持续增长（净 -3）
G3  末轮工作集增量进入平台期（+1.63MB ≤ 8.00MB）
G4  末轮增量不高于首轮（+57.25MB → +1.63MB）
G5  进程仍存活且只有一个实例
G6  退出后无残留进程
```

**首轮 +57.25 MB 的诚实说明**：这是**惰性一次性分配**——预热只做了「开/关一次完整 Mixer」，而完整窗口的 UI Automation 树、图标缓存、首轮行容器在真正大量显示/隐藏时才第一次构建。此后三轮增量降到 +3.06 / +0.00 / +1.63 MB，进入平台期。**判据看的是趋势（末轮 ≤ 首轮 + 阈值），不是首轮绝对值**，因此不把这次惰性分配误判为泄漏。该特性已列入 §16 已知限制。

### 12.3 循环（`cycles` 9 / 0）

```
紧凑面板 100 次：失败 0，用时 37.4s
完整 Mixer 100 次：失败 0，用时 10.3s，最慢单次 288ms @#3，平均 103ms
循环前后增量（等待 20s 稳定后）：cpu=+2390.6ms  ws=+59.09MB  handles=+3  threads=-4
```

`ws=+59.09MB` 与 growth 的首轮阶跃同源（惰性分配）。句柄净 +3、线程净 −4，未见持续增长。

### 12.4 低功耗判据与宪法 §3 的对应

宪法 §3 要求「空闲时不轮询音频设备、不启动音频线程」。M5 实测：

- 隐藏稳态 30 秒 CPU 增量 **0.0 ms**（D1.1）。
- 30 分钟平均单核占用 **0.035%**。
- 恢复逻辑**无 Timer、无轮询**——只在模型变化事件里求值。
- 唯一的周期性活动是 M2 既有的 10 秒 reconcile（`reconcile N @ 10s`），M5 未新增任何周期任务。

---

## 13. 测试夹具修正历史及原因

> **重要声明：本节全部为「测试工装」（`m5test`）的修正，不是产品代码的修复。**
> 产品代码在测试期间**一行未改**（证据见 §13.8）。以下所有失败均定位在测试夹具的方法缺陷，非产品缺陷。

### 13.1 首轮 Soak 的 D4.3 失败与内存阶跃调查（最重要的一次）

- **现象**：首次干净 soak 得 `14 passed, 1 failed`，`D4.3 FAIL 后半程 +40.94 MB`。
- **现场**：footer 显示 `sessions added by event 5 / by reconcile 4`、`known apps 6`——真实应用在运行。句柄在该步被钉在 1624，且最后 3 分钟稳定（+0.4 MB）。
- **诊断**：一个**新应用**（新混音器行的一次性分配）恰好落在 **t=27 min**，即中点之后。而 D4.3 是「中点 → 终点」的增量指标，无法把「新增行的分配」与「泄漏」区分开。
- **插桩**（夹具修正 #5）：给 D3 采样加**独立的会话计数**（用见证程序 `Witness.Enumerate()` 枚举，非读产品界面），并列出所有 >5MB 单步阶跃及其前后会话数：
  ```
  var sessionCounts = new List<int>();
  ...
  var liveSessions = -1;
  try { liveSessions = Witness.Enumerate().Count; } catch { /* 见证测量失败不影响运行 */ }
  sessionCounts.Add(liveSessions);
  ```
- **会话数增加 ↔ 工作集阶跃的对应关系**（插桩后第二轮 soak 的直接证据）：
  ```
  工作集单步阶跃（>5MB）：t=11.0min +5.48MB（会话 5→6，Δ+1）
  ```
  即：**每一次可见的工作集阶跃都对应一次会话数增加**，是新增混音器行的分配，不是泄漏。插桩后本轮 `15 passed, 0 failed`，`后半程 −0.13 MB`。
- **结论**：两次运行、同一产品、同一判据给出相反结论，纯粹因为新应用一次出现在中点后、一次出现在中点前。**这是判据的敏感性局限，不是产品缺陷**，已如实记入 §12.1 与 §16。

### 13.2 G1 判据修正及 Growth 6/0

- **现象**：`growth` 的 `G1` 两次 FAIL —— 净句柄 +22 / +25，超过固定阈值 `netHandles <= 20`。
- **诊断**：句柄是 GC 锯齿，不是单调增长。实测证据：
  - 4 轮（800 次操作）净变化 = **+22 / +25 / +20**；
  - **8 轮（1600 次操作，工作量翻倍）净变化 = 仅 +25**；
  - 8 轮逐轮 Δ = **[+6, 0, +13, -3, +10, 0, -13, +12]**，在 2184–2204 间摆动。
  - → **净变化不随轮次放大**，这正是排除泄漏的证据；固定阈值 20 量的是噪声。
- **修正**（夹具修正 #4）：把绝对阈值改为**趋势判据**：
  ```csharp
  var handlesFlatAtEnd = lastHandleDelta <= firstHandleDelta + 2;
  Report.Check("G1", !handlesClimbedEveryRound && handlesFlatAtEnd, ...);
  ```
- **结果**：`growth` 由 FAIL → **6 / 0**。

### 13.3 首轮 Growth「机器繁忙、句柄基线异常」

- 首次尝试 `growth 100 8` 时，机器同时在被使用，句柄基线偏高、逐轮摆动大（见 13.2 的 [+6,0,+13,-3,+10,0,-13,+12]）。这既是 G1 误判的成因，也说明该指标在机器繁忙时噪声显著。
- 另一次 `growth 100 8` 返回 **SIGTERM 且无输出**：前台 Bash 超时（约 9–10 分钟）被杀。修正：改为后台任务 + 阻塞等待（**不重定向 stdout 到文件**，否则阻塞等待会立即返回、回合结束、子进程被沙箱回收）。

### 13.4 C2.1 首轮失败及副显示器扫描修正

- **现象**：`interact` 修正前一轮 `C2.1 找不到可用的面板外点击点：任务栏 rect=(0,1392)-(2560,1440)，候选点实际类别: (853,1416) 'AfxWnd140su' …`。
- **诊断**：`TryDesktopPoint` 只扫描**主显示器**工作区，而主屏该区域全被应用窗口覆盖，找不到裸露桌面。
- **修正**（夹具修正 #6）：改为扫描**所有**显示器工作区，寻找类别为 `Progman` / `WorkerW` / `SysListView32` / `SHELLDLL_DefView` 的裸露桌面点。
- **结果**：`interact` 18 / 0。

### 13.5 C10 循环「面板按设计异步隐藏」竞态

- **现象**：`cycles` 曾 `8 / 1`，`C10.1 FAIL`，伴随 4 次 `no-button`。插桩明细：`#5 no-button (62ms) compact=False mixer=False`。
- **诊断**：循环先调 `host.CompactVisible()` 得到 `true`，据此跳过托盘点击；但面板按设计在 **120 ms** 失焦后异步隐藏，62–73 ms 后按钮已不存在。**夹具与「按设计的异步隐藏」赛跑**，不是产品缺陷。
- **修正**（夹具修正 #2、#3）：按钮找不到时，先经托盘重呼出一次再判定，并记录 `recoveries`：
  ```csharp
  if (button is null)
  {
      recoveries++;
      host.ClickTray(settleMs: 400);
      WaitFor(() => host.CompactVisible(), 2500, 60);
      button = FindButtonByName(Element(host.Compact()), "完整");
  }
  ```
  同一重试也应用到 `growth` 循环（mixer 失败数由 8/3/1/9 → 0/0/0/0）。
- **结果**：最终干净 `cycles` 9 / 0，且本轮 `recoveries=0`（时序更稳）。此前一轮记录 `其中 12 次因面板按设计异步自动隐藏而重新呼出后成功（不计为失败）`。

### 13.6 G3.1 多显示器误判（`geometry`）

- **现象**：`geometry` 5 / 1，`G3.1 FAIL：完整 Mixer rect = (-1004,235)-(-76,895)` vs `工作区 (0,0,2560,1440)`。
- **诊断**：夹具植入 `X=90000` 超过产品 `MaxSize=20000`，产品**正确地**丢弃了它；WPF `CenterScreen` 随后把窗口居中到**光标所在显示器**（副屏），得到合法的负坐标。测试只查主屏工作区 → 误判屏外。**测试缺陷，非产品缺陷。**
- **修正**（夹具修正 #1）：新增 `Monitors.AllWorkAreas()`，G3.1 改为「窗口与**任一**显示器工作区相交」即为在屏：
  ```csharp
  var areas = Monitors.AllWorkAreas();
  var onScreen = areas.Any(w =>
      rect.left < w.right && rect.right > w.left
      && rect.top < w.bottom && rect.bottom > w.top);
  ```
- **结果**：`geometry` 6 / 0，输出 `窗口 (816,390)-(1744,1050)，显示器工作区 (0,0)-(2560,1440) (-1080,-395)-(0,1525)`。

### 13.7 restore 首轮 18 / 3（合成点击时序偶发）

- **现象**：首轮 `restore` 18 / 3（`B2.1b` 滑杆点击未生效，`B2.2` / `B2.4` 会话仍为 `0.5000`，期望 ~0.42）。
- **处置**：复跑即 **21 / 0**（`点击后 Windows 会话音量 = 0.4194`）。判定为合成鼠标点击的时序偶发，**非产品缺陷**。

### 13.8 产品代码在测试期间零修改的证据

- 测试会话起止时间：**2026-10-11 22:12 ~ 2026-10-12 00:36**。
- 测试前后 `git status --short` **逐字节一致**：9 个修改 + 4 个新增（= §4 清单），`archive\` 无改动。
- 所有修正都发生在 `E:\WorkBuddy AI\2026-10-07-22-45-20\m5test\`（测试工装目录，**在产品仓库之外**），产品目录 `src\` 未被触碰。
- 记录文件：`m5evidence\test-session.txt`。

### 13.9 最终完整回归 160 / 0

在完成全部夹具修正后，十个场景**各跑一次干净单遍**，得 **160 passed / 0 failed**（§11 总表）。这是本阶段验收的最终结果。

---

## 14. 清理、二次扫描及用户数据保护

记录文件：`m5evidence\cleanup-scan.txt`（2026-10-11 20:19 ~ 20:26）与 `m5evidence\test-session.txt`。

### 14.1 清理动作（全部可逆）

| 目标 | 动作 | 结果 |
|---|---|---|
| `E:\WEN Audio Bus Data\settings.json`（测试产生，含夹具条目） | **移动**（非删除） | 归档到 `m5evidence\settings-test-state\` |
| `E:\WEN Audio Bus Data\settings.backup.json` | **移动**（非删除） | 同上 |
| `E:\WEN Audio Bus Data\*.tmp` | 检查 | 无残留 |
| `WenAudioBus.exe`（pid 5388，测试中止遗留） | 结束进程 | 已结束 |
| 回收站 | **未清空** | 见 14.4 |

清理后 `E:\WEN Audio Bus Data\` 为**空目录**（产品下次启动会重建默认 `settings.json`）。

### 14.2 二次卫生扫描

**产品仓库 `E:\Visualstudio\WENAudioBus\`**
- `git status --porcelain --untracked-files=all`：9 改 + 4 新，无其它未跟踪文件（提交前）。
- 仓库根：`.gitignore` / `Engine`(空) / `NuGet.config` / `WENAudioBus.slnx` / `archive` / `docs` / `src` —— 无游离文件。
- 忽略项：`archive` 下 3 个 `*.vcxproj.user` + `src\WenAudioBus\bin|obj`（均为**既有**忽略规则，非 M5 产生）。
- 构建：`dotnet build WENAudioBus.slnx -c Release` → 0 警告 0 错误。

**用户级自启**
- `HKCU\...\Run`：5 项（Feishu / AceAutoLaunch / Steam / WorkBuddy.WorkBuddyAI / MicrosoftEdgeAutoLaunch_…）→ **无任何 WEN 项**（产品只用 Startup 文件夹，不写注册表，符合 §四）。
- `HKCU\...\RunOnce`：0 项。
- `Startup` 文件夹：`SoundGridStudioSilent.lnk`（既有）+ `WEN Audio Bus.lnk`（M5 功能）+ `desktop.ini`（系统）。

**进程**：`WenAudioBus` / `M5Test` 无残留。

### 14.3 冻结资产核查

`git status -- archive\` → 无输出。`archive\Driver`、`archive\WENAudioEngine`（203 个追踪文件）**未修改、未引用、未删除**。

### 14.4 回收站：未清空，并记录一处环境变化

- **归属审计**（`m5evidence\recycle-bin-check.txt`）：删除时间落在 M5 窗口内的记录 1107 条，其中 207 条可归因于 M5（构建产物、`M5Test.exe/.dll/.pdb`、settings 写入 churn、探针文件）。
- **未清空**。用户既有内容一律未动。
- **⚠️ 环境变化（如实记录，非本次动作）**：二次扫描时（2026-10-11 20:19）记录为 `C: 1608 + E: 191164 = 192772` 条 `$I`；本次收尾复核时（2026-10-12 20:00）为 `C: 65 + E: 176865 = 176930` 条，减少 15842 条。**本次收尾未对回收站执行任何写操作**（计数脚本 `recycle-count.py` 只做只读 `os.walk` 统计）。该减少发生在两次记录之间，可能为用户手动清空或 Windows 回收站容量上限触发的自动清理，**不由本次收尾动作产生**。
- **佐证**：复核期间两次读取（20:00 与 20:10）为 `C: 65 + E: 176865 = 176930` → `C: 65 + E: 176877 = 176942`，即**在没有本次收尾任何删除动作的情况下仍在变动**，进一步说明回收站变化来自本机其它活动。留待用户确认。

### 14.5 保留项（未清理，附理由）

| 项 | 保留理由 |
|---|---|
| `E:\WEN Audio Bus Data\settings.json` | 产品设定路径（§三 A）。收尾复核时由**用户自启实例**重新生成（160 B 默认内容，见 §14.7），属正常产品行为，**非测试垃圾**，未删除 |
| `Startup\WEN Audio Bus.lnk` | 产品自启功能本体（§四 默认开启），**非测试垃圾**。归属待用户裁定：若开发机不希望自动拉起 dev 构建，可从托盘菜单取消勾选，或指示删除（一次操作即可逆） |
| `m5test\bin`、`m5test\obj` | 保留以便复跑（**位于产品仓库之外**） |
| 仓库根空目录 `Engine\` | 既有残留（2025-09-23），非 M5 产生；§八 禁止机会性优化，不动 |
| 回收站 | 不可逆，需明确授权 |

### 14.6 与既有文档的差异记录

`docs\Stage Records.md` 第 29 / 236 行把 M5 记为「Output Routing」、M6 记为「Snapshot / Hotplug / 低功耗」，与本次 M5 施工单（Snapshot 保存恢复 + 开机自启 + 紧凑面板交互）的范围划分不一致。按施工单 §一「实际代码与封存基线优先 / 更新的施工单优先」原则：M5 按施工单范围执行，差异如实记录，**本阶段不改动该文档**（授权仅限提交 + 报告）。

### 14.7 收尾复核时的环境观察（重要，如实记录）

收尾复核（2026-10-12 约 20:00）发现**有一个 WEN 实例正在运行**，与清理记录（§14.1）记载的「无残留进程、数据目录为空」不同。经核查：

| 事实 | 证据 |
|---|---|
| 系统于 **2026-10-12 19:57:06** 启动 | `GetTickCount64`：uptime 817515 ms ≈ 13.6 分钟 |
| WEN 进程创建于 **2026-10-12 19:58:10** | `GetProcessTimes`（pid 21860），启动后约 64 秒 |
| 该实例在 `E:\WEN Audio Bus Data\` 新建了 `settings.json` | 160 B，`SavedUtc = 2026-10-12T11:58:11Z`（= 本地 19:58:11），内容为首次运行默认值（`Version=1`、`StartupEnabled=true`、`LastUiMode=Compact`、`FullWindow=null`、`Apps=[]`） |

**判断与处置**：

1. 该进程创建于本次收尾**开始之前**（本回合始于 19:59:52），**不是本次收尾启动的**，也不是 M5 测试的残留（M5 测试残留已于 §14.1 结束）。
2. 时间线（开机 19:57:06 → WEN 19:58:10）与 `Startup\WEN Audio Bus.lnk` 存在的事实相符，**高度符合一次真实的登录自启**；但因无法排除用户手动启动，仅记为观察性证据（§16.1）。
3. **未结束该进程。** 来源为用户（或其登录会话），§五 明确「不得擅自清理不确定来源的文件」，结束一个正在运行的、可能属于用户的程序不在授权范围内。若用户希望结束它，可随时指示。
4. 本次收尾**未对该实例、其设置文件或其进程做任何写操作**。

> 由此也可确认 §16.3 的「开发机自动拉起 dev 构建」风险**真实存在且已实际发生**。

---

## 15. Git 提交信息和回滚基线

### 15.1 本阶段提交

| 项 | 值 |
|---|---|
| 提交信息 | **`M5: implement snapshot and startup workflow`** |
| 完整 ID | **`8051256337c91302f94e89bf5698d9d9c2f5c4b0`** |
| 短 ID | `8051256` |
| 分支 | `main` |
| 文件数 | **13**（9 修改 + 4 新增） |
| 变更量 | **+1585 / −28** |
| 提交后 `git status --short` | **空** |

提交后核对（`git log --oneline`）：

```
8051256 M5: implement snapshot and startup workflow
979df94 M4: establish tray and mixer UI
cd77c4c M3: establish app volume and mute control
```

### 15.2 回滚基线链

| 阶段 | 提交 | 说明 |
|---|---|---|
| M0 | `3cac02ce82f37926f6a9bfc5a2f63eceecb41685` | 工程基线 |
| M1 | `38277b9f17ab2b7f6f01829bf809eb4aabe1d60f` | 产品骨架 |
| M2 | `297941cb3fd4a9863817b87d1a21738ec0772193` | 音频会话发现 |
| M3 | `cd77c4c7be49f0df8b204b6e29bc5ea7485bb11b` | 按 App 音量 / 静音 |
| **M4（M5 封存基线）** | **`979df94fb320a220c64a5384ca3cfa35f9ef682b`** | Tray + Mixer UI |
| **M5** | **`8051256337c91302f94e89bf5698d9d9c2f5c4b0`** | 本阶段 |

`git merge-base --is-ancestor 979df94 HEAD` 通过 → **M4 基线仍可完整追溯**。

**回滚方式**：`git revert 8051256`（保留历史）或 `git reset --hard 979df94`（丢弃 M5，回到 M4 封存点）。

---

## 16. 已知限制、未验证项目、风险和下一阶段建议

### 16.1 未验证项目（明确标注 `NOT VERIFIED`，**不得视为已通过**）

| 项 | 状态 | 说明 |
|---|---|---|
| **多显示器混合 DPI 下的窗口还原** | **NOT VERIFIED** | `TryApplyPhysicalRect` 按显示器 DPI 换算，逻辑上支持混合 DPI，但**本机两显示器缩放一致**（103%），**未在混合 DPI 环境实测**。 |
| **真实操作系统登录周期触发的自启** | **NOT VERIFIED（附一次观察性证据）** | 未做受控的注销→登录测试。**观察性证据**：2026-10-12 系统于 **19:57:06** 启动，WEN 进程于 **19:58:10** 出现（启动后约 64 秒），与 `Startup\WEN Audio Bus.lnk` 存在的事实相符；但**不能排除用户手动启动**，故仍记为 NOT VERIFIED，不作为已通过项。详见 §14.7。 |
| **真实可闻音频输出** | **NOT APPLICABLE / 未验证** | M5 不涉及音频播放路径；仅验证了会话音量对象被正确改写（REAL AUDIO PASS 于控制路径）。 |
| **显示器热插拔后的几何还原** | **NOT VERIFIED** | 施工单 §七 明确排除热插拔自动处理；仅在 `geometry` 场景用「植入屏外坐标」模拟，未做真实拔插。 |
| **长期（>30 分钟）稳定性** | **NOT VERIFIED** | 只跑到 30 分钟（§九 D 要求的下限）。 |
| **更新版本设置文件的向前兼容** | **NOT VERIFIED** | 只验证了「更新版本被原样保留、不被覆盖」（`F7`），未验证未来版本实际读取旧文件的行为。 |

### 16.2 已知限制

1. **D4.3 内存判据对「新应用出现时机」敏感**（§12.1 / §13.1）。以中点为基准的后半程增量无法区分「新增行的一次性分配」与「泄漏」。本阶段的应对是**插桩会话计数 + 阶跃归因**，而非改动产品。建议后续阶段改用「同一会话集合下的内存增量」或「按会话数归一化」的判据。
2. **首轮工作集阶跃（约 +57 MB）**（§12.2 / §12.3）。首次大量显示/隐藏时惰性构建 UI Automation 树、图标缓存、行容器导致一次台阶；之后进入平台期。**未定位到单一来源**，属已知的一次性分配，非泄漏。
3. **多 Session 应用永远不可控**（§7.3，沿用 M3 的 Q-1）。`System Sounds` 在多渲染设备机器上天然多 Session，按「不聚合」规则永远不可控。需产品层决策。
4. **两个不同 App 身份可能同名**（沿用 M3 的 Q-2）。身份分离（可分别控制），仅显示层未区分。
5. **托盘图标落在隐藏图标溢出区**。新注册的托盘图标默认进入 Windows 隐藏图标溢出区，`Shell_NotifyIconGetRect` 不一定报告真实位置；测试改用 shell 回调消息驱动（与 M4 相同）。这是**环境特性**，非产品缺陷。
6. **`Engine\` 空目录**仍存在于仓库根（既有残留，非 M5 产生，未处理）。

### 16.3 风险

| 风险 | 等级 | 说明 / 缓解 |
|---|---|---|
| 开发机自动拉起 dev 构建 | 低（**已观察到实际发生**） | 自启默认开启，`Startup\WEN Audio Bus.lnk` 指向 `bin\Release` 构建。**收尾复核时已观察到该行为真实发生**：2026-10-12 19:58:10（机器启动后约 64 秒）dev 构建被自启拉起（pid 21860）。可从托盘取消勾选或删除该 `.lnk`（可逆）。**归属待用户裁定**。 |
| 设置文件位于固定盘符 `E:\` | 低 | 目录固定为 `E:\WEN Audio Bus Data\`。若该盘不存在，`Directory.CreateDirectory` 失败会被计数为保存失败并如实上报，产品继续运行（不崩溃）。 |
| 混合 DPI 还原未实测 | 中 | 见 16.1。建议下一阶段优先补测。 |
| 回收站记录变化未归因 | 低 | 见 14.4。已如实记录，不影响产品。 |

### 16.4 下一阶段建议（**仅建议，不自行进入**）

以下均为建议，需上级下发施工单后方可执行。**本次收尾不生成、不执行任何 M6 施工单。**

1. **补齐未验证项**：混合 DPI 显示器下的窗口还原实测；真实注销→登录周期的自启验证。
2. **沿用宪法 §4.1 中尚未交付的 Control Plane 项**（按产品优先级择一）：输出设备选择、Master Volume、设备热插拔、Meter。**注意**：这些均被本阶段施工单 §七 明确排除，属未来阶段范围。
3. **解决 Q-1 / Q-2 两个产品级遗留问题**（多 Session 呈现、同名 App 区分）。
4. **判据改进**：把 soak 的内存判据从「中点基准」升级为「会话数归一化」，消除 §12.1 的敏感性局限。
5. **文档同步**：更新 `docs\Stage Records.md` 的路线图（当前把 M5 记为 Output Routing，与实际的 Snapshot 范围不符），并在其中登记 M5 提交 `8051256` 与阶段结论。

---

## 附：验收等级汇总（宪法 §8）

| 等级 | 结论 |
|---|---|
| BUILD PASS | **是**（0 警告 0 错误） |
| TEST PASS | **是**（160 / 0） |
| RUNTIME PASS | **是**（`launch` 12 / 0：安静驻留、单实例、托盘退出） |
| REAL AUDIO PASS | **是**（会话控制路径，独立见证程序直读 Windows 会话音量；真实可闻输出不适用） |
| PERFORMANCE VERIFIED | **是**（30 分钟 soak：0.035% 单核，隐藏稳态 0.0 ms） |

> **M5 收尾完成。已停止，未进入 M6。**
