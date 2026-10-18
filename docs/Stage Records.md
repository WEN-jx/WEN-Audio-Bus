# WEN Audio Bus — Stage Records（阶段记录）

> 本文件记录各阶段的**目标、产出、结论与基线提交**。
> **报告存放约定（M6.5 修订）**：M0–M4 的正式报告（27 / 28 / 32 节）保存在**项目目录之外**的审计工作区；
> **自 M5 起，阶段报告改为放在仓库内 `docs\stage-reports\`**（M5_Final_Report.md、M6_Architecture_Audit.md、…）。

---

## Stage 0 — Product Constitution + Engineering Audit

| 项 | 内容 |
|---|---|
| 目标 | 下发产品宪法；对既有工程做接管审计；判断现有架构方向是否成立 |
| 基线提交 | 无（本阶段未改动项目文件） |
| 报告 | `WEN_Audio_Bus_Stage0_Report.txt`（27 节，项目外） |

### 关键结论

1. **现有架构方向应当放弃** —— 产品宪法要的是轻量 Control Plane，
   现有代码是「虚拟驱动 + 常驻引擎」，不是同一条路。
2. **V1 不需要虚拟音频驱动** —— P0 的 11 项中 9 项可由 Windows 原生 Core Audio 完成。
3. **唯一技术不确定点** = App 级输出设备切换
   （依赖未公开接口 `IPolicyConfig` / `IAudioPolicyConfigFactory`）。
4. **WENAudioEngine 处置 = PAUSE**（不删除、不重构，冻结为参考实现）。
5. **Driver 从未安装，零 WEN 业务代码。**

### 建议阶段路线（当时提出）

`M0 Git Baseline → M1 Cleanup/Baseline → M2 App Discovery → M3 Tray+Panel
→ M4 Per-App Volume/Mute → M5 Output Routing（先做可行性验证）→ M6 Snapshot/Hotplug/低功耗`

---

## M0 — 工程资产清理 + Git 基线建立

| 项 | 内容 |
|---|---|
| 目标 | 审计资产 → 分类 → 清理无价值垃圾 → 保留有价值资产 → `git init` → `.gitignore` → 首个回滚基线 |
| 基线提交 | **`3cac02c`**（完整：`3cac02ce82f37926f6a9bfc5a2f63eceecb41685`），信息 `M0: establish clean project baseline`，分支 `main` |
| 报告 | `WEN_Audio_Bus_M0_Report.txt`（28 节，项目外） |

### 产出

- 项目体积 **360 MB → 3.4 MB**（`.vs` 缓存 337 MB 与构建产物 18.4 MB 永久删除）。
- 追踪 **203 文件**；`.vcxproj.user` 被忽略（保留在磁盘）。
- `.gitignore` 设计要点：**不使用 `x64/` / `Debug/` / `Release/` 目录级规则**，
  只按文件扩展名忽略，以免误伤 `x64/Debug` 下保留的 `.cat` / `.cer` / `.bak` 参考文件。

### 回收站结论（实验证明）

- 本机 `rm` **不进入回收站**（50 文件对照实验证明：
  删除前 133,565 个 `$I` 条目 → 删除后 133,566，若进入回收站应为 +50）。
- 因此 **未清空回收站**（E 盘约 13.6 万条既有用户数据，归属不可验证）。
- 记录：**「移动到回收站 ≠ 清理完成」**。

---

## M1 — Product Skeleton / Architecture Baseline

| 项 | 内容 |
|---|---|
| 目标 | 建立产品骨架与架构基线：冻结历史资产、创建最小 WPF 产品壳、建立文档边界、建立第二 Git 基线 |
| 基线提交 | 提交信息 **`M1: establish product skeleton`**（完整 Hash 记录于项目外的 M1 Report） |
| 报告 | `WEN_Audio_Bus_M1_Report.txt`（32 节，项目外） |

### 产出

- 目录重组：`archive\{Driver, WENAudioEngine}\`（冻结）、`src\WenAudioBus\`（活跃）、`docs\`。
- 最小 WPF 产品壳：标题严格为 `WEN Audio Bus`，可构建 / 可启动 / 可干净退出 / 无残留进程。
- 分层边界：`View → ViewModel → Service → Core`（Service 层 V1 为空）。
- 文档边界：Product Constitution / Architecture Baseline / Frozen Assets / Stage Records。
- **未实现任何音频功能**（详见下文「音频边界」）。

### 音频边界（本阶段强制）

| 检查项 | 结果 |
|---|---|
| 启动 WASAPI | **NO** |
| Audio Session 轮询 | **NO** |
| Process Loopback | **NO** |
| 持续音频线程 | **NO** |
| 音频设备控制 | **NO** |
| 音频数据处理 | **NO** |
| Real Audio Verification | **NOT APPLICABLE**（本阶段不实现音频） |

---

## M2 — App Discovery（只读音频会话发现）

| 项 | 内容 |
|---|---|
| 目标 | 让 WEN 第一次真正知道「哪些 App 正在使用 Windows Audio」，并建立稳定的 App Identity / Audio Session / 生命周期模型 |
| 基线提交 | 提交信息 **`M2: establish audio session discovery`**（完整 Hash 记录于项目外的 M2 Report） |
| 报告 | `WEN_Audio_Bus_M2_Report.txt`（32 节，项目外） |

### 产出

- 只读的 Audio Session Discovery：Windows 原生 Core Audio（MMDevice API + Audio Session API）。
- **App Identity 与 Audio Session 严格分离**：一个 App Identity 可对应多个 Session。
- 稳定 Key 使用 **Executable Identity**（可执行文件全路径），**不使用 PID**。
- 生命周期：`Playing` / `Inactive` / `Idle` / `Exited`；**Active First** 排序。
- **事件驱动**：`IAudioSessionNotification`（新 Session）+ `IAudioSessionEvents`（状态变化 / 断开）。
- 低频兜底同步：10 秒一次 reconcile（理由 / 频率 / 成本见 M2 Report）。
- 最小 Observe UI：`正在播放` / `其他音频应用` 两段，含 PID / session 数 / FirstSeen / LastSeen（仅诊断）。
- **未实现任何控制功能**：无音量、无静音、无输出切换、无路由、无 Meter、无捕获、无处理。

### 音频边界（本阶段强制）

| 检查项 | 结果 |
|---|---|
| Volume / Mute / Output Switching / Routing | **未实现** |
| Process Loopback / Audio Capture / Audio Processing / DSP / VST | **未实现** |
| 虚拟音频驱动 | **未实现（且非默认架构）** |
| Real Audio Verification | **NOT APPLICABLE**（本阶段只做发现，不处理音频） |

---

## M3 — App Volume & Mute（按 App 调音量 / 静音）

| 项 | 内容 |
|---|---|
| 目标 | 先让 WEN 成为一个真正可靠的「按 App 调音量 / 静音」的 Windows 音量控制器；Session 复杂性留到后面单独解决 |
| 基线提交 | 提交信息 **`M3: establish app volume and mute control`**（完整 Hash 记录于项目外的 M3 Report） |
| 报告 | `WEN_Audio_Bus_M3_Report.txt`（19 节，项目外） |

### 产出

- 控制面接入 Windows 原生 `ISimpleAudioVolume`（在既有 Session 控制对象上 QueryInterface，
  不新建第二条 COM 对象链）。
- UI 每行新增 **Volume Slider（0–100%）** 与 **Mute Button**；行对象改为**可变 + 原地更新**，
  拖动中的 Slider 不会被重建。
- **双向同步**：WEN → Windows（真实写入）与 Windows → WEN（`OnSimpleVolumeChanged`
  定向更新，**不重扫设备、不重建 Registry、不做全量 Refresh**）。
- **自有 EventContext GUID** 区分「自身写入回显」与「外部改动」，无需事件总线。
- 应用退出：释放控制对象、不再写入已死 Session、身份保留、重启后自动重新绑定。
- **不保存音量**（无 SQLite / Profile / Snapshot / Preset / 开机恢复 / PID 映射）。

### §3 硬性边界：多 Session 不在本阶段解决

- M3 只处理 **App → 1 个可控 Session** 的情形。
- 一个 App 拥有 **> 1 个活跃 Session** 时：**不聚合、不平均、不猜测、不重构 M2 Registry**；
  UI 明确显示「多 Session（n）· 本阶段不支持控制」，控件置为**真正不可用**（驱动会被拒绝且不写入任何值），
  并以 `multi-session apps` 诊断计数记录。

### 音频边界（本阶段强制）

| 检查项 | 结果 |
|---|---|
| Master（端点）音量 `IAudioEndpointVolume` | **未实现（明确禁止）** |
| 输出设备切换 / 路由 | **未实现** |
| Meter `IAudioMeterInformation` | **未实现（明确禁止）** |
| `IAudioClient` / RenderClient / CaptureClient / Loopback / DSP / VST / Ring Buffer | **未实现** |
| 内核驱动 / SysVAD / APO / IOCTL | **未实现（`archive\` 未改动）** |
| Real Audio Verification | **APPLICABLE 且已实测** —— 通过独立见证程序验证 WEN 的写入真的改变了 Windows Session |

> **V2 修订（2026-10-19，`8e0cbec`）** —— 本表记录的是 M1–M4 当时的边界。V2 加入了**只读**
> `IAudioMeterInformation`（只调用 `GetPeakValue`），用于新的「输出音量平衡」提示：它 QueryInterface
> 自 discovery 已持有的 session control 对象，不开流、不捕获、不写入、不存储读数，也不进入音频路径。
> `S6-STA-002` 因此从「一律禁止」收紧为**更精确**的断言：该接口允许存在，但必须只声明读方法
> （有 `Set` 即判失败）。本表其余各行（`IAudioClient` / Render / Capture / Loopback / 路由 / 驱动）
> **维持原状不变**。

### 本阶段记录的产品级问题（未解决，留待产品决策）

| 编号 | 问题 | 状态 |
|---|---|---|
| Q-1 | **`System Sounds` 在多渲染设备机器上天然是多 Session**（本机实测 3 个），因此按 M3 规则**永远不可控**。这是「不聚合」规则的真实用户可见后果，需要产品层面决定后续如何呈现 / 是否允许按设备拆分。 | **Open — 需产品决策（M4+）** |
| Q-2 | 两个不同 App Identity 可能拥有**相同的显示名**（例如同一程序的两份副本），UI 目前无法区分。身份本身是分离的（可分别控制），仅显示层未区分。 | **Open — 显示层改进（M4+）** |

---

## M4 — Tray + Compact / Full Vertical Mixer

| 项 | 内容 |
|---|---|
| 目标 | 把 WEN 变成一个**安静常驻、Tray 唤起、类似 Windows 音量合成器的小型垂直 Mixer**：只优先展示真正有音频活动的 App，点击即可定位音量，按住即可拖动，X 只隐藏，Tray 才负责退出 |
| 基线提交 | 提交信息 **`M4: establish tray and mixer UI`**（完整 Hash 记录于项目外的 M4 Report） |
| 报告 | `WEN_Audio_Bus_M4_Report.txt`（项目外） |

### 产出

- **常驻外壳**：WEN 启动后**不显示任何窗口**，只在通知区域常驻（`Shell_NotifyIcon`，
  零第三方库）。Tray 左键 → Compact Panel；右键 → `打开 WEN Audio Bus / 打开完整 Mixer / ──── / 退出`。
- **X 只隐藏**（`OnClosing` 拦截 + `Hide()`），只有 Tray → 退出才结束进程；隐藏后音量控制继续有效。
- **单一实例**：命名 Mutex + 激活事件；重复启动只唤起已有实例，
  不会再起第二套 Discovery / Tray / Core Audio 控制器。
- **Compact Panel**（默认 520×300，固定尺寸）：每 App 一个垂直通道，
  顺序严格为 **Icon → Name → Volume % → Vertical Slider → Mute**；
  名称单行省略 + Tooltip 全名；只显示有限的活跃通道（上限 6），超出时提示去完整 Mixer。
- **Full Mixer**（默认 900×640）：同样的通道模板、同样的行对象，只是不限数量。
- **Slider 交互**：点击轨道任意位置立即定位；按住连续拖动；
  **鼠标滚轮不改变音量**（`OnMouseWheel` 有意不调用基类）。
- **窗口位置**：`SetWindowPos` 物理像素定位 + Working Area 钳制，按光标所在显示器选择监视器。
- **App Icon**：`SHGetFileInfo` → `BitmapSource` → `Freeze()`，**仅内存缓存**，取不到时统一回退字形。
- 明确**不**做：多 Session 聚合、输出设备切换、Master Volume、Meter、Snapshot、Gain、任何 Data Plane。

### Mixer Display Eligibility（§7–§9）

「进程存在」与「当前存在有效音频输出」必须区分。本阶段只用 Windows 已经给出的信息
（Session State + Session 生命周期）建立最小判定，**不引入 Meter、不引入 Loopback、不为筛选启动高频轮询**：

| 生命周期 | 是否进入 Mixer |
|---|---|
| `Playing`（至少一个 Active Session） | 总是 |
| `Inactive`（有 Session 但都不 Active） | 仅在最后一次被听到后的 **60 秒**内 |
| `Idle` / `Exited`（无活动 Session） | 从不 |

判定随时间老化，因此挂在**既有的 10 秒 reconcile 节拍**上重新求值（`ReconcilePassed`），
不新增第二个 Timer、不触碰任何音频 API，且只在结论真正改变时通知 UI。

> **诚实记录的局限**：这是"最近被听到"的近似，不是"此刻正在出声"的实时判定。
> 真正的实时有效输出检测需要 Meter 或 Data Plane，**不在 M4 强行实现**，记为后续 Stage（见 `Proposals.md` P-3a）。

### User Interaction Priority（§22）

- 行对象持有 `_userDraggingVolume`：拖动期间忽略模型推来的音量，避免后台刷新把 Thumb 拽回去。
- `MixerViewModel` 持有 `_userInteracting`：拖动期间**暂停通道集合的重排**，
  因为移动一个通道会重新生成它的容器、销毁用户正握着的 Slider。行本身仍按 Key 原地更新，只有顺序等待。
- 手势结束后一次 `Refresh()` 把顺序补回模型顺序。
- `Volume` setter **拒绝非有限值**：几何不可测时返回 NaN 的滑块不得被当成"音量 0"写进 Windows。
- 全部实现只有两个 bool，没有状态机。

### 音频边界（本阶段强制）

| 检查项 | 结果 |
|---|---|
| Master（端点）音量 / 输出设备切换 / 路由 | **未实现** |
| Meter / Loopback / Capture / DSP / EQ / VST / Ring Buffer | **未实现** |
| 虚拟音频驱动 / SysVAD / APO / IOCTL | **未实现（`archive\` 未改动）** |
| Channel Gain 0–200% | **未实现**（记为未来 Data Plane 能力，UI 不显示无实际功能的控件） |
| Real Audio Verification | **APPLICABLE 且已实测** —— 独立见证程序 + 真实鼠标手势验证双向同步 |

---

## M5 — Snapshot + Startup + Panel Interaction

| 项 | 内容 |
|---|---|
| 目标 | 让 WEN「设好，就不用管了」：配置快照 + 自动恢复 + 开机自启 + 安静常驻 + 紧凑面板交互 |
| 产品提交 | **`8051256337c91302f94e89bf5698d9d9c2f5c4b0`**，信息 `M5: implement snapshot and startup workflow`（13 文件 +1585/−28） |
| 文档提交 | **`388791b8752573e008fb3935849849e3b2af422b`**，信息 `docs: add M5 final stage report`（1 文件 +876） |
| 报告 | `docs\stage-reports\M5_Final_Report.md`（16 节 + 附，876 行，**仓库内**） |
| 验收 | **160 PASS / 0 FAIL**（launch 12 / interact 18 / restore 21 / fallback 46 / multi 10 / geometry 6 / startup 17 / cycles 9 / growth 6 / soak 30 分钟 15） |

### 产出

- **JSON Snapshot**：`E:\WEN Audio Bus Data\settings.json`（+ 一份备份），UTF-8 无 BOM，原子写（临时文件 → `File.Replace`），合并写（1.5 s 一次性定时器），关闭时同步有界 flush，更新版本文件**永不覆盖**。
- **恢复**：以 **session instance id** 为键的一次性恢复；App 缺席**不删设置**；多 Session 安全跳过。
- **开机自启**：用户 Startup 文件夹 + `IShellLinkW` 手写 COM；无管理员权限、无注册表、无服务；失败如实上报。
- **安静启动**：登录自启后只驻留托盘，**不弹出任何窗口**。
- **面板交互**：失焦隐藏（120 ms 一次性定时器，无全局鼠标轮询）、点托盘切换、两个进入完整 Mixer 的入口、关闭只隐藏。
- 明确**不**做：Master Volume、输出设备切换、Meter、多 Session 聚合、Gain、任何 Data Plane。

### 已知未验证（M5 报告 §16.1）

多显示器混合 DPI；真实 Windows 登录周期（仅一次观察性证据）；真实可闻音频输出；热插拔；>30 分钟稳定性；跨 Windows 版本兼容性。

---

## M6 — V1 Architecture & Platform Compatibility Audit

| 项 | 内容 |
|---|---|
| 目标 | 在不改代码的前提下审计 M0–M5 架构，确认 V1 最终架构方向，完成 Platform 兼容性设计 |
| 性质 | **只读审计 + 兼容性设计，未修改任何代码** |
| 报告 | `docs\stage-reports\M6_Architecture_Audit.md`（15 节 + 附 A/B，603 行，**仓库内**） |
| 提交 | **`79526d2`**，信息 `docs: add M6 architecture audit report`（1 文件 +603） |
| 基线 | `388791b`（审计前后 Git 工作区均为空） |

### 关键结论

1. **现有架构健康**：单一 COM 互操作层 + 单一写入点；COM 生命周期规范；全库 0 个 `TODO`/`FIXME`/未实现异常。
2. **M7 Master Volume 可行**：`IAudioEndpointVolume` 为官方公开接口，经 `IMMDevice::Activate` 获取（该方法已在互操作层声明）。
3. **App Output Device 最高风险**：Windows **无公开 API**，只能依赖未公开 `IPolicyConfig` / `IAudioPolicyConfigFactory`。
4. **Device Lifecycle**：`IMMNotificationClient` 为官方公开接口；最小必要 = `OnDefaultDeviceChanged` + `OnDeviceStateChanged`。
5. **Platform 判定 `Platform Contract Not Available`**：仅有决策级 1.0 契约，无接口级规范 / SDK / 可运行实现。
6. **发现 4 项宪法 vs 总施工单冲突（C-1～C-4）**，已提交用户裁决（裁决结果见 M6.5）。

---

## M6.5 — 文档与范围基线同步

| 项 | 内容 |
|---|---|
| 目标 | 把 M6 审计结论与用户四项裁决写入文档，消除历史文件冲突 |
| 用户裁决 | **C-1 Meter → `later`（不进入 V1）**；**C-4 App Output Device → `exclude`（不进入 V1）**；**C-2 完整 Device Lifecycle → `defer`**；**C-3 WEN Audio Platform → `integrate`（纳入 V1，但须有正式接口规范与真实实现）** |
| 产出 | 更新 `Product Constitution.md`（新增 §2.1 产品原则、§4.1.1 V1 排除项、§4.3 端点/Session 音量区分、§4.4 设备安全行为、§9 Platform 原则）、`Architecture Baseline.md`（§2.2 类型表、§4 未决点表、§5 红线、新增 §6）、`Proposals.md`（P-1/P-5/P-6 改写，新增 P-7/P-8，Rejected 表 +5）、`README.md`、本文件 |
| 提交 | **`688174c`**，信息 `M6.5: synchronize V1 scope and architecture baseline`（5 文件 +306/−42） |
| 报告 | `docs\stage-reports\M6.5_Documentation_Sync.md`（13 节，**仓库内**） |
| 性质 | **纯文档同步，`src\` 零改动，`archive\` 零改动**；提交后 Git 工作区完全干净 |

---

## M7 — Master Volume（系统主音量 / 静音）

| 项 | 内容 |
|---|---|
| 目标 | 实现**当前默认输出设备**的系统主音量与系统静音：读写、双向同步、设备不可用时安全降级、简单 UI 控件 |
| 前置基线 | `7d0ab1e`（M6.5 报告提交，工作区干净） |
| 产品提交 | **`9da0562`**，信息 `M7: add system master volume control`（13 文件 +1162/−35：9 修改 + 4 新增） |
| 报告 | `docs\stage-reports\M7_Master_Volume.md`（13 节，**仓库内**） |
| 验收 | **BUILD PASS（0 警告 0 错误）**；**全部运行期 / 功能项 = NOT VERIFIED**（环境阻塞，见下） |

### 产出

- **`IAudioEndpointVolume` + `IAudioEndpointVolumeCallback`**（均为**官方公开**接口）加入唯一的 COM 互操作层，18 槽位完整声明。
- **`EndpointVolumeControl`**：端点音量**唯一写入点**，镜像 M3 `SessionVolumeControl` 的设计（`TryRead` / `TrySetVolume` / `TrySetMute` / `Release` / `Clamp01`），复用同一 `WenEventContext`。
- **`MasterVolumeController`**：跟随当前默认端点（`GetDefaultAudioEndpoint(eRender, eConsole)`），经 `IMMDevice::Activate` 取得端点音量，注册官方变更回调，事件 marshal 回 UI 线程，设备不可用时安全降级。**借用** discovery 的 enumerator，不新建第二个。
- **`MasterVolumeViewModel` + `IMixerDragSink`**：主音量行与 App 通道行**是不同类型**；`ClickSlider` 改为按接口查找拖动守卫并支持水平形态。
- **UI**：完整 Mixer 增加**独立的「系统主音量」分区**，与 App 通道视觉分离。
- 版本 `0.5.0 → 0.6.0`。
- 明确**不**做：App 输出设备切换、Meter、Loopback、DSP、完整设备热插拔、切换默认设备、主音量持久化、**新增计时器**。

### 关键决策

1. **端点与 Session 彻底分离**：两套接口、两个写入类型、两个 UI 位置，互不代写（宪法 §4.3）。
2. **双向同步用官方回调，不新增计时器、不做轮询**（施工单禁止「不必要的后台轮询」）。
3. **角色取 `eConsole`** —— 任务栏滑块与音量键作用的正是该角色。
4. **读不到 ≠ 0**：端点读取失败返回「读失败」而非 0，避免把「读不到」变成整机静音。
5. **主音量 UI 放在完整 Mixer，紧凑面板本阶段不加** —— 紧凑面板是 M4/M5 已验证的固定尺寸布局，避免破坏；**作为 M11 的产品决策点上报**。

### ⚠️ 运行期验收未执行（环境阻塞）

- 本机存在登录自启拉起的 **dev 构建 WEN 实例（pid 21860，0.5.0）**，持有 `bin\Release\...\WENAudioBus.exe` 写锁与单实例互斥体。
- 因此**标准构建无法写盘**（MSB3027/MSB3021；C# 编译本身 0 错误），且任何新构建启动即退出。
- **用户裁决：保持不动，只做静态验收。** 故本阶段未结束该进程、未改 `Startup\WEN Audio Bus.lnk`。
- 构建改到项目外 `m7build\` 完成（0 警告 0 错误）。
- **影响**：M8 不受影响；M9 / M11 运行期验收受阻；**M12 / M13 / M14 根本性受阻，V1 在解决前无法封版**。

---

## M8 — V1 范围收口（正式排除 App Output Device）

| 项 | 内容 |
|---|---|
| 目标 | 正式把 App 级输出设备切换排除出 V1，并检查是否有实验性代码 / 未公开接口声明 / 误导性 UI |
| 依据 | 用户裁决 **C-4 = `exclude`**；宪法 §4.1.1 排除表；宪法 §5 红线 |
| 前置基线 | `24812dc`（M7 收尾，工作区干净） |
| 修正提交 | **`d32e665`**，信息 `M8: correct stale session-volume comment`（1 文件 +4/−2） |
| 报告提交 | **`1284988`**，信息 `docs: add M8 stage report`（2 文件 +234/−2） |
| 报告 | `docs\stage-reports\M8_Scope_Closure.md`（13 节，**仓库内**） |
| 结论 | **PASS** —— 代码零残留、零占位、零实验开关；**未新增任何功能代码** |

### 审计结果（五类扫描）

1. **未公开 / 路由接口**：`IPolicyConfig` / `IAudioPolicyConfigFactory` 仅出现在 `CoreAudioInterop.cs` 的「**Deliberately absent**」注释中；`SetDefaultEndpoint` / `SetDefaultAudioEndpoint` 全仓 **0 命中**。
2. **设备选择 UI**：无 `ComboBox` / `ListBox` / `Selector`；唯一含「设备」的 UI 文本是主音量提示「当前默认输出设备」，**描述准确**。
3. **实验性 / 隐藏开关**：`Experimental` / `FeatureFlag` / `#if` / `DefaultOff` **全仓 0 命中**。
4. **设备枚举实际用法**：只有 `EnumAudioEndpoints`（只读枚举）与 `GetDefaultAudioEndpoint`（只读取得）；**全仓无任何设置 / 切换默认设备的调用**。
5. **用户可见文本**：逐条核对，无任何承诺输出设备切换的表述；`BoundaryText` 明确声明「never changes which device is the default, never routes one application to a different device」。

