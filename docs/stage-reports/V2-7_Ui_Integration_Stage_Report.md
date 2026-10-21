# WEN Audio Bus — V2-7 UI 集成 阶段报告

- 提交：本次提交（前一提交 `ca5cb7a` = V2-6）
- 依据：`docs/Product Constitution V2 Amendment.md`（**A-V2-1，RATIFIED，2026-10-15**）§10.3、§11.1、§13.2、§14.2.5；功能规格 F-B/F-C/F-F；工单 C-3
- 施工视图：`E:/V2Lab/deliverables/09-Stage施工路线.md` §9；验收标准：同目录 `10-Stage交付物与验收标准.md`
- 验证：`tools/WenBusVerify`，输出 `E:/Temp/wenbusverify/v2s7/verify-report.json`（另 28 份用例级证据 JSON 同目录）
- **结果：279 例 → 276 PASS / 0 FAIL / 3 BLOCKED**（2 项 V1 既有安全项 + 1 项本阶段需改系统设置项）
- 构建：产品工程 0 警告 0 错误；验证器 0 警告 0 错误

---

## 1. 本阶段做了什么

V2-7 的目标是「把 V2 能力接入 WPF 界面」。此前 V2-2…V2-6 的成果全部只有代码和测试，**没有任何界面**：用户看不到链、加不了插件、调不了参数。本阶段把这条链路接通，并修掉了接通时暴露的一个会**每次重启丢掉全部插件链**的缺陷。

**新增 5 个文件**

| 文件 | 职责 |
|---|---|
| `Core\Plugins\Bridge\IsolatedPluginHost.cs` | 产品侧插件加载器：**一个插件一个子进程**，负责启动/释放/存活判定，失败原因外露 |
| `ViewModels\PluginChainViewModel.cs` | 一条链的编辑器：槽位行 / 参数行 / 链级统计；三个 ViewModel 都在这里 |
| `ViewModels\PluginRackViewModel.cs` | 机架：轨集合 + Master + 扫描 + 增删 + 快照恢复/记录 + 对齐信息 |
| `Views\PluginRackPanel.xaml(.cs)` | 面板：链列表 / 插件行 / 参数降级 UI / 延迟修正 / 状态词 |
| `Themes\PluginRackTheme.xaml` | 面板自己的样式，独立字典（删一个文件即可整体回滚外观） |

**修改 7 个文件**

| 文件 | 改动 |
|---|---|
| `Core\Plugins\IPluginParameterStage.cs` | 新建（参数控制面窄接口：`ReadParameters` / `GetParameter` / `SetParameter`） |
| `Core\Plugins\Vst3PluginStage.cs` | 实现 `IPluginParameterStage` + `TryCreateView` |
| `Core\Plugins\Bridge\RemoteVst3PluginStage.cs` | 实现 `IPluginParameterStage`（id → index 映射，未命中重读一次）+ `OpenRemoteEditor` / `CloseRemoteEditor` |
| `ViewModels\MixerViewModel.cs` | 持有 `Plugins`；`Refresh()` 里同步轨行与状态词；`Start()` 末尾恢复链；`Dispose()` 释放；`BoundaryText` 补 V2 边界 |
| `Views\MixerWindow.xaml` | 头部加「插件链」开关；通道区与机架**互斥占用同一块空间** |
| `App.xaml` / `App.xaml.cs` | 合并新主题字典；退出时在 `Flush()` **之前**记录插件预设 |
| `tools\WenBusVerify\VerifyFramework.cs` | 注册 `V27UiChecks.All()` |

### 1.1 WBS 逐项落点

| # | WBS 项 | 落点 | 用例 |
|---|---|---|---|
| 1 | 插件链编辑 UI（增删、排序、启用/旁路） | `PluginRackPanel.xaml` 插件行 6 个按钮 + `PluginChainViewModel.AddPlugin/Remove/Move/SetBypass` | `MOD-001/002/003/004/006` |
| 2 | 插件参数 UI（通用降级，由 `getParameterInfo` 构建） | `PluginSlotViewModel.Parameters` + `RackParameterTemplate`（滑块归一化 + 插件自己的单位） | `MOD-005/006/013` |
| 3 | 插件编辑器嵌入（HWND 父窗口，I-01..I-06） | **V2-3 已在子进程内实现**（`PluginHost\PluginEditorHost` + `PluginEditorWindow` + `BridgeEditorSurface`）；本阶段只接入口 `OpenRemoteEditor()` | `RUN-001/002` |
| 4 | 延迟显示与手动覆盖入口 | 行内 `LatencyText` + `LatencyOverrideText`（**毫秒**，F-5） | `MOD-007` |
| 5 | 处理状态指示（五态） | `PluginChainViewModel.EngineStateText` / `PluginSlotViewModel.StateText` | `STA-005`、`MOD-008` |

