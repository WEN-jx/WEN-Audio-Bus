# WEN Audio Bus — M6 Architecture & Platform Compatibility Audit

> **Stage:** M6 — V1 Architecture & Platform Compatibility Audit
> **基线:** `388791b8752573e008fb3935849849e3b2af422b`（分支 `main`）
> **产品提交:** `8051256337c91302f94e89bf5698d9d9c2f5c4b0`（M5）
> **审计日期:** 2026-10-12
> **性质:** **只读审计 + 兼容性设计。未修改任何代码，未修改其他 WEN 项目。**
> **结论:** 现有架构健康、可直接承载 M7–M12；**发现 4 项需用户裁决的宪法/范围问题**（见 §15），其中 1 项属"必须先决策才能进入 M7"。

---

## 0. 审计范围、方法与边界声明

### 0.1 本次实际读取的内容

| 类别 | 实际读取 |
|---|---|
| 宪法与基线文档 | `docs\Product Constitution.md`、`docs\Architecture Baseline.md`、`docs\Stage Records.md`、`docs\Frozen Assets.md`、`docs\Proposals.md` |
| M5 报告 | `docs\stage-reports\M5_Final_Report.md`（876 行） |
| 产品源码（只读） | `App.xaml.cs`、`Core\Apps\AudioAppModel.cs`、`Core\Audio\CoreAudioInterop.cs`、`Core\Audio\SessionVolumeControl.cs`、`Core\Audio\AudioSessionDiscovery.cs`（关键段）、`Core\Settings\*`、`Platform\StartupRegistration.cs` 等 |
| Git | `branch / log / status / diff / merge-base` 全量核对 |
| Platform 资料 | `E:\WorkBuddy Ai\2026-10-12-21-01-52\WEN-Audio-Platform\` 的目录结构 + 仅有的 2 份文档 |

### 0.2 边界声明（施工单 §4.4 / §9）

- **未遍历整个磁盘**。Platform 检索范围限于：当前项目、当前工作区、以及工作区内名称明确为 Platform 的目录。
- **未修改任何文件**。对 `WEN-Audio-Platform`、`SoundCleaner`、`WENAudioBus` 均为只读访问。
- **未打开** `SoundCleaner` 源码（仅在 Platform 文档中读到其被第三方审计的结论）。
- 本次审计**不产生代码变更**，Git 工作区在审计前后均为空（见 §2.4）。

### 0.3 基线核对结果

```
分支                    main
HEAD                    388791b8752573e008fb3935849849e3b2af422b
git status --short      （空）
git diff / --cached     （空）
8051256 是 HEAD 祖先    是
```

**Git 完全干净，基线与施工单声明一致。未发现代码与文档不一致导致的阻塞项**（文档与代码的不一致见 §4，均属文档滞后，非阻塞）。

---

## 1. 当前代码结构

### 1.1 规模

- 产品源文件 **24 个**（`.cs` + `.xaml`，不含 `obj/bin`），其中 `.cs` 合计 **约 5,350 行**。
- 单一活跃工程 `src\WenAudioBus\`（WPF，`net10.0-windows`），**零第三方依赖**。
- 全代码库 **无** `TODO` / `FIXME` / `HACK` / `NotImplementedException`（已全局检索，0 命中）。

### 1.2 目录与分层

```
src\WenAudioBus\
├─ App.xaml(.cs)              组合根（475 行）：单实例 → 设置 → 自启 → 模型 → 建窗 → 托盘
├─ Core\
│   ├─ ProductInfo.cs          产品标识（0.5.0 / M5）
│   ├─ Audio\
│   │   ├─ CoreAudioInterop.cs       ★ 唯一 COM 互操作层（239 行，手写）
│   │   ├─ AudioSessionDiscovery.cs  Session 发现 + 事件 + 10s 兜底 + 控制入口（901 行）
│   │   ├─ AudioSessionSnapshot.cs   不可变观察快照
│   │   └─ SessionVolumeControl.cs   ★ 唯一写入点（ISimpleAudioVolume）
│   ├─ Apps\AudioAppModel.cs    App Identity / 生命周期 / 单 Session 规则 / 显示资格（570 行）
│   └─ Settings\                M5：WenSettings / SettingsStore / SnapshotRestore
├─ Platform\                    TrayIcon / WindowPlacement / AppIconProvider / SingleInstance / StartupRegistration
├─ ViewModels\                  MixerViewModel（两窗口共用）/ AudioAppViewModel（行对象）
├─ Views\                       CompactWindow / MixerWindow
├─ Controls\ClickSlider.cs      垂直滑块（点击定位 / 拖动 / 滚轮无效）
└─ Themes\MixerTheme.xaml       共享模板与样式
```

### 1.3 分层边界的真实状态（关键结论）

`docs\Architecture Baseline.md` 定义的是 `View → ViewModel → Service → Core`，但 **`Services\` 目录至今不存在**——这是 M2 的**有意决定**：Service 的职责由 `Core\Audio\AudioSessionDiscovery` 承担，依「能简单解决就不要复杂解决」原则不为目录形式而建层（Baseline §2.2 有明确记载）。

**审计判断：这不是技术债，是正确的取舍。** 但需要在 M7/M8 时明确一件事——**Master Volume 与 Output Device 的新增能力放在哪一层**。建议（见 §9/§10）：

- 继续放在 `Core\Audio\`，与 `SessionVolumeControl` 平级，**不新建 `Services\`**；
- 但**必须保持「唯一写入点」原则**：M7 的端点写入应成为新的、明确的第二个写入点（`EndpointVolumeControl`），而不是塞进 `SessionVolumeControl`。

### 1.4 COM 资源生命周期（审计结论：健康）

- 唯一互操作文件 `Core\Audio\CoreAudioInterop.cs`，所有 `[ComImport]` 声明集中于此。
- 释放纪律：`SafeRelease()` 统一封装 `Marshal.ReleaseComObject`，容错 `ArgumentException` / `InvalidComObjectException`；对象保留判定使用 `ReferenceEquals` 守卫（第 175、290 行），避免误释放被保留的对象。
- `Dispose()` 顺序正确：先 `UnregisterSessionNotification` / `UnregisterAudioSessionNotification`，再释放设备与 Session 对象。
- M3 已修复"枚举对象句柄锯齿爬升"问题（M3 报告记载 +25/分钟 → 已消除）；M5 实测句柄 30 分钟稳定（区间 1615–1713，回落 10 次）。
- **M7/M8/M9 必须延续同一纪律**：任何新增 COM 对象都必须在 `Dispose` 路径上被显式释放，并继续用 `ReferenceEquals` 守卫"被保留对象"。

### 1.5 线程模型

所有 COM 调用固定在 WPF UI 线程（STA）；回调通过 `Dispatch()` marshal 回该线程，因此**模型层无需加锁**。M5 的 30 分钟 soak（含 100 次显示/隐藏 ×2）未出现竞争。

---

## 2. M0—M5 成果核对

### 2.1 逐阶段核对

| 阶段 | 施工单声明成果 | 实际核对 | 结论 |
|---|---|---|---|
| M0 | 项目清理 + Git 初始化 | 仓库 203→235 追踪文件演进正常；`.gitignore` 存在 | **一致** |
| M1 | WPF 产品骨架 | `src\WenAudioBus\` 单工程；文档边界 4 份 + Stage Records | **一致** |
| M2 | Audio Session Discovery | `AudioSessionDiscovery` + `AudioAppModel`；事件驱动 + 10s reconcile；App Identity（`exe:`/`proc:`/`sid:`/`inst:`/`sys:sounds`） | **一致** |
| M3 | App Volume & Mute | `SessionVolumeControl`（唯一写入点）；自有 EventContext；单 Session 规则 | **一致** |
| M4 | Tray + Mixer UI | `TrayIcon`（裸 Shell_NotifyIcon）；Compact/Full 共用 ViewModel；显示资格 60s | **一致** |
| M5 | Snapshot + Startup | `WenSettings`/`SettingsStore`/`SnapshotRestore`/`StartupRegistration`；E 盘设置目录；登录自启 | **一致** |

### 2.2 施工单声明与实际的差异（如实记录）

| 施工单声明 | 实际 | 说明 |
|---|---|---|
| "M5：**设置文件独立存放在 E 盘**" | 实际为 `E:\WEN Audio Bus Data\settings.json` | 一致 |
| "M5：**Windows 登录自启**" | 已实现（用户 Startup 快捷方式）；M5 期间**观察到一次真实登录自启**（开机后 64 s） | 一致，但完整登录周期仍为 NOT VERIFIED（§13） |
| "M5：**100 次显示隐藏循环**" | 实际为**紧凑 100 次 + 完整 Mixer 100 次**（各 100，共 200） | 实际**超出**声明 |
| "M5：**30 分钟稳定性测试**" | 已做，15/0 | 一致 |

### 2.3 冻结资产核对

`archive\Driver\`（199 文件）、`archive\WENAudioEngine\`（6 文件）—— `git status -- archive\` 无输出，**未修改、未引用、未删除**。`src\` 无任何指向冻结资产的引用。

### 2.4 工作区状态

审计前后 `git status --short`、`git diff`、`git diff --cached` **均为空**。本次审计**未产生任何文件变更**（报告落盘除外）。

---

## 3. 产品宪法符合性

对照 `docs\Product Constitution.md`（RATIFIED，最高约束）。

### 3.1 已交付部分的符合性

| 宪法条款 | M0–M5 落实情况 |
|---|---|
| §1 产品定义（增强型音量控制器，非 DAW/引擎/路由矩阵） | **符合** |
| §2 核心理念「设好，就不用管了」 | **符合**（M5 快照 + 恢复 + 自启即为此） |
| §3 低功耗硬要求 | **符合且已实测**（0.035% 单核；隐藏稳态 0.0 ms；无 Loopback/DSP/音频线程） |
| §4.1 Control Plane | **部分交付**：App 发现✅ 名称/图标✅ 音量✅ 静音✅ Tray✅ Compact/Full✅ Snapshot✅ ／ 输出设备❌ Master Volume❌ 设备热插拔❌ **Meter❌** |
| §4.2 Data Plane | **未触碰**（无 Loopback/DSP/EQ/路由/送 DAW） |
| §5 虚拟驱动非默认架构 | **符合**（未新增驱动；`archive\` 未动） |
| §6 代码原则 | **符合**（无 DI/EventBus/Plugin/DSP Graph；`CoreAudioInterop` 为唯一互操作层） |
| §7 V1 明确不做 | **符合**（EQ/VST3/APO/ASIO/Pan/环绕/录音/虚拟麦克风/路由矩阵/Patchbay 均未实现） |
| §8 验证纪律 | **符合**（M5 报告逐级标注 PASS，未验证项单列） |

### 3.2 ⚠️ 宪法与 V1 总施工单之间的冲突 / 覆盖缺口（施工单 §1 要求识别并上报）

> 施工单 §1 规定：发现冲突时必须**指出、不得自行选择、停止冲突部分并交用户决定**。以下逐项列出，**本报告不做选择**。

| 编号 | 冲突/缺口 | 宪法原文 | 施工单实际 | 性质 |
|---|---|---|---|---|
| **C-1** | **Meter（电平显示）** | §4.1 明确把「Meter（电平显示）」列入 **Control Plane（V1 的全部内容）** | M6–M14 **无任何 Meter 阶段**；§M7 明确「禁止：Meter」 | **范围冲突 —— 需用户裁决** |
| **C-2** | **设备热插拔** | §4.1 明确把「设备热插拔（Device Hotplug）」列入 V1 Control Plane | §M9 将其降级为「只做满足 V1 可靠性所必需的工作」，并声明「热插拔不是当前优先级」 | **范围降级 —— 需用户确认** |
| **C-3** | **Platform 边界** | 宪法**完全没有 Platform 章节**（全文 0 处提及 Platform / Sound Cleaner / Asset ID） | 第四部分要求 Audio Bus 预留 Platform 接入边界 | **覆盖缺口 —— 建议宪法增补，需用户决定** |
| **C-4** | **未公开 API 与「原生 Core Audio 优先」** | §4.1 实现原则：「优先使用 **Windows 原生 Core Audio**」 | §M8 要求 App 级输出设备切换，该能力**只能依赖未公开接口**（见 §6） | **原则张力 —— 需用户裁决** |

**另有 1 项文档层面的矛盾（非宪法冲突，属技术债，见 §4）**：`docs\Stage Records.md` 与 `docs\Proposals.md` 仍把 Snapshot 记为「M6 待做」，而实际 M5 已完成。

**审计意见**：C-1 与 C-4 **会直接影响 M7 的开工**（M7 一开工就要确定"V1 到底做不做 Meter"，以及"是否允许未公开 API"），建议在进入 M7 前先裁决。

---

## 4. 现有技术债

按「是否阻塞 M7」分类。

### 4.1 文档滞后（不阻塞，但必须修）

| 编号 | 位置 | 问题 |
|---|---|---|
| D-1 | `docs\Stage Records.md` 第 236–237 行 | 路线图把 **M5 记为 Output Routing（NOT STARTED）、M6 记为 Snapshot/Hotplug/低功耗**，与实际（M5 = Snapshot + Startup）完全不符 |
| D-2 | `docs\Architecture Baseline.md` §3/§4 | §4 表仍写「音量持久化 / Snapshot / Profile — **Not Implemented**」、「开机自启」未列；§2.2 表标注「当前实际存在的类型（**M4**）」，缺 M5 的 4 个新类型 |
| D-3 | `docs\Proposals.md` P-3 / P-6 | P-3 写「未实现：**开机自启**」；P-6 写「Snapshot / Hotplug / 低功耗 — Not Implemented（**计划 M6**）」 |
| D-4 | `docs\Architecture Baseline.md` 头部 | 「最近修订：M4」，未随 M5 更新 |
| D-5 | `docs\Architecture Baseline.md` §4 | 「Master（端点）音量 — Not Implemented（**明确禁止**）」「输出设备选择 — Not Implemented」，与 V1 施工单 M7/M8 的授权相冲突（属派生文档滞后，非宪法） |

**建议**：M7 开工前做一次**纯文档同步提交**（不改代码），把 D-1～D-5 修正。这属于"只更新文档"，风险极低，但能让后续 Stage 的宪法/架构核对有可信基准。

### 4.2 代码层面的已知边界（不是缺陷，是有意设计）

| 项 | 说明 |
|---|---|
| 多 Session 不可控（Q-1） | `System Sounds` 在多渲染设备机器上天然多 Session → 永远不可控。需产品决策（沿用 M3/M5） |
| 同名 App 不可区分（Q-2） | 两个不同 App Identity 可能同名；身份分离但显示层未区分 |
| Mixer Display Eligibility 是近似 | "最近被听到 60s"≠"此刻真的在出声"；实时判定需 Meter/Data Plane（见 C-1） |
| 首轮工作集阶跃约 +57 MB | 惰性一次性分配（UIA 树/图标缓存/行容器），之后进平台期，非泄漏 |

### 4.3 仓库卫生

| 项 | 状态 |
|---|---|
| 根目录空目录 `Engine\` | 既有残留（2025-09-23），记录为 R-3，未删除 |
| `.gitignore` 扩展名规则偏宽（`*.inf`/`*.sys`/`*.dll`/`*.exe`） | 记录为 R-1，当前影响为零 |
| `archive\Driver\brand_and_minimize.py` 静默失败缺陷 | 记录为 R-2，资产冻结不修复 |

### 4.4 无代码技术债

**审计未发现任何 TODO/FIXME/未实现异常/死代码标记。** 无 God Class（最大文件 901 行且职责单一）。无循环依赖（依赖方向单向）。

---

## 5. Master Volume 可行性（M7）

### 5.1 技术路径（官方公开接口 —— 可行）

| 项 | 结论 |
|---|---|
| 接口 | **`IAudioEndpointVolume`**（`endpointvolume.h`） |
| 获取方式 | `IMMDevice::Activate(IID_IAudioEndpointVolume, CLSCTX_ALL, nullptr, out ppInterface)` |
| 官方性 | **微软官方公开文档**（learn.microsoft.com 有完整参考 + 「终结点卷控件」示例） |
| 关键方法 | `GetMasterVolumeLevelScalar` / `SetMasterVolumeLevelScalar` / `GetMute` / `SetMute` / `RegisterControlChangeNotify` |
| 变化通知 | `IAudioEndpointVolumeCallback::OnNotify`（官方公开），或复用 M9 的 `IMMNotificationClient` |

### 5.2 与现有架构的契合度（高）

- **`IMMDevice.Activate` 已经在互操作层声明**（`CoreAudioInterop.cs` 第 115 行）。M7 **不需要新增设备枚举管道**，只需新增 `IAudioEndpointVolume` 的 `[ComImport]` 声明 + 一个 `EndpointVolumeControl` 写入点。
- 现有 `GetDefaultAudioEndpoint` 也已声明（第 95 行）。
- 现有自有 EventContext 机制（`WenEventContext`）可**同样用于**区分"WEN 自己写的端点音量"与"外部改动"，无需新机制。

### 5.3 必须由用户先明确的三个问题（施工单 §M7 已点明，本报告确认其必要性）

1. **多活动输出设备时，Master Volume 作用于谁？** 建议默认作用于 `GetDefaultAudioEndpoint(eRender, eConsole)`（与 Windows 任务栏音量一致的语义），但**这是一个产品语义选择，不得由我假设**。
2. **默认设备切换后，Master Volume 的绑定是否跟随？** 需要 M9 的设备通知配合，否则会出现"显示的是 A 设备的音量、实际写的是 B"。
3. **UI 呈现**：Master Volume 与 App Volume 必须在视觉上**明确分离**（宪法 §4.1 要求两者独立；M7 施工单明确「两者不得混用」）。

### 5.4 风险

| 风险 | 等级 | 缓解 |
|---|---|---|
| 与 App Volume 语义混淆 | 中 | UI 分区 + 独立写入点 + 独立快照字段 |
| 多设备语义错误 | 中 | 先定语义再写代码（§5.3-1） |
| 误改用户系统音量 | 中 | 快照恢复需遵循 M5 的"一次性"语义；不得在用户操作后回写 |

**审计结论：M7 技术上完全可行，是官方支持路径，且与现有互操作层高度契合。阻塞点只有"产品语义"（§5.3），不是技术。**

---

## 6. App Output Device 可行性（M8）

### 6.1 技术现状（研究结论）

| 途径 | 官方性 | 说明 |
|---|---|---|
| Windows 设置 → 应用音量和设备首选项（每应用输出设备） | — | Windows 11 原生**有该功能**，但**没有对应的公开 API** |
| **`IPolicyConfig`** | **未公开（undocumented）** | 社区长期使用的 COM 接口（`PolicyConfig.h` 明确标注 "Undocumented COM-interface"），用于设置**默认设备** |
| **`IAudioPolicyConfigFactory`** | **未公开（undocumented）** | 研究仓库归类于 `undocumented/`；Windows 10/11 上用于默认设备/路由设置 |
| WinRT / WASAPI 官方 API | — | **不存在**公开的"设置某应用输出设备"接口 |
| 微软官方问答（2024） | — | 有用户询问"如何以编程方式设置应用音量和设备首选中的某个应用的输出设备"，官方未给出公开 API 方案 |

**结论：M8 所要求的能力（应用级输出设备切换）在 Windows 上没有公开、受支持的 API。** 这一点与项目 `Proposals.md` P-5「V1 唯一技术不确定点」以及 `Architecture Baseline.md` §4 的判断**完全一致**——该判断已被本次独立研究证实。

### 6.2 风险分析（这是本报告最重要的风险项）

| 风险 | 说明 |
|---|---|
| **稳定性** | 未公开接口无兼容性承诺，Windows 更新可能改变其行为或 vtable |
| **可持久化性** | 未公开接口写入的路由**是否被 Windows 记住**、能否跨重启保持，需要实测，不能假设 |
| **可读取性** | "某应用当前路由到哪个设备"的读取路径同样不明确 |
| **外部变化同步** | 用户在 Windows 设置里改了路由，WEN 能否可靠感知——不明确 |
| **多 Session 语义** | 一个 App 多个 Session 时"路由"作用于哪个——与 Q-1 同源，**不得自行聚合** |
| **与宪法 §4.1「优先使用 Windows 原生 Core Audio」的张力** | 未公开接口不是"公开的原生 Core Audio 接口"（见 §3.2 C-4） |

### 6.3 审计建议（施工单 §M8 已要求"先验证后实现"，本报告支持并细化）

**必须先完成独立可行性验证（最小原型 + 真实验证），通过后才进入正式实现：**

1. **可行性原型**（不改产品代码，独立小工具）：
   - 枚举渲染端点；为指定 App 设置输出设备；
   - 读取当前路由；观察 Windows 设置 UI 是否同步；
   - 重启后是否保持；注销/登录后是否保持。
2. **兼容性矩阵**：至少在 1 台机器上验证；记录 Windows 版本与结果（不虚报）。
3. **判定标准**：
   - 若"设置 + 读取 + 外部同步 + 重启保持"四项全部可靠 → 可进入实现；
   - 若任一项不可靠 → **停止正式实现并上报风险**，不得把不稳定能力包装成可靠功能（施工单 §M8 明文要求）。
4. **若判定不可行**：建议把 M8 降级为"**只读显示当前输出设备**"（只读枚举是官方接口，无风险），把"切换"记为 V2 候选——**但这需要用户批准，本报告不擅自决定**。

**审计结论：M8 是本路线图中风险最高的阶段，且其"是否应当实现"取决于 §3.2 C-4 的宪法裁决。建议 M8 前先做可行性原型，并把结果与宪法裁决一并交用户。**

---

## 7. Device Lifecycle 必要性（M9）

### 7.1 技术路径（官方公开接口 —— 可行）

| 项 | 结论 |
|---|---|
| 接口 | **`IMMNotificationClient`**（`mmdeviceapi.h`），**微软官方公开文档** |
| 关键回调 | `OnDefaultDeviceChanged`、`OnDeviceStateChanged`、`OnDeviceAdded`、`OnDeviceRemoved`、`OnPropertyValueChanged` |
| 注册方式 | `IMMDeviceEnumerator::RegisterEndpointNotificationCallback` |
| 官方性 | **公开**；官方文档含"设备事件"示例 |

### 7.2 与现有架构的契合度（高，但有一处需改）

- `IMMDeviceEnumerator.RegisterEndpointNotificationCallback` **已在互操作层声明**，但当前参数是 `IntPtr pClient` **占位**（第 97–98 行）。
- M9 需要把该 `IntPtr` 改成 `IMMNotificationClient` 真实接口，并实现回调 sink（可复用 M3 已验证的"managed 类实现 `[ComImport]` 接口作回调 sink"模式）。

### 7.3 真实必要性判断（施工单要求"先判断真实需求"）

| 场景 | 是否 V1 必需 | 理由 |
|---|---|---|
| **默认输出设备变化** | **必需** | M7 的 Master Volume 绑定对象会变；不处理会出现"显示/写入不一致" |
| **设备启用/禁用/移除/恢复** | **必需（最小）** | 避免 WEN 对已消失设备持续写入或崩溃；但**不需要**复杂设备管理中心 |
| 热插拔（用户插拔耳机等） | **非当前优先级**（与宪法 §4.1 的 C-2 缺口相关） | 用户环境输出设备稳定；施工单已声明降级 |
| 为展示技术能力做设备管理中心 | **明确不做** | 施工单 §M9 明文禁止 |

**审计结论：M9 的"最小必要"范围 = `OnDefaultDeviceChanged`（M7 依赖）+ `OnDeviceStateChanged`（防崩溃/防误写）。这两个回调足以支撑 V1 可靠性，且都是官方接口。**
**与 C-2 的关系**：宪法把"设备热插拔"列为 V1 内容，而 M9 只做最小必要。**建议 M9 完成后，由用户确认"最小必要"是否满足宪法 §4.1 的"设备热插拔"要求**，或明确该条降级为 V2。

---

## 8. Platform 正式标准审计结果

### 8.1 检索结果

| 检索位置 | 结果 |
|---|---|
| 项目内 `E:\Visualstudio\WENAudioBus\` | **无任何 Platform 文档**（唯一命中是代码命名空间 `WenAudioBus.Platform` 与 vcxproj 的 `<Platform>` 标签，均为无关同名） |
| 当前工作区 `E:\WorkBuddy Ai\2026-10-07-22-45-20\` | **无**（仅 WEN Audio Bus 各阶段报告与证据） |
| 工作区 `E:\WorkBuddy Ai\2026-10-12-21-01-52\WEN-Audio-Platform\` | **找到 Platform 项目（脚手架）** |

### 8.2 `WEN-Audio-Platform` 的实际状态（只读审计）

```
WEN-Audio-Platform\
├─ docs\          9 个子目录：ADR / API / Architecture / Compatibility / Constitution /
│                 DataModel / Events / Migration / Security / Standards / Tasks / UI
│                 → 其中**仅 Architecture\ 有 2 个文件**，其余目录**全部为空**
├─ src\           8 个工程目录（Contracts / Events / Platform / Protocol / SDK /
│                 Security / Storage / Tasks）→ **无任何源文件**
├─ tests\         8 个测试目录 → 空
├─ tools\         5 个工具目录 → 空
├─ fixtures\ handoff\ reports\  → 空
└─ 文件总数：**2**（均为 .md）
```

**仅有的 2 份文档：**

| 文档 | 内容 |
|---|---|
| `docs\Architecture\stage0-environment-audit.md` | 环境审计：.NET 10.0.401；Cleaner 真实 schema（`Files` 表 537,953 行、`FileHash` = SHA-256）；**明确声明 Cleaner 现有身份 = `(LibraryId, FullPath)`，无 UUID、无全局 Asset ID**；Cleaner 不直连 Platform 库 |
| `docs\Architecture\stage1-industry-research.md` | 行业研究 + **冻结 1.0 基础契约**（见下） |

### 8.3 Platform 已冻结的 1.0 基础契约（Stage 1 结论，可直接引用）

| 领域 | 冻结决定 |
|---|---|
| **身份** | Asset ID = **UUIDv7**（时间有序）；Content ID = `sha256:` + 64 位十六进制 + 算法版本字段 |
| **通信** | Named Pipe `\\.\pipe\WEN.Audio.Platform.<version>`；**JSON-RPC 2.0**；帧 = 单行 JSON + `\n` |
| **存储** | Platform 自有 SQLite（WAL），事件溯源 + 资产投影；**Cleaner/Library 不直连** |
| **事件** | 持久化 Event Log（Sequence 单调递增）+ 幂等键 + 消费者 ACK；至少一次投递 + 消费者幂等 |
| **任务** | Task 生命周期状态机（10 状态，合法转换固定）；跨应用交接经 Task API |
| **安全** | 应用注册表 + 每进程令牌 + PipeSecurity 限当前用户；破坏性操作需显式 scope + 用户确认 |
| **版本** | Protocol / Contract / Schema **三版本号分离**；DB `user_version` 由迁移器管理 |
| **不采用** | OpenAssetIO（C++/Python，无 .NET 绑定）、OpenTimelineIO（同）、Protobuf（复杂度无收益） |
| **借鉴** | OpenAssetIO 的 Entity Reference / 按需解析 / 特性化属性；UCS 作**可选**分类（不强制） |

### 8.4 ⚠️ 审计判定

> **Platform Contract Not Available（作为"可实现的接口规范"）**

**理由**：
1. `docs\API`、`docs\DataModel`、`docs\Events`、`docs\Standards`、`docs\Compatibility`、`docs\Security`、`docs\Tasks`、`docs\ADR`、`docs\Constitution`、`docs\UI` **全部为空** → **没有任何方法签名、没有 JSON Schema、没有事件定义、没有 ADR 正文**。
2. `src\` 8 个工程**无任何源文件** → **没有可引用的 SDK / 契约程序集**。
3. Stage 1 冻结的是**决策级契约**（用什么技术），**不是接口级契约**（有哪些方法、什么字段、什么语义）。

**因此**：
- Audio Bus **不得**按 Stage 1 的技术选型自行"推演"出方法名与字段（施工单 §4.2 明文禁止"自创 SDK / 未经确认的 IPC 协议"）。
- 但 Stage 1 的**技术选型本身**是已确认的，因此 §9 的 Adapter 设计可以**对齐这些已冻结的技术方向**（命名管道 + JSON-RPC 2.0 + UUIDv7 + 三版本号），而不必虚构。
- **注意**：该 Platform 项目位于**另一个工作区**，且施工单明确"不要修改 WEN Audio Platform 本身"。本次仅只读。

### 8.5 一个关键的概念澄清（对 Adapter 设计至关重要）

**Platform 的身份体系面向"音频资产（文件/内容）"，Audio Bus 的身份体系面向"正在运行的应用"。两者是不同域，不可混用。**

| | Platform | Audio Bus |
|---|---|---|
| 身份对象 | 音频**资产**（文件、内容） | 正在发声的**应用** |
| Asset ID | UUIDv7 | 不存在 |
| Content ID | `sha256:`（对齐 Cleaner `FileHash`） | 不存在 |
| App Identity | —（Platform 无"应用"概念，只有"应用注册表"用于安全/权限） | `exe:` / `proc:` / `sid:` / `inst:` / `sys:sounds` |
| 唯一性依据 | 内容哈希 / 逻辑 ID | 可执行文件全路径（**不含 PID**） |

**结论：施工单 §4.2「不强迫 Audio Session 使用资产管理 ID」是完全正确的。Audio Bus 的 App Identity 与 Platform 的 Asset ID 属于正交维度，Adapter 的作用是"应用注册/身份声明"，不是"把 App 变成资产"。**

---

## 9. Platform Adapter 设计（仅设计，不实现）

**设计原则**：最小、可替换、不改变 Audio Bus 现有结构、Platform 不存在时完全独立运行。**不建立全局 EventBus，不引入网络/后台服务。**

### 9.1 能力边界（Capability Boundary）

```
Core\Platform\                        ← 新增，独立于 Core\Audio
├─ IPlatformBridge.cs                 最小能力边界（Audio Bus 侧唯一的 Platform 接触面）
├─ PlatformPresence.cs                Platform 是否存在 + 接口版本 + 可用能力
└─ NullPlatformBridge.cs              Platform 不存在时的默认实现（空实现，零开销）
```

`IPlatformBridge` 只暴露**查询式**能力（不引入事件总线）：

| 成员 | 语义 | Platform 缺失时 |
|---|---|---|
| `bool IsAvailable` | Platform 是否存在 | `false` |
| `Version ContractVersion` | 契约版本 | `0.0.0` |
| `PlatformCapabilities Capabilities` | 哪些能力可用 | `None` |
| `bool TryGetAppIdentity(string wenKey, out PlatformAppRef app)` | App Identity → Platform 应用引用 | `false` |
| `string? GetDiagnostics()` | 诊断字符串（供 UI 诊断行） | `"platform: not present"` |

### 9.2 App Identity Adapter（关键设计）

- **保持 Audio Bus 现有 Key 规则不变**（施工单 §6.4 明文要求：不得未经确认改变现有 Key 规则）。
- Adapter 是**单向映射**：`wenKey → PlatformAppRef`，**永不反向**（不允许 Platform 覆盖 Audio Bus 的 App Identity）。
- **绝不用 PID / Session ID 作永久身份**（现有规则已经满足）。
- 映射表**不持久化到 Platform**；Audio Bus 的快照只存自己的 `wenKey`。

### 9.3 Event Boundary（预留但不实现）

- V1 **不建立**任何事件订阅通道。
- 只在 `IPlatformBridge` 上预留一个**可选**的、**拉取式**的 `TryReadPendingPlatformEvents(...)`（返回空集合即可），**不注册回调、不起后台线程、不建 EventBus**。
- 施工单 §4.3 C 允许"未来可接入"，但明确"V1 不建立复杂的全局 EventBus"——本设计遵守。

### 9.4 版本兼容（Version Compatibility）

- 三版本号分离（对齐 Platform Stage 1 的冻结决定）：`ProtocolVersion` / `ContractVersion` / `SchemaVersion`。
- Audio Bus 只**检查**，不**协商**；不匹配时降级为 `NullPlatformBridge` 行为（可用能力置空），**绝不崩溃、绝不阻塞启动**。
- 不实现版本管理系统（施工单 §4.3 E 明文）。

### 9.5 接入位置（不破坏现有分层）

```
UI → ViewModel → Core\Audio（现有，完全不动）
                     ▲