### 处置

- 修正 `SessionVolumeControl.cs` 一处**因 M7 而过时**的注释（原文称 WEN「从不触碰端点音量」且该类型是「唯一写入 Windows 音频之处」）。**仅注释准确性修正，非行为变更。**
- 其余**不新增代码**（符合 M8 施工单要求）。

### 正式范围声明

> **WEN Audio Bus V1 不支持按 App 切换输出设备，也不支持 App 级输出路由。** 该能力保留为 V2+ 历史提案（`Proposals.md` P-5），重新评估前提是出现公开且受支持的接口。**禁止**在 M9–M14 中以任何形式偷偷纳入。

---

## M9 — 设备相关安全行为（最小必要）

| 项 | 内容 |
|---|---|
| 目标 | 为**默认输出设备变化**、**设备暂时不可用**、**COM 对象失效**提供 V1 最低安全行为 |
| 依据 | 宪法 **§4.4 设备安全行为**（四项保证 + 四项禁止）；用户 2026-10-12 约束**第二条**（先静态审查，只有**明确且属 V1 最低安全要求**的缺口才允许修改） |
| 前置基线 | `b44b3a6`（M8 报告哈希回填，工作区干净） |
| 代码提交 | **`d04a2b4`**，信息 `M9: follow the default output device`（5 文件 +542/−64） |
| 报告提交 | **`d55ee96`**，信息 `docs: add M9 stage report`（3 文件 +350/−9） |
| 哈希回填 | **`be73652`**，信息 `docs: record M9 commit hashes`（2 文件 +6/−5） |
| 报告 | `docs\stage-reports\M9_Device_Safety.md`（13 节，**仓库内**） |
| 结论 | **BUILD PASS + STATIC REVIEW PASS**；**运行期 NOT VERIFIED** |

