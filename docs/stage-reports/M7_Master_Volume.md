# WEN Audio Bus — M7 Master Volume（阶段报告）

> **Stage:** M7 — Master Volume（系统主音量 / 系统静音）
> **授权依据:** 《WEN Audio Bus — V1 连续完成施工总指令（M6.5 → M14）》§四 M7 阶段目标
> **前置基线:** `7d0ab1e`（M6.5 报告提交，分支 `main`）
> **产出提交:** `9da0562`（产品） / `420cf2f`（报告）
> **日期:** 2026-10-12
> **性质:** **实现阶段。新增 4 个文件、修改 9 个文件；未修改任何冻结资产，未修改其他 WEN 产品。**
> **结论:** **BUILD PASS / 静态审计 PASS**；**全部运行期与功能验收项 = NOT VERIFIED**（环境阻塞，见 §10）。

---

## 1. 阶段目标与授权依据

M7 目标（施工单 §四）：实现 **系统主音量（Master Volume）与系统静音**，作用于**当前默认输出设备**。

要求：
- 读取与写入系统主音量 / 系统静音；
- 双向同步（WEN 的写入与外部改动都能反映到 UI）；
- 设备不可用时**安全降级**；
- 提供一个**简单的 UI 主音量控件**；
- **明确区分 Master Volume 与 App Volume**；
- 避免重复 COM 对象；严格 COM 生命周期；避免回调泄漏；
- **不得影响** M3 App 音量控制、M4 托盘/窗口交互、M5 Snapshot。

明确禁止（施工单 §四 M7）：App Output Device、Meter、Loopback、DSP、完整 Device Lifecycle、**不必要的后台轮询**、新建复杂音频服务框架。

依据的裁决：**C-4**（App Output Device 排除）、**C-1**（Meter 归 V2）、**C-2**（完整热插拔延后，只做基本安全行为）。宪法 §4.3 确立的「端点音量 vs Session 音量」分离原则是本阶段的实现红线。

---

## 2. 范围与边界声明

### 2.1 本阶段做了什么

- 在**唯一**的 COM 互操作层新增两个**官方公开**接口：`IAudioEndpointVolume`、`IAudioEndpointVolumeCallback`，以及 `AUDIO_VOLUME_NOTIFICATION_DATA`。
- 新增 `EndpointVolumeControl`（端点音量**唯一写入点**，镜像 M3 的 `SessionVolumeControl` 设计）。
- 新增 `MasterVolumeController`（跟随当前默认输出端点、注册变更回调、双向同步、安全降级）。
- 新增 `MasterVolumeViewModel` + `IMixerDragSink`，把主音量接入既有 ViewModel 体系。
- 在**完整 Mixer** 增加一个**独立的「系统主音量」分区**（与 App 通道视觉分离）。
- 版本 `0.5.0 → 0.6.0`，Stage 字符串更新。

### 2.2 本阶段明确**不做**

| 不做项 | 依据 |
|---|---|
| App 级输出设备切换 / 输出路由 | 裁决 **C-4 = exclude**；宪法 §4.1.1 |
| Meter / 电平采集 | 裁决 **C-1 = later**（归 V2） |
| Loopback / 捕获 / DSP | 宪法 §3、§4.2 |
| 完整设备热插拔框架 | 裁决 **C-2 = defer**（基本安全行为由 M9 落实） |
| 切换 / 选择默认输出设备 | 宪法 §4.1.1（V1 无此能力） |
| 主音量写入 Snapshot | 属 **M11** 决策点，本阶段不持久化 |
| 新建计时器 / 后台轮询 | 施工单 §四 M7 明文禁止；双向同步改用**回调** |
| 修改 M3/M4/M5 既有行为 | 施工单 §四 M7 明文禁止 |

---

## 3. 前置状态核对

| 检查项 | 结果 |
|---|---|
| 分支 | `main` |
| 前置 HEAD | `7d0ab1e`（`docs: add M6.5 documentation sync report`） |
| `git status --short` | **空**（M6.5 收尾后工作区完全干净） |
| 最近 6 次提交 | `7d0ab1e` / `688174c` / `79526d2` / `388791b` / `8051256` / `979df94` |
| 文档基线 | M6.5 已同步（宪法 §4.3 端点/Session 分离、§4.4 设备安全行为、§4.1.1 排除表） |

