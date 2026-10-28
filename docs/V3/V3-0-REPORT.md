# V3-0 真机实测报告（多 Session + 数据目录隔离）

> 日期：2026-10-28 21:20 – 21:32
> 机器：本机（3 个渲染端点；网易云音乐在跑；LeagueClient / Riot / pallas 有会话）
> 工具：`tools/WenSessionLab`（V3-0 新增，非产品），驱动产品自身的 `AudioSessionDiscovery` 与 `AudioAppRegistry`
> 证据：`docs/V3/evidence/v3-0/*.json`
> **未改动 V1/V2 正式目录的代码。** 数据目录方面发生了一次事故，见 §5，已回滚并留痕。

---

## 1. 结论一览

| 问题 | 结果 |
|---|---|
| 同一应用多个音频 Session 能否正确识别？ | **能识别，但不能控制**（应用轨判定为 `MultipleSessions`，`primary=none`） |
| 每个 Session 的音量/静音能否独立控制？ | **Windows 层完全可以**；产品层完全不行（规则禁止） |
| 应用轨与 Session 子行关系？ | 无子行概念：`AudioAppSnapshot` 只有 `SessionCount`，没有会话列表 |
| 应用退出/重启/会话增减是否稳定？ | 稳定：移除 2 s 内可见、新增 2 s 内可见、无重复与幽灵条目 |
| V3 数据目录是否与 V1/V2 隔离？ | **默认不隔离**（硬编码同一目录）；新增了只在开发时设置的变量，设了之后完全隔离 |

一句话：**V3-1 要解决的不是"Windows 不让控"，而是"产品自己不让控"。** 这条从实测里钉死了。

---

## 2. 多 Session 识别与控制（实测）

### 2.1 同 exe 两个会话（`WenAudioProbe` 两个进程各放一路音）

`list-212537.json`：

```
31140  WenAudioProbe  Active  vol=1.00 mute=-   pid 31140
36448  WenAudioProbe  Active  vol=1.00 mute=-   pid 36448
应用轨：WenAudioProbe sessions=2 state=Playing ctl=MultipleSessions primary=none mixer=yes
```

Windows 给出了两个真实会话，应用轨把它们归并成一个应用轨（归并键 = exe 路径，正确），
然后**判定为不可控**：`AudioAppRegistry.ApplyControl()` 的规则是「恰好 1 个活会话才可控」。

### 2.2 每会话独立控制（Windows 层）

`control-212550.json`，RESULT **PASS**：

| 步骤 | A（pid 31140） | B（pid 36448） |
|---|---|---|
| 初始 | vol 1.00 / 不静音 | vol 1.00 / 不静音 |
| 写 A 音量 0.35、B 静音 | vol **0.35** / 不静音 | vol **1.00 未变** / **已静音** |
| 还原后 | vol 1.00 / 不静音 | vol 1.00 / 不静音 |

结论：两个会话的音量与静音**互相完全独立**，写入持久化也正常，且可完整还原。
产品把这条能力整体挡在门外。

### 2.3 生命周期（杀掉一个、再启一个，20 s 观察）

`watch-212619.json`：

```
0.00s  + pid 31140  Active
0.00s  + pid 36448  Active
8.01s  - pid 31140        （6 s 时杀掉进程）
14.01s + pid 32972 Active  （12 s 时重新启动）
reconcilePasses=3  byEvent=1  lastError=none
```

- 进程被杀 → **约 2 s 内**会话从集合消失；重新启动 → **约 2 s 内**新会话出现。
- 全程会话数在 1–2 之间，**没有重复条目、没有幽灵会话、没有抖动**。
- 事件与 10 s 兜底对账都在工作（`byEvent=1`、`reconcile=3`）。

### 2.4 网易云音乐（PRD 指定的实测对象）

`list-212359.json` / `watch-212747.json`：

```
cloudmusic.exe 3 个进程（8016 / 18544 / 19148），但只有 pid 8016 有音频会话，
state=Inactive，ctl=Available。
发送全局媒体播放/暂停键后，16 s 观察窗口内：会话数仍为 1，state 仍为 Inactive，
未产生第二个会话。
```

