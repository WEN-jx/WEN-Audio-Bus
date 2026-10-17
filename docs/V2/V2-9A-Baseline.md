# V2-9A — 项目状态与技术基线复核

> **阶段**：V2-9A（补充调查 Stage A）
> **审计基线**：`935d414`（V2-9 报告提交）
> **性质**：只读复核 + 在基线上重跑全量验证。**未修改任何产品代码。**
> **日期**：2026-10-17
> **结论**：**基线与施工单一致，未触发停止条件。** 全部 6 项复核通过；发现 2 处需要修正的取证细节（见 §7）。

---

## 1. 复核项与结果总表

| # | 施工单要求 | 结果 | 证据 |
|---|---|---|---|
| 1 | 确认当前分支、HEAD、工作区状态 | ✅ `main` / `935d414` / 干净 | `git rev-parse`、`git status --short` |
| 2 | 确认 `935d414` 确实存在 | ✅ 存在，2026-10-17 23:21:56 +0800 | `git cat-file -t 935d414` → `commit` |
| 3 | 阅读 V2-9 报告与 T-01…T-12 | ✅ 已读，12 项计划齐备 | `docs/V2/V2-9-Virtual-Audio-Device-Audit.md` §7 |
| 4 | 核对 285 PASS / 3 BLOCKED | ✅ 在 `935d414` 上**重跑**，数字一致 | `E:\Temp\wenbusverify\v2s9a\verify-report.json` |
| 5 | 重新检查真实产品音频数据通路 | ✅ 结论不变：**产品内无数据通路** | `grep`（§5） |
| 6 | 检查是否有其他提交或未提交改动 | ✅ 无。`935d414..HEAD` 为空，工作区空 | `git log`、`git status` |

---

## 2. 仓库基线

```
branch      : main
HEAD        : 935d4149607bf2c4a49d73231d921279d3878cc9
HEAD 时间   : 2026-10-17 23:21:56 +0800
HEAD 说明   : docs(v2-9): audit the audio path before wiring a virtual device
工作区      : (空) —— 无未暂存、无未跟踪、无未合并
remote      : (无)
```

`935d414..HEAD` 的提交数 = **0**，即 HEAD 就是审计基线本身。

自 V2-8 基线 `af2048c` 以来的全部改动：

```
docs/Stage Records.md                      |  33 ++
docs/V2/V2-9-Virtual-Audio-Device-Audit.md | 757 +++++++++++++++++++++
2 files changed, 790 insertions(+)
```

**`src/`、`tools/`、`packaging/` 零改动**（`git diff --stat af2048c..HEAD -- src/ tools/ packaging/` 为空）。

提交链（V2 全期，10 + 1）：

```
935d414 docs(v2-9): audit the audio path before wiring a virtual device
af2048c docs(v2): report the final delivery against the eighteen conditions
3370f0c feat(v2-8): ship 2.0.0 as a verifiable per-user package
b52f83f feat(v2-7): edit plugin chains in the mixer and keep them across restarts
ca5cb7a feat(v2-6): carry plugin chains and their presets in the settings snapshot
86a40a0 feat(v2-5): mix many tracks and apply the master bus after the sum
2480a36 docs(v2-4): report the plugin chain and the delay compensation
b95fca8 feat(v2-4): compensate the plugin latency across the mix
45373e1 feat(v2-3): run each plugin in its own process
ae3e9dc feat(v2-3): host VST3 plugins inside the product
e9ab0b7 docs: ratify the V2 amendment to the constitution
```

---

## 3. V2-9 报告与测试计划复核

`docs/V2/V2-9-Virtual-Audio-Device-Audit.md`（757 行）存在，§7 的 T-01…T-12 十二项齐备。复核后的状态分布：

| 状态 | 数量 | 项 |
|---|---|---|
| `MEASURED`（同机制替代，非真实线缆） | 4 | T-02 原声隔离、T-03 捕获、T-07 重复声音、T-08 多应用 |
| `MODEL` + `MEASURED` | 2 | T-04 DSP、T-05 插件链 |
| `MEASURED`（原型闭环） | 1 | T-06 物理输出 |
| `PARTIAL` | 1 | T-09 延迟（组件预算 44.67 ms，真实脉冲测量未做） |
| `BLOCKED` | 4 | T-01 应用路由、T-10 稳定性、T-11 退出恢复、T-12 热插拔 |

**没有一项 T 用例处于 PASS（真实线缆端到端）。** 这一口径在本轮补充调查中不得改变。

---

## 4. 测试结果复核（在 `935d414` 上重跑）

### 4.1 构建

```
产品  src/WenAudioBus            → E:/Temp/wab-v29a/Release/net10.0-windows/
验证器 tools/WenBusVerify        → E:/Temp/wab-v29av/Release/net10.0-windows/
两者均：0 个警告，0 个错误
```

> 构建输出改到 `E:/Temp/`，因为用户的产品进程 `pid 19364` 仍锁着 `bin\Release\...\WENAudioBus.exe`。
> **未结束该进程**（C-6）。

### 4.2 全量结果

```
generatedUtc : 2026-10-17T15:43:55Z
productHead  : 935d4149607bf2c4a49d73231d921279d3878cc9   ← 与审计基线一致
repoRoot     : E:\Visualstudio\WENAudioBus

total 288 · pass 285 · fail 0 · skip 0 · blocked 3
Static  102 / 102
Model   125 / 125
Runtime  61 → 58 PASS + 3 BLOCKED
```

3 个 BLOCKED（与音频接管无关）：