---

## 4. 实现内容（按文件）

### 4.1 新增（4 个）

| 文件 | 行数 | 职责 |
|---|---|---|
| `Core\Audio\EndpointVolumeControl.cs` | 209 | 端点音量的**唯一写入点**。`TryCreate`（经 `IMMDevice::Activate` 激活 `IAudioEndpointVolume`）／`TrySubscribe`／`TryRead`／`TrySetVolume`／`TrySetMute`／`Release`／`Clamp01`。 |
| `Core\Audio\MasterVolumeController.cs` | 296 | 跟随**当前默认输出端点**：`GetDefaultAudioEndpoint(eRender, eConsole)` → 激活端点音量 → 注册回调 → 双向同步 → 安全降级 → 严格释放。 |
| `ViewModels\MasterVolumeViewModel.cs` | 231 | 主音量行：`Volume`/`Mute` 双向、`VolumeAvailable`、`VolumeText`、`MuteGlyph`、`ControlNote`、拖动守卫（`IMixerDragSink`）。 |
| `ViewModels\IMixerDragSink.cs` | 28 | 拖动守卫接口。`ClickSlider` 按**接口**而非具体类型查找守卫，使 App 通道行与主音量行共用同一套交互规则。 |

### 4.2 修改（9 个）

| 文件 | 增/删 | 变更要点 |
|---|---|---|
| `Core\Audio\CoreAudioInterop.cs` | +115/−1 | 新增 `IAudioEndpointVolume`（18 槽位**完整**声明，GUID `5CDF2C82-841E-4546-9722-0CF74078229A`）、`IAudioEndpointVolumeCallback`（GUID `657804FA-D6AD-4496-8A60-352752AF4F89`，`[PreserveSig] int OnNotify(IntPtr)`）、`AudioVolumeNotificationData`；`CoreAudioGuids` 增加端点 GUID；更新文件头「surface used」与「Deliberately absent」；修正 `ISimpleAudioVolume` 的过时注释（原文称 WEN「不碰端点音量」）。 |
| `Core\Audio\AudioSessionDiscovery.cs` | +13/−0 | **仅新增** `internal IMMDeviceEnumerator? Enumerator` 只读属性（借用语义，归属不变）。**既有逻辑零改动。** |
| `ViewModels\MixerViewModel.cs` | +69/−? | 保存 `_dispatcher`；新增 `_master` / `_masterRow`；`Start()` 中在 discovery 启动后创建控制器（借用其 enumerator）；`OnMasterChanged`；`MasterRow` 属性；诊断新增 master 行；`Dispose()` 中**先于** discovery 释放控制器；修正 `BoundaryText`（原文声称「从不改变系统主音量」，现已不成立）。 |
| `ViewModels\AudioAppViewModel.cs` | +1/−1 | 类声明增加 `IMixerDragSink`（两个方法早已存在）。**零行为变更。** |
| `Controls\ClickSlider.cs` | +65/−? | 拖动守卫改为按 `IMixerDragSink` 查找；`ValueFromPoint` 拆为水平/垂直两支（垂直路径逻辑不变）。 |
| `Themes\MixerTheme.xaml` | +62/−0 | 新增 `MixerSliderFillHorizontal`（水平填充）与 `MasterVolumeSlider`（水平 `ClickSlider` 模板，复用既有 Thumb / Rail）。 |
| `Views\MixerWindow.xaml` | +72/−? | 新增 `xmlns:controls`；行定义由 5 行扩为 6 行；在「作用域声明」与「App 通道」之间插入**独立的系统主音量分区**（`DataContext="{Binding MasterRow}"`）；诊断与页脚行号顺延。 |
| `Core\ProductInfo.cs` | +2/−2 | `0.5.0 → 0.6.0`；Stage `M7 - Master Volume`。 |
| `WenAudioBus.csproj` | +14/−11 | `<Version>0.6.0</Version>`；范围注释改写（Master Volume 已交付；端点/Session 分离说明）。 |