**这是一个需要如实记录的结论**：网易云音乐在这台机器上当前只暴露 1 个音频会话，
它本身**不足以**复现"同一应用多会话"。真正每天都会撞上多会话的是下面这个。

### 2.5 真正的多会话现场：System Sounds

```
System Sounds  sessions=3  ctl=MultipleSessions  primary=none  mixer=yes
```

三个渲染端点各产生一个系统声音会话，归并键 `sys:sounds` 把它们合成一个应用，
于是**系统声音在这台机器上永远不可控**。这不是理论缺陷，是当前正在发生的缺陷。

---

## 3. 数据目录隔离

- 默认行为不变：`SettingsStore.DirectoryPath = "E:\WEN Audio Bus Data"`。
- 新增：`WEN_AUDIO_BUS_DATA` 只在显式设置时改指向；空/未设置时与旧行为**逐字节一致**。
- 实测（21:31）：设置变量后启动产品 → 只创建 `E:\WEN Audio Bus V3 Data\settings.json`（918 B，全新），
  正式目录两个文件哈希前后**完全相同**（`b4489a14…`）。

## 4. 两个 Snapshot FAIL 的根因（基线复核要求）

`V2-7-MOD-011` / `V2-7-MOD-014` 红的原因在 `39cd344` 的提交信息里写得很清楚：

> chains and presets are no longer captured or restored (**SnapshotsEnabled=false**)
> until the plugin path is confirmed; nothing on disk is deleted

`PluginRackViewModel.cs:286` 是 `private static readonly bool SnapshotsEnabled = false;`，
它同时门住 `CaptureChains()`（:1305）、`CaptureSoon()`（:1540）和恢复分支（:1217，会显示
"快照功能已关闭：本次不读取、也不写入已保存的插件链"）。

复现方式（不需要真机音频）：
1. `dotnet run --project tools/WenBusVerify -c Release -- --repo <repo> --out <dir>` → 两条 MOD 必然 FAIL；
2. 或启动产品 → 插入插件 → 退出重进 → 链没了，状态栏显示那句中文。
这两条不是 V3 引入的回归，就是 **V3-4 的验收对象**（D-3 两步方案的第一步：先让加载失败可见）。

## 5. 事故：一次产品启动写到了正式数据目录（已回滚）

21:28 第一次带变量启动产品时，变量**没有传进进程**，于是它按默认路径写了正式目录：

- `settings.json`：`LastUiMode` 由 `Full` 被改成 `Compact`（只此一处实质字段，另有 `SavedUtc`）。
- 处理：用产品自己写下的 `settings.backup.json`（`LastUiMode=Full`）回滚，
  被写坏的版本另存为 `evidence/v3-0/settings-after-v3run.json` 留证。
- 为什么确认原值是 `Full`：隔离目录下的全新设置里 `LastUiMode=Compact`，说明 `Compact` 是产品默认值；
  那次运行中产品先写的是 `Full`，只能来自它读到的原始文件。
- 后续：变量传参方式改为命令行内联，隔离已复验通过（§3）。

**这是本次唯一一次碰到 V1/V2 用户数据，且已恢复。** 之后所有 V3 运行必须带 `WEN_AUDIO_BUS_DATA`。

---

## 6. V3-1 从这里出发（最小方案）

1. 给应用轨加**会话子行**：`AudioAppSnapshot` 携带 `IReadOnlyList<AudioSessionRow>`（instanceId / pid / state / vol / mute / 可控性与原因）。
2. 控制规则从「恰好 1 个才可控」改为「**每个会话各自可控**」；应用轨保留聚合控制（写它 = 写它名下全部会话）。
3. System Sounds 单独处理：它是 1 个应用 N 个端点会话，聚合控制即可，不能整体判死。
4. UI：完整 Mixer 与缩略界面共用同一套数据，子行可展开。
