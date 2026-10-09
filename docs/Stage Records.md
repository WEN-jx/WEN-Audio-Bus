# WEN Audio Bus — Stage Records（阶段记录）

> 本文件记录各阶段的**目标、产出、结论与基线提交**。
> 每个阶段正式报告（27 / 28 / 32 节）保存在**项目目录之外**的审计工作区，不污染项目仓库。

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

## 阶段路线图（当前）

| 阶段 | 名称 | 状态 |
|---|---|---|
| M0 | Git Baseline | **DONE** |
| M1 | Product Skeleton / Architecture Baseline | **DONE** |
| M2 | App Discovery（只读音频会话发现） | **DONE** |
| M3 | App Volume & Mute（按 App 音量 / 静音） | **DONE** |
| M4 | Tray + Compact / Full Vertical Mixer | **DONE** |
| M5 | Output Routing（先做可行性验证） | NOT STARTED |
| M6 | Snapshot / Hotplug / 低功耗 | NOT STARTED |

> **路线图变更说明**：Stage 0 当时建议的顺序为 `M3 Tray+Panel → M4 Per-App Volume/Mute`。
> 实际施工按上层下发的 M3 施工单调整为 **M3 = App Volume & Mute**，Tray + Panel 顺延为 M4。
> 变更原因：先让 WEN 具备「真正有用的控制能力」，再补外壳形态。