---

## 5. 设计要点与关键决策

### 5.1 端点音量与 Session 音量彻底分离（宪法 §4.3）

| | Master Volume | App Volume |
|---|---|---|
| 接口 | `IAudioEndpointVolume` | `ISimpleAudioVolume` |
| 写入类型 | **`EndpointVolumeControl`** | **`SessionVolumeControl`** |
| 作用域 | 端点（设备） | Session（单个应用） |
| UI | 完整 Mixer 的独立分区 | App 通道列 |

两者**没有任何共享写入路径**，互不代写。这直接落实宪法 §4.3 与 §5 红线。

### 5.2 复用既有 COM 对象（施工单「避免重复 COM 对象」）

- `MasterVolumeController` **借用** `AudioSessionDiscovery` 的 `IMMDeviceEnumerator`，**不新建第二个 enumerator**。为此仅在 discovery 增加 1 个只读属性（既有逻辑零改动）。
- `IAudioEndpointVolume` 只激活**一次**并长期持有，不在每次读写时重新激活。

### 5.3 双向同步用回调，**不新增计时器、不做轮询**

`IAudioEndpointVolumeCallback.OnNotify` 是 Windows 官方推送通道。WEN 的写入携带 `SessionVolumeControl.WenEventContext`，回调里用事件上下文区分**自身回显**与**外部改动**，与 M3 完全同一套思路（无事件总线、无关联表）。

- 回调在 COM 线程到达 → 通过 `Dispatch()`（`CheckAccess` / `BeginInvoke`）**marshal 回 UI 线程**，与 discovery 一致 → 模型层**无需加锁**。
- 回调计数 `SelfOriginatedChanges` / `ExternalChanges` 暴露在诊断行，供验收与排障使用。
- **M7 未新增任何计时器**（静态核验：全仓仍只有 `_compactHideTimer` / `_reconcileTimer` / `SettingsStore._timer` 三个既有计时器）。

### 5.4 角色选择：`eConsole`

`GetDefaultAudioEndpoint(eRender, eConsole)`。`eConsole` 正是**任务栏音量滑块与音量键**作用的角色，也就是用户所说的「系统音量」。选择已在代码注释与本节记录在案。

### 5.5 读不到 ≠ 0

`EndpointVolumeControl.TryRead` 在读到非有限值时返回 **false**（读失败），而不是返回 0。
理由：把「读不到」当成「0」会**把整机静音**。同理 `TrySetVolume` 拒绝非有限输入而不是钳制。这与 `SessionVolumeControl.Sanitize`（非有限 → 0）**有意不同**，差异已写入 XML 注释。

### 5.6 UI 放置决策（**需要用户知悉**）

主音量控件放在**完整 Mixer**，紧凑面板**本阶段不加**。理由：

- 紧凑面板是**固定尺寸**（520×300 / `ResizeMode=NoResize`），其布局已被 M4/M5 验收覆盖；在其中插入控件会改变已验证的布局，与「不得影响 M4/M5」的约束直接冲突。
- 施工单只要求「**一个**简单的 UI 主音量控件」，未指定位置。

**后果与待决点**：宪法 §2.1 原则 3 是「Compact Panel First」，而主音量目前不在紧凑面板上，用户需打开完整 Mixer 才能调系统音量。**这是一个真实的产品决策点，建议在 M11（Snapshot / Startup / UI 整合）一并裁定**，本阶段不擅自扩展。

### 5.7 设备不可用时的降级

`MasterVolumeController.Start()` 在以下任一情况安静降级为「不可用」并记录 `LastError`：无 enumerator、无默认端点、端点不提供音量控制、读取失败、`COMException`。
此时：主音量分区显示为禁用 + 原因文字，**其余功能（App 音量、托盘、设置）完全不受影响**，不崩溃、不阻塞启动。

---

## 6. 与产品宪法的符合性自检

