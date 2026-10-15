# WEN Audio Bus — Product Constitution（产品宪法）

> **Status: RATIFIED（已生效）**
> 生效日期：Stage 0（2026-10-07）
> **最近修订：M6.5（2026-10-12）** —— 依据用户对 M6 四项冲突的正式裁决同步 V1 范围
> （C-1 Meter → V2；C-4 输出设备选择 → 移出 V1；C-2 完整设备热插拔 → 延后；
> C-3 WEN Audio Platform → 纳入 V1 并新增 §9），并明确端点音量与 Session 音量、
> 设备安全行为、Platform 兼容原则。
> 优先级：**本文件高于一切既有代码、设计草案与个人发挥。**
> 当代码与本文件冲突时，以本文件为准。

> **⚠️ V2 修订案已生效（A-V2-1，2026-10-15）** —— 见
> **[Product Constitution V2 Amendment.md](Product%20Constitution%20V2%20Amendment.md)**。
> 该修订案新增 §10–§19（Plugin-Driven DSP / DSP 状态机 / Clock Management /
> Latency Management / 实时处理约束 / V2 边界），并对本文件施加两处**范围限定**的变更：
> 1. **§3 低功耗硬要求**：新增受严格约束的**例外通道**（仅在用户显式启用插件且模块处于
>    `Active`/`Tail` 时生效；未启用插件时本文件 §3 原样生效）。
> 2. **§6 代码原则**：其中「禁止 Plugin 系统」「禁止 DSP Graph」两项，**限 V2 DSP 模块解除**；
>    DI 容器 / EventBus / MessageBus / 预建抽象**依然禁止**。
>
> **本文件 §1–§9 全部条款继续有效，无一条被废除。**
> V1 用户不插入任何插件时，产品行为与 1.0.0 **完全一致**。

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

- 一个「状态栏一点 → 快速面板 → 看到正在发声的 App → 调音量 / 静音 / 调主音量 → 收起」的
  **快速控制面板**。

> 注：「选择某个 App 的输出设备」**不属于 V1**（见 §4.1.1）；V1 的主音量作用于当前**默认输出端点**。

## 2. 核心理念

> **「设好，就不用管了。」**

WEN 平时只作为 **Control Plane（控制面）**存在；音频播放继续由 Windows 原生音频栈负责。
用户不需要「管理 WEN」，WEN 应该 **像壁纸一样放在那里**。

### 2.1 产品原则（M6.5 明确）

1. **Windows Core Audio First** —— 优先使用 Windows 原生 Core Audio 的公开、受支持接口。
2. **Tray First** —— 常驻托盘，不主动占屏。
3. **Compact Panel First** —— 默认形态是紧凑面板，完整 Mixer 是按需展开。
4. **App First** —— 应用（而非设备）是主要控制对象。
5. **Active First** —— 默认优先显示正在发声的应用。
6. **Remember the User** —— 记住用户的音量 / 静音 / 界面设置。
7. **Stay Quiet** —— 后台低 CPU、低内存增长、低唤醒、低磁盘活动。
8. **One Click** —— 常用操作尽量一次点击完成。
9. **Frozen Engine Boundary** —— Driver 与 WENAudioEngine 为冻结参考资产，不得修改或重新启用。

**默认音频路径**：`App → Windows Audio System → Physical/System Output`。
V1 不插入任何自有音频处理环节。

## 3. 低功耗硬要求

正常状态下必须满足：

- 低 CPU / 低内存 / 低功耗
- **无持续音频处理**
- **无持续 Loopback**
- **无持续 DSP**
- 空闲时不轮询音频设备、不启动音频线程

**任何违反本条的实现方案，无论功能多完整，一律不予采纳。**

## 4. Control Plane 与 Data Plane 的分离

### 4.1 Control Plane（V1 的实际内容）

V1 交付以下 Control Plane 能力：

- App 发现（谁在发声）
- App 名称 / 图标
- 音量（Per-App Volume）
- 静音（Per-App Mute）
- **Master Volume**（系统主音量 / 系统静音，作用于当前**默认输出端点**）
- Tray（托盘图标）
- Compact / Full Panel（紧凑 / 完整面板）
- Snapshot（配置快照）
- **基本的设备安全行为**（见 §4.4）
- **WEN Audio Platform 接入边界**（见 §9）

实现原则：**优先使用 Windows 原生 Core Audio 的公开、受支持接口。**

### 4.1.1 V1 明确不在范围内（V2 及以后）

> 以下项**不属于 V1**。不得在 V1 中以实验性功能、隐藏开关或默认关闭的形式偷偷纳入。

| 项 | 归属 | 依据 |
|---|---|---|
| **输出设备选择 / App 级输出路由** | **V2+** | 用户裁决 C-4（exclude）：Windows **无公开、受支持 API**，只能依赖未公开接口（`IPolicyConfig` / `IAudioPolicyConfigFactory`），风险不可接受 |
| **Meter（电平显示）** | **V2** | 用户裁决 C-1（later）：需要 Meter / Data Plane 能力，V1 不引入 |
| **完整设备热插拔（Device Hotplug）** | **V2+** | 用户裁决 C-2（defer）：V1 只做 §4.4 的最小安全行为 |

