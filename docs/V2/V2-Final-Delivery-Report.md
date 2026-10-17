# WEN Audio Bus V2 — 最终交付报告

| 项目 | 内容 |
|---|---|
| 报告日期 | 2026-10-17 |
| 版本 | **2.0.0**（阶段 V2） |
| 仓库 | `E:\Visualstudio\WENAudioBus`（分支 `main`，HEAD `3370f0c`，工作区干净） |
| 依据 | 用户《WEN Audio Bus V2 — 全量连续开发授权（直至正式交付）》第八节 18 项 |
| 结论 | **18 项中 15 项完成；第 7、11 项部分完成；第 5 项（核心的应用音频接管）受一项产品边界裁决阻塞。因此 V2 未达「全部完成」，不宣布开发完成。** |

> 按授权第八节末段：「如果某项受外部条件限制而无法完成，必须如实列明具体阻塞、已完成部分、证据和所需条件，不得将其标为完成。」
> 本文件即按此要求编写。**第 5 项需要你做一次裁决**（见 §2），其余工作已全部落地。

---

## 1. 18 项逐条对照

| # | 交付条件 | 状态 | 证据 / 说明 |
|---|---|---|---|
| 1 | 完整的 V2 正式产品代码 | ✅ | 10 个提交（`e9ab0b7`…`3370f0c`）；`src/` 82 个受版本控制的文件；V2 新增 `Core/Dsp`（13）、`Core/Plugins`（12）+ `Bridge`（8）、`PluginHost`（3）、机架 VM/视图/主题 |
| 2 | 可安装、可运行的 Windows 正式发布版本 | ✅ | `WEN-Audio-Bus-2.0.0-Setup.zip`（60.5 MB，自包含 x64）；端到端 E2E-01/02/03/09 实测安装并启动 |
| 3 | 正式安装包及卸载、升级、恢复方案 | ✅ | `packaging/Install.ps1`、`Uninstall.ps1`、`Build-Release.ps1`；E2E-12…16 实测卸载无残留且数据保留；升级与回退方案见 `docs/release/V2-安装升级卸载与数据保护.md` §2/§6 |
| 4 | 完整 VST3 插件宿主 | ✅ | V2-3（`ae3e9dc` + `45373e1`，27/27）：扫描 / 加载 / 实例化 / 处理 / 卸载 / 参数 / 状态 / 尾音 / 延迟 / 链管理 / GUI / **进程隔离** / 崩溃遏制（杀进程后 508 ms 内恢复、引擎仍 Active） |
| 5 | **真正可工作的应用音频接管和独立分轨** | ❌ **未完成（BLOCKED）** | 机制层**已实测**：E-R1 6/6，原声抑制 **40.7 dB**、跨端点逐应用隔离 **71.9 / 69.1 dB**；但**产品化未启用**。阻塞点是一个**产品边界裁决**，见 §2 |
| 6 | 多轨 DSP 混音和 Master Bus | ✅ | V2-5（`86a40a0`）：最多 64 轨，逐轨处理后在求和点汇总，**Master Bus 在求和之后**；MIX-010 60 s 处理堆增量 **0 B** |
| 7 | Clock Management 与 Latency Management | ⚠️ **部分** | **Latency ✅**：V2-4（`b95fca8` + `2480a36`）六类延迟模型、逐轨 PDC、毫秒级手动覆盖、链变化重规划。**Clock ⚠️**：分数位置累加器、32 taps 重采样（90.7 dB）只在原型验证；**产品内无时钟管理模块** —— 因为没有接管路径，采样率转换与设备时钟对齐没有作用对象 |
| 8 | 完整 UI、托盘与 Snapshot | ✅ | V1 托盘/紧凑面板/完整 Mixer 不变；V2-7（`b52f83f`）插件机架；V2-6（`ca5cb7a`）Snapshot 扩展（链 + 参数 + 延迟覆盖 + 侧车） |
| 9 | V1 回归测试结果 | ✅ | V1 用例 145 例 → **143 PASS / 0 FAIL / 2 BLOCKED**（`E:\Temp\wenbusverify\v2s8\verify-report.json`）；与 V1 封版时一致 |
| 10 | V2 自动化测试和隔离环境测试报告 | ✅ | V2 用例 143 例 → 142 PASS / 0 FAIL / 1 BLOCKED；各阶段报告 `docs/stage-reports/`（V2-2…V2-8） |
| 11 | 真实性能与稳定性测试报告 | ⚠️ **部分** | DSP：757× 实时、60 s 堆增量 0 B、休眠后处理链调用 0 次、Standby 重启 5.0 µs、空闲 0 缓冲；跨进程音频最大误差 **2.98E-008**；故障遏制 **508 ms**。**缺**：2 小时以上长稳（M-08）、真实设备下的持续负载 |
| 12 | 驱动和第三方组件的许可、签名、分发说明 | ✅ | `E:\V2Lab\deliverables\` ⑫ 方案调查、⑬ 对比、⑯ 安装卸载升级恢复、⑰ 签名与商业分发；产品侧声明见 `docs/release/V2-已知限制.md` §5 与 `V2-虚拟音频设备接入指引.md` §2 |
| 13 | 用户安装和使用手册 | ✅ | `docs/release/V2-安装升级卸载与数据保护.md`、`V2-用户使用说明.md`、`packaging/README.txt` |
| 14 | 发布说明及版本信息 | ✅ | `docs/release/V2-Release-Notes.md`；`BUILD-INFO.txt`（版本/提交/哈希）；版本在 9 个来源 + 二进制一致（E2E-18） |
| 15 | 已知问题和功能边界 | ✅ | `docs/release/V2-已知限制.md`（13 条插件限制、13 条未验证项、V1 遗留限制现状、安全边界） |
| 16 | 集中验收清单 | ✅ | `docs/V2/V2-Manual-Acceptance-Checklist.md`（M-01…M-14，含逐项回退方式） |
| 17 | Git 提交记录和干净工作区 | ✅ | 10 个提交，`git status --short` 为空 |
| 18 | 完整的交付目录与文件清单 | ✅ | 见 §4 |

**统计**：✅ 15 · ⚠️ 2（第 7、11 项，部分完成）· ❌ 1（第 5 项，阻塞）。

---

## 2. 第 5 项：具体阻塞、已完成部分、所需条件

### 2.1 阻塞点是什么

要把「别的应用的声音」送进 WEN 的处理链，必须解决两件事：

| 环节 | 状态 |
|---|---|
| **捕获**该应用的音频，且逐应用分离 | ✅ 已解决：Windows 原生 **Process Loopback**，原型 6/6 实测，跨端点隔离 71.9 / 69.1 dB |
| **让该应用的声音不从默认端点出来**（否则原声与处理结果重复播放） | ❌ **未解决**：唯一可行的「逐应用改输出设备」需要**非公开接口** |

具体冲突：

- 逐应用改输出设备的旧接口是 **`IPolicyConfig`**（CLSID `870AF99C-171D-4F9E-AF0D-E63DF40C2BC9`），新路径是 **`IAudioPolicyConfigFactory`** —— **两者都是非公开接口**。
- V1 宪法裁决 **C-1** 明文规定：**「禁用 `IPolicyConfig` 等非公开接口」**。该裁决至今有效。
- 「把虚拟线缆设为系统默认设备」可以让所有应用默认进入，但**你已在授权第六节明令禁止修改默认音频设备**。

所以这不是技术没做出来，而是**缺一次授权层面的选择**。

### 2.2 已完成的部分（可直接复核）

| 事项 | 证据 |
|---|---|
| 接管死结的绕开方式已找到并实测 | `E:\V2Lab\deliverables\15-应用独立音频接管验证.md`；6/6 PASS |
| 原声确实不泄漏 | 440 Hz 带内 −14.5 dB → **−55.2 dB**（静音基线 −55.3 dB），抑制 **40.7 dB** |
| 逐应用隔离 | 71.9 / 69.1 dB |
| 捕获与端点无关 | 送非默认端点 rms 0.173610 / peak 0.250000，对照 0.173595 / 0.250000 |
| 处理侧全部就绪 | 多轨混音、Master Bus、VST3 宿主、PDC、五态生命周期、Snapshot 全部已交付并可运行 |

也就是说：**链的另一半已经建好了，只差「把音频引进来」这一步的授权。**

### 2.3 三个可选方案

| 方案 | 做法 | 风险 | 需要什么 |
|---|---|---|---|
| **A. 修订 C-1 的适用范围**（推荐） | 在宪法修订案中把 C-1 的禁令**限定在 V1 范围**，V2 新增「逐应用路由」条款，允许使用 `IPolicyConfig` / `IAudioPolicyConfigFactory` 做**仅对用户选中应用**的路由 | 依赖非公开接口：Windows 更新可能改变行为，需要版本探测与失败回退；不修改默认设备，影响面限于被选中的应用 | **一次正式宪法修订裁决**（A-V2-2） |
| **B. 引导用户手动路由**（零非公开接口） | WEN 不路由；由你在 **Windows 11 设置 → 系统 → 声音 → 音量合成器** 里把该应用的输出改到虚拟线缆，WEN 只做捕获 + 处理 + 渲染 | 每个应用一次性手工设置；Windows 10 无此逐应用选项；用户体验依赖手动步骤 | 仍需虚拟音频设备；**不需要**任何裁决 |
| **C. 设为系统默认设备** | 虚拟线缆做默认设备，所有应用默认进入 | 全局改变系统默认输出；**你已明令禁止** | 不可选 |

### 2.4 我的建议

**A + B 并存**：默认走 B（零非公开接口，任何 Windows 版本都能用，只是要手工设一次），
在 Windows 11 上若你同意修订 C-1，则自动完成路由（A）。

无论选哪条，都还需要**一个虚拟音频设备**（第三方 VB-CABLE 或你机器上已有的闲置静默端点）——
安装驱动同样需要你单独授权，`docs/release/V2-虚拟音频设备接入指引.md` 已写好流程与回退。

**在你给出裁决前，我不会：** 安装/启用驱动、改默认音频设备、启用 Test Signing、关 Secure Boot、改 MOTU/ASIO/Pro Tools 设置。

---

## 3. 为什么现在停在这里（而不是继续写接管代码）

1. **架构由裁决决定**：A 与 B 的代码结构不同（A 需要路由管理器与设备策略，B 只需要捕获 + 提示）。
   先写再改，就是 V2-2 那次「命名不合规整体返工」的重演。
2. **写了也验不了**：没有静默端点就没有端到端可跑的路径。按本项目纪律，那样的代码只能标 `NOT VERIFIED`，
   而「把未验证的东西写成已完成」正是授权第四节明令禁止的。
3. **不拖累已封板的 2.0.0**：当前发布包 18/18 端到端通过、288 例零 FAIL。
   在最后一刻塞入无法验证的大块代码，风险远大于收益。

其余 17 项已经全部落地，随时可继续。

---

## 4. 交付目录与文件清单

### 4.1 发布产物

```
E:\WEN Audio Bus Releases\
    WEN-Audio-Bus-2.0.0-Setup\          安装包目录（可解压即用）
        Install.cmd / Install.ps1        每用户安装器（免管理员，只写 HKCU）
        Uninstall.cmd / Uninstall.ps1    卸载器（数据目录不动）
        Payload\                         自包含 x64 程序（401 文件 / 147 688 791 B）
        README.txt                       快速上手
        BUILD-INFO.txt                   版本 / 提交 / 哈希
        SHA256SUMS.txt                   包内逐文件校验和
        V2-*.md (5) + V1-*.md (6)        发布文档
    WEN-Audio-Bus-2.0.0-Setup.zip        60.5 MB
    SHA256SUMS.txt                       覆盖 zip + 包内每个文件
    WEN-Audio-Bus-1.0.0-Setup\ (+.zip)   上一版本，用于回退