### 1.2 三处落点说明（与 WBS 字面不同，理由在此）

1. **编辑器不是「HWND 父窗口嵌入」**。产品路径的插件活在子进程里（V2-3 的隔离决定），它的 view 对象属于那个进程，**父进程无法把它 SetParent 到自己的窗口**。因此产品路径是「请子进程显示自己的窗口」（`OpenRemoteEditor`），子进程内才是真正的 HWND 宿主。这不是降级，是隔离架构下的唯一正确机制。真实夹具实测可开可关（`RUN-001/002`）。
2. **面板只挂在 Full 面板，不进 Compact**。Compact 是 520×340 固定尺寸、`CompactChannelLimit = 6` 的已封板形状（`S3-STA-006` 断言），没有空间；塞进去等于改 V1 布局。`STA-002` 断言 Compact 里没有这个面板。
3. **「入口默认隐藏」按「面板默认隐藏 + 开关可见」实现**。若连开关都隐藏，用户在不改设置文件的情况下永远找不到这个功能。面板 `IsVisible` 默认 `false`，`STA-002` 断言字段无初值且无人置 true；关掉开关，这个窗口就是 V1 的窗口。

---

## 2. 缺陷与修正

### 2.1 ★★★ 真缺陷：每次启动都会把已保存的插件链写空（`MOD-014` 抓到）

**现象**：机架构造 → 主总线行 `PluginChainViewModel` 首次 `Reload()` → `RaiseAll()` → `changed` 回调 → `OnChainEdited()` → `_snapshots.Capture(...)` → `settings.Chains` 被**当时的空图**覆盖。而真正的恢复在 `MixerViewModel.Start()` 末尾才跑，读到的已经是空列表。

**后果**：用户加的插件、调的参数，下次启动**全部消失**，且没有任何提示——不是崩溃，不是报错，是安静地清空。

**为什么不是「测试环境特有」**：产品启动顺序就是 `new MixerViewModel(...)`（构造机架）→ `Start()`（恢复）。构造早于恢复，所以每一次真实启动都走这条路。

**修复**：把「记录」和「重规划」拆开，只有记录被门控。

```csharp
private void OnChainEdited()
{
    // 图永远跟随编辑：这一半无条件，否则就是 V2-4 / V2-5 各踩过一次的
    // 「插件在链里、在界面上，就是不在音频里」。
    _mix.Replan();

    // 记录要等恢复完成，否则会把空列表写进用户刚存的链。
    if (!_updating && _readyToCapture) { _snapshots.Capture(...); _settings.NoteChanged(); }
}
```

`_readyToCapture` 在 `RestoreChains()` 的 `finally` 里置 true，因此「恢复中途抛异常」也不会让会话变成只读。

**第一版修错了**：一开始把整个 `OnChainEdited` 都门控了，结果 `MOD-002/003/004` 立刻失败——因为重规划也被挡住，编辑不再到达引擎。测试在 30 秒内把这个过度修正抓了回来。

**守门用例 `MOD-014`**：先造一个「有 1 条链、链上 1 个插件」的 settings 文件，再建新机架，**在恢复之前**读 `settings.Chains`，断言仍是 2 条链 / 1 个插件。这个用例在修复前必然失败，修复后 PASS。

### 2.2 用例层：引擎的「阶段总数」不等于「插件数」（不是产品缺陷）

`MOD-001` 首跑报 `chain=1, engine=2`，我原本断言 `engine == 1`。原因是**每条轨的链都带一个延迟补偿器，而补偿器本身是一个阶段**（`PluginChain.PostStage`），必须在信号路径里才能对齐。所以轨道引擎的阶段数 = 插件数 + 1。

断言改为**关系式**而不是数字，并补上「音频真的变了」：

- `MOD-001`：`chain == 1` 且 `engine == chain + 1` 且 0.8 输入经增益 0.5 后输出 **0.4**；
- `MOD-003`：删掉插件后 `chain == 0`、`engine == 1`（只剩补偿器）、输出 0.8 透传；
- `MOD-004`：旁路后 `StageCount == 2`、`EnabledStageCount == 1`（补偿器不旁路，否则时间轴会动）。

**教训（与 V2-4/V2-5 同源）**：只断言数字会同时漏掉「少一个」和「多一个」两种错；断言关系 + 断言音频，才是真正的守门。

