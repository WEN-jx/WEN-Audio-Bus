# WEN Audio Bus

Windows 音频总线应用：按音频会话抓取系统 / 应用声音，经内置 VST3 插件处理链加工后，再路由到指定的物理输出设备。

- 平台：Windows 10 / 11 x64
- 运行时：.NET 10（`net10.0-windows`）+ WPF
- 音频后端：WASAPI（进程环回抓取 + 默认输出设备共享模式渲染，无独占模式、无重采样、无内核驱动）
- 插件：自研 VST3 宿主，通过独立子进程桥接（共享内存 + 命名事件）隔离加载，不依赖 Steinberg 官方 SDK
- 不捆绑任何第三方商业插件，插件由用户自行安装并提供路径

## 版本状态

| 版本 | 状态 | Git 标记 | 安装包实际编译自 | 说明 |
| --- | --- | --- | --- | --- |
| 1.0.0 | 已发布 | `v1.0.0` → `9e8fb28` | `9e8fb28` | 交付文档完整 |
| 2.0.0 | 已发布 | `v2.0.0` → `39cd344` | `39cd344`（2026-10-25） | 文档记录的发版点与产物不一致，见下方说明 |
| 3.0.0 | 已发布 | 未打 tag | `2836beb` | V3 全部阶段；374 条用例 371 通过、0 失败、3 阻塞，安装卸载端到端 18/18；见 `docs/V3/V3-FINAL-REPORT.md` |
| 3.0.19 | 已发布 | `v3.0.19` | 同 `v3.0.19`（2026-11-04） | 插件参数第一次真正到达声音；见 `docs/release/V3-Release-Notes.md` |
| 4.0.0 | **当前版本** | 工作区 | 本地构建 | WEN Studio Design System v1 界面重构、音频引擎与桥接稳定性修复及版本统一对齐 |

### 关于 V1 的两个提交

- `4feb620` — `feat(v1-s7): seal V1 at 1.0.0 …`，V1 的**封版提交**。
- `9e8fb28` — `docs(v1-s7): record the final acceptance supplement`，**1.0.0 安装包的实际编译点**。

`v1.0.0` 标签指向 `9e8fb28`，以保证 tag 与分发产物可对应。

### 关于 2.0.0 的重要说明

- `docs/release/V2-Release-Notes.md` 记录 2.0.0 于 **2026-10-17** 在提交 `3370f0c` 发布。
- 但实际分发的 `WEN-Audio-Bus-2.0.0-Setup.zip` 编译自 **`39cd344`（2026-10-25）**，比 `3370f0c` 晚 **37 个提交**，其中包含 V2-7 阶段的后续改动。
- 由于「文档记录的发版点」与「实际产物来源」无法一一对应，`v2.0.0` 标签**指向实际构建提交 `39cd344`**，与 `v1.0.0` 采用同一规则：**tag 对齐分发产物，而不是文档记录的封版点**。
- 需要强调的是：`39cd344` 是 2.0.0 安装包的**构建来源**，**不是**文档意义上的 2.0.0 发布提交。文档记录的发布点仍是 `3370f0c`。这一处版本记录不一致**尚未修复**，保留在案，待版本边界重新对齐后处理。
- 2.0.0 安装包的 SHA-256 记录见 Release 资产中的 `SHA256SUMS.txt`。

## 仓库结构

```
WENAudioBus.slnx     解决方案入口
src/WenAudioBus/     主程序（WPF）
archive/             冻结资产
  Driver/            微软 SysVAD 虚拟音频驱动样本（MS-PL，仅作参考，不参与构建）
  WENAudioEngine/    早期引擎实现存档
tools/               辅助工具
  WenBusVerify/      自动化验证 / 回归工具
  WenBusRouter/      音频路由原型
  WenAudioProbe/     会话采集探针
packaging/           打包、安装、卸载、发布校验脚本
docs/                设计文档、阶段记录、发布说明
  release/           面向用户的 V1 / V2 说明与已知限制
```

## 构建

需要 .NET 10 SDK 与 Windows 10/11。

```powershell
dotnet build WENAudioBus.slnx -c Debug
dotnet run --project src/WenAudioBus/WenAudioBus.csproj
```

生成安装包（需要 .NET 10 SDK，详见 `packaging/Build-Release.ps1`）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File packaging/Build-Release.ps1
```

## 已知限制

- `docs/release/V1-已知限制.md`
- `docs/release/V2-已知限制.md`

V2 中部分能力（虚拟音频设备、多轨）仍处于原型或验证阶段，尚未达到正式发布标准，详见 `docs/V2/` 下的阶段报告。

## 许可证

本项目代码 **保留所有权利（All rights reserved）**，详见 [LICENSE](LICENSE)。

仓库中 `archive/Driver/` 为微软官方示例代码，按 **MS-PL** 许可分发，其归属与许可条款见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
