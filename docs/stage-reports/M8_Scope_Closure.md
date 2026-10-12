# WEN Audio Bus — M8 V1 范围收口（阶段报告）

> **Stage:** M8 — V1 范围收口：正式排除 App Output Device
> **授权依据:** 《WEN Audio Bus — V1 连续完成施工总指令（M6.5 → M14）》§四 M8 阶段目标 + 用户裁决 **C-4**
> **前置基线:** `24812dc`（M7 报告哈希回填，分支 `main`）
> **产出提交:** `d32e665`（注释修正） / `1284988`（报告）
> **日期:** 2026-10-12
> **性质:** **审计 + 范围收口。除一处过时注释修正外，未改动任何代码。**
> **结论:** **PASS** —— 代码中**不存在**任何 App 级输出设备切换的实现、接口声明、实验开关或误导性 UI；V1 范围正式收口。

---

## 1. 阶段目标与授权依据

M8 目标（施工单 §四）：**正式把 App Output Device（App 级输出设备切换）排除出 V1**，并检查代码中是否残留：

1. 实验性代码；
2. 未公开接口声明；
3. 误导性 UI（让用户以为可以切换 App 输出设备）。

若不存在，**只记录范围结论，不新增代码**。

依据：**用户裁决 C-4 = `exclude`** ——「不进入 V1；不使用 `IPolicyConfig`、`IAudioPolicyConfigFactory` 等未公开或非正式接口；不得以实验性、隐藏开关或默认关闭的形式偷偷纳入」；宪法 §4.1.1 排除表；宪法 §5 红线「不得依赖未公开音频接口」。

---

## 2. 范围与边界声明

| 项 | 说明 |
|---|---|
| 本阶段做 | 静态审计 + 记录范围结论 + 修正 1 处因 M7 而过时的代码注释 |
| 本阶段**不**做 | **不新增任何功能**；不实现输出设备切换；不添加占位接口；不改动 M0–M7 既有行为 |
| 不涉及 | 运行期验证（本阶段为纯静态收口；且环境阻塞见 M7 §10） |

---

## 3. 前置状态核对

| 检查项 | 结果 |
|---|---|
| 分支 | `main` |
| 前置 HEAD | `24812dc` |
| `git status --short` | **空** |
| M7 状态 | 产品 `9da0562` / 报告 `420cf2f` / 哈希回填 `24812dc`，均已提交 |

---

## 4. 审计方法

对 `src\WenAudioBus\` 全量执行五类扫描（`.cs` + `.xaml`）：

| # | 扫描目标 | 模式 |
|---|---|---|
| 1 | 未公开 / 路由接口 | `PolicyConfig`、`SetDefaultEndpoint`、`SetDefaultAudioEndpoint`、`IPolicyConfig`、`RouteTo`、`OutputDevice` |
| 2 | 设备选择类 UI | `ComboBox`、`ListBox`、`Selector`、`设备`、`Device` |
| 3 | 实验性 / 隐藏开关 | `Experimental`、`FeatureFlag`、`#if`、`Hidden`、`DefaultOff` |
| 4 | 设备枚举的全部实际用法 | `IMMDeviceEnumerator`、`GetDefaultAudioEndpoint`、`EnumAudioEndpoints` |
| 5 | 全部用户可见文本 | XAML 中的 `Text=` / `Content=` / `Header=` |

---

## 5. 审计结果（逐项）

### 5.1 未公开 / 路由接口 —— **零残留**

- `IPolicyConfig`、`IAudioPolicyConfigFactory` **仅出现在** `CoreAudioInterop.cs` 第 42–44 行的「**Deliberately absent**」注释里（即：明确列出「本产品不声明这些接口」）。
- `SetDefaultEndpoint` / `SetDefaultAudioEndpoint`：**全仓 0 命中**。
- 结论：**不存在任何未公开接口的声明或调用。**

### 5.2 设备选择类 UI —— **零残留**

- 无 `ComboBox` / `ListBox` / `Selector`。
- 唯一含「设备」字样的 UI 文本是主音量控件的提示：「系统主音量（**当前默认输出设备**，0–100%）」——这是**准确描述**，不含任何「可选择设备」的暗示。

### 5.3 实验性 / 隐藏开关 —— **零残留**

- `Experimental` / `FeatureFlag` / `#if` / `DefaultOff`：**全仓 0 命中**。
- 结论：**不存在以实验性、隐藏开关或默认关闭形式夹带的能力。**

### 5.4 设备枚举的实际用法 —— **只读，从不写**

| 用法 | 位置 | 性质 |
|---|---|---|
| `EnumAudioEndpoints(eRender, Active)` | `AudioSessionDiscovery.SyncDevices` | **只读枚举**活跃渲染端点（M2 建立） |
| `GetDefaultAudioEndpoint(eRender, eConsole)` | `MasterVolumeController.Start` | **只读取得**当前默认端点（M7 建立） |

**全仓没有任何「设置 / 切换默认设备」的调用。** 这从代码层面证明：WEN 从不改变默认输出设备，也从不把某个 App 路由到别的设备。

### 5.5 用户可见文本 —— 与 V1 范围一致

逐条核对全部可见文本（版本行、作用域声明、通道标签、主音量分区、托盘菜单、页脚提示），**未发现任何承诺输出设备切换的表述**。`BoundaryText` 明确写着：

> "It never changes which device is the default, never routes one application to a different device, and the audio path itself is untouched: no capture, no loopback, no processing."

---

## 6. 发现的过时陈述与处置

