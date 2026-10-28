# V3 基线记录（Baseline Record）

> 建立日期：2026-10-28
> 性质：开发环境记录。**不修改任何产品代码、不修改正式仓库、不改动 V1/V2 发布物。**

---

## 1. 隔离方式

| 项 | 值 |
|---|---|
| **V3 工作目录** | `E:\WEN\WENAudioBus-V3` |
| **正式仓库（禁止触碰）** | `E:\WEN\WENAudioBus`（另有外层文档壳仓库，`src/` 为独立内层仓库） |
| **隔离手段** | 独立 `git clone`（自带 `.git`，非 worktree、无共享 object 目录），与正式仓库无任何引用关系 |
| **V3 分支** | `v3`（从克隆到的 `main` HEAD 拉出；正式仓库仍只有 `main`，未新增分支、未新增提交） |
| **正式仓库是否被改动** | **否**。核对期间只做了 `git status` / `git diff` / `git log` 等只读操作；`git status` 仍是原来的 6 项 |
| **与 V1/V2 的隔离** | ① 代码：V3 的一切提交只存在于 `v3` 分支；② 构建：产物落在 V3 目录自己的 `bin/obj`；③ 数据：V3 运行用的是 `%LOCALAPPDATA%` 下同一产品数据目录，**尚未做命名空间隔离**（见 §5 待办）；④ 发布：V3 不参与 `packaging/` 的 2.0.0 发布链 |
| **远端已移除** | 克隆时 `origin` 指向 `E:/WEN/WENAudioBus/src`，`git push` 极可能把 V3 分支推进正式仓库。已在 `v3` 建好后执行 `git remote remove origin`，现在**没有任何推送路径**；需要备份时手动 `git bundle` 或推到独立远端，**不得**指回正式仓库。 |

---

## 2. 基线 commit

| 项 | 值 |
|---|---|
| **起始 commit** | `ff9e43f` — `chore(repo): add README, license, third-party notices, line-ending and ignore rules` |
| 关系 | `39cd344`（执行令中记录的已知 HEAD）是 `ff9e43f` 的**直接父提交**，即在基线之内 |
| 分支名 | `v3` |
| 备注 | 准备期间正式仓库自己前进了一个提交（并行任务所为）。V3 选择 `ff9e43f` 而不是 `39cd344`：它只增加仓库卫生文件（README / LICENSE / 第三方声明 / 行尾与忽略规则），不含任何代码改动，作为基线更完整。**该前进不是 V3 造成的，V3 也没有回写。** |

---

## 3. 六项未提交修改：核实与处置

### 3.1 实际内容（逐项核实）

| # | 文件 | 规模 | 实际做了什么 |
|---|---|---|---|
| 1 | `Core/Audio/AudioEngine.cs` | +467 / −86 | ① 采集开流移到独立 worker（`WEN capture opener`），渲染线程不再被 `ActivateAudioInterfaceAsync` / `Initialize` 阻塞；② 空集时渲染流保持 3 s（`IdleCloseMs`）再关，避免"改一个推子就断音"；③ `AudioTrackRequest` 增加 `SessionVolume`：按会话**当时真实持有的音量**做除法还原，修掉"应用自己动了一下音量就爆一下"的残留缺陷 |
| 2 | `Core/Audio/Wasapi/WasapiInterop.cs` | +35 | 配套的互操作补充（会话音量读取/格式判定路径） |
| 3 | `Core/Plugins/Vst3ProcessorInstance.cs` | +28 | 新增 `ConfigureFailure`：把"插件配置失败"从静默变成可命名的原因（此前失败时插件在机架上仍显示为已加载） |
| 4 | `ViewModels/MixerViewModel.cs` | +82 | 记录每个被接管应用"写入前的会话音量"（`_divisor`），并把诊断行补上 `stalls / max stall / opening` |
| 5 | `WenAudioBus.csproj` | +3 | 给临时诊断工具 `WenPluginDiag` 开 `InternalsVisibleTo`（注释写明"发布前移除"） |
| 6 | `tools/WenPluginDiag/`（未跟踪） | 2 文件 | 临时诊断工具：加载一个真实插件，报告它是否配置成功、是否真的处理音频 |