### 静态审查 → 缺口判定

先审查、后修改（用户约束第二条要求的顺序）：

| # | 宪法 §4.4 保证 | M7 实现情况 | 判定 |
|---|---|---|---|
| 1 | 检查当前默认输出设备是否仍然有效 | 仅 `Start()` 时取一次，此后无检查 | **缺口** |
| 2 | 默认设备变化时按最小必要逻辑刷新 Master Volume 控件 | `GetDefaultAudioEndpoint` 全仓**仅 1 处调用**，此后永久绑定旧端点 | **缺口** |
| 3 | 设备不可用时安全降级 | 启动期有 `catch`；**运行期写入失败被静默吞掉**（滑块仍显示旧值） | **缺口** |
| 4 | 恢复后重取对象并清理失效 COM 与订阅 | **无重取路径**；失效对象仅在整体 `Dispose` 时释放 | **缺口** |

**判定：存在明确缺口，且四项全部直接对应 V1 最低安全要求（§4.4 明文列举）**，故授权条件成立，允许修改。

### 实现要点

- **新增 COM 面仅 1 个官方公开接口**：`IMMNotificationClient`（`7991EEC9-7E89-4D85-8390-6C703CEC60C0`）。5 槽位中**仅 3 个有实现**（`OnDefaultDeviceChanged` / `OnDeviceStateChanged` / `OnDeviceRemoved`），`OnDeviceAdded` 与 `OnPropertyValueChanged` 为**刻意空实现**。
- `IMMDeviceEnumerator.RegisterEndpointNotificationCallback` / `UnregisterEndpointNotificationCallback` 由 `IntPtr` **占位**改为**真实接口**（M7 及以前从未被调用）。
- 新增 `ERole` 枚举（`eConsole = 0`）与 `PropertyKey` 结构（仅为 vtable 形状）。
- `OnDefaultDeviceChanged` **仅在 `flow == eRender && role == eConsole`** 时生效 —— 即任务栏滑块与媒体键所作用的角色。
- **默认设备变更 / 被跟随设备消失 → 重取端点控件**；**同设备则保留既有控件与订阅**（只重读），不同设备才重建。
- **写入失败即降级**：标记不可用（UI 显示 `--`）+ 释放失效对象 + **重取一次**；不再静默失败。
- **不持有 `IMMDevice`**：设备代理仅用于 `Activate`，用完即放。理由见报告 §6.2（CLR 对同一 COM 身份复用同一 RCW，长期持有会使引用计数无法归属）。
- **新增 0 个计时器**：全仓仍为 3 个（`App` / `AudioSessionDiscovery` / `SettingsStore`）。
- 版本 `0.6.0` → **`0.7.0`**；阶段 `M7 - Master Volume` → **`M9 - Device Safety`**。

### 明确未做（§4.4 禁止项）

完整热插拔框架、设备列表管理器、独立设备切换 UI、设备属性管理 —— **均未引入**。`MixerWindow.xaml` 零改动。**完整 Device Lifecycle 仍按用户裁决 C-2 延后。**

### 验证分级

