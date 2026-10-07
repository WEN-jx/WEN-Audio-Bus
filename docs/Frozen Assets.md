# WEN Audio Bus — Frozen Assets（冻结资产）

> **Status: FROZEN / HISTORICAL**
> 冻结日期：M1（2026-10-08）
> 冻结范围：`archive\Driver\`、`archive\WENAudioEngine\`

---

## 0. 冻结含义（三条铁律）

1. **不修改**：不得改动 `archive\` 下任何文件的**内容**。
2. **不引用**：`src\` 下活跃工程**不得**以任何方式引用 / 依赖 / Include / ProjectReference 冻结资产。
3. **不删除**：冻结资产作为历史与参考保留；**未经上层明确批准不得删除**。

冻结资产 **不参与** V1 构建，**不属于** V1 架构。

---

## 1. `archive\Driver\` — 微软 SysVAD 示例副本

| 项 | 内容 |
|---|---|
| 来源 | 微软官方 `Windows-driver-samples\audio\sysvad` |
| 性质 | 完整复制，仅改名（`TargetName=WENAudioBus`、INX 字符串改为 "WEN AUDIO BUS"、`minipairs.h` 端点裁剪） |
| WEN 业务代码 | **零**。在 `.cpp` / `.h` 中搜索 WEN 符号 **0 命中** |
| 是否安装过 | **从未安装**（PnP 枚举未发现任何 WEN / SYSVAD 设备） |
| 是否可编译 | **当前不可编译**（环境问题，见下） |
| 文件数 | 199（含 3 个被 `.gitignore` 忽略的 `.vcxproj.user`） |

### 1.1 已知环境问题（不属于本阶段修复范围）

- VS 18.10.2 Community 仅安装 `v145` 工具集；
  缺 `WindowsKernelModeDriver10.0` / `WindowsApplicationForDrivers10.0`（WDK 的 VS 集成未安装）。
- 报错 **MSB8020**。
- WDK 内容位于 `E:\Windows Kits\10`（Include/Lib 22621、26100、28000 + `build/10.0.28000.0`）齐全，
  缺的仅是 VS 集成。
- 时间线：9/20 原 sample 用该工具集编译成功 → 9/24 VS18 重装后驱动再也编不出。
- **M0/M1 规则禁止修复此问题。此处仅记录。**

### 1.2 已知脚本缺陷（记录，不修复）

`archive\Driver\brand_and_minimize.py` 存在静默失败缺陷：

- 匹配 `PENDPOINT_MINIPAIR  g_CaptureEndpoints[]`（两空格），但文件中实际为一空格；
- 导致 **采集端点裁剪被静默跳过**。
- 该脚本含项目内唯一的硬编码绝对路径 `E:\Visualstudio\WENAudioBus\Driver`。

---

## 2. `archive\WENAudioEngine\` — 原型引擎

| 项 | 内容 |
|---|---|
| 性质 | 控制台测试程序（845 行） |
| 采集方式 | 进程回环 `VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK` |
| 是否可出声 | **否**。全文件无 `IAudioRenderClient`，`m_mixBuffer` 算完即丢弃 |
| 与 Driver 的关系 | **零连接**。两者之间无 IPC / 共享内存 / 环形缓冲桥接 |
| 「测试报告」性质 | **硬编码字符串**（`Crash: NO`、`PASS` 等），**非真实断言** |
| 文件数 | 6（含 1 个被忽略的 `.vcxproj.user`） |

### 2.1 处置结论：PAUSE（暂停 / 冻结）

- **不删除、不重构**，冻结为**参考实现**。
- 原因：其「虚拟驱动 + 常驻引擎」路线与产品宪法要求的轻量 Control Plane **不是同一条路**。

### 2.2 可复用资产（未来可参考，非直接调用）

| 资产 | 位置（原型内） | 说明 |
|---|---|---|
| `DiscoverAudioSessions()` | 第 85–135 行 | 音频会话枚举思路 |
| `GetProcessNameById()` | 第 60–77 行 | 进程名解析 |
| `AudioRingBuffer` | 第 140–246 行 | 环形缓冲 |
| `ChannelAudioInterfaceCompletionHandler` | 第 251–284 行 | 完成回调 |
| `AudioChannelInstance::Start()` | 第 411–478 行 | 通道启动 |
| `AudioMixer` | 第 521–621 行 | 混音器 |

> 复用资产仅供**参考其思路**。V1 若要使用，必须在 `src\` 内**重新实现**，不得直接引用冻结代码。

---

## 3. 冻结区清单

| 路径 | 冻结标记 | 状态 |
|---|---|---|
| `archive\FROZEN.md` | 冻结声明文件 | ACTIVE |
| `archive\Driver\` | 见 `archive\FROZEN.md` | FROZEN / HISTORICAL |
| `archive\WENAudioEngine\` | 见 `archive\FROZEN.md` | FROZEN / HISTORICAL |