| ID | 内容 | 阻塞原因 |
|---|---|---|
| `S3-RUN-003` | 托盘交互、隐藏后驻留、退出拆解 | 需手工驱动运行中的产品进程，C-6 保护 |
| `S4-RUN-004` | 切换系统默认输出设备并跟随 | 会改用户真实音频配置 |
| `V2-7-RUN-003` | 103% 显示缩放下面板布局 | 需改系统缩放 |

**口径**：285 PASS **不含** 3 BLOCKED。288 例中**没有一例**涉及真实虚拟线缆或真实应用音频接管。

### 4.3 与 V2-8 记录的差异（取证修正，非结果差异）

V2-8 阶段留档的 `E:\Temp\wenbusverify\v2s8\verify-report.json` 记录的是：

```
productHead : b52f83f68516f39850e610b638c2ce3e32b56c76   ← V2-7 的提交
generatedUtc: 2026-10-17T08:46Z
```

也就是说，那份报告是在 **V2-8 的改动尚未提交时**生成的（当时 HEAD 还是 V2-7）。数字 285/0/3 本身是真实的，但**它的出处标注与提交号对不上**。

本轮已在 `935d414` 上重新构建、重新运行，得到**同一组数字**，且 `productHead` 与审计基线一致。**以本轮报告为准**（`E:\Temp\wenbusverify\v2s9a\verify-report.json`）。

> 这类"报告里的 HEAD 不是被测量代码的 HEAD"的问题，正是施工单要求"以实际仓库为准"的原因。它不影响结论，但会影响可追溯性。

---

## 5. 真实产品音频数据通路复核

### 5.1 捕获 / 渲染接口

```
$ grep -rn "IAudioClient\|IAudioRenderClient\|IAudioCaptureClient\|ActivateAudioInterfaceAsync\|ProcessLoopback" --include="*.cs" src/
Core/Audio/CoreAudioInterop.cs:53:// Deliberately absent: IAudioClient, IAudioRenderClient, IAudioCaptureClient,
Core/Audio/CoreAudioInterop.cs:56:// ActivateAudioInterfaceAsync / process loopback.
```

**只有两行注释命中，没有任何声明或调用。**

### 5.2 混音图的实际调用

```
ViewModels/PluginRackViewModel.cs:201,202   _mix.MasterChain / MasterEngine   （构造，挂 UI）
ViewModels/PluginRackViewModel.cs:338-346   _mix.AlignmentIsExact / Format …  （只读属性）
ViewModels/PluginRackViewModel.cs:454,594,730  _mix.Replan()                  （改图）
ViewModels/PluginRackViewModel.cs:630,631   _mix.FindTrack / TryAddTrack      （改图）
ViewModels/PluginRackViewModel.cs:814       _mix.Dispose()                    （释放）
```

**`BeginBlock` / `ProcessTrack` / `EndBlock` 在产品内仍然 0 调用。**

### 5.3 结论

与 V2-9 报告 §2.2 一致，**无需修正**：

> 产品是一台零件齐全但没接水管和出水口的机器。捕获、DSP、渲染三段分别存在于「原型」与「产品内的孤立模块」，**从未在同一进程里串起来**。

---

## 6. 基线一致性判定

| 停止条件（施工单要求"发现基线不一致立即停止并报告"） | 是否触发 |
|---|---|
| HEAD 不是 `935d414` | ❌ 未触发 |
| `935d414` 不存在 | ❌ 未触发 |
| 工作区有未提交改动 | ❌ 未触发 |
| 产品代码与 V2-9 报告描述不符 | ❌ 未触发（`grep` 结果完全一致） |
| 测试结果与 285/3 不符 | ❌ 未触发（重跑一致） |

**判定：基线一致，可进入 Stage B。**

---

## 7. 本轮发现的两处需要记录的事实

### 7.1 V2-8 报告的 HEAD 标注滞后

见 §4.3。已用新报告覆盖口径，旧报告保留作为历史证据（不删除）。

### 7.2 本机 ACTIVE 渲染端点从 3 个变成 4 个

V2-9 报告 §4.1 记录 **4** 个 ACTIVE；更早的 `E-R1`（2026-10-16）与 `B-audio-access`（2026-10-14）记录 **3** 个。差异是 `Realtek Digital Output` 这次处于 ACTIVE。

这不是矛盾，是**端点状态会随系统变化**（设备被系统唤醒、驱动重载、显示器上下电都会改变 `DeviceState`）。含义：

> **任何"设备基线"都必须在使用它的当天重新取，不能沿用昨天的表。**
> 后续 Stage C 的安装前基线、Stage D 的故障注入，都要现场重取端点快照。

---

## 8. 证据路径

| 文件 | 内容 |
|---|---|
| `E:\Temp\wenbusverify\v2s9a\verify-report.json` | 本轮全量结果（`productHead = 935d414`） |
| `E:\Temp\wenbusverify\v2s9a\*.json` | 288 份用例级证据 |
| `E:\Temp\wab-v29a\` / `E:\Temp\wab-v29av\` | 本轮构建输出（不入仓库） |
| `E:\V2Lab\out\` | 前期原型实测（引用，不重跑） |

---

## 9. 下一步

按施工单进入 **Stage B：隔离测试环境准备**。

已完成的只读环境探测（结果见 Stage B 报告）表明：本机**没有**可直接使用的隔离环境。Stage B 将给出最低成本的环境准备方案，并据此判定 Stage C 是否可执行。

**本阶段到此结束，未进入 Stage B 的设备操作，未安装任何东西。**