### 2.3 用例层：`MOD-002` 用两个增益无法观测顺序

首版用 `Square` 与 `Double`… 不，首版用的是两个增益（1.0 与 0.5），结果**交换顺序输出相同**（乘法可交换），用例虽然 PASS 却什么都没证明。改为**不交换的两个阶段**：先平方再乘 2 → 0.5；先乘 2 再平方 → 1.0。顺序错了输出立刻不同。

### 2.4 跨阶段：`V2-5-MIX-010` 的测量仪器（V2-5 的用例，本阶段修正）

`MIX-010` 断言「60 s 音频零分配」，用的是 `GC.GetTotalAllocatedBytes(precise: true)`——**全进程**计数。本阶段新增的用例会在同一进程里创建 `SettingsStore`（内含 1.5 s 定时器）和一个 WPF `Application`，于是四次运行里有一次读到 **98 352 B**，而音频路径一个字节都没改。

改为 `GC.GetAllocatedBytesForCurrentThread()`：要断言的属性本来就是「**处理这一块的那个线程**不分配」，全进程计数会把运行时自己线程的活动也算进去。这是**收紧归属**而不是放宽阈值——阈值仍是 0。改动写进了用例注释与本报告，不隐藏。

---

## 3. 设计要点

1. **机架不是第二份链**。所有编辑直接落到 `PluginChain`，行从链重建；没有任何状态能在「界面显示的」和「引擎处理的」之间漂移。V2-4 的 `LAT-011` 就是漂移，最省的防法只有一份真相。
2. **面板不加定时器**。V1 已经用完产品的定时器预算（3 个），`S1-STA-005` 与 `S3-STA-006` 都在数。状态词由**混音器已有的发现刷新**顺带 `RefreshEngineStates()`（只重发属性通知，不读插件），因此 `STA-003` 仍报 3 / 2。
3. **轨行只增不减**。应用不出声了，行还在、链还在，只标 `IsLive = false`。「这条轨空闲」与「这条轨被删了」是两件事。
4. **参数写入后回读插件实际值**。插件可以量化或拒绝，把用户拖到的数字显示回去就是撒谎（`MOD-005`：写 0.6，插件量化到 0.5，行显示 0.5）。
5. **延迟修正用毫秒**（F-5）。行里的输入框是**字符串**而不是可空数字：空框的意思是「不修正」，绑成 0.0 会变成「修正了 0 毫秒」，而 §13.2 说这是两件事。
6. **按 key 匹配，不按位置**。恢复时复用保存的 `InstanceKey`（`InsertRaw`），否则 V2-6 的预置全部落空；新增插件用 `NextFreeKey()` 跳过已占用 key。
7. **删除插件要连子进程一起收**。面板走 `rack.Remove()` 而不是行自己的 `Remove()`，因为只有机架知道那个 stage 背后有一个子进程。
8. **`BoundaryText` 补了 V2 边界**：插件只跑在 WEN 自己的混音图里，不从别的应用的音频流里取任何东西（接管仍由 V2-1 负责，尚未接通）。

---

## 4. 逐条对照验收标准（路线 §9）

| 验收项 | 结论 | 证据 |
|---|---|---|
| 无编辑器插件有可用的参数 UI | **达成** | `MOD-006`（无参数替身 → 有文案、旁路与删除仍可用）；`MOD-005`（有参数 → 滑块 + 单位 + 回读） |
| 编辑器开关 3 次无崩溃 | **达成** | `RUN-002`：真实夹具、真实子进程、3 次开/关，无异常，子进程存活，参数数不变 |
| DPI 103% 下布局正确 | **BLOCKED** | `RUN-003`：需改用户显示缩放（系统设置），本阶段禁止；面板全用 Auto/Star 无固定像素假设，但那是检查不是测量。已列入交付时的人工验收清单 |
| V1 的 145 个用例全部仍通过 | **达成** | 全量 279 例，V1 用例 0 FAIL；2 项 BLOCKED 为 V1 既有安全项（`S3-RUN-003` / `S4-RUN-004`），状态与 V2-6 一致 |

补充达成项（路线未列但本阶段必须回答的）：

- **面板与窗口真的能加载并布局**：`RUN-004` 合并两个主题字典 → 造一条有插件的链 → 展开参数列表 → `Measure`/`Arrange` → 构造完整 `MixerWindow`。无异常，面板 243×137，窗口 900×640。这一条覆盖「XAML 能编译但 `StaticResource` 找不到键」这类只在运行期炸的错误。
- **编辑真的到达引擎**：`MOD-001/002/003/004` 同时断言链、引擎、音频三者。
- **重启不丢链**：`MOD-011`（存→读→预置 0.5 回来）+ `MOD-014`（构造机架不覆盖未恢复的链）。

