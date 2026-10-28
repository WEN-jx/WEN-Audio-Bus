# V3-1 多 Session 真实控制（应用轨 + 会话子行）

> 状态：已实现 + 已编译 + 已跑全量 + 真机复测
> 日期：2026-10-28 21:33 – 21:53
> 决策：D-2（应用轨 + Session 子行）

---

## 1. 改了什么

**规则变更（这是本阶段的实质）**
`AudioAppRegistry.ApplyControl()` 原来是「恰好 1 个活会话才可控，>1 一律判死」。现在：

| 情况 | 旧 | 新 |
|---|---|---|
| 1 个活会话 | 可控 | 不变 |
| 多个活会话 | **不可控**（`MultipleSessions` = 拒绝） | **可控**：每个会话一个子行，各自可调；应用轨推子写入全部会话 |
| 会话无音量接口 | 不可控 | 不变（子行仍显示，并写明原因） |
| 会话已结束（Expired） | 计入 | 仍显示为行，但不计入可控数 |

**数据结构**
- 新增 `AudioSessionRow`（instanceId / pid / state / 音量 / 静音 / 可控性 / 不可控原因）。
- `AudioAppSnapshot` 增加 `SessionRows`、`ControllableSessionCount`、`SessionsDisagree`；
  `VolumeAvailable` 现在对多会话也为真。
- `AudioAppRegistry` 增加 `TrySetSessionVolume/Mute`、`RowsOf`、`SetAppVolume`、`SetAppMute`（按应用写全部会话，返回真正写成功的条数）。
- `SnapshotRestore`：保存值恢复到该应用的**每一条**会话，不再是「多会话就跳过」。
- UI：新增 `AudioSessionRowViewModel`，完整 Mixer 与缩略界面共用同一个 `AudioAppViewModel`（两个模板都挂了会话子行，`HasSessionRows` 才显示）。

**不猜值**：多会话且各会话值不同时，`SessionsDisagree` 为真，界面写「各会话当前值不同，拖动轨道会统一写入全部」，轨道推子显示第一个会话的值但绝不假装它是全部。

## 2. 真机结果（本机，两个 `WenAudioProbe` 进程各放一路音）

```
app WenAudioProbe rows=2 controllable=2 available=True disagree=False
   row pid=30296 vol=1.00 writable=True
   row pid=36164 vol=1.00 writable=True
SetAppVolume -> 2 write(s); rows now: 30296=0.45, 36164=0.45
after restore: 30296=1.00, 36164=1.00 -> restored=True
RESULT PASS
```
```
--control（单会话独立控制回归）
A vol→0.35 且 B 静音；B 音量未变，A 静音未变；两条都能还原。RESULT PASS
```
改前同一场景：`sessions=2 ctl=MultipleSessions primary=none`——**完全不可控**。

System Sounds（本机 3 个端点各一个会话）：现在 `available=True`，同样可控。

证据：`docs/V3/evidence/v3-1/`（`appwrite-215207.json`、`control-215229.json`、`list-215231.json`）。

## 3. 测试

`V2-7-MOD-011 / 014` 之外全部通过：**279 PASS / 2 FAIL / 22 BLOCKED / 1 SKIP（304 例）**。
新增 7 条 `V3-1-MOD-001…007`（多会话成行、应用轨写全部、子行只写自己、不可控会话仍显示并说明原因、Expired 不算活、系统声音 3 会话可控、不同应用的会话不混）。

被这次规则变更影响的 5 条旧断言（S2-MOD-001、S1-MOD-009、S3-MOD-006、S4-MOD-003、S5-RUN-010、S5-STA-008）已**按新规则重写且全部收紧**：例如 S2-MOD-001 除「不聚合」外，现在还逐条断言两个 instance id 都在、都可控；S5-RUN-010 从「0 次写入」改为「两条会话各写入 0.25、RestoredSessionCount=2」。

## 4. 过程中的一次数据事故（已处理）

V3-0 结尾与 V3-1 期间两次启动产品做隔离验证时，产品按自身崩溃记录把**网易云音乐的会话压到了 −80 dB（0.0001）**（正式设置里本来就有一条 cloudmusic 的 PinnedSessions 记录），随后进程被 taskkill 结束，压低状态没被还原——网易云会变成听不见。

- 已用探针把 cloudmusic 会话写回 1.00 并复核；
- 正式数据目录哈希未变（`b4489a14…`）；
- 后续规则：**不再用 taskkill 结束产品**；真机音频试验只用 `--isolated` 思路 + 独立数据目录，且不让产品去承载正在播放的应用。