**BUILD PASS**（独立目录 `m9build\` 构建，0 警告 0 错误）+ **STATIC REVIEW PASS**。**RUNTIME / FUNCTIONAL / REAL AUDIO 全部 NOT VERIFIED**（环境阻塞：PID 21860 持有 exe 写锁，用户约束第一条要求保持不动）。**本阶段不得被读作「设备安全行为已通过功能验收」。**

### 自审中修复的两处缺陷（未进入提交）

1. **RCW 双重释放**：同设备分支内释放后又由 `finally` 再次释放 → 已改为交由 `finally` 统一释放。
2. **RCW 别名**：沿用 M7 的长期持有 `IMMDevice` 写法，在重解析路径下与新代理指向同一 RCW → 已改为不持有设备代理。

---

## M10 — WEN Audio Platform 集成（前置核查）

| 项 | 内容 |
|---|---|
| 目标 | 核查 Platform 是否已具备开展真实集成的**正式接口规范 / SDK / 可运行服务 / 真实通信条件** |
| 依据 | 宪法 §9.1–§9.5；用户 2026-10-12 约束**第三条**（不得发明协议、不得改 Platform、缺接口或环境则标 BLOCKED、不得以 Mock/内部 Adapter 冒充集成） |
| 前置基线 | `cb5b008`（M9 收尾，工作区干净） |
| 代码提交 | **无**（本阶段不产生 Audio Bus 代码改动） |
| 文档提交 | **`c8f93de`**，信息 `docs: add M10 platform integration review`（3 文件 +525/−7） |
| 报告 | `docs\stage-reports\M10_Platform_Integration_Review.md`（13 节，**仓库内**） |
| 结论 | **BLOCKED** —— `Integration Point Not Defined` + `Runtime Environment Unavailable` |

### 核查结果（四项）

| # | 核查项 | 结果 | 证据 |
|---|---|---|---|
| Q1 | 正式接口规范 | ✅ **已具备** | `docs/Spec/` 7 份（api-reference / data-model / event-protocol / task-protocol / error-codes / state-machines / schema）+ `docs/ADR/` 10 份 + `handoff/` 3 份 |
| Q2 | SDK 与可运行服务 | ✅ **已具备** | `src/WEN.Audio.SDK/`（`PlatformClient`/`PipeTransport`）；`WEN.Audio.Platform.Host.exe`（已构建）；8 源码工程 + 9 测试工程 + 5 工具 |
| Q3 | 真实通信条件 | ❌ **本机不可用** | 见下 |
| Q4 | Audio Bus 集成点 | ❌ **不存在** | 见下 |

### Q3 实测（三条独立证据）

1. 新 Host 启动即退出：`[Host] Another instance is already running. Exiting.`
2. 官方参考客户端 `tools\ThirdPartyClient --search=door` → `System.IO.IOException: Pipe is broken.`（栈顶为官方 `WEN.Audio.SDK.PipeTransport.SendAsync`）
3. 自建单行 JSON-RPC 客户端：管道**可连接**（对照实验证明探测有效），但 25 秒**零响应**

**根因（内核级确认）**：`GetNamedPipeServerProcessId` → 管道服务端为 `WEN-Audio-Platform\tests\Integration\bin\Debug\net10.0-windows\testhost.exe`；`CreateMutexW("Local\WEN.Audio.Platform.Host")` → `ERROR_ALREADY_EXISTS`。即 **Platform 自身遗留的挂起集成测试进程占用了单实例互斥体与管道**（该目录下存在 `testhost_*.dmp` 挂起转储）。核查期间其 PID 变化（7616 → 27436），说明相关测试活动仍在反复启动 Host。

**未采取任何处置**：该进程非本项目产物，用户约束第一条只保护 PID 21860，**未授权结束其他进程** → 如实报告，不擅自处理。

### Q4 判定（决定性）

| 契约维度 | 数量 | 是否含 Audio Bus |
|---|---|---|
| `ApplicationKind` | 7 | ❌（SoundCleaner/SoundLibrary/Daw/Plugin/VideoEditor/ThirdParty/Tool） |
| `Capability` | 15 | ❌（全部面向文件资产） |
| 协议方法 | 26 | ❌（连接 5 / 资产 10 / 事件 2 / 任务 8 / 操作 1） |
| `EventType` | 19 | ❌（全部面向资产/目录/库/操作/任务） |

全仓检索 `AudioBus` / `Audio Bus` / `WENAudioBus` / `Mixer` / `音量` = **0 命中**；`Volume` 的命中语义为**存储卷**（`LocationState.OfflineVolume`）。`README.md` 的首批与规划接入方清单中**无 WEN Audio Bus**。

> **Platform 1.0 的契约域 = 音频资产（文件）；Audio Bus 的域 = 运行中的应用及其音量。二者正交（宪法 §9.2）。契约中 Audio Bus 不是当事人。**

### 与 M6 结论的差异（必须讲清）

M6 判定 `Platform Contract Not Available`（无接口级规范 / SDK / 可运行实现）。M10 实测：**这两个前置条件现已满足**，但集成仍无法开展 —— 原因从「Platform 没准备好」变为「**Platform 1.0 没有给 Audio Bus 留位置**」。**属产品方向问题，须用户裁定。**

### 本阶段未做的事（约束合规）

未发明任何协议 / 方法 / 字段 / 事件；未修改 Platform 项目（**零写入**）；未创建任何 `Core\Platform\` 适配层或 Mock 客户端；未结束任何进程（含 pid 21860 与占用 Platform 资源的 `testhost.exe`）。探针数据目录位于 `E:\Temp\`，退出前已删除。

### 顺带发现（仅记录，不修改）

`docs/Spec/api-reference.md` 任务域标题标「（7）」但表格实为 **8** 行；全文方法总数为 **26**，与同文件「25 API」及分节标题之和（25）不一致。`README.md` 亦同时出现「25 API」与「26 个协议方法」。

---

## M11 — Snapshot / Startup / UI 整合（审查 + 决策建议）

| 项 | 内容 |
|---|---|
| 目标 | 审查 M5 Snapshot 与 M7 Master Volume 的关系，回答四个指定问题并给出决策建议 |
| 依据 | 宪法 §2.1 / §4.3 / §4.1.1 / §6；用户 2026-10-12 约束**第四条**（恢复规则不明确 → 先出决策建议、**暂停实现**、不得自行假设） |
| 前置基线 | `c8f93de`（M10 收尾，工作区干净） |
| 代码提交 | **无**（约束第四条要求暂停实现） |
| 文档提交 | **`48db94a`**，信息 `docs: add M11 snapshot and master volume review`（3 文件 +351/−5） |
| 报告 | `docs\stage-reports\M11_Snapshot_Master_Volume_Review.md`（13 节，**仓库内**） |
| 结论 | **STATIC REVIEW PASS**；建议 **Master Volume 不进入 V1 Snapshot**；**恢复规则不明确 → 实现暂停** |

### 审查结果：M5 Snapshot 与 M7 Master Volume **零耦合**

| 检查项 | 结果 |
|---|---|
| `Core\Settings\` 中出现 `Master` / `Endpoint` / `_master` | **0 命中** |
| `WenSettings` 持久化字段 | `Version` / `StartupEnabled` / `LastUiMode` / `FullWindow` / `SavedUtc` / `Apps[]`（`Key`=**M2 稳定 App Key** / `Name` / `Volume` / `Mute`） |
| `SnapshotRestore` 写入委托 | `MixerViewModel.TrySetVolume` → `_discovery.TrySetSessionVolume`（**严格 Session 级**） |

**M7/M9 未把任何端点（设备）概念带进设置层。**

### 核心发现：两种"恢复"缺少同一个前提

| | M5 Session 恢复 | 假想的主音量恢复 |
|---|---|---|
| 身份键 | M2 稳定 App Key | **不存在** |
| **"一次性"触发器** | **有**：`_restoredSessions` 以 **session instance id** 为键；应用重启 = 全新 session = 该恢复的时刻 | **没有**：端点无 session instance 对应物，**不存在**"设备全新开始"的事件 |
| 用户优先 | 首次写入后**永不重申** | **无法保证** |

> `SnapshotRestore` 的注释明确："**'Once' is what keeps WEN from fighting the user.**" 主音量缺少这个锚点 —— 这是 Q4 风险的根源。

### 四个问题的回答

| # | 问题 | 结论 |
|---|---|---|
| Q1 | 是否应进入 Snapshot | **建议不进入**。理由：① 无可用身份键（App Key ≠ 设备 id）；② 无"一次性"触发器；③ 宪法 §4.3 要求端点/Session 分离 |
| Q2 | 存系统主音量还是设备音量 | **两者都不可安全保存**。存标量 → 设备一变就作用到错误设备；存设备音量 → 需新身份域（device id）+ schema 变更 |
| Q3 | 默认设备变化后如何恢复 | **规则不明确**。R1 启动无条件恢复=不安全；R2 同设备再默认=判据未定义；R3 永不恢复=等价于不进入 |
| Q4 | 是否覆盖用户刚改的音量 | **会**。可用触发点只有"应用启动"与"默认设备变更"（M9 新增路径），两者都不是"设备全新开始"的语义 |

### 待决问题 Q5：紧凑面板是否加主音量入口

**建议不加**（M7 §5.6 遗留决策点）。理由：紧凑面板职责是「看到正在发声的 App → 调音量」；尺寸固定 520×300 且 `NoResize`；整机音量已有 Windows 托盘图标与媒体键。若加入，最小方案为一条横向主音量条（复用 M7 样式，不新增 COM 面）。**本阶段不实现。**

### 决策请求（D-1…D-5）

| # | 建议 |
|---|---|
| D-1 | Master Volume **不进入** V1 Snapshot |
| D-2 | 若进入，只能是 **per-device**（需新身份域） |
| D-3 | 恢复规则：**R3（永不恢复）= 等价于不进入** |
| D-4 | 知情：任何恢复都会覆盖用户刚改的音量 |
| D-5 | 紧凑面板**不加**主音量入口 |

> D-1 与 D-3 高度耦合：选「不进入」自动解决 D-2/D-3/D-4。**建议先裁定 D-1。**

### 未得出结论的核查（如实记录）

尝试用只读注册表核实「Windows 自身是否已按端点持久化音量」→ **未能定位到音量电平**（`{9855c4cd-...}` 属性解码为 `41 00 00 00 01 ...`，非电平值；端点键下无 0–100 / 0.0–1.0 候选）。**该点标记 NOT VERIFIED，不作为论据。**

### 本阶段未做的事

**零代码改动**（约束第四条：暂停实现）；未改 schema / 未新增持久化字段 / 未改 UI / 未新增计时器；未自行选定任何恢复规则。注册表仅只读。

---


## 阶段路线图（M11 修订）

| 阶段 | 名称 | 状态 |
|---|---|---|
| M0 | Git Baseline | **DONE** |
| M1 | Product Skeleton / Architecture Baseline | **DONE** |
| M2 | App Discovery（只读音频会话发现） | **DONE** |
| M3 | App Volume & Mute（按 App 音量 / 静音） | **DONE** |
| M4 | Tray + Compact / Full Vertical Mixer | **DONE** |
| M5 | Snapshot + Startup + Panel Interaction | **DONE** |
| M6 | V1 Architecture & Platform Compatibility Audit | **DONE** |
| M6.5 | 文档与范围基线同步 | **DONE** |
| M7 | Master Volume（系统主音量 / 静音） | **DONE**（BUILD PASS；**运行期 NOT VERIFIED**） |
| M8 | V1 范围收口（正式排除 App Output Device） | **DONE** |
| M9 | 设备相关安全行为（最小必要，非完整生命周期） | **DONE**（BUILD PASS + STATIC REVIEW PASS；**运行期 NOT VERIFIED**） |
| M10 | WEN Audio Platform 集成（前置核查） | **BLOCKED**（`Integration Point Not Defined` + `Runtime Environment Unavailable`） |
| M11 | Snapshot / Startup / UI 整合 | **DONE**（STATIC REVIEW PASS；建议主音量不进 Snapshot；**实现已按约束暂停**） |
| M12 | V1 全面回归测试 | 计划中 |
| M13 | V1 发布准备 | 计划中 |
| M14 | V1 最终验收与封版 | 计划中 |

### V1 范围（按 M6.5 裁决确定）

**在范围内**：App 发现 / 名称 / 图标、Per-App Volume、Per-App Mute、**Master Volume**、Tray、Compact / Full Panel、Snapshot、基本的设备安全行为、WEN Audio Platform 接入边界。

> **Platform 接入边界项的状态（M10 核查后）**：边界**已定义**（宪法 §9 / 架构基线 §6），但 **Platform 1.0 契约中不存在 Audio Bus 的集成点**，故该项**当前无可实施内容**，标记 **BLOCKED**，**不产生 V1 功能**。宪法 §9.3 明确 Audio Bus 不得依赖 Platform 才能启动，因此**不构成 V1 封版的额外阻塞**。是否接入须由用户裁定（见 M10 报告 §13.1）。

**明确不在 V1 范围**：输出设备选择 / App 级输出路由（V2+）、Meter（V2）、完整设备热插拔（V2+）、Channel Gain > 100%、多 Session 聚合、Data Plane 全部内容、虚拟声卡、驱动。

> **路线图变更说明（历史）**：Stage 0 当时建议 `M3 Tray+Panel → M4 Per-App Volume/Mute`；
> 实际按施工单调整为 **M3 = App Volume & Mute**、Tray+Panel 顺延 M4。
> 早期文件曾把 **M5 记为 Output Routing、M6 记为 Snapshot/Hotplug**；实际施工为
> **M5 = Snapshot + Startup**、**M6 = Architecture Audit**，本表已按实际修订。

---

## V2 阶段记录（自 2026-10-16 起）

> 宪法依据：`docs/Product Constitution V2 Amendment.md`（**A-V2-1，RATIFIED，2026-10-15**）。
> 施工视图与 WBS：`E:/V2Lab/deliverables/09-Stage施工路线.md`；验收标准：同目录 `10-Stage交付物与验收标准.md`。
> V1 的 M0–M14 记录保持不变；下表是 V2 的独立追加。

| 阶段 | 名称 | 状态 |
|---|---|---|
| V2-0 | 施工前审计 + 技术原型验证（13 原型） | **DONE**（11 份交付物；接管死结由 E-R1 绕开） |
| V2-1 | 虚拟设备接入 | **待命**（机制已实测打通；待 VB-CABLE 实际安装或零安装降级确认） |
| **V2-2** | **DSP 引擎核心** | **DONE**（BUILD PASS + 23/23 用例 PASS；**未接入音频路径**；真实设备项 NOT VERIFIED） |
| **V2-3** | **VST3 插件宿主（含独立进程隔离）** | **DONE**（BUILD PASS + 27/27 用例 PASS，含真实插件**跨进程**端到端音频与**杀死插件进程后的遏制实测**） |
| **V2-4** | **插件链与延迟补偿** | **DONE**（BUILD PASS + 23/23 用例 PASS；**E-L01..E-L05 全部复现**；六类延迟模型、手动覆盖、§13.1.5 全触发重评估） |
| **V2-5** | **多轨与 Master Bus** | **DONE**（BUILD PASS + 22/22 用例 PASS；F-M01..F-M06 + A-5.7 实测；**64 轨 99.8x 实时**；Master「先和后」由非线性阶段证明） |
| **V2-6** | **Snapshot 扩展** | **DONE**（BUILD PASS + 16/16 用例 PASS；V1 文件无损迁移、1 MiB 截断、16 MiB 拆分侧车、逐插件降级） |
| **V2-7** | **UI 集成** | **DONE**（BUILD PASS + 21/21 用例 PASS / 1 BLOCKED；编辑到达引擎、旁路保留实例、无编辑器插件有参数 UI、真实插件开窗 3 次无崩溃、重启不丢链） |
| V2-8 | 安装包与发布系统 | **DONE**（2.0.0 发布包；端到端 18/18；全量 288 例 → 285 PASS / 0 FAIL / 3 BLOCKED） |

**V2 新增代码落点**（V1 冻结面之外）：`Core\Dsp\`、`Core\Plugins\`、`Core\Routing\`、`PluginHost\`。
**冻结面（V2 不得修改）**：`Core\Audio\`、`Integration\`、`Platform\`、`archive\`。

### V2-2 记录（2026-10-16）

- 新增 `src\WenAudioBus\Core\Dsp\`（7 文件）与 `tools\WenBusVerify\V2DspChecks.cs`（23 用例）。
- 报告：`docs\stage-reports\V2-2_DSP_Engine_Stage_Report.md`。
- ★ 关键更正：V2-0 原型的状态命名（`Idle/Ready/Running/Sleeping/Faulted`）**被宪法修订案 §11.1 取代**为
  `Disabled/Ready/Active/Tail/Standby`；原型「休眠后仍逐块执行处理链」「静音计时硬编码 48 kHz」
  「帧数隐式除以 2」三处缺陷一并修正。**测试全绿不等于合规**，本轮据此发生过一次整体返工。
- 未验证项：真实设备运行、真实插件尾音/延迟联动、多轨开销、非托管崩溃隔离、时钟与重采样（U-1..U-7，见报告 §6）。

### V2-3 记录（2026-10-16，进程内宿主层）

- 新增 `src\WenAudioBus\Core\Plugins\`（10 文件）与 `src\WenAudioBus\PluginHost\`（2 文件，插件 GUI 承载），
  以及 `tools\WenBusVerify\V23PluginChecks.cs`（19 用例）。报告：`docs\stage-reports\V2-3_VST3_Host_Stage_Report.md`。
- ★ **本阶段最重要的发现是一个真实产品缺陷**：首次以**真实 VST3 插件**跑端到端音频时，`process()` 返回 S_OK、
  引擎 Active，但输出**全程静音**。根因是 `Vst3ProcessorInstance.Process` 把托管数据发布给插件后
  **从未把插件写回的原生缓冲读回** —— 音频处理完被丢弃。同一处还有次生缺陷：每块开始前预发布零值输出，
  会覆盖上一块的插件输出（对跨块累加型插件破坏性）。两处一并修复。
  **修复后 1292 个样本逐样本比对最大误差 0.00E+000**，且插件声明的 128 样本延迟在音频中可见（首 129 个零样本）。
  教训：**结构性命中（实例/参数/状态全对）不能替代真实音频验证**。
- 同时修正了一个**测试缺陷**：`FakeTailStage` 在引擎 `Active` 期就被逐块调用，导致 20 块尾音在静音窗内被消耗殆尽，
  使 MOD-001 假失败。改为「仅在输入停止后开始振铃」的真实混响语义后通过。**该现象本身是真实行为**：
  静音确认窗（200 ms）会消耗插件尾音时间，已如实记入证据文件。
- 未验证项：第三方商业插件加载、**独立进程隔离**、插件 GUI 真实交互、长期泄漏、扫描超时（U-8..U-13，见报告 §6）。
  其中**独立进程隔离为用户第三节 ③ 的明确要求**，且 V2-0 实测 18% 的插件会崩溃宿主，为必需项，列为 V2-3 剩余工作单元。

#### V2-3 记录（续）：独立进程隔离（2026-10-16，同一阶段完成）

- 新增 `src\WenAudioBus\Core\Plugins\Bridge\`（7 文件）与 `src\WenAudioBus\PluginHost\BridgeEditorSurface.cs`、
  `src\WenAudioBus\PluginHostRole.cs`，以及 `tools\WenBusVerify\V23BridgeChecks.cs`（8 用例）。V2-3 合计 **27 用例**。
- ★ **架构决策**：桥接进程 = **同一个可执行体的第二个进程**（`WENAudioBus.exe --plugin-host-bridge <name>`），
  **不新增第二个工程** —— 隔离来自独立进程，不是独立工程，因此 V1「单工程、零包引用」不变量得以保持。
  角色判定置于 `App.OnStartup` 最前面，早于单实例互斥体与托盘。
- ★ **实测遏制**（`V2-3-BRG-006`）：在引擎 Active 时杀死插件进程 —— 交换在 **508 ms** 内失败（界限 500 ms）、
  故障数 **1**、引擎**仍为 Active**、故障阶段被命名、链上后续阶段调用数 3 → 3 → **4**（恢复运行）。
  崩溃后新桥接可重新托管同一插件（rms 两次均为 0.287904）。
- 跨进程真实音频（`BRG-004`）：6 块、**5504 样本比对最大误差 2.98E-008**、首 129 帧零样本 vs 声明延迟 128。
- ★ **发现并修复缺陷二**：参数**标题**未跨进程传递（`title=""` vs 进程内 `"Gain"`）—— 客户端在成功时读了消息字段
  而非响应负载。已修复并加断言防止静默退化。另有一次**测试缺陷**（把交错缓冲当平面布局比对）伪装成产品缺陷，已记录。
- ★ **对 V2-2 引擎的尾音缺陷修正**：原实现按「剩余尾音块数」判断是否进入 `Tail`，而阶段在响音段落中每块都被调用，
  计数在音乐播放期间即被耗尽 ⇒ 混响尾音在音乐停止瞬间被切断（违反 §11.3.7 与「尾音未完不得释放」）。
  修正为按**声明值**判断并在进入 `Tail` 时重新装填（`IDspStage.TailBlocksDeclared` + `BeginTail()`）。
  `MOD-001` 现断言尾音完整持续 40 块（修正前 21 块）。
- ★ **对两处 V1 静态用例做精确收窄**（保持强度，非放宽）：`S1-STA-004` 允许 `Core/Plugins/Bridge/` 作为第二个传输位置，
  并新增 `BRG-001` 断言该目录无 Platform 类型 / 无 socket / 无管道；`S1-STA-005` 由「恰好 1 个 `new Thread`」改为
  「恰好 2 个，其一必须在 `Integration/`，其一必须在 `Core/Plugins/Bridge/`」。两者仍全绿。
- 未验证项：第三方商业插件、插件 GUI 真实交互、长期泄漏、**跨进程延迟抖动分布**、**子进程挂起**（非崩溃）的遏制
  （U-8 / U-10 / U-11 / U-14 / U-15，见报告 §6）。

### V2-4 记录（2026-10-16，插件链与延迟补偿）

- 新增 `src\WenAudioBus\Core\Dsp\`（7 文件：六类延迟模型 / 预算 / 规划 / 补偿缓冲 / 链 / 链变更 / 可旁路接口）
  与 `tools\WenBusVerify\V24LatencyChecks.cs`（**23 用例**：6 Static + 17 Model）。
  报告：`docs\stage-reports\V2-4_Plugin_Chain_Latency_Stage_Report.md`。提交 `b95fca8`。
- **全量验证：218 例 → 216 PASS / 0 FAIL / 2 BLOCKED**（2 项为 V1 既有安全项 `S3-RUN-003` / `S4-RUN-004`，正确未执行）。
  V1 全部用例、V2-2 全部 23 例、V2-3 全部 27 例在本轮**全部 PASS**。
- ★ **本阶段最重要的发现是一个真实产品缺陷**（由 `V2-4-LAT-011` 抓到，非听感发现）：
  `DspEngine.RefreshChain()` 只重跑 `BuildOrDisable`，重新评估的是引擎**当前持有**的数组；而 `PluginChain`
  的插入/移除/重排改的是**链的**数组 —— 两者之间没有任何东西把它们重新连起来。
  后果：用户新加插件后引擎**继续处理上一个链**，插件永远不会被听到，而**音频不给任何提示**（无报错、无静音、无失真）。
  修复：链跟踪**结构性修订号**，`RefreshEngine` 自行判断「重新挂载」还是「原地重准备」。
  教训：**必须同时断言「链的总数」与「引擎的总数」**，只断言链无法暴露此类缺陷。
- **E-L 系列全部复现**：E-L01（四轨 `{0,64,1024,997}` → 目标 1024、补偿 `{1024,960,0,27}`、求和后**单帧**幅度 **4.0**）；
  E-L02 对照（不补偿时能量落在 `[0,64,997,1024]`，**证明 E-L01 有区分度**）；E-L03（`128+256+64=448`，链/引擎/音频三者一致）；
  E-L04（`0/1/512/513/2000` 帧全部精确，含跨块与跨分块边界）；E-L05（`1024@48k = 21.3333 ms → 941/2048/4096 @44.1/96/192k`）。
- **六类延迟（§13.1.6）按类记账**，并实现 §13.1.7 的核心区分：**类别 1、2 是唯一在轨之间不同的两类**，
  因此 `RelativeAlignmentIsKnown` 只看这两类；只有系统四类时**不能**声称对齐，只有轨道两类时可以而系统数字仍不完整。
  未记账的类**默认未知而非已知的零**（§13.2 在默认值层面成立）。
- **手动覆盖用毫秒而非帧**（F-5）：时长在采样率变化下不变，帧数会变。E-L05 的往返因此从「需要小心」变成「不可能错」。
  同时暴露并修正了一处潜伏缺陷：`Vst3PluginStage.Prepare` / `RemoteVst3PluginStage.Prepare` 原先**未调用
  `base.Prepare(format)`**，使 `Format` 停留在默认 48 kHz，毫秒制覆盖在任何非 48 kHz 设备上都会被解析成错误的帧数。
- ★ **一处契约收紧**（需用户知悉）：`DspStage.LatencySamples` 由 `public virtual` 改为**非虚**，
  插件自身报告移到 `protected virtual int ReportedLatencySamples`；`IDspStage` 接口未改动。
  理由：手动覆盖必须**无法被绕过** —— 若 `LatencySamples` 仍可被覆写，任何阶段都能悄悄忽略宿主的修正，且代码里看不见。
  连带三处跟随改名（`Vst3PluginStage` / `RemoteVst3PluginStage` / `V2DspChecks.LatencyProbeStage`）。
  **`V2-2-DSP-020` 的断言、期望值、通过条件一字未改**，改的只是跟随被改名的成员；该用例仍报
  `0 + 64 + 1024 = 1088`，与 V2-2 报告原始数据逐字一致。**这不是「修改断言以制造 PASS」。**
- ★ **一处所有权显式化**（需用户知悉）：新增 `DspEngine.Borrow`；`Configure` 语义不变（拥有并处置旧集合）。
  理由：链编辑的目的是**保住**插件实例，重新挂载时若处置旧集合，销毁的正是这次编辑想保住的东西。
  证据 `V2-4-LAT-017`：`Configure` 两次 → 第一个被处置 1 次；`Borrow` 两次 + `Unload` → 一个都没被处置。
- 实测数据：补偿器 60 s / 5625 块托管堆增量 **0 B**（§14.1）；补偿环长度 = 延迟长度，延迟 0 时 **0 缓冲**且逐位透传（§13.1.10）；
  链中间阶段故障后状态仍在五态内、幸存阶段合计 320 帧、两轨仍同落一帧（§10.1.8 / §14.2.6）；
  补偿器自身报告 **0 延迟**，连续两次规划**什么都不变**（防止规划追自己的尾巴）。
- 未验证项：MOTU 上 3 插件串联听感（U-18）、跨进程延迟抖动下的补偿（U-19）、多轨开销（U-20，属 V2-5）、
  类别 3–6 的实测数值（U-21，宿主尚不存在）、手动覆盖的 UI（U-22，属 V2-7）、链变化后自动重规划（U-23，属 V2-5）。

### V2-5 记录（2026-10-17，多轨与 Master Bus）

- 新增 `Core\Dsp\DspTrack.cs`（每轨 = 自己的链 + 自己的补偿 + 自己的引擎）、`Core\Dsp\MixGraph.cs`
  （轨集合 → 求和 → Master）、`tools\WenBusVerify\V25MixChecks.cs`（**22 用例**：4 Static + 18 Model）；
  改 `Core\Dsp\PluginChain.cs`（`PostStage` / `PluginLatencySource` / `RefreshEngine` 第三分支）。
  报告：`docs\stage-reports\V2-5_Multitrack_Master_Stage_Report.md`。
- **全量验证：240 例 → 238 PASS / 0 FAIL / 2 BLOCKED**（85 Static / 98 Model / 57 Runtime）。
  2 项 BLOCKED 仍是 V1 既有安全项 `S3-RUN-003` / `S4-RUN-004`。V1 与 V2-2/V2-3/V2-4 全部用例 PASS，**无一例期望值被改动**。
- ★ **本阶段最重要的发现是一个真实产品缺陷**（与 V2-4 `LAT-011` 同类，在**混音层**复现）：
  `MixGraph.Replan()` 只在**补偿值变化**时才刷新轨道引擎，而零延迟插件（增益、滤波、绝大多数效果器）
  不改变补偿值 ⇒ `SetCompensation` 提前返回 ⇒ 引擎继续持有旧数组 ⇒ **插件在链里、在界面上、在延迟统计里，就是不在音频里**。
  修复两处：① `PluginChain.RefreshEngine` 增加**第三分支**「什么都没变 → 什么都不做」（否则无条件刷新会周期性清空所有延迟线，比原缺陷更糟）；
  ② `DspTrack.SetCompensation` 去掉提前返回，**总是**刷新。守门用例 `V2-5-MIX-008`：1.0 → 0.5，且目标未变（否则没复现该条件）。
- ★ **两处用例预期错误**（首跑 2 FAIL，复核为**用例写错、产品正确**，如实记录）：
  `MIX-007` 在延迟线尚未填满（前 300 帧输出静音）时就取和 ⇒ 加 8 块预热；`MIX-015` 假设故障轨会持续静音，
  实际 `IsolateFault` 把阶段**移出**后该轨**透传**（混音器不得意外静音用户）⇒ 改为断言「1.0 → 2.0、故障 1→1」。
  两处都是把断言改成与实际语义一致，不是放宽；`MIX-015` 的修改反而加强。
- **F-M03 的证明方式**：线性 Master 下 `Σf(xᵢ) = f(Σxᵢ)`，顺序**不可观测**；因此用平方阶段，两轨 2 与 3 →
  求和后平方 = **25**，逐轨平方再和会得 13。旁路对照 = 5，证明 Master 确实起了作用。
- 实测数据：求和偏差 **3.166E-008**；E-L01 在混音层复现（补偿 `{1024,960,0,27}`、单帧幅度 **4.0**）且有 E-L02 对照；
  块长 64→1920 实时倍率 **730x/769x/806x/825x/840x/771x**；**64 轨 99.8x**（5 s 音频 50 ms，3.26 ns/轨帧）；
  8→64 轨每轨成本 **1.08x**（限 1.6x）；空链 8 轨与 64 轨均 **2 块缓冲**；60 s / 5625 块分配 **0 B**；
  补偿上界 9600 帧，12000 帧需求被报告为「不精确」并说明原因（§13.1.9）；21.3333 ms = 1024@48k / **941**@44.1k。
- ★ **两处需要用户知悉的设计取舍**：① `MasterLatencyFrames` **不计入**对齐目标（它推迟每一条轨同样的量，
  算进去等于把绝对延迟翻倍），`MIX-006` 断言追加 Master 插件后每条轨补偿值一个都不变；
  ② 对齐目标**遍历含静音轨在内的全部轨**，否则按 Mute 会让整个混音的时间轴位移，而这两件事没有可见联系。
- 未验证项：真实 VST3 插件链下的 64 轨开销（U-20）、MOTU 上 64 轨听感（U-24）、1→64 轨渐变过程是否断音（U-25）、
  轨级 Mute/Solo 的 UI 语义（U-26）、类别 3–6 实测数值（U-21）。
  **F-10 决策（V2.0 是否含多轨）仍待用户拍板**；本轮按「包含」实现，若最终不含可整体回滚（报告 §7）。

### V2-6 记录（2026-10-17，Snapshot 扩展）

- 新增 `Core\Settings\PluginSnapshot.cs`（链/槽位模型 + 五项上限 + 清洗器）、`Core\Settings\PluginStateBlob.cs`
  （侧车 `pluginstate.bin`）、`Core\Plugins\PluginSnapshotService.cs`（捕获/施加 + 逐插件降级）、
  `Core\Dsp\IPluginStateStage.cs`（插件状态窄接口）、`tools\WenBusVerify\V26SnapshotChecks.cs`（**16 用例**：4 Static + 12 Model）。
  报告：`docs\stage-reports\V2-6_Snapshot_Stage_Report.md`。
- **全量验证：256 例 → 254 PASS / 0 FAIL / 2 BLOCKED**（89 Static / 110 Model / 57 Runtime）。
  2 项 BLOCKED 仍是 V1 既有安全项 `S3-RUN-003` / `S4-RUN-004`。V1 与 V2-2..V2-5 全部用例 PASS，**无一例期望值被改动**。
- `SettingsVersion` **1 → 2**。迁移 = **重新保存**，不是重写值：V1 文件没有 `Chains` 字段，读入即为空列表，
  `Apps` 每一项原样保留，只在内存里把版本置 2 并标记「需回写」。`SNAP-001` 逐项比对 `StartupEnabled` /
  `LastUiMode` / `FullWindow` 四坐标 / 两个应用的 `Volume`·`Mute`，并断言回写后 `"Version": 2`。
- **两级上限回答两个不同问题**：`MaxStateBytesPerPlugin` = 1 MiB 管**单个**插件行为异常（**截断并逐条告警**）；
  `MaxInlineStateBytes` = 16 MiB 管**文件整体**（载荷移出 JSON，**不截断任何东西**）。若只有总量上限，
  一个巨大插件会挤掉其他所有插件的预置；若只有单插件上限，13 个正常大插件就能让 `settings.json` 变成 20 MB。
- **匹配按 key 绝不按位置**：链按 `TrackKey`、槽位按 `InstanceKey`；侧车里每槽记**显式索引** `StateIndex`。
  位置式方案会在删轨或重排之后把一个插件的预置交给另一个，而音频里没有任何东西会说出来。
- 实测：V1 迁移无损；**0.5 → 0.9 → 0.5** 跨保存与重载（D-23/D-24）；2 MiB 预置截到 **1048576** 字节并告警；
  13 × 1 MiB → JSON **7415 B** / 侧车 **13,631,552 B** / 13 个预置全恢复；小预置内联且**不产生侧车**；
  缺失 1 / 拒绝 1 / 恢复 1 且拒绝者的值未被改动；删掉侧车后 **14 条链完好**、13 个预置报不可用、无异常；
  砍掉 2.5 条侧车后 **10 恢复 / 3 不可用**、文件仍可读；80 槽位 → 1 链 64 槽、谎报长度者丢弃。
- ★ **一处落点调整（需用户知悉）**：WBS 把「超 16 MiB 拆分」放在 `SettingsStore`，本实现放在
  `PluginSnapshotService` —— 只有捕获那一瞬同时持有全部载荷；放存储层会让每次保存（含只改一个音量）
  都重新读取与编码全部插件状态。代价：侧车与 `settings.json` **不在同一次原子操作**里，
  故每个槽位记 `StateBytes` 做**逐条**校验，结构全在 JSON 侧 —— 最坏情况是「结构完好、部分预置丢失、每处丢失都有说明」。
- ★ **已知限制（U-28）**：现有 `CaptureControllerState` 取的是 `IEditController::getState`，恢复时**同时**推给
  controller 与 component。对 controller 即预置的插件正确；对把状态放在 component 里的插件会丢失那部分。
  改动需动桥接协议，风险大于收益，本轮不动并如实记录。
- 未验证项：真实 VST3 预置往返（U-27）、从快照**重建**插件链（U-29，属 V2-7，快照已记 `BinaryPath`/`ClassId`）、
  快照与轨生命周期的联动（U-30）、杀进程/断电瞬间的侧车一致性（U-31）。

### V2-7 记录（2026-10-17，UI 集成）

- 范围：把 V2-2…V2-6 的能力接进 WPF 界面。此前全部成果只有代码与测试，用户看不到链、加不了插件、调不了参数。
  报告：`docs\stage-reports\V2-7_Ui_Integration_Stage_Report.md`。
- 新增：`Core\Plugins\Bridge\IsolatedPluginHost.cs`（**一个插件一个子进程**）、`ViewModels\PluginChainViewModel.cs`
  （槽位行 / 参数行 / 链统计）、`ViewModels\PluginRackViewModel.cs`（轨集合 + Master + 扫描 + 增删 + 快照 + 对齐）、
  `Views\PluginRackPanel.xaml(.cs)`、`Themes\PluginRackTheme.xaml`（独立字典，删文件即回滚外观）。
- ★★★ **本阶段最重要的发现是真缺陷（`MOD-014` 抓到）**：机架构造时主总线行首次 `Reload()` 触发 `changed` →
  `OnChainEdited()` → 快照**捕获**，而真正的恢复在 `MixerViewModel.Start()` 末尾才跑 ⇒ 每次启动都用**空图**
  覆盖用户刚保存的链。**不是崩溃、不是报错，是安静地清空**；产品启动顺序决定了每次真实启动都会走这条路。
  修复：`OnChainEdited` 拆成两半 —— `_mix.Replan()` **无条件**（图必须跟随编辑），`_snapshots.Capture` 由
  `_readyToCapture` 门控（在 `RestoreChains()` 的 `finally` 置位）。**第一版把整个方法门控，30 秒内被
  `MOD-002/003/004` 抓回**（重规划也被挡住，编辑不再到达引擎）。
- **引擎阶段数 ≠ 插件数**：每轨链都带延迟补偿器作 `PostStage`，补偿器本身是阶段 ⇒ 轨道引擎 = 插件 + 1。
  故断言写成**关系式**（`engine == chain + 1`）并同时断言音频（0.8 经增益 0.5 → **0.4**；删除后透传 0.8；
  旁路后 2 阶段 / 1 启用）。只断言数字会同时漏掉「少一个」与「多一个」。
- **`MOD-002` 首版无区分度**：两个增益相乘可交换，交换顺序输出相同 ⇒ 用例 PASS 但什么都没证明。
  改为不交换的**平方**与**乘 2**：先平方再乘 2 = 0.5，先乘 2 再平方 = 1.0。
- **编辑器不是 HWND 父窗口嵌入**：产品路径插件活在子进程，其 view 属于那个进程，父进程无法 `SetParent`。
  子进程内才是真正的 HWND 宿主（V2-3 已交付 `PluginHost\PluginEditorHost`）；父进程只是请它显示自己的窗口。
  实测夹具 `WenMiniPlugin.vst3` **有 view**（此前以为无界面），`RUN-001` 开窗成功、`RUN-002` 3 次开/关子进程存活。
- 实测：`MOD-007` 未报延迟 → `latency unknown`，填 21.3333 ms → **1024 帧 / 21.333 ms（corrected）**；
  `MOD-008` ready → ready → running → sleeping → bypassed（轨永远不是 Disabled：补偿器在链上，但空闲 **0 缓冲**）；
  `MOD-010` 64 轨上限拒绝并出声；`MOD-011` 存 → 读 → 预置 0.5 回来；`RUN-004` 面板布局 243×137、`MixerWindow` 构造成功。
- ★ **跨阶段修正（V2-5 的用例）**：`V2-5-MIX-010` 用 `GC.GetTotalAllocatedBytes(precise: true)`（**全进程**）断言
  「60 s 零分配」，本阶段新增用例在同进程创建 `SettingsStore`（1.5 s 定时器）与 WPF `Application` 后，
  四次运行里有一次读到 **98 352 B**。改为 `GC.GetAllocatedBytesForCurrentThread()` —— 要断言的属性本就是
  「处理这一块的那个线程不分配」，这是**收紧归属**，阈值仍为 0。
- 全量：**279 例 → 276 PASS / 0 FAIL / 3 BLOCKED**（Static 95/95 · Model 123/123 · Runtime 58/61）。
  3 项 BLOCKED = `S3-RUN-003`（C-6 保护）+ `S4-RUN-004`（改默认输出设备）+ `V2-7-RUN-003`（改显示缩放至 103%）。
- 未验证项：面板真实观感（U-32）、DPI 103%/150% 实际布局（U-33）、第三方商业插件参数 UI 与编辑器（U-34）、
  真实音频下的听感与拖动爆音（U-35，接管未接通）、长时间运行开销（U-36）。

### V2-8 记录（2026-10-17，安装包与发布系统）

- 范围：把 2.0.0 做成可安装、可校验、可回退的发布包，并让「安装/卸载」这件事第一次有**可复现的证据**。
  报告：`docs\stage-reports\V2-8_Packaging_Stage_Report.md`。
- 新增：`packaging\Verify-Release.ps1`（**端到端验证器**：命名隔离安装 → 注册表/快捷方式/版本 → 启动 →
  卸载 → 数据目录与用户原安装未被触碰 → `V2-8-e2e.json`）、`tools\WenBusVerify\ReleaseIdentity.cs`
  （发布身份单一来源）、`V28PackagingChecks.cs`（9 例）、`docs\release\V2-*.md` 五份 + 索引。
- ★★ **安装器「运行中」判定过宽（真缺陷）**：1.0.0 只要存在任意 `WENAudioBus` 进程就拒绝安装/卸载，
  与它真正关心的事（「要覆盖的那个文件是否被占用」）不是一回事；且本机用户的产品正在运行（`C-6` 不得结束），
  旧判定让「既不动用户进程、又要验证安装」在逻辑上不可能。改为**逐个进程比对 `Path` 与目标目录的 exe**，
  路径读不到（属于别的用户）时**仍拒绝** —— 无法证明文件空闲就不动。
- ★ **`-TestNamespace`**：本机 `%LOCALAPPDATA%\WEN Audio Bus` 装的是 1.0.0 且正在运行，直接装会覆盖它。
  两个脚本因此接受 `-TestNamespace <name>`（严格 `^[A-Za-z0-9-]{1,24}$`），只改**显示名 / 快捷方式名 / 卸载键**，
  不改任何安全行为（仍拒绝系统目录、仍只写 HKCU、仍不装驱动服务）。文档标注「发布验证专用」。
- ★ **版本号 9 个来源**：csproj 四属性 + `app.manifest` + `ProductInfo.Version` + `ProductInfo.Stage`
  + `Install.ps1` + `Build-Release.ps1` + `README.txt`，再加**装出来的 exe 版本资源**。
  `Stage7Checks` 的版本断言改为引用 `ReleaseIdentity`（**参数化，不是放宽**：改常量即 FAIL）。
- ★ **自我更正：上一阶段报告的「0 警告」不准确**。V2-7 报「两个工程 0 警告 0 错误」，本阶段首次构建验证器
  出现 **6 个 CS8600/CS8602**（`((RackStage)slot.Stage)` 把 `DspStage?` 直接强转）。成因是 V2-7 最后一次
  构建走增量、警告没重新打印。三处补 `!`，现在确实 0 警告 0 错误。**教训：构建结论要看完整输出，不能看增量构建的沉默。**
- ★ `V2-8-STA-007` 首跑 FAIL：文档写「未做代码签名」但没写「未签名」这个词。**改文档，不改断言** ——
  未签名是用户最需要一眼看到的事实。
- 实测（`E:/Temp/wenbusverify/v2s8/V2-8-e2e.json`，18/18 PASS）：标准用户、`elevated=false`、
  桌面 `D:/桌面D`（**重定向后**，验证了 `GetFolderPath('Desktop')` 的必要性）；payload **401 文件 / 147 688 791 B**；
  装出 402 文件；`DisplayVersion 2.0.0`；无 HKLM / 无服务 / 无计划任务；启动后 **1854 ms** 以 0 退出
  （驻留实例应答单实例交接）；**数据目录安装前后、卸载前后逐字节未变**；**用户自己的安装（程序目录 / 注册表 / 桌面快捷方式）未变**；
  同名第三方 `.lnk` 安装不覆盖、卸载不删除。
- 发布产物：`E:/WEN Audio Bus Releases\WEN-Audio-Bus-2.0.0-Setup\` + `.zip`（60.5 MB，
  sha256 `FF7FE155…70FDE9`）+ **两份** `SHA256SUMS.txt`（包内=解压后就地核对；包外=解压前核对 zip 与包内每个文件）。
- 全量：**288 例 → 285 PASS / 0 FAIL / 3 BLOCKED**（Static 102/102 · Model 125/125 · Runtime 58/61）。
  按来源：V1 145 例 → 143 PASS / 0 FAIL / 2 BLOCKED；V2 143 例 → 142 PASS / 0 FAIL / 1 BLOCKED。
- 未验证项：虚拟音频设备流程的实际执行（U-37，2.0.0 不含该能力）、真实降级到 1.0.0（U-38，会覆盖运行中的用户安装）、
  装出副本独立驻留时托盘可见（U-39，无交互会话）、SmartScreen 实际提示（U-41）、另一台干净机器首装（U-42）。
  已知限制：缺失插件条目会在下次改动时被覆盖（U-40，`V2-已知限制.md` P-8）。
- 边界：未装改驱动、未启用 Test Signing、未改 Secure Boot、未改默认音频设备、未改 MOTU/ASIO/Pro Tools、
  **未结束任何用户进程**（`pid 19364` 全程运行）、未删数据目录任何文件、测试产物不入发布包。

### V2 交付状态（2026-10-17）

- 最终交付报告：`docs\V2\V2-Final-Delivery-Report.md`（用户第八节 18 项逐条对照）。
  统计：✅ 15 · ⚠️ 2（Clock 部分 / 长稳与真实设备性能部分）· ❌ 1（第 5 项应用音频接管）。
- **第 5 项阻塞点不是技术缺失，是一次产品边界裁决**：捕获侧（Process Loopback）已实测 6/6、
  原声抑制 40.7 dB、跨端点隔离 71.9/69.1 dB；但「让该应用的声音不从默认端点出来」只能靠
  **逐应用改输出设备**，其接口 `IPolicyConfig` / `IAudioPolicyConfigFactory` 均为**非公开接口**，
  而 V1 宪法裁决 **C-1** 明文禁用；「设为系统默认设备」又被用户授权第六节明令禁止。
  ⇒ 三个可选方案（A 修订 C-1 适用范围 / B 引导用户在 Windows 设置里手动逐应用路由 / C 默认设备，不可选）
  与建议（A+B 并存）见报告 §2.3–§2.4。
- 人工验收清单：`docs\V2\V2-Manual-Acceptance-Checklist.md`（M-01…M-14，逐项含回退方式）。
- 决定：**不在裁决前抢写接管代码** —— 架构由 A/B 决定（先写再改＝V2-2 命名返工重演），
  且没有静默端点就无法端到端验证，按纪律只能标 `NOT VERIFIED`，那正是授权禁止的「把未验证写成完成」。

### V2-9 记录（2026-10-17，虚拟音频设备接入前审计）

- 性质：**只读审计**。未安装/启用/停用/卸载任何设备与驱动，未改默认播放设备，未改任何应用路由，
  未使用非公开接口，未动 MOTU / Pro Tools 配置，未结束运行中的产品进程（`pid 19364` 全程运行）。
- 报告：`docs\V2\V2-9-Virtual-Audio-Device-Audit.md`（A–H 结构 + 10 个施工单章节逐条对照）。
- ★★★ **最重要的发现：产品内没有任何一行音频数据通路代码。**
  `Core/Audio/CoreAudioInterop.cs:53-56` 自己写明「刻意缺失 `IAudioClient` / `IAudioRenderClient` /
  `IAudioCaptureClient` / `ActivateAudioInterfaceAsync` / process loopback」。
  `DspEngine.ProcessInto` 只被 `DspTrack` / `MixGraph` / 测试调用；`MixGraph` 在产品内**唯一**的运行时
  调用是 `Replan()`（改图，不处理音频）；渲染侧没有任何 `IAudioRenderClient`。
  ⇒ **288 个用例全绿，与「应用音频接管是否可用」是两件无关的事** —— 没有一例把真实捕获音频送进 `MixGraph`。
- ★★ **B 方案的固有失效模式（需用户接受）**：应用被路由到虚拟线缆后，WEN 停止或崩溃 ⇒ **该应用静音**，
  且 WEN 无权自动改回（逐应用路由只能由用户在音量合成器里改）。已逐条排除四种绕法：
  静音原会话（实测**同时杀死捕获**，rms 1.7537E-001 → 0）、会话音量置 0（等价）、
  线缆「侦听转发」（WEN 运行时即双重声音）、看门狗改路由（同样需要非公开接口）。
- ★ **B 方案技术前提成立**：Microsoft 支持文档明写逐应用输出设备可选；Microsoft 示例文档明写
  「the capture is **not tied to a specific audio endpoint**」；本机以 HDMI 端点做同机制实测
  （440 Hz 抑制 40.7 dB，−55.16 dB vs 静音基线 −55.28 dB；跨端点隔离 71.9/69.1 dB）。
  **但没有任何一项是在真实虚拟线缆上验证的** —— 全部标注为「同机制替代」。
- 本机实测（`E:/Temp/v29/system-audio-audit.json`，非管理员）：43 渲染端点 / **4 ACTIVE**
  （MOTU `Out 1-2` 48k·24in32·2ch、`5 - H27T22X`、`1 - N50PRO IV`、`Realtek Digital Output`）、
  33 捕获端点 / 5 ACTIVE、**虚拟端点 0**；VoiceMeeter 驱动服务 4 条**残留且已停**、`.sys` 多数已不存在
  ⇒ 本机无可用现成虚拟设备（优先级 A 结论：无）。ASIO 已注册 `MOTU M Series`（x64 + x86）；
  Pro Tools 12.5.0.395 已安装；MOTU 独占模式**打不开**（B-04 FAIL）。
- 产品级缺口（不是测试缺口）：**无捕获源、无渲染汇、无重采样器**（全仓无 `Resampl*`）。
  时钟域冲突（线缆时钟 vs MOTU 时钟）必然漂移；分数累加器方案在原型验证为 0 漂移，**未进产品**。
- 施工单称该约束为 C-1，宪法 §4.1.1 表内记为裁决 **C-4**（同一条：禁 `IPolicyConfig` /
  `IAudioPolicyConfigFactory`）。**两条都未修改**，报告 §1.3 已如实记录编号差异。
- 裁决建议：**需要补充调查**。需用户答复三项：D-1 是否授权安装 VB-CABLE 标准版（本机/隔离机）、
  D-2 是否接受「WEN 停止 ⇒ 已接管应用静音」、D-3 多轨是否进 V2.0。
  在答复前**不开工 V2-10**（否则重演 V2-2 的「先写再返工」）。
- 文件变更：仅新增本报告；`git status --short` = `?? docs/V2/V2-9-Virtual-Audio-Device-Audit.md` + 本记录。

### V2-9 后续补充调查（2026-10-17，A–F 六阶段）

- 授权：用户下发《V2-9 后续补充调查施工单》，裁决 **D-1 仅隔离机装 VB-CABLE**、**D-2 不接受 WEN 退出即静音**、**D-3 多轨纳入 V2.0**。
  全程**只读 + 设计**：未装任何设备/虚拟化软件，未改默认设备与路由，未改产品代码。
- 六份文档：`V2-9A-Baseline` / `V2-9B-Isolated-Environment` / `V2-9C-Blocked` / `V2-9D-Failure-Recovery` /
  `V2-9E-Virtual-Device-Comparison` / `V2-9F-Multitrack-Architecture` + 总报告 `V2-9-Followup-Report`。
- **★ 基线重取**：在 `935d414` 上重新构建并重跑全量 → **288 例 / 285 PASS / 0 FAIL / 3 BLOCKED**，`productHead = 935d414`。
  顺带修正：V2-8 留档报告的 `productHead` 记为 `b52f83f`（当时 V2-8 未提交），数字真、出处不准，已换口径。
- **★ 无隔离环境**：单一 Windows 安装、无任何虚拟机软件、Hyper-V 未启用、WSL 被策略阻止、**C: 仅剩 2.0 GB**、
  还原点与卷影副本查询需提升被拒 ⇒ **不能称主力机可回滚**。三个候选：第二台电脑 / VirtualBox（宿主音频=Null）/ 独立 SSD。
  Hyper-V（无音频设备）、沙盒（不可重启）、云主机（无端点）均不可用。⇒ **Stage C 一步未执行（BLOCKED）**。
- **★★★ D-2 的必要性证明**：「WEN 退出后不静音」⟺「存在一个比 WEN 长寿的音频消费者」。这不是设计选择，是逻辑必要条件。
  已否决四种做法：WEN 自恢复（进程已死）、看门狗重启（1–3 s 静音 + 崩溃循环）、「侦听此设备」（未文档化属性 + 运行时双重声音）、
  依赖第三方常驻混音器（成为新单点 / 产品定位冲突）。
- **★ 推荐 Audio Router**：常驻小进程持有 N 条捕获 + 1 条渲染，WEN 退化为 DSP 客户端；心跳 150 ms 无推进 ⇒ **换源**到直通
  （不叠加，故无重复播放）；自激活（线缆无会话即退出）；复用 `--audio-router` 角色保持单工程不变量。
  它**不重启任何东西、不改任何路由** ⇒ 不是被禁止的「看门狗」。
- **★ 残余风险不可消除**：路由器自身崩溃仍有 **1–5 s** 静音。没有内核驱动就做不到「永不静音」——建议把验收口径改为
  「WEN 退出/崩溃/挂起不得静音；恢复组件自身故障 ≤5 s 且自动重启」。**该口径需用户裁决（D-2'）**。
- **十种故障场景：零种实测**。1/2/3/10 = 设计可恢复（C）；4 = 部分恢复（C）；5/6/8/9 = 未验证（E）；7 = 物理不可恢复。
- **VAC 对比**：VAC 4 最多 256 线 / 1k–384kHz / 8–32bit / 32 声道 / 每 pin 多客户端 / **带时钟校正**，但**无再分发授权**；
  VB-CABLE 唯一允许随产品分发 ⇒ 主选 VB-CABLE、技术备选 VAC。**没有候选能替代 Router**（线缆无消费者即静音）。
  新增实测项 **C-17**（双客户端同时读同一线缆捕获端）——决定换源是「换指针」还是「重建流」。
- **多轨设计**：六概念分开（①多应用接管 ❌ / ②处理 ✅ / ③混音 ✅ / ④独立 DSP ✅ / ⑤输出路由 ❌ / ⑥同步补偿 ✅）；
  **多轨不增加时钟域**（N 条流共享线缆时钟，跨域只有「线缆→MOTU」一处）；瓶颈是**插件实例数**（25–80 MB/进程）不是轨数；
  上限 56 轨（`WaitForMultipleObjects` 63 句柄）；**同一应用的多个声音无法分轨**（进程环回按进程不按会话，须写进产品文档）。
  延迟 512 帧块 ≈ 66 ms / 1024 帧块 ≈ 87 ms；估算 ~6 000 行；验收 A-1…A-12 全部待验证。
- **V2-10 门槛 8 条只满足 1 条**（第 6 条多轨架构已定）⇒ **不得进入 V2-10**。
- 待用户答复：**E-1** 环境类型、**E-2** 是否授权装 VirtualBox、**D-2'** 是否接受 ≤5 s 静音口径。
- Git：6 个阶段各一提交 + 总报告；`src/` `tools/` `packaging/` **零改动**；工作区干净。

### V2-9H 技术路线裁决调查（2026-10-18，只读）

- 授权：用户下发《V2-9 后续技术路线裁决调查》，要求重新验证「音频连续性目标」是否真的必须自研内核驱动。
  全程**只读**：未装任何驱动/虚拟化软件，未改默认设备、MOTU/Pro Tools 配置，未结束进程，未改 `src` `tools` `packaging`，未启动 V2-9G，未进 V2-10。
- 三份文档：`V2-9H-Technology-Decision`（主报告 A/B/D + 路线对比 + 推荐 + 待办）、
  `V2-9H-Failure-Matrix`（E 部分 10 场景 × 6 属性）、`V2-9H-Candidate-Licenses`（C 部分候选与许可原文）。
- **★★★ 核心裁决：自研内核驱动不必要、不推荐。** 三条必要性命题全部不成立：
  ① 不存在"只有自研驱动才能满足"的需求（Router 已满足 D-2 字面要求）；
  ② 自研驱动**不能**消除残余静音 —— 哑驱动与 VB-CABLE 等价，带 fail-open 的驱动等于"核内音频路由器"，仍会崩且崩得更惨；
  ③ 代价（12–19 人月 + EV/HLK + 每版本重新验证 + 蓝屏风险）远高于收益（1–5 秒音频中断）。
- **★ 本轮最重要的新事实**：**Thin Audio Gateway**（VAC 作者另一产品）—— WDM/KS **内核驱动**，按客户定制命名，
  host 应用经共享内存环形缓冲直接读写、无中间缓冲、时序完全由 host 决定。⇒ **不必自研也能拿到"自己的驱动"**。
  但其原文 "If the host application is not running, driver pins are marked as 'unplugged'" **不是 fail-open**：
  `[MSDOC]` 明确端点失效时 WASAPI **关闭会话全部流**、恢复责任在应用。价格/分发权/源码授权**全部待询价**。
- **★ 一处前轮结论被推翻**：V2-9D §5 场景 5「线缆被禁用 ⇒ 系统把流改到默认设备」的乐观猜测**不成立**。
  `[MSDOC]`（Recovering from an Invalid-Device Error）：WASAPI 只关闭流；显式选定设备的应用恢复路径是"重开同一设备"，
  失败才 "as an option, prompt the user" —— **没有系统级迁移**。该场景降级为"不可依赖"。
- **★ 对 V2-9D 的一处修正**：Router **不能用 Windows 服务**（服务在 session 0，碰不到用户音频会话），
  必须用计划任务（登录启动 + `RestartOnFailure`）。
- **★ APO 路线被否决**（新评估）：`[MSDOC]` APO 是 COM 进程内对象、跑在音频引擎里、靠**改目标设备 INF** 安装、
  作用域是"按流/按模式/按端点"而**没有应用身份**。⇒ 拿不到应用身份、要改 MOTU 的 INF、崩了全系统失声。
- **Windows 原生架构三条硬结论**（均 `[MSDOC]` 原文支撑）：会话随最后一个流删除而终止（进程死 ⇒ 流死）；
  端点失效时 WASAPI 关闭会话全部流、恢复责任在应用；引擎只做混音，**没有**端点→端点转发能力。
- **故障矩阵 60 格，实测 0 格**。全部 10 项验证都需要"隔离环境 + 已装线缆" ⇒ 当前 `BLOCKED`。
  建议把"永不静音"改为**分级判据**：A 级（WEN 退出/崩溃/挂起不静音，≤250 ms）可达；
  B 级（Router 自身故障 ≤5 s + 自动重启）需用户接受；C/D 级为 Windows 与硬件固有。
- 待用户裁决 **H-1…H-7**（隔离机装线缆 / 邮件询价 TAG / Router 原型 / **分级判据 H-4** / 破坏性故障注入 /
  主力机冒烟 / 线缆再分发）。**H-4 是硬前提**，不裁决则永远无法验收。
- Git：新增 3 份文档 + 本记录；`src/` `tools/` `packaging/` **零改动**；工作区干净。

### V2-10 真实音频通路验证与 Router 最小原型（2026-10-18，三阶段）

- 授权：用户下发《V2-10 施工总令》，三个 Stage（合并 H-1+H-2 / H-3 / H-5+H-6+H-7），要求"少步骤、快推进"。
  开工前核实 HEAD = `3b654e3`、工作区干净、`WENAudioBus.slnx` 仅含产品工程。
- **★ Stage 1（`f5d4968`）：2 PASS / 2 BLOCKED。** 许可与安装条件核实 **PASS**（原文：允许随产品分发 + 内嵌静默安装，
  须署名 + 捐赠途径 + donationware 声明；公司场景需付费；A+B/C+D 禁分发；装/卸**各需一次重启**）。
  **安装 BLOCKED**：重新核实仍无隔离环境（无虚拟机软件、C: 仅 2.1 GB、无虚拟端点、回滚不可确认），
  且 D-1 裁决禁止主力机安装。**OEM 询价 BLOCKED**：本会话无任何 connector，无邮件通道 ⇒ 询价函已备好未发送。
- **★★ Stage 2（`7bf6fc1`）：真实音频通路打通。** 新建 `tools/WenBusRouter`（1384 行、零第三方依赖、不入 slnx）。
  T1 渲染到 MOTU：注入 −24 dBFS → Loopback 观测 **−24.0 dBFS**，THD −66 dB，0 ms 间隙，精确实时。
  T2 端到端：落盘输出 **−50.0 dBFS**（期望 −50.0），进出 RMS 比 **0.09977 = −20.02 dB**（施加 −20 dB），欠载仅启动 1 次。
  T3 源对照：噪声在**源**不在路由（源 1 kHz 从 −143.9 升至 −74.5 dBFS，440 全程 −30.0 不变）。
  T4 60 s 长稳：`渲染/墙钟 1.001011`、丢弃 0、环形缓冲无增长（**无漂移**）、CPU **2.3 ms/s**、进出 RMS 比 0.99973。
  T5 格式转换（真实音频离线）：声道映射 **+0.00 dB**、48k→44.1k→48k 往返 **−0.01 dB**、比例精确 0.918750。
- **★ 两个真实缺陷（只能靠运行发现）**：① COM 接口缺 `[PreserveSig]` ⇒ 幻影端点属性读取失败被抛成异常，
  **渲染端点枚举整体失败**（`0xE000020B`）；② 命令行模式开关未解析 ⇒ 所有调用退化为 `--list`，**首次"测试"实际没播放任何音频**。
- **★ Stage 3：2 PASS / 8 BLOCKED 或 NOT TESTED。** Router 正常退出 PASS；Router `taskkill /F` 崩溃 PASS
  （无残留、端点未锁死、立即重启成功）；自动重启 **PARTIAL**（未建计划任务）；其余 8 项因无隔离环境/未授权 BLOCKED。
  **A/B/C/D 四级目标没有一级被验证**——原型**没有心跳换源**，A 级结构上不可验证。
- **★ 主力机门禁 5 条中 0 条完全满足 ⇒ 不申请 H-6**，未在主力机安装任何东西。
- **★ 分发审查**：VB-CABLE 有条件允许但三项义务**一项未落实** ⇒ 暂不可打包；TAG 无依据 ⇒ 不可打包；Router 自有代码无第三方依赖（仓库无 LICENSE 文件，观察项）。
- 实测延迟：缓冲预算 **140 ms**（50+40+50，实测缓冲尺寸相加）；**真实往返延迟 NOT TESTED**（未实现脉冲法）。
- 产品代码 `src/` 零改动；`dotnet build WENAudioBus.slnx` **0 警告 0 错误**（输出 `E:/Temp/wab-v210p/`，未 taskkill 运行中的产品）。
  未重跑 288 例全量（产品代码零改动）。
- 临时产物全部在 `E:/Temp/wenbusrouter/`（日志 8 + WAV 5 约 19 MB + `analyze.py`），**未提交 Git**。
- Git：3 个 Stage 各一提交；工作区干净。

### V2-10 换源机制实测（2026-10-18，Stage 2 延伸，不新增 Stage）

- 授权：用户在两项外部依赖裁决中选「**先做换源机制原型**」，不装任何设备。
- **★ 新增 `tools/WenBusRouter/SwitchTest.cs`（564 行，累计 1947 行）**：`--switchtest` 模式，warm（备用流常驻）／cold（切换瞬间打开）两种策略，`--prefill-ms` 预充、`--xfade-ms` 淡变、`--probe-hz` 探针。生产者在自身线程内完成切换并分开计时 dispose / open。
- **★ 结论一（PASS）暖备切换 0 ms 代价、0 掉音**：6 次 warm 运行（含 3 次 A→A 对照）切换代价均 **0.0 ms**，环形缓冲从未低于 20 ms，接缝**一次零点游程都没有**。
- **★★ 结论二（方案否决）冷重开必然 ~50 ms 静音，加大缓冲无效**：dispose+open 实测 18.0–31.0 ms，之后必现 **45.3–60.7 ms 整段零点**，出现在切换后 90–120 ms。**预充 150 ms 后欠载为 0 而静音段仍在**（f4：50.7 ms）⇒ 静音是**新流自己吐的静音包**，属内容层面，非欠载。g3 还出现 7 次欠载 / 110 ms，说明首包延迟本身不稳定。
- **★★ 结论三（FAIL，机制缺陷）接缝台阶真实存在且幅度不可预测**：两条独立打开的捕获流**没有受控样本对齐**，尾对齐相关从 **+0.69 到 −0.97** 不等，台阶从 **0.0083（−41.7 dBFS）到 0.0560（−25.0 dBFS）**，跨度 17 dB；最坏达音调满幅（0.0316）的 1.8 倍，且是该文件 12 s 内最大跳变（99.5 分位）。f1 排除启动后接缝即全文件最大不连续点。
- **★ 环境事实（改变判据设计）**：`Loopback` 在**什么都不播**时 RMS **−34.2 dBFS**、峰值 0.086、各离散频率 ≤ −61 dBFS ⇒ 噪声在**宽带**；播放 −30 dBFS 音调时 440 Hz 干净落在 −30.0。源瞬态峰值 −18 dBFS 比待测台阶还高 ⇒ **绝对跳变判据在本机不可用**。
- **★ 两次判据假阳性（方法论教训，已写入报告 §6）**：① 4 kHz 宽带爆发判据报「接缝低 9–24 dB ⇒ 无爆音」，实为源瞬态把探针频段抬高 35 dB，该判据在本机**恒为无爆音**；② 50 ms 相位序列报出 58°–180° 台阶，逐样本查波形发现接缝 ±30 ms 最大跳变仅 0.003–0.0055（若真 170° 应为 0.063）⇒ 相位估计被噪声污染。**最终判据**：接缝窗口最大逐样本跳变 / 本文件 60 ms 窗口分布分位（自校准，不依赖绝对阈值）。
- 未验证：爆音**是否听得见** NOT TESTED（源噪声底高于待测台阶，无听感测试）；交叉淡变能否消除台阶 NOT TESTED（需样本级对齐，本机无法验证）；目标拓扑 BLOCKED；>1 h 漂移 NOT TESTED。
- 产品含义 5 条：fail-open 必须常驻备用而非出事再开；仅指针切换不够需对齐+淡变；对齐量可运行时估计；**环形缓冲容量 ≠ 余量**（稳态占用恒等于一个设备缓冲，要余量必须主动预充并付出等量延迟）；爆音验证必须换到干净捕获通路（与隔离环境同一依赖）。
- 边界：未装/卸任何设备或驱动、未装虚拟化、未改默认设备与 MOTU/Pro Tools、未结束用户进程（仅终止本测试自启的测试音进程）。`src/`、`tools/WenBusVerify/`、`packaging/` 零改动，未进 V2-11。构建 0 警告 0 错误。
- 证据：14 份日志 + 同名 WAV + 9 个分析脚本，全在 `E:/Temp/wenbusrouter/`，**未提交 Git**。报告 `docs/V2/V2-10-SourceSwitch-Measurement.md`。