### 3.2 判断：进入 V3 基线（不改一个字符）

理由：

1. **它们是 V2 音频主通路上的修正，不是新功能**。V3 的 P0 第一项（多 Session 真实控制）建立在同一条通路上；如果 V3 从 `39cd344` 干净起步，这 530 行工作要么丢失，要么在 V3-1 里重写一遍。
2. **`SessionVolume` / `_divisor` 正好是 V3-1 的地基**：要按会话独立调音量，就必须知道"采集到的这一块音频里，已经被会话音量乘了多少"。
3. **可构建**：V3 目录 `dotnet build WENAudioBus.slnx -c Release` → **0 警告 0 错误**。

处置方式：在 `v3` 分支上作为**独立提交**承载（不 squash 进 V3 开发提交），提交信息写明来源与"未经上游提交"。

### 3.3 验证结果（这是本次最需要知道的事实）

| 运行 | 结论 |
|---|---|
| 干净基线 `ff9e43f`（无这 6 项） | **271 PASS / 2 FAIL / 1 SKIP / 23 BLOCKED**（297 例） |
| 带上这 6 项 | 先是 **269 / 4 FAIL**，其中 2 条 FAIL 是"线程清单"静态断言（音频路径多了第 2 个线程） |
| 对齐断言后 | 见 `docs/V3/BASELINE-VERIFY.md` 的实测记录 |

两点必须说清：

- **`docs` 里流传的「285 PASS / 0 FAIL」已经过期**。`39cd344` 把 `PluginRackViewModel.SnapshotsEnabled` 置为 `false`，直接导致 `V2-7-MOD-011`（链与预置往返）与 `V2-7-MOD-014`（启动时不覆盖未恢复的链）**在干净基线上就是红的**。这与那 6 项未提交修改无关，**是 P0-4（完整 Snapshot）的施工对象本身**。
- 因此 V3 的验收口径不能沿用"0 FAIL"，而应写成"**除已知的两条快照用例（V3-4 的目标）外 0 FAIL**"。

---

## 4. 环境事实

| 项 | 值 |
|---|---|
| 工具链 | .NET SDK 10.0.401，`net10.0-windows`，WPF |
| 产品工程 | `src/WenAudioBus/WenAudioBus.csproj`（`WENAudioBus.slnx` 只含此一个工程，不变量保持） |
| 验证器 | `tools/WenBusVerify`（297 例，零第三方依赖），须以 `--repo` / `--out` 指向 V3 路径运行 |
| 验证产物 | `E:\Temp\wenbusverify\v3-*`（不入库） |
| 本机可用的真实被测应用 | 网易云音乐已安装（`%LOCALAPPDATA%\NetEase\CloudMusic`），PRD §1 要求的真实应用实测**可在本机执行** |

---

## 5. 已知待办（不阻塞开发，但必须记住）

1. **V3 运行数据与正式版共用 `%LOCALAPPDATA%\WEN Audio Bus`**：V3 调试会读到 V2 的设置、快照与插件缓存。首次运行前应加 `--data-dir` 或环境变量隔离，否则"V3 弄坏了我的链"无法排除。
2. `WenPluginDiag` 只在 V3 存在，`InternalsVisibleTo` 必须在任何发布前移除（csproj 注释已写明）。
3. `plugins` 扫描无持久缓存 → 每次打开选择器全量重扫（V3-5 处理）。
4. V3 一旦改动 `Core/Audio` / `Core/Dsp`，**V1/V2 的静态边界用例会跟着变**；每次改边界都要像本次一样，把断言与理由一起改，并写明强度没有降低。