---

## 5. 实测结果

### 5.1 本阶段 22 例（`E:/Temp/wenbusverify/v2s7/verify-report.json`）

| 用例 | 结果 | 实际值 |
|---|---|---|
| `V2-7-STA-001` | PASS | 面板 / 主题 / ViewModel 齐备并接线 |
| `V2-7-STA-002` | PASS | 默认隐藏、开关绑定、Compact 内无此面板 |
| `V2-7-STA-003` | PASS | 3 个 DispatcherTimer、2 个 new Thread（与 V1 预算一致） |
| `V2-7-STA-004` | PASS | ViewModels 内零 Core Audio 类型引用 |
| `V2-7-STA-005` | PASS | 五态全部映射，原型命名零残留 |
| `V2-7-MOD-001` | PASS | chain=1，engine=2（1 插件 + 补偿器），输出 0.4 |
| `V2-7-MOD-002` | PASS | 顺序 p2,p1；输出 0.5 → 1；engine stages 3 |
| `V2-7-MOD-003` | PASS | chain=0，engine=1（仅补偿器），输出 0.8 透传 |
| `V2-7-MOD-004` | PASS | 实例未换、延迟 64 帧不变、2 阶段 / 1 启用 |
| `V2-7-MOD-005` | PASS | 插件 0.5、行 0.5（写 0.6 被量化） |
| `V2-7-MOD-006` | PASS | 降级文案存在，旁路与删除仍可用 |
| `V2-7-MOD-007` | PASS | 前：`latency unknown`；后：1024 帧 / 21.333 ms（corrected） |
| `V2-7-MOD-008` | PASS | ready → ready → running → sleeping → bypassed；空闲 0 缓冲 |
| `V2-7-MOD-009` | PASS | 3 行；静音应用保留行与 1 个插件 |
| `V2-7-MOD-010` | PASS | 64 轨；状态 `the mix is limited to 64 tracks` |
| `V2-7-MOD-011` | PASS | 存取一轮后预置 0.5 回来 |
| `V2-7-MOD-012` | PASS | 拒绝并说明：`scan for plugins, then select one` |
| `V2-7-MOD-013` | PASS | 面板打开时重读到 0.75 |
| `V2-7-MOD-014` | PASS | 恢复前 2 链 / 1 插件；恢复后轨上 1 插件 |
| `V2-7-RUN-001` | PASS | 真实插件在子进程开窗，1 个参数，子进程存活 |
| `V2-7-RUN-002` | PASS | 3 次开/关，子进程存活，参数数不变 |
| `V2-7-RUN-004` | PASS | 面板布局 243×137；MixerWindow 构造成功 900×640 |
| `V2-7-RUN-003` | BLOCKED | 需改用户显示缩放至 103% |

### 5.2 全量回归

```
total 279 · pass 276 · fail 0 · skip 0 · blocked 3
Static 95/95 · Model 123/123 · Runtime 58/61（3 BLOCKED）
```

BLOCKED 3 项：`S3-RUN-003`（需手工驱动运行中的产品进程，C-6 保护）、`S4-RUN-004`（切默认输出设备会改用户真实音频配置）、`V2-7-RUN-003`（改显示缩放）。三项均**未执行**，未以任何形式记为 PASS。

### 5.3 真实插件实测（`RUN-001/002`）

夹具 `E:\V2Lab\out\vst3mini\WenMiniPlugin.vst3`，子进程为**产品自身的第二个进程**（`--plugin-host-bridge`）：

- 编辑器：`OpenRemoteEditor()` **成功**（此前以为该夹具是无界面插件，实测它有 view），子进程 pid 26096 / 22056 存活；
- 参数：1 个参数，开窗前与 3 次开关后数量一致；
- 3 次开关无异常、无崩溃、子进程未退出。

---

## 6. 未验证事项

| 编号 | 事项 | 原因 |
|---|---|---|
| **U-32** | 面板在真实窗口中的观感（间距、对比度、长插件名截断） | 验证器只做了 `Measure`/`Arrange` 与构造，**没有显示到屏幕**；需人工看一眼 |
| **U-33** | DPI 103% / 150% 下的实际布局 | `RUN-003` BLOCKED（需改系统显示缩放） |
| **U-34** | 第三方商业插件的参数 UI 与编辑器 | 本机唯一可用夹具是自建最小插件；U-8/U-10 延续 |
| **U-35** | 插件链在**真实音频**下的听感（拖动参数、旁路切换的爆音） | 接管未接通（V2-1 BLOCKED），机架目前没有真实音频输入 |
| **U-36** | 长时间运行下参数重读与快照捕获的开销 | 未做 soak；捕获只在结构变化与退出时发生，未测 1 小时以上 |