| 自检项 | 结果 |
|---|---|
| 是否引入 V1 范围外能力？ | **否。** 仅新增宪法 §4.1 明列的 Master Volume；未触碰 §4.1.1 排除项 |
| 是否混用端点音量与 Session 音量？ | **否。** 两套类型、两套接口、两个 UI 位置（§5.1） |
| 是否使用未公开接口？ | **否。** 只用 `IAudioEndpointVolume` / `IAudioEndpointVolumeCallback`（官方公开）。静态扫描确认无 `IPolicyConfig` / `IAudioPolicyConfigFactory` / `IAudioMeterInformation` / `IMMNotificationClient` / `IAudioClient` 声明 |

> **V2 补记（2026-10-19，`8e0cbec`）** —— M7 当时的确如此。V2 之后静态扫描仍确认无
> `IPolicyConfig` / `IAudioPolicyConfigFactory` / `IAudioClient` / Render / Capture；但
> `IAudioMeterInformation` 已作为**只读**接口加入。本行因此是 M7 的历史结论，不再代表当前代码。
| 是否新增常驻音频处理 / Loopback / DSP？ | **否** |
| 是否新增计时器或后台轮询？ | **否**（§5.3） |
| 是否破坏 §3 低功耗要求？ | 静态判断：**未新增任何周期性活动**，唯一新增事件源是 Windows 推送的端点变更回调（低频、被动）。**运行期功耗未实测 → NOT VERIFIED** |
| 是否修改 M3/M4/M5 既有行为？ | 静态核对：`AudioAppViewModel` 仅加接口声明（+1/−1）；`ClickSlider` 垂直路径逻辑未变；`AudioSessionDiscovery` 仅加只读属性；`MixerViewModel` 仅新增分支与释放顺序。**运行期回归未实测 → NOT VERIFIED** |

---

## 7. 与 M6 审计结论的对应

| M6 结论 | M7 处置 |
|---|---|
| M7 可行：`IAudioEndpointVolume` 为官方公开接口，经 `IMMDevice::Activate` 获取（该方法已在互操作层声明） | **按此实现**，未新增获取路径 |
| M6 §5.3 提出三个必须先明确的问题 | ① 是否含 Mute → **本阶段实现**（`SetMute`）；② UI 呈现 → **完整 Mixer 独立分区**（§5.6，紧凑面板待 M11 裁定）；③ Snapshot 是否纳入 → **本阶段不纳入**，留 M11 |
| M6 记录「`IAudioEndpointVolume` 在互操作层被明确列为 absent」 | 已从 absent 列表移除并实现；列表更新为仍缺失的 `IMMNotificationClient` / `IPolicyConfig` 等 |
| M6 记录文档滞后 D-5（Baseline §4 称 Master 音量「明确禁止」） | 本阶段同步修正（见 §11 文档提交） |

---

## 8. 验证与证据（严格分级）

| 等级 | 适用 | 结果 |
|---|---|---|
| **BUILD PASS** | 是 | **PASS** —— `dotnet build -c Release`：**0 警告 0 错误** |
| **XAML 编译** | 是 | **PASS** —— BAML 生成成功（含新增的水平滑块模板与主音量分区） |
| **静态审计 PASS** | 是 | **PASS** —— 无禁用接口声明、无 `TODO`/`FIXME`/`HACK`/`NotImplementedException`、无新增计时器 |
| **TEST PASS**（功能测试） | 是 | **未执行 → NOT VERIFIED**（§10） |
| **RUNTIME PASS** | 是 | **未执行 → NOT VERIFIED**（§10） |
| **REAL AUDIO PASS** | 是 | **未执行 → NOT VERIFIED**（§10） |
| **PERFORMANCE VERIFIED** | 是 | **未执行 → NOT VERIFIED**（§10） |

### 8.1 可复现证据