| # | 位置 | 问题 | 处置 |
|---|---|---|---|
| 1 | `Core\Audio\SessionVolumeControl.cs` 类注释 | M7 之后**已不成立**的两句话：「this type is the **only** place that writes to Windows audio」「WEN **never** touches the endpoint (system master) volume or the output device」 | **已修正**：改为「唯一写入 **session** 音量」，并指向 `EndpointVolumeControl`（M7），强调两者互不代写 |

> 这是**注释准确性**修正，**不是**行为或接口变更；不违反 M8「不新增代码」的约束。修正内容与宪法 §4.3 一致。

---

## 7. 与产品宪法 / 裁决的对应

| 依据 | 落实 |
|---|---|
| 裁决 **C-4 = exclude** | 代码零残留、零占位、零实验开关（§5.1、§5.3） |
| 宪法 §4.1.1 排除表（输出设备选择 / App 级输出路由 → V2+） | 与代码实际状态一致 |
| 宪法 §5 红线（不得依赖未公开音频接口） | 静态扫描通过（§5.1） |
| `Proposals.md` **P-5 = Rejected for V1** | 与代码实际状态一致，无需修改 |

---

## 8. 验证与证据（严格分级）

| 等级 | 适用 | 结果 |
|---|---|---|
| **静态审计 PASS** | 是 | **PASS** —— 五类扫描全部通过，结论见 §5 |
| **BUILD PASS** | 是 | **PASS** —— 注释修正后重新构建：0 警告 0 错误（输出至项目外 `m7build\`） |
| TEST / RUNTIME / REAL AUDIO / PERFORMANCE | 是 | **未执行 → NOT VERIFIED**（本阶段为纯静态收口；且环境阻塞见 M7 §10） |

### 8.1 可复现证据

```
grep -rn "PolicyConfig|SetDefaultEndpoint|SetDefaultAudioEndpoint|IPolicyConfig|RouteTo|OutputDevice" --include=*.cs --include=*.xaml .
→ 仅注释（CoreAudioInterop.cs:44「Deliberately absent」列表）与文档性注释；无声明、无调用

grep -rn "Experimental|FeatureFlag|#if |Hidden|DefaultOff" --include=*.cs .
→ 无

grep -rn "ComboBox|ListBox|Selector" --include=*.xaml .
→ 无

grep -rn "IMMDeviceEnumerator|GetDefaultAudioEndpoint|EnumAudioEndpoints" --include=*.cs .
→ EnumAudioEndpoints（只读枚举）、GetDefaultAudioEndpoint（只读取得）；无任何 Set* 调用

dotnet build src/WenAudioBus/WenAudioBus.csproj -c Release -o "E:\WorkBuddy Ai\2026-10-07-22-45-20\m7build"
→ 已成功生成。0 个警告 0 个错误
```

---

## 9. NOT VERIFIED 清单

| 项 | 状态 | 说明 |
|---|---|---|
| 运行期不存在输出设备切换入口 | **NOT VERIFIED** | 静态审计已证明代码层无该能力；未运行产品复核 UI 实际呈现 |
| 全仓无第三方依赖 | 已由构建配置静态证明 | `WenAudioBus.csproj` 无任何 `PackageReference` |

> 本阶段的核心结论（**代码中不存在 App 输出设备切换**）是**静态可判定**的，不依赖运行期验证。

---

## 10. 范围结论（正式声明）

> **WEN Audio Bus V1 不支持按 App 切换输出设备，也不支持 App 级输出路由。**
>
> - 该能力依赖 Windows **未公开**接口（`IPolicyConfig` / `IAudioPolicyConfigFactory`），与产品宪法「优先使用 Windows 原生 Core Audio 的**公开、受支持**接口」冲突，经用户裁决 **C-4** 排除出 V1。
> - 代码中**不存在**该能力的实现、接口声明、占位、实验性开关或默认关闭的隐藏路径。
> - 该能力保留为 **V2+ 历史提案**（`docs\Proposals.md` P-5），重新评估的前提是出现公开且受支持的接口。
> - **禁止**在 V1 的后续阶段（M9–M14）中以任何形式把它偷偷纳入。

---

## 11. Git 检查点

| 项 | 值 |
|---|---|
| 分支 | `main` |
| 修正提交 | **`d32e665`**，信息 `M8: correct stale session-volume comment`（1 文件 +4/−2） |
| 报告提交 | **`1284988`**，信息 `docs: add M8 stage report`（2 文件 +234/−2：报告 + `Stage Records.md`） |
| 提交后 `git status --short` / `git diff` / `git diff --cached` | **全部为空** |
| 是否新增功能代码 | **否**（仅 1 处注释修正） |
| 是否推送远端 | **否** |

---

## 12. 工程卫生检查

| 检查项 | 结果 |
|---|---|
| 项目目录内是否残留本次产生的临时文件 | **无** |
| 是否删除或移动用户数据 | **否** |
| 是否结束来源不确定的进程 | **否**（沿用 M7 用户裁决） |
| 是否修改冻结资产 / 其他 WEN 产品 | **否** |
| 报告位置 | `docs\stage-reports\` |

---

## 13. 风险与下一阶段前置条件

| 编号 | 项 | 说明 |
|---|---|---|
| R-1 | 无人值守的「偷偷纳入」风险 | 已通过 §10 的正式声明 + 宪法 §4.1.1 排除表 + `Proposals.md` P-5 三处固化；后续阶段须持续遵守 |
| R-2 | M8 未做运行期验证 | 低 —— 本阶段结论静态可判定 |
| R-3 | 环境阻塞（运行实例） | 沿用 M7 §10；M9 运行期验收将同样受阻 |

**M8 到此结束（PASS）。下一阶段为 M9（设备相关安全行为）。**