**已知限制（非缺陷）**：参数拖动本身不触发快照记录（每次拖动都 `getState` 太重）。参数值在下一次结构变化或退出时被记录；面板没有「保存预设」按钮，因为退出路径已经覆盖。这条写在这里而不是藏在代码里。

---

## 7. 回滚方案

**整体回滚（外观 + 功能）**：

1. 删 `Views\PluginRackPanel.xaml(.cs)`、`ViewModels\PluginRackViewModel.cs`、`ViewModels\PluginChainViewModel.cs`、`Themes\PluginRackTheme.xaml`、`Core\Plugins\Bridge\IsolatedPluginHost.cs`、`Core\Plugins\IPluginParameterStage.cs`；
2. 撤 `App.xaml` 的第二条合并、`App.xaml.cs` 的 `CaptureChains()`、`MixerWindow.xaml` 的开关与面板、`MixerViewModel` 的 `Plugins` 三处调用；
3. 撤 `Vst3PluginStage` / `RemoteVst3PluginStage` 的接口实现（`IPluginParameterStage` 与 `TryCreateView`/`OpenRemoteEditor`）。

**只关功能不删代码**：把 `Plugins.IsVisible` 恒为 false（默认即如此），面板不可达，`Start()` 里的 `RestoreChains()` 也可以去掉——此时不加载任何插件、不启动任何子进程，产品行为与 V1 一致。

**注意**：回滚后 `settings.json` 里仍会留下 `Chains` 与 `pluginstate.bin`。V1 的读取器忽略未知字段，不会报错；如要清理，需手工删这两处。

---

## 8. 取舍

| 决定 | 理由 | 代价 |
|---|---|---|
| 机架与通道**互斥占用同一块空间**，不做左右分栏 | 900 px 宽下分两栏两边都不够用；通道仍是主视图 | 看链时看不到通道（一次点击切换） |
| 面板不进 Compact | Compact 是固定 520×340、6 通道的已封板形状 | 小面板用户要开 Full 才能用插件 |
| 编辑器交给子进程显示自己的窗口 | 隔离架构下父进程无法 SetParent 别人的 HWND | 窗口不在 WEN 窗口内，位置由插件决定 |
| 面板不新增定时器，靠已有发现刷新 | V1 定时器预算是硬约束（3 个） | 空闲时状态词最多延迟一个发现周期 |
| 轨行只增不减 | 应用静音不等于用户想删链 | 长时间运行会积累空轨行（上限 64 轨，且可手工清） |
| 参数不回写用户拖动的值，显示插件实际值 | 插件会量化/拒绝，显示用户值等于撒谎 | 用户偶尔会觉得「滑块弹回去」 |
| 参数改动不在拖动中记录快照 | 每 tick 调 `getState` 太重 | 极少数情况（拖完参数立刻断电）会丢最后一次调整 |
| 只对 `RemoteVst3PluginStage` / `Vst3PluginStage` 开放编辑器入口 | 其它阶段没有 view 概念 | 未来新阶段需显式接入口 |

---

## 9. 追加（2026-10-20）：扫描与调音台快速插插件

本阶段交付后，用户实际使用时暴露两件事：点「扫描 VST3」几乎扫不出插件；调音台上没有
直接加插件的入口。两件都已修正，技术记录见
`docs/V2/V2-7-PluginScan-And-ConsoleQuickAdd.md`。

摘要：

- 根因是 VST3 标识符编码三处错误（`TUID` 字节序、`IComponent` IID、`createInstance` 传字符串），
  修好之后本机 **57/70** 可读；
- 扫描改为每个模块一个子进程、20 秒超时、最多 3 路并行，**31.6 / 44.4 秒**（两次实测）扫完 70 个模块，
  10 个会崩的 WaveShell 模块全部被隔离；
- 每列底部新增「插插件」，输出列新增「插插件到主链」，插入走机架同一条
  `AddPluginToChain` 路径；灰推子下面写明原因；
- 新增 `V2-7-STA-007`（并按要求先验证它会 FAIL），全量 **291 PASS / 0 FAIL / 0 SKIP / 5 BLOCKED**；
- **未变化**：WEN 仍不采集/回放音频，插件与增益听不到效果；多会话仍不可控（M3 未改）。