```
"C:\Program Files\dotnet\dotnet.exe" build src/WenAudioBus/WenAudioBus.csproj -c Release -v minimal
  -o "E:\WorkBuddy Ai\2026-10-07-22-45-20\m7build"
→ 已成功生成。 0 个警告 0 个错误
→ WenAudioBus -> ...\m7build\WENAudioBus.dll

git status --short
→ 9 个已修改 + 4 个未跟踪（全部在 src/WenAudioBus 下）

grep -rn "IPolicyConfig|IAudioPolicyConfigFactory|IAudioMeterInformation|IMMNotificationClient|IAudioClient|Loopback" src/
→ 仅命中 CoreAudioInterop.cs 第 42–44 行的「Deliberately absent」注释

grep -rn "TODO|FIXME|HACK|NotImplementedException" src/
→ 无

grep -rn "DispatcherTimer|new Timer|System.Timers" src/
→ 仅 App.xaml.cs:50/115、AudioSessionDiscovery.cs:34/124、SettingsStore.cs:54/64（均为 M4/M5 既有）
```

---

## 9. NOT VERIFIED 清单（本阶段如实标记）

> **全部运行期与功能验收项均未执行。** 原因见 §10。**不得把下列任何一项当作已通过。**

| 项 | 状态 | 说明 |
|---|---|---|
| 主音量滑块写入真实端点音量 | **NOT VERIFIED** | 需运行产品 |
| 系统静音 / 取消静音 | **NOT VERIFIED** | 同上 |
| Windows 反向修改（任务栏滑块 / 音量键 → WEN UI 同步） | **NOT VERIFIED** | 同上 |
| 外部改动同步（其他程序改端点音量） | **NOT VERIFIED** | 同上 |
| 与 App 音量互不干扰（改主音量不改变各 App 相对音量） | **NOT VERIFIED** | 同上 |
| 设备不可用时的降级表现 | **NOT VERIFIED** | 代码路径已实现并静态复核，未实测 |
| 反复开关窗口（Compact / Full） | **NOT VERIFIED** | 同上 |
| 长跑稳定性 | **NOT VERIFIED** | 同上 |
| CPU / 内存 / 句柄稳定（含新增回调是否引起句柄或唤醒增长） | **NOT VERIFIED** | 同上 |
| 主音量分区实际渲染（绑定解析、水平滑块几何、点击定位、禁用态） | **NOT VERIFIED** | XAML 可编译，但绑定在运行期解析 |
| M3 / M4 / M5 行为未回归 | **NOT VERIFIED** | 仅静态核对改动面（§6），未做运行期回归 |
| 低功耗要求（§3）在新增回调后仍成立 | **NOT VERIFIED** | 未实测 |
| 多显示器混合 DPI / 真实登录自启周期 | **NOT VERIFIED** | 沿用 M5 §16.1，本阶段未涉及 |

---

## 10. ⚠️ 环境阻塞说明（**必须记录**）

### 10.1 现象

标准构建 `dotnet build WENAudioBus.slnx -c Release` **失败**，但不是编译失败：

```
error MSB3027 / MSB3021: 无法将 apphost.exe 复制到 bin\Release\net10.0-windows\WENAudioBus.exe。
文件被“WEN Audio Bus (21860)”锁定。
```

**C# 编译本身 0 错误**；失败只发生在最后一步写盘。改用独立输出目录（`-o`）后构建**成功**。

### 10.2 根因

本机存在一个**正在运行的 dev 构建 WEN 实例**：`pid 21860`，版本 **0.5.0**，由登录自启的 `Startup\WEN Audio Bus.lnk` 于 2026-10-12 19:58:10（开机后约 64 s）拉起（M5/M6 报告已记录该观察）。它：

1. 持有 `bin\Release\net10.0-windows\WENAudioBus.exe` 的**写锁**；
2. 持有单实例互斥体 `Local\WENAudioBus.SingleInstance` —— 因此**任何新构建一启动就会立即退出**。

### 10.3 用户裁决

M7 开工时已就此向用户提出选择。**用户裁决：保持不动，只做静态验收。**
（选项原文含「M7 仅交付 BUILD PASS + 代码/文档静态审计，全部运行期项如实标记 NOT VERIFIED，等你自己关闭后再补测」。）

因此本阶段**未结束该进程**，也未修改 `Startup\WEN Audio Bus.lnk`。

### 10.4 对后续阶段的影响（**需用户知悉**）

