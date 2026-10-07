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

## 阶段路线图（当前）

| 阶段 | 名称 | 状态 |
|---|---|---|
| M0 | Git Baseline | **DONE** |
| M1 | Product Skeleton / Architecture Baseline | **DONE** |
| M2 | App Discovery（只读音频会话发现） | **DONE** |
| M3 | Tray + Panel | **NOT STARTED — 等待上层批准** |
| M4 | Per-App Volume / Mute | NOT STARTED |
| M5 | Output Routing（先做可行性验证） | NOT STARTED |
| M6 | Snapshot / Hotplug / 低功耗 | NOT STARTED |