### 4.2 Data Plane（未来可选，非 V1）

- Loopback
- DSP
- EQ / Effects
- 音频路由
- 送入 DAW

**只有在用户主动需要时，才进入 Data Plane。**
**两者不得合并成一个永远运行的 Audio Engine。**

### 4.3 端点音量与 Session 音量的区别（M6.5 明确）

| | Master Volume | App Volume |
|---|---|---|
| 层级 | **端点（endpoint）级** | **Session 级** |
| 接口 | `IAudioEndpointVolume` | `ISimpleAudioVolume` |
| 作用对象 | 当前**默认输出设备** | 单个应用的一个音频会话 |

- 两者**不得混用**：Master Volume 不得写入 Session，App Volume 不得写入端点。
- 两者在 UI 上必须**明确分离**；在 Snapshot 中必须是**不同字段**。
- 修改其中一个**不得**改变另一个，也不得改变各应用之间的相对音量比例。

### 4.4 设备安全行为（V1 最小范围，M6.5 明确）

V1 **不是**完整的设备生命周期管理系统。V1 只保证：

1. 能检查当前默认输出设备是否仍然有效。
2. 默认输出设备发生变化时，按**最小必要逻辑**刷新 Master Volume 控制对象。
3. 设备暂时不可用时**安全降级**（不崩溃、不写入失效对象）。
4. 恢复后重新获取必要对象，并清理失效的 COM 对象与事件订阅。

V1 **禁止**：完整热插拔框架、复杂设备列表管理器、独立设备切换 UI、与 V1 无关的设备属性管理。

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

另见 §4.1.1：**输出设备选择 / App 级输出路由**、**Meter（电平显示）**、**完整设备热插拔** 亦不属于 V1。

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

---

## 9. WEN Audio Platform 兼容与集成原则（M6.5 新增）

> 依据用户裁决 **C-3（integrate）**：WEN Audio Platform 集成纳入 V1 范围。
> 但集成**必须以正式接口规范与真实实现为前提**，见 §9.4。

### 9.1 职责分离

| | WEN Audio Bus | WEN Audio Platform |
|---|---|---|
| 负责 | Windows 音频的应用与 Session 控制 | WEN 产品之间共享的身份、数据标准与协作能力 |

两者必须保持职责独立。Platform **不是** Loopback、**不是** Audio Bus 内部的音频引擎、**不是**虚拟声卡，**不得**被重新实现成 Audio Bus 的一个子模块。

### 9.2 身份体系分离（关键，不得违反）

**Asset Identity（Platform）与 App Identity（Audio Bus）是两个正交体系：**

| | Platform | Audio Bus |
|---|---|---|
| 身份对象 | 音频**资产**（文件 / 内容） | 正在运行的**应用** |
| 代表标识 | Asset ID（UUIDv7）、Content ID（`sha256:`） | 稳定 App Key（`exe:` / `proc:` / `sid:` / `inst:` / `sys:sounds`） |

- **严禁将 App Identity 映射为 Asset ID。**
- **严禁**将 PID 或 Audio Session ID 作为长期身份。
- **不得**强迫 Audio Session 使用资产管理 ID。
- Audio Bus 不负责管理 Sound Library 的文件资产（去重 / Asset ID / Content ID / 音效元数据均不属于 Audio Bus）。

### 9.3 独立性硬要求

- **Audio Bus 不得依赖 Platform 才能启动。**
- Platform 不存在 / 不可用 / 启动失败 / 接口版本不兼容 / 超时 / 数据格式异常时，Audio Bus 必须**完全独立正常工作**。
- Platform **不得**成为 Windows 音频控制的必要条件。
- Platform 不可用时，不得产生无意义的后台活动。

### 9.4 集成前提（必须同时满足，缺一不可）

1. 存在 **正式接口级规范**（API Schema / JSON-RPC 方法定义 / Named Pipe 协议 / 事件定义 / 应用注册规范）。
2. 存在 **真实可运行实现**。

**仅概念级约定**（例如 Asset ID=UUIDv7、Content ID=`sha256:`、Named Pipe `\\.\pipe\WEN.Audio.Platform.<version>`、JSON-RPC 2.0、SQLite WAL Event Sourcing、Task State Machine、三独立版本号）**不足以**开展真实集成。

- **不得**自行猜测 Platform API。
- **不得**自行发明 JSON-RPC 方法、参数、消息结构或事件名称。
- **不得**用 Mock 测试冒充真实 Platform 集成。
- 缺少规范或实现时，相关项标记为 **BLOCKED**，并如实报告 V1 封版前需要解决的外部依赖。

### 9.5 禁止

- 修改 WEN Audio Platform 项目或其他 WEN 产品（除非用户另行授权）。
- 为 Platform 引入复杂 DI / EventBus / MessageBus / Plugin Framework / 多层抽象。
- 自创 SDK / 自创网络协议 / 引入微服务 / 自创插件市场。
- 把 Platform 的全部功能提前放进 Audio Bus。
- 把 Asset ID 强塞进 Audio Session。