| 阶段 | 是否受影响 |
|---|---|
| M8（V1 范围收口，静态） | **不受影响** |
| M9（设备安全行为） | 可实现 + 构建，**运行期验收受阻** |
| M10（Platform 集成） | 本就 **BLOCKED**（`Platform Contract Not Available`），不受此影响 |
| M11（Snapshot / Startup / UI 整合） | 可实现 + 构建，**运行期验收受阻** |
| **M12（V1 全面回归测试）** | **根本性受阻** —— 该阶段的全部内容就是运行产品 |
| **M13（V1 发布准备）** | 首次启动 / 覆盖升级 / 卸载等**要求真实启动**，受阻 |
| **M14（V1 最终验收与封版）** | **不可能达标** —— 无法在全部达标前标 `V1 SEALED` |

**结论**：在运行实例不被结束（或不被替换为最新构建）之前，**V1 无法完成封版**。这一条将在 M12 开始时再次正式上报（施工单 §六 停止条件）。

### 10.5 本阶段产生的构建产物

`E:\WorkBuddy Ai\2026-10-07-22-45-20\m7build\`（Release 输出，含可运行 `WENAudioBus.exe`）—— 位于**项目目录之外**的审计工作区，**保留**，供用户关闭运行实例后补做运行期验收。

---

## 11. Git 检查点

| 项 | 值 |
|---|---|
| 分支 | `main` |
| 产品提交 | **`9da0562`**，信息 `M7: add system master volume control`（13 文件 +1162/−35：9 修改 + 4 新增） |
| 文档提交 | **`420cf2f`**，信息 `docs: add M7 stage report`（3 文件 +378/−10：报告 + `Stage Records.md` + `Architecture Baseline.md`） |
| 提交后 `git status --short` / `git diff` / `git diff --cached` | **全部为空** |
| 是否修改 M5 / M6.5 既有提交 | **否** |
| 是否推送远端 | **否** |

---

## 12. 工程卫生检查

| 检查项 | 结果 |
|---|---|
| 项目目录内是否残留本次产生的临时文件 | **无** |
| 是否删除或移动用户数据 | **否** |
| 是否清空回收站 | **否** |
| 是否结束来源不确定的进程 | **否**（用户裁决保持不动） |
| 是否修改冻结资产 `archive\` | **否** |
| 是否修改其他 WEN 产品 | **否** |
| 报告位置 | `docs\stage-reports\`（M5 起约定） |
| 构建产物位置 | 项目外 `m7build\`（非仓库内，不污染 Git） |

---

## 13. 风险、遗留问题与下一阶段前置条件

### 13.1 风险

| 编号 | 风险 | 影响 | 处置 |
|---|---|---|---|
| R-1 | **运行期零验证**：M7 的全部功能行为未经实测 | 高 —— 互操作槽位顺序、回调 marshalling、绑定解析、XAML 渲染均只经过静态核对 | 用户关闭运行实例后补测；在补测前 M7 **不得**被计入「已验证」 |
| R-2 | 运行实例会持续重写 `E:\WEN Audio Bus Data\settings.json` | 中 —— 影响 M11 的 Snapshot 验收 | M11 前须解决 |
| R-3 | 紧凑面板无主音量入口 | 低 —— 产品体验问题，非缺陷 | M11 决策点（§5.6） |
| R-4 | 主音量未持久化 | 低 —— 明确属 M11 | M11 处理 |
| R-5 | 默认设备变更后主音量对象不会自动刷新 | 中 —— 属 **M9** 范围 | M9 落实宪法 §4.4 |

### 13.2 下一阶段（M8）前置条件

| 前置条件 | 状态 |
|---|---|
| M7 代码已提交、Git 干净 | **本阶段完成** |
| M8 内容（正式排除 App Output Device + 检查残留）为纯静态审计 | **不受运行实例阻塞** |
| 是否触发 §六 停止条件 | 未触发新的停止条件；**但 §10.4 的运行期阻塞已如实上报** |

**M7 到此结束（BUILD PASS / 运行期 NOT VERIFIED）。下一阶段为 M8（V1 范围收口）。**
