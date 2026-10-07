# WEN Audio Bus — Architecture Baseline（架构基线）

> **Status: ESTABLISHED（M1 建立）**
> 基线日期：M1（2026-10-08）
> 适用范围：V1（Control Plane）

---

## 1. 目录边界

```
WENAudioBus\
├─ src\
│   └─ WenAudioBus\            ← V1 唯一活跃工程（WPF）
├─ archive\
│   ├─ Driver\                 ← FROZEN / HISTORICAL（微软 SysVAD 示例副本）
│   └─ WENAudioEngine\         ← FROZEN / HISTORICAL（原型引擎）
├─ docs\                       ← 文档边界
├─ WENAudioBus.slnx            ← 解决方案（仅包含 src 下的活跃工程）
├─ NuGet.config                ← 仓库级 NuGet 配置（自包含，不依赖机器级回退源）
└─ .gitignore
```

**规则：`archive\` 为冻结区，内容不得修改。**

## 2. 分层边界（src\WenAudioBus）

```
View (XAML)
  │  只负责呈现，不接触任何 Windows 音频 API
  ▼
ViewModel
  │  呈现逻辑；保持薄；不接触任何 Windows 音频 API
  ▼
Service            ← V1 目前为空（尚无服务实现）
  │  未来唯一允许调用 Core Audio 的层
  ▼
Core               ← V1 目前仅含 ProductInfo（产品标识）
     未来承载 Core Audio 封装
```

### 2.1 依赖方向（单向，不得反向）

`View → ViewModel → Service → Core`

- View 不得直接引用 Service / Core 之外的音频能力。
- **任何 Windows 音频 API 调用只允许出现在 Service / Core 层，且必须由 ViewModel 通过接口调用。**

### 2.2 当前实际存在的类型（M1）

| 层 | 文件 | 类型 | 职责 |
|---|---|---|---|
| Core | `Core\ProductInfo.cs` | `ProductInfo` | 产品名称 / 版本 / 阶段（唯一事实来源） |
| ViewModel | `ViewModels\MainWindowViewModel.cs` | `MainWindowViewModel` | 呈现产品名 / 版本 / 阶段 / 边界说明 |
| View | `MainWindow.xaml(.cs)` | `MainWindow` | 窗口呈现，标题 `WEN Audio Bus` |
| App | `App.xaml(.cs)` | `App` | 应用入口 |

## 3. 明确禁止（M1 建立，V1 期间有效）

- 禁止 DI 容器
- 禁止 EventBus / MessageBus
- 禁止 Plugin 系统
- 禁止 DSP Graph
- 禁止「为了未来可能需要」而预建的抽象层
- 禁止巨型类（God Class）

## 4. 未决技术点（Not Implemented / Future）

| 项 | 状态 | 说明 |
|---|---|---|
| App 级输出设备切换 | **Future / 待可行性验证** | 依赖未公开接口 `IPolicyConfig` / `IAudioPolicyConfigFactory`，是 V1 唯一技术不确定点 |
| Service 层实现 | **Not Implemented** | M1 未创建任何服务实现 |
| 虚拟音频驱动 | **Not Implemented（且非默认架构）** | 见产品宪法第 5 条 |

## 5. 架构红线

- 不得把 Control Plane 与 Data Plane 合并成常驻 Audio Engine。
- 不得引入持续音频线程 / 持续 Loopback / 持续 DSP。
- 不得引入虚拟音频驱动作为 V1 基础。
