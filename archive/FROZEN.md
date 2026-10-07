# FROZEN / HISTORICAL — 冻结区

> **本目录及其子目录为冻结资产（FROZEN / HISTORICAL）。**
> 冻结日期：M1（2026-10-08）

---

## 铁律

1. **不修改** —— 不得改动本目录下任何文件的**内容**。
2. **不引用** —— `src\` 下活跃工程不得引用 / 依赖 / Include / ProjectReference 本目录任何内容。
3. **不删除** —— 未经上层明确批准不得删除本目录内容。

本目录 **不参与 V1 构建**，**不属于 V1 架构**。

---

## 内容

| 子目录 | 内容 | 性质 |
|---|---|---|
| `Driver\` | 微软 SysVAD 示例完整副本 | 历史参考。零 WEN 业务代码；从未安装；当前因缺 WDK VS 集成而不可编译（MSB8020） |
| `WENAudioEngine\` | 原型引擎（控制台，845 行） | 历史参考。结构上不能出声（无 `IAudioRenderClient`）；处置为 PAUSE |

---

## 为什么冻结

产品宪法（见 `docs\Product Constitution.md`）将 WEN 定义为
**Windows 音量合成器的增强型快速控制器（轻量 Control Plane）**。

- `Driver\` 代表「虚拟音频驱动」路线 —— 宪法明确：**虚拟音频驱动不是默认架构**。
- `WENAudioEngine\` 代表「常驻 Audio Engine」路线 —— 宪法明确：
  **Control Plane 与 Data Plane 不得合并成常驻 Audio Engine**。

两者与 V1 目标路线不同，故整体冻结保留，**不作为 V1 的基础**。

---

## 处置记录

| 资产 | 处置 | 决策依据 |
|---|---|---|
| `Driver\` | FROZEN | 非 V1 架构；零 WEN 代码；不可编译（环境问题，不修） |
| `WENAudioEngine\` | PAUSE / FROZEN | 路线冲突；结构上不能出声；保留为参考实现 |

详见 `docs\Frozen Assets.md`。
