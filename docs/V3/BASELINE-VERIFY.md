# V3 基线验证记录

> 日期：2026-10-28
> 命令：`dotnet build WENAudioBus.slnx -c Release` + `dotnet run --project tools/WenBusVerify -c Release -- --repo <root> --out <dir>`
> 所有运行都在 `E:\WEN\WENAudioBus-V3` 或 `E:\Temp\v3-clean` 内完成，**正式仓库未参与任何构建或运行。**

## 1. 编译

| 工程 | 配置 | 结果 |
|---|---|---|
| `src/WenAudioBus/WenAudioBus.csproj` | Release / net10.0-windows | **0 警告 0 错误** |
| `tools/WenBusVerify` | Release | **0 警告 0 错误** |

## 2. 全量用例（297 例）

| 运行 | 代码状态 | PASS | FAIL | SKIP | BLOCKED | 证据 |
|---|---|---|---|---|---|---|
| A | `ff9e43f` 干净（不含 6 项未提交修改） | **271** | **2** | 1 | 23 | `E:\Temp\wenbusverify\v3-clean\verify-report.json` |
| B | `ff9e43f` + 6 项未提交修改，未动断言 | 269 | **4** | 1 | 23 | `E:\Temp\wenbusverify\v3-baseline\verify-report.json` |
| C | `ff9e43f` + 6 项 + 线程清单断言对齐 | **271** | **2** | 1 | 23 | `E:\Temp\wenbusverify\v3-baseline2\verify-report.json` |

## 3. 差异归因（A → B → C）

| 用例 | A | B | C | 原因 |
|---|---|---|---|---|
| `S1-STA-005` 定时器/线程清单 | PASS | **FAIL** | PASS | 音频路径新增第 2 个线程（采集开流 worker），原断言写死「3 个线程 / 音频 1 个」 |
| `V2-7-STA-003` 机架不占预算 | PASS | **FAIL** | PASS | 同上（同一计数） |
| `V2-7-MOD-011` 链与预置往返 | **FAIL** | FAIL | FAIL | `39cd344` 把 `SnapshotsEnabled` 置 `false` ⇒ 捕获不到链。**与 6 项改动无关** |
| `V2-7-MOD-014` 启动不覆盖未恢复的链 | **FAIL** | FAIL | FAIL | 同上 |

## 4. 断言改动说明（不得被视为"改断言制造 PASS"）

改动只发生在两处，且都**收紧**：

- `S1-STA-005`：由「3 个 `new Thread`」改为「**4 个**，且桥接目录 1、音频目录 **2**、常驻 1」，
  **新增**要求 `AudioEngine.cs` 里两个线程都必须带名字（`"WEN audio"` / `"WEN capture opener"`）——
  这样"数量对但多出来一个没名字的音频线程"不能通过。
- `V2-7-STA-003`：原断言只能证明"总数没变"，无法证明"机架没花预算"。改为
  **机架自身文件构造的 timer/thread 必须为 0**（直接断言本用例的命题），产品总数 3/4 仅作附带护栏。

两条用例的**命题本身未被改写**，也没有任何期望值被调松。

## 5. 已知红项（保留，不修）

`V2-7-MOD-011` 与 `V2-7-MOD-014` **故意保持红色**：它们指出的是产品缺口，不是代码缺陷——
完整快照的产品面被关闭。这两条正是 **V3-4（完整 Mixer Snapshot）** 的验收对象；
在 V3-4 之前，任何"全绿"的说法都不成立。

## 6. 未执行项（如实记录）

- 未做真实应用多 Session 实测（V3-0 的任务，PRD §1 强制要求）。
- 未做任何输出设备切换实测（V3-3 依赖裁决 D-1）。
- 23 项 BLOCKED 均为环境限制（无隔离环境、无虚拟线缆、需改默认设备等），本轮未尝试解除。