```

### 4.2 仓库

| 目录 | 内容 |
|---|---|
| `src/WenAudioBus/` | 产品工程（82 文件）：`Core/{Audio,Apps,Settings,Dsp,Plugins,ProductInfo}`、`PluginHost`、`Integration`、`Platform`、`ViewModels`、`Views`、`Themes`、`Controls` |
| `tools/WenBusVerify/` | 零依赖验证器（24 文件，288 用例） |
| `packaging/` | 安装器 / 卸载器 / 发布构建 / **端到端验证器** |
| `docs/` | 宪法 + 修订案、Stage 记录、阶段报告（25）、发布文档（12）、`V2/`（本报告 + 验收清单） |

### 4.3 测试证据

| 文件 | 内容 |
|---|---|
| `E:\Temp\wenbusverify\v2s8\verify-report.json` | 288 例（285 PASS / 0 FAIL / 3 BLOCKED） |
| `E:\Temp\wenbusverify\v2s8\V2-8-e2e.json` | 安装/启动/卸载端到端 18/18 |
| `docs/stage-reports/V2-2…V2-8_*.md` | 各阶段报告（含未验证项与回滚方案） |

### 4.4 提交记录（V2 期间 10 个）

```
3370f0c feat(v2-8): ship 2.0.0 as a verifiable per-user package
b52f83f feat(v2-7): edit plugin chains in the mixer and keep them across restarts
ca5cb7a feat(v2-6): carry plugin chains and their presets in the settings snapshot
86a40a0 feat(v2-5): mix many tracks and apply the master bus after the sum
2480a36 docs(v2-4): report the plugin chain and the delay compensation
b95fca8 feat(v2-4): chain plugins and align the tracks by delay compensation
45373e1 feat(v2-3): host VST3 plugins in a separate process, and stop cutting reverb tails
ae3e9dc feat(v2-3): add the in-process VST3 plugin host
3cc0022 feat(v2-2): add the DSP engine core with the ratified five-state lifecycle
e9ab0b7 docs(v2-constitution): ratify the V2 DSP amendment and register it
```

---

## 5. 未验证项索引（全部集中在验收清单）

`docs/V2/V2-Manual-Acceptance-Checklist.md` 的 M-01…M-14 覆盖：
托盘交互、显示缩放、干净机器首装、SmartScreen、1.0.0→2.0.0 升级、真实商业插件、
插件崩溃隔离、长时间运行、延迟修正听感、虚拟音频设备、MOTU 听感、Pro Tools/ASIO 共存、
回退到 1.0.0、卸载后数据仍在。

每项都写了「为什么只能你做」「怎么做」「通过标准」「**怎么撤回**」。
