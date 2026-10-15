# WEN Audio Bus — Docs Index

| 文件 | 内容 | 状态 |
|---|---|---|
| [Product Constitution.md](Product%20Constitution.md) | 产品宪法（**最高优先级**） | RATIFIED（M6.5 修订；含 V2 修订案指针） |
| [Product Constitution V2 Amendment.md](Product%20Constitution%20V2%20Amendment.md) | **V2 宪法修订案**（Plugin-Driven DSP / DSP 状态机 / Clock / Latency / 实时边界 / V2 边界） | **RATIFIED（A-V2-1，2026-10-15）** |
| [Architecture Baseline.md](Architecture%20Baseline.md) | 架构基线与分层边界 | ESTABLISHED（M1；M2–M5 增补；M6.5 修订；M7–M11 更新） |
| [Frozen Assets.md](Frozen%20Assets.md) | 冻结资产说明 | FROZEN / HISTORICAL |
| [Stage Records.md](Stage%20Records.md) | 各阶段目标 / 产出 / 结论 / 基线提交 | 持续更新（至 M11） |
| [Proposals.md](Proposals.md) | 提案与未决项（**均未实现**） | Proposed / Future / Not Implemented / Rejected |
| [stage-reports/](stage-reports/) | 阶段正式报告（**M5 起**入库） | M5 – M11 已完成；含 `M9-M11_Stage_Summary.md` |
| [V2-0 Preconstruction Audit Prompt.md](V2-0%20Preconstruction%20Audit%20Prompt.md) | **V2-0 施工前完整审计 Prompt**（可直接交给外部执行者） | ISSUED（2026-10-15，**未执行**） |

## 阅读顺序建议

1. **Product Constitution** —— 先知道「产品是什么、不是什么」。
2. **Product Constitution V2 Amendment** —— 知道「V2 新增了什么、哪些 V1 禁令被限定解除」。
3. **Architecture Baseline** —— 再知道「代码怎么分层、红线在哪」。
4. **Frozen Assets** —— 知道「哪些是历史、为什么冻结」。
5. **Stage Records** —— 知道「已经做到哪一步」。
6. **Proposals** —— 知道「哪些只是想法、还没做」。
7. **V2-0 Preconstruction Audit Prompt** —— 知道「V2 开工前必须先验证什么」。
8. **stage-reports/** —— 需要细节时，读该阶段的正式报告。

## 重要约定

- 本 `docs\` 目录位于**项目仓库内**，随仓库版本化。
- **报告位置变更（自 M5 起）**：M0–M4 的正式审计报告（27 / 28 / 32 节）保存在项目目录**之外**的审计工作区，
  不污染项目仓库；**M5 及以后**的阶段报告改为入库，统一放在 `docs\stage-reports\` 下。
- 产品范围的最高依据是 **Product Constitution**；`Proposals.md` 中的任何内容**均不代表当前范围**。