Core\Platform\IPlatformBridge  ← 仅被 App（组合根）与诊断行引用
```

- **Platform 相关代码不进 `Core\Audio`**，避免污染音频控制面。
- 组合根（`App.xaml.cs`）在启动时创建一个 bridge 实例并注入需要它的少数位置；**Platform 不存在时不创建任何后台活动**。
- 满足施工单 §M10 验收：Adapter 不存在 / 不可用 / 版本不兼容 → Audio Bus 均正常启动与工作。

### 9.6 本设计不做的事

不创建 SDK、不创建消息总线、不创建网络协议、不引入微服务、不引入插件市场、不修改其他 WEN 项目、不让 Audio Bus 依赖 Platform 才能启动、不把 Asset ID 塞进 Audio Session。

---

## 10. V1 完整功能范围（审计建议）

### 10.1 建议的 V1 范围（与宪法 §4.1 逐条对齐）

| 宪法 §4.1 条目 | 现状 | V1 计划 | 备注 |
|---|---|---|---|
| App 发现（谁在发声） | ✅ M2 | 完成 | — |
| App 名称 / 图标 | ✅ M2/M4 | 完成 | — |
| Per-App Volume | ✅ M3 | 完成 | — |
| Per-App Mute | ✅ M3 | 完成 | — |
| **Master Volume** | ❌ | **M7** | 官方接口，可行 |
| **输出设备选择** | ❌ | **M8** | **未公开接口，高风险，待裁决** |
| Tray | ✅ M4 | 完成 | — |
| Compact / Full Panel | ✅ M4 | 完成 | — |
| Snapshot（配置快照） | ✅ M5 | 完成（M11 扩展） | M11 纳入 Master/设备 |
| **设备热插拔** | ❌ | **M9（最小必要）** | **与宪法 §4.1 存在 C-2 缺口，待确认** |
| **Meter（电平显示）** | ❌ | **无阶段** | **与宪法 §4.1 存在 C-1 冲突，待裁决** |
| 未来 Platform 接入边界 | ❌ | **M10** | 宪法无对应章节（C-3） |

### 10.2 建议 V1 明确"不做"（写入 Release Notes）

多 Session 聚合（Q-1）、同名 App 区分（Q-2）、Gain > 100%（属 Data Plane）、实时"是否真在出声"判定（需 Meter/Loopback）、Data Plane 全部内容、虚拟声卡、驱动。

---

## 11. M7—M14 调整建议

| Stage | 原计划 | 审计建议 | 理由 |
|---|---|---|---|
| **M6** | Architecture Audit | **保持**（本报告） | — |
| — | — | **新增 M6.5（建议）：文档同步提交** | 修 D-1～D-5；纯文档，不改代码；为 M7 提供可信基准。**需用户批准** |
| **M7** | Master Volume | **保持，但先答 §5.3 三问** | 技术可行；阻塞在产品语义与 C-1/C-4 裁决 |
| **M8** | App Output Device | **建议改为"可行性验证优先"** | 未公开接口；建议先做独立原型，再决定是否实现（§6.3） |
| **M9** | Device Lifecycle | **保持，范围=两个回调** | `OnDefaultDeviceChanged` + `OnDeviceStateChanged` 已足够 |
| **M10** | Platform Boundary | **保持，但降级为"内部边界"** | Platform Contract Not Available（§8.4）；只做 §9 的 Adapter 骨架 |
| **M11** | Snapshot/UI/Lifecycle 集成 | **保持** | 注意：Master/设备纳入快照需遵循 M5 的"一次性"语义 |
| **M12** | V1 验收 | **保持**，但需先解决 C-1（Meter 是否在验收范围） | — |
| **M13** | Release Preparation | **保持** | 建议保持"便携/简单"路线，不引入复杂安装器 |
| **M14** | Final Acceptance & Seal | **保持** | — |

**顺序建议不变**：M7 → M8 → M9 → M10 → M11 → M12 → M13 → M14，逐阶段审核。

**一个额外建议**：M7 之前插入 **M6.5 文档同步**（半天量级），否则 M7 的"宪法核对"会在 D-5 的滞后条目上产生误导。

---

## 12. 风险清单

| 编号 | 风险 | 等级 | 影响阶段 | 缓解 |
|---|---|---|---|---|
| R-1 | **M8 依赖未公开 API**，稳定性/持久性/可读性均无保证 | **高** | M8 | 先做可行性原型；不通过则停止实现（§6.3） |
| R-2 | **宪法 §4.1 的 Meter 与 V1 路线图冲突**（C-1），可能导致 V1 验收标准不清 | **高** | M12/M14 | **用户裁决**（§15） |
| R-3 | **未公开 API 与宪法"原生 Core Audio 优先"的张力**（C-4） | **中高** | M8 | 用户裁决（§15） |
| R-4 | 文档滞后（D-1～D-5）导致后续 Stage 基线核对失真 | 中 | M7+ | M6.5 文档同步 |
| R-5 | Master Volume 多设备语义未定 → 写错设备 | 中 | M7 | 先定语义（§5.3） |
| R-6 | 快照恢复 Master Volume 可能与用户刚做的操作冲突 | 中 | M11 | 沿用 M5 的 session 级"一次性"语义 |
| R-7 | 多显示器混合 DPI 未验证（M5 遗留） | 中 | M12 | M12 补测，不得虚报 |
| R-8 | 真实登录周期自启未受控验证（M5 遗留） | 低 | M12 | M12 补测 |
| R-9 | 热插拔降级（C-2）可能不满足宪法 §4.1 | 中 | M9 | 用户确认降级 |
| R-10 | Platform 接口未定 → 若急于实现会自创协议 | 中 | M10 | 只做 §9 的内部边界 |
| R-11 | 新增 COM 对象若释放不当会重现句柄泄漏 | 中 | M7/M8/M9 | 延续 `SafeRelease` + `ReferenceEquals` 纪律 |
| R-12 | dev 构建已被登录自启拉起（M5 已实际发生） | 低 | 全部 | 测试前先结束实例；测试后确认无残留 |

---

## 13. 不确定事项（明确标注，不猜测）

| 项 | 状态 | 说明 |
|---|---|---|
| 多显示器混合 DPI 下的窗口还原 | **NOT VERIFIED** | M5 遗留；本机两屏缩放一致，未实测混合 DPI |
| 真实 Windows 登录周期的自启 | **NOT VERIFIED（仅一次观察性证据）** | M5 期间观察到开机后 64 s 拉起，但未受控验证 |
| 实际音频输出的听音验证 | **NOT VERIFIED** | 仅验证了会话音量对象被改写，未验证可闻输出 |
| 设备热插拔 | **NOT VERIFIED** | 未做真实拔插 |
| >30 分钟长时间稳定性 | **NOT VERIFIED** | 只跑到 30 分钟 |
| 跨 Windows 版本兼容性 | **NOT VERIFIED** | 仅在当前机器当前版本验证 |
| **M8 的 Windows 版本兼容性** | **UNKNOWN** | 未公开接口的行为需实测 |
| **Platform 的接口级契约** | **NOT AVAILABLE** | 见 §8.4 |
| **Platform 的 ADR 正文** | **NOT AVAILABLE** | `docs\ADR` 为空；Stage 1 提到的 ADR-001～006 只有引用，无正文 |
| `IAudioPolicyConfigFactory` 在 Windows 11 最新版的实际可用性 | **UNKNOWN** | 需实测 |
| Windows 设置 UI 对未公开 API 写入的路由是否即时同步 | **UNKNOWN** | 需实测 |

---

## 14. 推荐的小巧思（研究所得，**不自动成为需求**）

> 施工单 §8：研究结果不自动成为开发需求，须用户确认后才可加入正式 Stage。

| 编号 | 小巧思 | 价值 | 成本 | 归属建议 |
|---|---|---|---|---|
| T-1 | **托盘图标右键直接切换默认输出设备**（子菜单列出渲染端点） | 高频操作一次点击（呼应"One Click"） | 中（需 M9 + 默认设备 API） | 用户确认后考虑 |
| T-2 | **Compact 面板顶部加一个 Master 音量条** | 与 Windows 任务栏语义一致，符合直觉 | 低（M7 落地后顺手） | 用户确认后考虑 |
| T-3 | **"当前设备"标签**：在 Full Mixer 顶部显示默认输出设备名 | 用户一眼知道在控制哪个设备 | 低（只读枚举） | 用户确认后考虑 |
| T-4 | **快照导出/导入**（`settings.json` 手动备份） | 换机/重装零成本迁移 | 低 | 用户确认后考虑 |
| T-5 | **诊断行加"Platform: not present"** | 为 M10 预留可见性，便于未来排障 | 极低 | 用户确认后考虑 |
| T-6 | **音量变化的轻量 toast**（可选关闭） | 提升"一次点击"的反馈感 | 中（新增 UI 表面） | 需谨慎，可能违反"Stay Quiet" |

**注**：T-6 与宪法 §3「Stay Quiet」存在潜在张力，**建议不做或默认关闭**。

---

## 15. 是否需要用户决策

### 15.1 ⛔ 必须先决策（阻塞 M7 开工）

| 编号 | 待决事项 | 选项 | 为什么必须现在决定 |
|---|---|---|---|
| **C-1** | **V1 是否包含 Meter（电平显示）？** | (a) 纳入 V1，新增 Meter 阶段；(b) 明确移出 V1，宪法 §4.1 相应修订；(c) 保持现状（宪法写了但不做） | 宪法 §4.1 与 V1 路线图直接矛盾；M7 一开工就会碰到"Meter 是否禁止"的边界判断 |
| **C-4** | **是否允许使用未公开 API 实现 M8？** | (a) 允许（接受风险，需先可行性验证）；(b) 不允许 → M8 降级为"只读显示当前设备"；(c) M8 整体推迟到 V2 | 决定 M8 是否值得投入；且影响"宪法 §4.1 原生 Core Audio 优先"的解释 |

### 15.2 需要确认（不阻塞 M7，但影响后续 Stage）

| 编号 | 待确认事项 | 建议 |
|---|---|---|
| **C-2** | M9 把"设备热插拔"降级为"最小必要"是否可接受？ | 建议接受（用户环境设备稳定），但需明确写入 V1 范围 |
| **C-3** | 宪法是否需要新增 **Platform 章节**？ | 建议新增（当前宪法 0 处提及 Platform，M10 将无宪法依据） |
| **D-1～D-5** | 是否批准 **M6.5 文档同步提交**（纯文档，不改代码）？ | 强烈建议批准 |
| **T-1～T-6** | 小巧思是否纳入？ | 逐项决定；建议至少 T-2/T-3/T-5 低风险项 |
| **M8 降级预案** | 若可行性验证不通过，是否接受"只读显示"降级？ | 建议预先约定，避免届时再等决策 |

### 15.3 本报告不做的事

- **不修改任何代码**（本阶段为只读审计）。
- **不修改宪法 / Architecture Baseline / Stage Records / Proposals**（文档同步需用户批准后作为独立提交）。
- **不进入 M7**，不生成 M7 施工单。
- **不修改 `WEN-Audio-Platform` 或 `SoundCleaner`**。

---

## 附 A：审计证据清单（可复现）

| 项 | 命令 / 位置 | 结果 |
|---|---|---|
| 基线 | `git rev-parse HEAD` | `388791b8752573e008fb3935849849e3b2af422b` |
| 工作区干净 | `git status --short` / `git diff` / `git diff --cached` | 均为空 |
| 产品提交可追溯 | `git merge-base --is-ancestor 8051256 HEAD` | 通过 |
| 源码规模 | `find src -name '*.cs' \| wc -l`（排除 obj/bin） | 24 文件 / ~5,350 行 |
| 无未完成标记 | `grep -rn "TODO\|FIXME\|HACK\|NotImplementedException"` | 0 命中 |
| COM 释放纪律 | `AudioSessionDiscovery.SafeRelease` + `ReferenceEquals` | 第 717 / 175 / 290 行 |
| 互操作层缺席接口 | `CoreAudioInterop.cs` 头部注释 | `IAudioEndpointVolume` / `IMMNotificationClient` / `IPolicyConfig` 明确声明为 absent |
| 冻结资产 | `git status -- archive\` | 无输出 |
| Platform 资料 | `E:\WorkBuddy Ai\2026-10-12-21-01-52\WEN-Audio-Platform\` | 2 个 .md；`src/` 空 |
| 官方 API 核实 | learn.microsoft.com（IAudioEndpointVolume / IMMNotificationClient） | 均为公开文档 |
| 未公开 API 核实 | `IPolicyConfig`（"Undocumented COM-interface"）/ `IAudioPolicyConfigFactory`（undocumented 归类） | 未公开 |

## 附 B：审计结论摘要

1. **现有架构健康**：分层清晰、单一互操作层、单一写入点、COM 生命周期规范、零未完成标记。
2. **M0—M5 成果与施工单声明一致**，且 M5 实际测试量超出声明（200 次循环而非 100 次）。
3. **M7（Master Volume）技术可行**，官方接口，与现有互操作层高度契合；阻塞点是产品语义（3 个问题）。
4. **M8（Output Device）是本路线图最高风险项**，只能依赖未公开 API，必须先做可行性原型。
5. **M9（Device Lifecycle）用两个官方回调即可满足最小必要**。
6. **Platform Contract Not Available**：Platform 仅冻结了技术选型，无接口级规范；本报告已给出最小 Adapter 设计（仅设计）。
7. **发现 4 项宪法层面的冲突/缺口（C-1～C-4）**，其中 **C-1（Meter）与 C-4（未公开 API）建议在 M7 开工前裁决**。
8. **未修改任何代码或文档**；Git 工作区保持完全干净。

> **M6 审计完成。已停止，等待审核。未进入 M7。**
