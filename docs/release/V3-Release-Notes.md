# WEN Audio Bus 3.0.26 — Release Notes

| 项目 | 内容 |
|---|---|
| 产品 | WEN Audio Bus |
| 版本 | **3.0.26** |
| 阶段 | **V3** |
| 发布日期 | 2026-11-06 |
| 构建提交 | 本文件所在提交（逐字记录在包内 `BUILD-INFO.txt` 的 `commit` 行） |
| 运行时 | .NET 10 / WPF（`net10.0-windows`） |
| 平台 | Windows 10 / 11 x64 |
| 依赖 | **零第三方依赖**（自包含发布，目标机无需预装 .NET） |

上一版说明见 `V3-Release-Notes-3.0.25.md`。

---

## 0. 一句话

**插件被冤枉了。**「独立进程中崩溃，已拒绝加载」这句话，说的不是插件坏了，
而是**试加载的子进程在回答完之后自己崩了**——答案是"能用"，我们却先看了退出码，
把它读成了"崩溃"。Accentize 一整个厂的插件因此一条条被挡住，实际上它们全都通过。

## 1. 证据

本机把 dxRevive Pro 的试加载连跑 12 次：

| 次数 | 输出 | 退出码 | 旧判定 |
|---|---|---|---|
| 1–8、10–12 | `create: ok  status: Success  latency: 3993` | 0 | 可用 |
| **9** | `create: ok  status: Success  latency: 3993` | **0xC0000005** | **"崩溃，拒绝加载"** |

第 9 次的答案**已经写出来了**，插件建实例、配格式、处理一块样本全都成功；
崩溃发生在之后——`instance.Destroy()` 或运行时的托管收尾，落在 `coreclr.dll` 里。
旧代码的判断顺序是**先看退出码、后看答案**，于是这一类的 1/12 全变成拒绝。

同一现象在本机的崩溃转储里留了痕：`CrashDumps` 里 `Accentize-dxRevivePro` /
`Accentize-SpectralBalance2` 两份转储的异常地址都是 `coreclr.dll +0x3596cf`，
与 WaveShell 的崩溃地址不同——它不是插件的代码出错，是我们**在插件还活着的时候拆运行时**。

## 2. 三处修改

### 2.1 答案优先于退出码

`PluginCreateProbe.Verdict` 现在按这个顺序判定：

1. 打印了 `create: ok` → **可用**，退出码不参与；
2. 打印了 `create: failed` → 拒绝（插件自己说的，尊重它）；
3. 什么都没说、以 NTSTATUS 结束（`0xC00xxxxx`）→ **崩溃**，这是这个探针存在的理由；
4. 什么都没说、以小退出码结束 → 拒绝，但**不叫崩溃**（子进程自己的问题，不记在插件头上）。

判定被抽成一个可测的方法，这条顺序因此有断言守着（`V3-PL-PRB-001` 直接喂四种组合）。

### 2.2 子进程回答完就硬退，不再拆运行时

`Answer()` 写出那一行、`Flush()`，然后 `TerminateProcess` 直接结束进程：
不跑托管收尾、不跑各 DLL 的 `DETACH`。插件实例在那一刻还活着、它自己的线程还在跑，
而唯一该做的事已经做完了——把答案交出去。答案之后再执行任何代码，都只会制造
"这次崩溃算在谁头上"的假信息。

连跑 20 次：20/20 `create: ok`、退出码 0、**零新崩溃转储**。

### 2.3 崩溃重试一次，拒绝说清是哪个插件

- 第一次没有答案就崩 → 再跑一次（第二次通过就按通过算）。两次都不给答案，才是真的建不起来。
- 拒绝信息带上模块名：`插件在独立进程中崩溃，已拒绝加载：Accentize-dxRevivePro · …`。
  同一个厂的模块共享前缀，只说"某个插件"会让人把一条读成整个目录。

## 3. 实测（本机，10 个 Accentize 模块）

| 模块 | 结果 |
|---|---|
| Chameleon2 | `create: ok` |
| ChameleonSurround | `create: ok`，latency 2048 / tail 22701 |
| DeRoomPro2 | `create: ok`，latency 5120 |
| dxRevive | `create: ok`，latency 3880 |
| **dxRevive Pro** | `create: ok`，latency 3993 |
| SpectralBalance2 | `create: ok` |
| VoiceGate2 | `create: ok`，latency 5120 |
| DeRoom2 | `create: ok`，latency 5120 |
| DialogueEnhance2 | `create: ok`，latency 2048 |
| PreTube | `create: ok` |

真崩溃的仍然拦得住：FabFilter One 在 `Vst3ProcessorInstance.Process` 里 `0xC0000005`，
没有打印任何答案 → 依旧判为崩溃、拒绝加载。"放宽"没有把它一起带走。

## 4. 验证

| 项 | 结果 |
|---|---|
| 全量校验 | 407 条：**399 通过**、2 失败（`V2-5-MIX-012` 64 轨性能为环境；`V2-8-MOD-002` 读旧录制）、6 阻塞（缺硬件） |
| 新增用例 | `V3-PL-PRB-001`（答案 vs 退出码的四种组合）、`V3-PL-PRB-002`（唯一出口 + 先刷新后硬退）、`V3-PL-PRB-003`（崩溃重试一次 + 拒绝带模块名） |

## 5. 已知遗留

- 桥进程（隔离宿主）死掉后不自动重建。
- 插件自己改延迟时无人重规划总线补偿。
- 桌面小框宽度只增不减。
- `V2-5-MIX-012` 的 64 轨性能判定依赖本机负载，本机长期 19–20 倍（阈值 50 倍），
  未改动版本同样失败。
