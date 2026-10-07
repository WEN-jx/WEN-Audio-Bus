# WEN Audio Bus — Product Constitution（产品宪法）

> **Status: RATIFIED（已生效）**
> 生效日期：Stage 0（2026-10-07）
> 优先级：**本文件高于一切既有代码、设计草案与个人发挥。**
> 当代码与本文件冲突时，以本文件为准。

---

## 1. 产品定义

WEN Audio Bus 是 **Windows 音量合成器的「增强型快速控制器」**。

它 **不是**：

- 不是 DAW
- 不是 Voicemeeter / 虚拟声卡替代品
- 不是音频处理引擎
- 不是常驻 Audio Engine
- 不是路由矩阵 / Patchbay

它 **是**：

- 一个「状态栏一点 → 快速面板 → 看到正在发声的 App → 调音量 / 静音 / 选输出 → 收起」的
  **快速控制面板**。

## 2. 核心理念

> **「设好，就不用管了。」**

WEN 平时只作为 **Control Plane（控制面）**存在；音频播放继续由 Windows 原生音频栈负责。
用户不需要「管理 WEN」，WEN 应该 **像壁纸一样放在那里**。

## 3. 低功耗硬要求

正常状态下必须满足：

- 低 CPU / 低内存 / 低功耗
- **无持续音频处理**
- **无持续 Loopback**
- **无持续 DSP**
- 空闲时不轮询音频设备、不启动音频线程

**任何违反本条的实现方案，无论功能多完整，一律不予采纳。**

## 4. Control Plane 与 Data Plane 的分离

### 4.1 Control Plane（V1 的全部内容）

- App 发现（谁在发声）
- App 名称 / 图标
- 音量（Per-App Volume）
- 静音（Per-App Mute）
- 输出设备选择（Output Device）
- Master Volume
- Tray（托盘图标）
- Compact / Full Panel（紧凑 / 完整面板）
- Snapshot（配置快照）
- 设备热插拔（Device Hotplug）
- Meter（电平显示）

实现原则：**优先使用 Windows 原生 Core Audio。**

### 4.2 Data Plane（未来可选，非 V1）

- Loopback
- DSP
- EQ / Effects
- 音频路由
- 送入 DAW

**只有在用户主动需要时，才进入 Data Plane。**
**两者不得合并成一个永远运行的 Audio Engine。**

## 5. 虚拟音频驱动的定位

**虚拟音频驱动不是默认架构。**

> 不得因为项目中已经存在 SysVAD 示例，就认为 WEN 必须建立在虚拟声卡之上。

- Process Loopback 只能作为 **能力储备（capability reserve）**，
  不得作为普通工作模式。
- V1 不引入虚拟音频驱动。

## 6. 代码原则

- 简单、小而直接。
- **禁止**提前建立：DI 容器 / EventBus / MessageBus / Plugin 系统 / DSP Graph / 复杂抽象层。

## 7. V1 明确不做

EQ、VST3、APO、ASIO、Pan、环绕声、录音、虚拟麦克风、路由矩阵、Patchbay、音频数据处理。

## 8. 验证纪律

必须严格区分以下等级，**不得混用**：

| 等级 | 含义 |
|---|---|
| BUILD PASS | 编译通过 |
| TEST PASS | 自动化测试通过 |
| RUNTIME PASS | 实际启动并观察到预期运行行为 |
| REAL AUDIO PASS | 真实音频链路端到端验证通过 |
| PERFORMANCE VERIFIED | 性能已实测 |

**未实测的项目一律写 `NOT VERIFIED`，不得写 `PASS`。**
不得为了「让结果看起来好看」而添加未验证功能，或把未验证项写成 PASS。
