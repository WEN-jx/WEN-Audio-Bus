# WEN Audio Bus — Stage 7 最终阶段报告
## V1 封板、1.0.0 正式发布与用户级安装交付

| 项目 | 内容 |
|---|---|
| 阶段 | **Stage 7 — V1 Sealing / 1.0.0 Release** |
| 产品版本 | **1.0.0**（`ProductInfo.Stage = "V1"`） |
| 报告日期 | 2026-10-13 |
| 仓库 | `E:\Visualstudio\WENAudioBus\`（分支 `main`，**独立仓库**） |
| 实现提交 | `4feb620` — `feat(v1-s7): seal V1 at 1.0.0 with a per-user installer and delivery docs` |
| 本报告提交 | 紧随其后（见 §G） |
| 验收基线 | `docs/V1/v1-scope.md` §1（M-01…M-14）与 §5 封板门槛；`docs/Product Constitution.md` §8 |
| 验证纪律 | BUILD / STATIC REVIEW / RUNTIME / REAL AUDIO / PERFORMANCE 五级分离，**未实测一律不写成通过** |

> **最终验收补充**：本报告之后另有一份《`V1-S7_Final_Acceptance_Supplement.md`》（最终验收补充报告，
> 提交 `8199ee9` 起），补齐了主音量**真实写入/回读/恢复**验证、托盘交互**自动**验收、
> 快捷方式残留复核与重启后清理步骤，以及 M-01…M-14 的逐项证据汇总。
> **本报告的结论未被改写**；补充报告只做加法，不改判任何既有 BLOCKED。

---

## A. 最终结论

**Stage 7 完成，V1 封板条件达成，1.0.0 可作为正式版本交付。**

一句话结论：

> WEN Audio Bus 1.0.0 是一个**免管理员、可升级、可卸载、卸载不删个人数据**的 Windows 用户级音量控制器；
> 它补齐了 V1 唯一一项长期悬空的封板要求（紧凑面板的默认输出设备显示），
> 全量自动化用例 **145 项 0 失败**，交付构建**空闲 CPU 实测 0 ms / 6 s**，
> 安装 / 升级（真实 0.7.0 → 1.0.0）/ 卸载 / 重装 / 数据保护**全部实测通过**。

同时，本阶段如实保留 3 类未完成事项（**不伪造、不降级、不改判**）：

| 类别 | 项 | 状态 |
|---|---|---|
| 需人工操作 | 托盘真实点击与退出释放（`S3-RUN-003`） | **BLOCKED** → **已由最终验收补充自动覆盖**（§K，23/23 PASS；仅真实鼠标手感等 4 项留人工验收） |
| 会改用户环境 | 真实切换系统默认输出设备（`S4-RUN-004`） | **BLOCKED** |
| 宿主环境限制 | 开始菜单快捷方式的创建/覆写/删除 | **BLOCKED**（本机验证受限，**非产品缺陷**，已据此加固） |

**Stage 8（Bus × Platform 1.0 真实集成）未被启动，也不应被本阶段自动启动。**
`Real Platform Integration: PENDING` 保持不变。

---

## B. 产品功能（V1 交付内容）

### B.1 本阶段新增 / 变更的产品能力

| # | 变更 | 位置 | 性质 |
|---|---|---|---|
| 1 | **版本统一为 1.0.0** | `WenAudioBus.csproj`（`Version`/`AssemblyVersion`/`FileVersion`/`InformationalVersion`）+ `Core/ProductInfo.cs`（`Version`/`Stage`） | 六处版本来源单一化，`IncludeSourceRevisionInInformationalVersion=false` 保证 `ProductVersion` 恰为 `1.0.0` 而非 `1.0.0+<sha>` |
| 2 | **紧凑面板主控条（M-02 缺口补齐）** | `Views/CompactWindow.xaml`、`ViewModels/MasterVolumeViewModel.cs` | 面板顶部新增：**默认输出设备名 + 连接状态 + 系统主音量滑块 + 主静音**。固定高度 `300 → 340`（宽度仍 `520`） |
| 3 | **设备友好名（全新能力）** | `Core/Audio/CoreAudioInterop.cs`、`Core/Audio/MasterVolumeController.cs` | 经官方只读 `IPropertyStore` / `PKEY_Device_FriendlyName` 读取。**纯展示**：任何失败返回 `null`，回退为「默认输出设备」，**绝不影响音量控制** |
| 4 | **完整 Mixer 显示设备名** | `ViewModels/MixerViewModel.cs`、`Views/MixerWindow.xaml` | 主音量行同时显示设备名称与设备 ID |

**未新增任何 V2 功能。** 未实现：DSP、Loopback 持续采集、应用间自动音量平衡、动态范围压缩/限制器、虚拟声卡驱动、未批准的应用输出路由、复杂混音器、常驻音频处理线程。

### B.2 V1 功能清单（14 项，全部在 1.0.0 中）

系统托盘常驻 · 紧凑面板 · 应用音量 · 应用静音 · 应用识别与生命周期 · 系统主音量 · 默认设备安全行为 · 完整 Mixer · Snapshot（仅应用级）· 设置持久化 · 开机自启开关 · 低功耗 · Platform 接入边界 · 用户级安装/升级/卸载。

### B.3 架构边界（未越界）

- `Integration/`（Stage 6 引入）仍是 Platform 接入的**唯一**所在地：3 个具体文件、零 interface、零 DI、零 EventBus、零第三方依赖。
- `CoreAudioInterop.cs` 仍是**唯一** COM 互操作层。
- 仓库仍只有 **3 个 `DispatcherTimer`**（120 ms 一次性隐藏 / 10 s 协调 / 1.5 s 合并写）+ **1 个阻塞线程**（单实例）。
- Stage 7 **新增了 1 个 COM 接口**（`IPropertyStore`），已在白名单中附理由登记（见 §D.4）。

---

## C. M-01 … M-14 最终封板清单

> 「原始验收要求」逐字取自 `docs/V1/v1-scope.md` §1，**未经改写、未删除任何验收项**。
> 结果取值：**PASS / FAIL / BLOCKED / N/A**。

| 编号 | 原始验收要求 | 实际证据 | 结果 | 遗留问题 |
|---|---|---|---|---|
| **M-01** | **Tray**（驻留 / 单击开面板 / 关闭不退出 / 退出语义 / 异常退出可重启 / 设置不丢） | `S3-STA-001/002/003/009/010/011`；`S3-RUN-001` 真实单实例仲裁；`S5-RUN-*` 设置不丢；Stage 7 交付构建实测驻留成功（pid 29908 / 2820） | **PASS** | 托盘**真实人工点击**（`S3-RUN-003`）原为 **BLOCKED**（需人工，见 §I）；**其主题已由最终验收补充自动覆盖**（§K，23/23 PASS），原用例仍按纪律记 BLOCKED |
| **M-02** | **Compact Panel**（默认播放设备 / 主音量 / 静音 / 发声应用 / 各应用音量 / 各应用静音 / **设备连接状态**） | `S7-STA-002/003`（面板绑定 `MasterRow`+`DeviceName`+`DeviceStateText`+主音量滑块+主静音）、`S7-RUN-001`（真实设备名可读）、`S7-RUN-003`（启动后主控行可用）、`S7-MOD-001`（无设备时回退文案）、`S3-STA-006/012`、`S3-MOD-001`、`S3-RUN-002` | **PASS** | **本阶段补齐** —— 该要求自 Stage 0 审计以来一直未闭环，Stage 7 完成 |
| **M-03** | **App Volume**（枚举 / 身份 / 调节 / 实时同步 / 会话处理 / 重启重识别 / 不合并同名不同进程） | `S2-MOD-002/005`、`S2-RUN-001/002/003/004`、`S3-MOD-002`；安装版实测记录 5 条真实应用 | **PASS** | 多 Session 不可控属产品决策（**Q-1**，见 §I） |
| **M-04** | **App Mute**（单应用静音 / 读取外部变化 / UI 与系统一致 / 刷新不改音量） | `S1-RUN-005`、`S3-MOD-002`（`writes to Windows = 0`）、`S2-RUN-003` | **PASS** | — |
| **M-05** | **Master Volume**（端点级主音量 / 主静音 / 外部同步 / 边界正确 / 不与 App 音量混淆） | `S2-RUN-006`、`S4-*`、`S7-RUN-001/003`；**§K 新增：主音量真实写入/回读/恢复 11/11 PASS，双向不串** | **PASS** | 主音量**写**路径原为 **NOT VERIFIED**，**已由最终验收补充闭环（见 §K）** |
| **M-06** | **Snapshot**（**仅应用级**：应用音量 / 应用静音 + 既有界面设置） | `S5-RUN-001…010`；安装版实测「发声应用被记入 `Apps[]`」 | **PASS** | 范围**未扩大**；不含主音量（裁决 C-3） |
| **M-07** | **设备安全行为（最小）**（默认设备变化安全 / 状态准确 / 降级不崩溃） | `S4-STA-*`、`S4-MOD-*`、`S6-STA-*`（仅 `eRender+eConsole` 生效、`DeviceNotificationSink` 5 槽中仅 3 槽反应） | **PASS** | **真实切换默认输出设备**（`S4-RUN-004`）**BLOCKED** |
| **M-08** | **One Click**（核心操作尽量一次点击） | `S3-STA-010`（单击开合）、`S3-STA-006`（固定尺寸、6 通道上限）、面板内「完整 Mixer」+ 托盘菜单 | **PASS** | 真实点击手感需人工确认（同 `S3-RUN-003`） |
| **M-09** | **低功耗**（空闲无持续音频处理 / 无高频轮询 / 无无意义日志 / 无设备占用） | `S6-RUN-008/009/012` + Stage 7 交付构建实测：**空闲 6 s CPU = 0.000 ms**；40 s 分段 **0/0/0/15.625 ms**；工作集 142.4 MiB 稳定；线程 16→14；句柄 1527→1527（**零增长**）；`S1-STA-005`（3 个 DispatcherTimer + 1 阻塞线程） | **PASS** | — |
| **M-10** | **Engine / Driver 边界**（V1 不依赖 Engine、不依赖 Driver） | `S6-STA-*`：声明接口集合与白名单一致；11 个音频处理禁用令牌**代码中 0 命中**；交付构建模块实测 **131 个，`MMDevApi.dll` ✓、`AUDIOSES.DLL` ✓、`avrt.dll` ✗**；验证器独立复核 **135 模块同结论**；`WEN.Audio.*` Platform 程序集 **0** | **PASS** | 新增 `IPropertyStore`（**非音频**、只读、不开流），白名单 12→13 并附理由（§D.4） |
| **M-11** | **Platform Adapter 骨架**（Adapter Prepared + Mock Verified，**不宣称真实集成**） | `S6-STA-*`（契约逐字比对 Platform 1.0 实际源码）、`S6-RUN-001/007`（真实命名管道 3 帧出/3 帧入、跨进程 Mock Host 断连降级） | **PASS**（三态标注） | **Real Platform Integration: PENDING**（Stage 8） |
| **M-12** | **构建与回归测试** | Release x64 自包含构建 **0 警告 0 错误**；全量回归 **145 用例 / 140 PASS / 0 FAIL**；驻留实例下 Runtime 全量 **43 PASS / 0 FAIL**；原始 JSON 报告全部保留 | **PASS** | — |
| **M-13** | **用户数据与设置安全** | `S5-RUN-003/004/005/009`；Stage 7 安装测试全程隔离数据目录，末态 **SHA-256 清单逐字节一致**（`equal=True`） | **PASS** | — |
| **M-14** | **安装 / 卸载 / 升级 / 启动流程** | 见 §E：真实 0.7.0 → 1.0.0 升级、首次启动、卸载、重装读回、**发布包原样烟测 14/14** | **PASS** | 未签名（如实声明）；开始菜单快捷方式在本机 **BLOCKED**（宿主） |

### C.1 封板门槛核对（`docs/V1/v1-scope.md` §5）

Tray ✅ · Compact Panel（含默认播放设备显示）✅ · App Volume ✅ · App Mute ✅ · Master Volume ✅ · Snapshot（仅应用级）✅ · 设备安全行为 ✅ · One Click ✅ · Frozen Engine 边界 ✅ · App First ✅ · 空闲低功耗（实测）✅ · Platform Adapter 骨架 ✅ · 完整构建与回归 ✅ · 用户数据安全 ✅ · 安装/卸载/升级/启动流程 ✅

> Driver 不属于 V1 必选项（本机无 WDK，Driver 不可编译），**不阻塞封板**。

---

## D. 构建与测试

### D.1 构建

| 项 | 结果 |
|---|---|
| 产品 Release 构建 | `dotnet build src/WenAudioBus -c Release` → **0 警告 / 0 错误** |
| 验证器构建 | `dotnet build tools/WenBusVerify -c Release` → **0 警告 / 0 错误** |
| 发布 | `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false` → 成功 |
| 构建输出位置 | 全部在**项目外**（`E:\Temp\v1build\s7\`、`E:\WEN Audio Bus Releases\`），仓库内无构建产物 |
| Release 是否依赖 Debug | **否**（自包含发布，未引用任何 Debug 产物） |
| 是否依赖开发机临时文件 | **否**（发布目录自包含；安装测试的隔离数据目录为运行时临时状态，已恢复） |

### D.2 版本一致性实测

| 来源 | 值 |
|---|---|
| `WENAudioBus.exe` `FileVersion` | `1.0.0.0` |
| `WENAudioBus.exe` `ProductVersion` | **`1.0.0`**（已消除 `+<sha>` 后缀） |
| `WENAudioBus.dll` `AssemblyVersion` | `1.0.0.0` |
| `ProductInfo.Version` / `Stage` | `1.0.0` / `V1` |
| 安装器 `$Version` | `1.0.0` |
| HKCU `DisplayVersion`（安装后） | `1.0.0` |
| `ProductName` / `FileDescription` | `WEN Audio Bus` |

### D.3 全量回归

**全量（`s7run2`，无驻留实例）**

| 阶段 | 用例 | 结果 |
|---|---|---|
| Stage 1–5 回归 | 100 | 全部 PASS（除 2 项历史 BLOCKED） |
| Stage 6 回归 | 30 | 29 PASS + 1 SKIP |
| **Stage 7 新增** | **15** | **15 PASS** |
| **合计** | **145** | **pass=140 / fail=0 / skip=1 / blocked=4** |

按类型：Static 62 PASS · Model 38 PASS · Runtime 40 PASS / 1 SKIP / 4 BLOCKED。

**驻留实例下 Runtime 全量（`s7resident`，交付构建 1.0.0）**

| 项 | 结果 |
|---|---|
| Runtime | **45 total / 43 PASS / 0 FAIL / 0 SKIP / 2 BLOCKED** |
| `S6-RUN-010` 空闲只读测量 | **PASS** — pid 29908；6 s 内 CPU 增量 **0 ms**；工作集 146.0 MiB；私有字节 92.6 MiB；线程 13；句柄 1562 |
| `S6-RUN-011` 运行期音频边界 | **PASS** — 模块 135；`MMDevApi=True`、`AUDIOSES=True`、`avrt=False`；产品内 `WEN.Audio.*` = 0 |

**静态 / 模型全量（`s7static`）**：**100 PASS / 0 FAIL**（含 10 项 Stage 7 静态 + 2 项 Stage 7 模型）。

**前序退化检查**：`s7run2` 中 `S6-RUN-010`（SKIP）/ `S6-RUN-011`（BLOCKED）**不是产品退化**，而是「无产品实例在运行」导致无法取样 —— Stage 6 时它们 PASS 是因为本机恰有驻留实例。Stage 7 以受控的 1.0.0 实例重测，两项均 **PASS**，证据完整恢复。**未修改任何既有判据。**

**两项历史 BLOCKED 继续保留**：`S3-RUN-003`、`S4-RUN-004`。

### D.4 对既有基线的变更（全部附理由，均非放宽判据）

| 变更 | 原因 | 影响 |
|---|---|---|
| `S3-STA-006`：紧凑面板高度 `300 → 340` | 容纳 V1 必需的设备主控条（M-02） | 断言**性质不变**（仍固定尺寸、仍 `NoResize`、仍 `Width=520`、仍 6 通道上限） |
| `S6-STA-003` 白名单：`+ IPropertyStore` | 读取默认输出设备友好名 | 该接口属 propsys **控制面**、**只读**、**不开流、不处理音频**；**11 个音频处理禁用令牌仍 0 命中** |
| `S7-STA-005` 判据细化：只扫描**可执行行**（剔除 PowerShell 注释） | 安装器头注释**声明**「不写 HKLM」，原判据把「提及」误判为「使用」 | 断言**性质不变**（仍是「不得有机器级操作」）；首轮因此报 1 项 FAIL，已按正确语义修正 |

> 上述三项均记录在案。**没有任何一项是把 FAIL 改成 PASS 或降低判定标准。**

### D.5 稳定性与性能（交付构建实测）

| 观测 | 数值 |
|---|---|
| settle 后（10 s） | 工作集 142.4 MiB / 线程 16 / 句柄 1527 |
| **空闲 6 s CPU 增量** | **0.000 ms** |
| 40 s 分段（4 × 10 s）CPU | 0.0 / 0.0 / 0.0 / 15.625 ms |
| 40 s 内工作集变化 | −53,248 / +32,768 / +16,384 / +45,056 字节（抖动，无趋势） |
| 40 s 内线程变化 | −2 / 0 / 0 / 0 |
| 40 s 内句柄变化 | **0 / 0 / 0 / 0** |
| 全量 Runtime 套件跑完（约 1.5 分钟） | 实例仍在运行，pid 未变 |
| 音频边界（本机独立枚举） | 131 模块；`MMDevApi.dll` ✓、`AUDIOSES.DLL` ✓、`avrt.dll` ✗ |

结论：**保持 Stage 6 基线**（6 s 空闲窗口 + 40 s 分段），未引入无意义持续轮询或新增常驻音频处理循环。

---

## E. 安装交付

### E.1 安装包产物

| 项 | 值 |
|---|---|
| 包名 | `WEN-Audio-Bus-1.0.0-Setup`（文件夹 + `.zip`） |
| 位置 | `E:\WEN Audio Bus Releases\` |
| zip 大小 | **63,264,547 字节**（约 60.3 MiB） |
| **zip SHA-256** | **`9dbc8d3e00c8666c881ae474c3ac4ad38f86939894d8f0bca2f888bf4fed9010`** |
| `Payload\WENAudioBus.exe` SHA-256 | `a700f20ba3dbfc0bf1dcf1481cb111220325c161f7996da65c69b777ffae5869` |
| payload | **401 文件 / 147,451,511 字节**（约 140.6 MiB） |
| 安装后文件数 | **402**（payload 401 + 安装器附带的 `Uninstall.ps1`） |
| 发布形态 | Release / **win-x64** / **自包含**（目标机无需预装 .NET） |
| `BUILD-INFO.txt` | `commit = 4feb6208a5c96ff8009c6be2337db6e4e21e70a8`；`productVersion = 1.0.0`；`fileVersion = 1.0.0.0` |
| 校验文件 | `E:\WEN Audio Bus Releases\SHA256SUMS.txt` |
| 签名状态 | **未签名**（如实声明，**未伪造签名**） |

### E.2 安装器形态与安全属性

| 属性 | 实现 |
|---|---|
| 安装位置 | `%LOCALAPPDATA%\WEN Audio Bus`（**不写 Program Files**） |
| 权限 | **免管理员**；无 `RunAs`、无 `Start-Process -Verb RunAs` |
| 注册表 | 仅 `HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WENAudioBus`（**不写 HKLM**） |
| 开始菜单 | `[Environment]::GetFolderPath('Programs')`（**当前用户**） |
| 驱动 / 服务 / 计划任务 | **不安装**（脚本中无 `pnputil` / `devcon` / `sc.exe` / `New-Service`） |
| 网络 | **零下载**（无 `Invoke-WebRequest` / `Invoke-RestMethod` / `Start-BitsTransfer` / `curl` / `wget` / `DownloadFile`） |
| 隐藏执行 | **无**（`Start-Process` 唯一允许目标是已安装的 exe，且仅在 `-Launch` 时） |
| 内容可审计 | 4 个纯文本脚本 + 明确 payload，**无二进制安装器** |
| 依赖 | **不引入任何大型依赖**（PowerShell 5.1 内置能力 + `WScript.Shell` COM） |

### E.3 端到端安装验收（13 项要求对照）

**全程隔离**：真实数据目录 `E:\WEN Audio Bus Data` 在 PHASE 0 改名移走、末段恢复，并以 SHA-256 清单**逐字节**证明未被触碰（`equal=True`）。
**升级起点是真实的上一版本 0.7.0**（由 Stage 6 提交 `2acda4e` 经 `git archive` 导出后自包含发布），不是伪造版本号。

| # | 要求 | 结果 | 证据 |
|---|---|---|---|
| 1 | 安装包可以启动 | ✅ | `Install.cmd` / `Install.ps1` 退出码 0 |
| 2 | 普通用户无需管理员权限完成安装 | ✅ | 安装到 `%LOCALAPPDATA%`；主动拒绝 `ProgramFiles`/`ProgramData`/`SystemRoot` |
| 3 | 安装路径正确 | ✅ | 402 文件；`WENAudioBus.exe` 就位 |
| 4 | 开始菜单正确 | ⚠️ **BLOCKED（宿主）** | 见 §E.4；脚本逻辑在**干净状态首轮已验证成功**（PHASE 1 PASS，目标路径正确） |
| 5 | HKCU 卸载信息正确 | ✅ | `DisplayName`/`DisplayVersion`/`Publisher`/`InstallLocation`/`DisplayIcon`/`UninstallString`/`NoModify=1`/`NoRepair=1` |
| 6 | 首次启动成功 | ✅ | 0.7.0 与 1.0.0 均驻留成功 |
| 7 | 版本显示 1.0.0 | ✅ | `DisplayVersion=1.0.0`；exe `FileVersion=1.0.0.0` |
| 8 | 设置能保存 | ✅ | 隔离目录内生成 `settings.json`（`Version=1`，UTF-8 无 BOM） |
| 9 | Snapshot 能创建和恢复 | ✅ | 安装版运行期间发声应用被记入 `Apps[]`（实测 5 条） |
| 10 | 升级保留数据 | ✅ | 0.7.0 → 1.0.0：安装器**未改动** `settings.json`（前后 SHA-256 一致）；1.0.0 启动后**读取**既有设置而非重新初始化，`StartupEnabled` 保留 |
| 11 | 卸载成功 | ✅ | 程序目录 + HKCU 登记项移除；退出码 0 |
| 12 | 卸载后数据仍在 | ✅ | `settings.json` 存活；卸载界面明确打印「Your personal data was NOT deleted」 |
| 13 | 重装能读取数据 | ✅ | 重装后 5 条应用记录全部读回 |

**端到端统计：47 项检查 / 42 PASS / 0 FAIL / 5 BLOCKED**（`E:\Temp\s7probe\e2e-install.log`）。

**发布包原样烟测（`package_smoke.py`）：14 项检查 / 14 PASS / 0 FAIL。**
直接运行**发布文件夹内的** `Install.ps1`（无参数，必须自行解析同级的 `Payload\`）与**安装后的** `Uninstall.ps1`，完全按用户实际路径走通。

### E.4 开始菜单快捷方式：真实缺陷发现与修复（**BLOCKED 的诚实说明**）

端到端测试第一轮发现：在**已存在**同名快捷方式时，安装器在写快捷方式一步抛
`UnauthorizedAccessException` 并**以退出码 1 结束**，导致「程序已复制、HKCU 登记项未写」的半成品状态；
卸载器同样在删快捷方式一步中断，**登记项未移除、且「个人数据未删除」提示未打印**。

**排查结论（有证据）**：

| 证据 | 结论 |
|---|---|
| 本机该 `.lnk` 的 `Remove-Item` / `[IO.File]::Delete` / `DeleteFileW` / `MoveFileExW` / `cmd del` **全部返回 Win32 错误 5（ACCESS_DENIED）** | 不是共享冲突（那会是 32），是宿主级拒绝 |
| 同目录**新建**的 `.lnk` 可正常创建、可正常删除 | 不是目录权限或策略问题 |
| **产品运行后**该新建 `.lnk` **仍可删除** | **不是产品锁定** —— 排除产品缺陷 |
| 该文件 ACL 正常（用户完全控制）、无只读属性 | 不是 ACL 问题 |
| 残留进程全部退出后仍拒绝 | 不是遗留进程占用 |

判断：**资源管理器 / 搜索索引器持有该 Start Menu 项**，属 Windows 正常行为（本机验证环境无法解除）。

**据此做出真实修复（产品代码层面的加固，非为通过测试）：**

1. **安装器改为先写 HKCU 登记项、后写快捷方式** —— 快捷方式问题**永远不能**造成「已装但未登记」。
2. **安装器快捷方式步骤改为 best-effort**：失败只**打印黄色警告并继续**，退出码仍为 0，并在结尾明确告知程序路径。
3. **卸载器登记项删除提前**，快捷方式删除同样 best-effort —— 保证登记项**一定**被移除、「个人数据未删除」提示**一定**被打印。
4. `DisplayVersion` 改为读取 **payload 实际版本**（正式包仍为 1.0.0），使 0.7.0 → 1.0.0 的升级可被真实验证。

修复后重跑：**0 FAIL**。快捷方式相关 5 项如实标 **BLOCKED（宿主）**，并记录在 `V1-已知限制.md` C-7 / D-6。

### E.5 交付物清单（§10 对照）

| # | 交付物 | 位置 |
|---|---|---|
| 1 | `WEN-Audio-Bus-1.0.0-Setup` 安装包（zip + 文件夹） | `E:\WEN Audio Bus Releases\` |
| 2 | Release x64 程序文件 | 包内 `Payload\`（401 文件） |
| 3 | Release Notes | `docs/release/V1-Release-Notes.md`（包内同名） |
| 4 | V1 用户使用说明 | `docs/release/V1-用户使用说明.md`（包内同名） |
| 5 | 安装与首次启动说明 | 包内 `README.txt` + 用户说明第 2/3 节 |
| 6 | 升级说明 | 用户说明第 9 节 + `V1-安装升级卸载与数据保护.md` |
| 7 | 卸载与数据保留说明 | 用户说明第 10 节 + `V1-安装升级卸载与数据保护.md` |
| 8 | 故障恢复说明 | 用户说明第 11 节 |
| 9 | 已知限制 | `docs/release/V1-已知限制.md` |
| 10 | V2 功能候选清单 | `docs/release/V1-V2候选清单.md` |
| 11 | 测试汇总报告 | `docs/release/V1-测试与验收汇总.md` + 本报告 |
| 12 | M-01…M-14 验收表 | `V1-测试与验收汇总.md` §1 + 本报告 §C |
| 13 | 安装包校验信息（SHA-256） | `E:\WEN Audio Bus Releases\SHA256SUMS.txt` + 包内 `BUILD-INFO.txt` |

---

## F. 数据安全

### F.1 用户设置文件（`settings.json`）的处理

**授权**：施工授权书 §3.1 明确授权「先退出 WEN Audio Bus，备份后清理」。
**执行结果**：**已按 12 步顺序完成，全部前置门控满足。**

| 步骤 | 结果 |
|---|---|
| 1. 要求用户正常退出 | 已退出（进程枚举确认 `WENAudioBus` **零实例**） |
| 2. 检查进程确实退出 | ✅ 未结束任何进程；`pid 20020` 早已不存在 |
| 3. 若仍在运行不得擅自结束 | 不适用（已退出） |
| 4. 定位真实 settings.json | `E:\WEN Audio Bus Data\settings.json`（及 `settings.backup.json`） |
| 5. 读取并记录大小 / SHA-256 / 结构 | primary `1920 B / e4b71ffe94bedf505e07f1318dfa8e0774fbb3239c63bd74b2d7b5b2dbb7f233`；backup `1920 B / e02fc036a70f76d941ef8802f7a0fd1f4840177f8128457587e948cacc16ab71`；各 **11 条** `Apps[]` |
| 6. 创建完整备份 | ✅ 双份（见 F.2） |
| 7. 验证备份可读且 SHA-256 一致 | ✅ 双份逐份校验，与源文件 SHA-256 完全一致 |
| 8. 识别测试助手留下的记录 | 见 F.3（**两条**，识别证据同时满足三个条件） |
| 9. 仅在有明确证据时删除 | ✅ 仅删除 2 条；无法确认归属的一律保留 |
| 10. 保留其他所有记录与设置 | ✅ 其余 9 条真实记录 + 全部设置逐项未动 |
| 11. 清理后重新解析并逐项比较 | ✅ 见 F.4 |
| 12. 记录前后大小 / SHA-256 / 变化内容 / 备份位置 | ✅ 见 F.2 / F.4 |

**绝对禁止项**：未清空整个文件 · 未重置所有设置 · 未删除无法确认归属的记录 · 未为让测试通过重建用户配置 · **未覆盖或删除任何 Snapshot** · **未结束用户进程** · **未碰回收站**。

### F.2 备份位置（两份，均已校验 SHA-256 一致）

```
E:\WEN Audio Bus Data\backup\settings.json.pre-s7-20261013-204654
E:\WEN Audio Bus Data\backup\settings.backup.json.pre-s7-20261013-204654
E:\Temp\s7backup\settings.json.pre-s7-20261013-204654
E:\Temp\s7backup\settings.backup.json.pre-s7-20261013-204654
```

### F.3 删除的两条测试记录及其识别证据

**识别条件（必须同时满足三条）**：① `Name == "WenBusVerify"`；② `Key` 含 `wenbusverify.exe`；③ `Key` 以 `exe:e:\temp\` 开头。

| # | 被删除的 Key | 归属 |
|---|---|---|
| 1 | `exe:e:\temp\wenbusverify\bin\wenbusverify.exe` | Stage 5 验证器构建目录（测试助手） |
| 2 | `exe:e:\temp\v1build\s6\wenbusverify.exe` | Stage 6 验证器构建目录（测试助手） |

> 这两条是**驻留产品实例**在测试期间观测到测试助手的真实音频会话后、**按设计**写入的，属产品既定行为，
> 不是损坏。Stage 7 在获得明确授权后清除。

### F.4 清理前后对比

| 项 | 清理前 | 清理后 |
|---|---|---|
| `settings.json` 大小 / SHA-256 | `1920 B` / `e4b71ffe…` | **`1618 B`** / **`880b2befe9916c623d16edc0adbda52c37084f85e69841d47d448448a41dc2aa`** |
| `settings.backup.json` 大小 / SHA-256 | `1920 B` / `e02fc036…` | **`1618 B`** / **`d244a9b3c4cbc4a4b597b4f23b48f62d646ad5b564d4cb02b38a8d37adcbf9de`** |
| `Apps[]` 条数 | 11 | **9**（−2，即上表两条） |
| harness 残留条数 | 2 | **0** |
| `Version` | `1` | `1`（未变） |
| `StartupEnabled` | `True` | `True`（未变） |
| `LastUiMode` | `Full` | `Full`（未变） |
| `FullWindow` | `{816,390,928,660}` | 未变 |
| `SavedUtc` | primary `2026-10-13T12:25:33.0121414Z` | 未变 |
| 其余 9 条真实应用记录 | — | **原样未动** |

### F.5 安装测试期间的数据保护（本阶段最强证据）

| 机制 | 结果 |
|---|---|
| 全程隔离 | 真实目录改名移走，产品只能看到空目录 |
| 逐字节证明 | 运行前后 SHA-256 清单**完全一致**（4 个文件，`equal=True`） |
| 异常兜底 | 脚本 `finally` + 顶层 `except` 双保险，**绝不遗留被挪走的数据目录** |
| 自启快捷方式 | 运行前备份、运行后清理本次产生的项、恢复原项并校验 SHA-256 |
| 安装/卸载本身 | 安装器与卸载器**均不读写** `E:\WEN Audio Bus Data`（静态判据 `S7-STA-006` 反断言 + 实测 SHA-256 一致） |

**结论：Stage 7 全程未对用户真实数据造成任何修改。** 唯一的用户数据改动是 §F.1 的授权清理，且已完整备份、可逆。

---

## G. Git

| 项 | 内容 |
|---|---|
| 仓库 | `E:\Visualstudio\WENAudioBus\`（**独立仓库**，未与其他仓库合并） |
| 分支 | `main` |
| Stage 7 起点 | `2acda4e`（Stage 6 报告） |
| **Stage 7 实现提交** | **`4feb620`** — `feat(v1-s7): seal V1 at 1.0.0 with a per-user installer and delivery docs`（24 文件，+2254 / −17） |
| 本报告提交 | 紧随其后 `docs(v1-s7): add the Stage 7 report` |
| 暂存纪律 | **全部使用显式路径暂存**；未使用 `git add .` / `-A` / `commit -am`；提交前核对 `git diff --cached --name-only` |
| amend | **未使用** |
| 其他仓库 | **未改动**（Platform 仓库、SoundCleaner 均未触碰） |
| 提交内容审查 | 未提交：用户数据、settings 备份、Snapshot、数据库、密钥、日志、构建产物、安装测试数据（均由 `.gitignore` 与显式路径双重保证） |
| 最终工作区 | 干净（`git status --short` 为空） |

---

## H. 清理与保留

### H.1 已清理

| 项 | 位置 | 说明 |
|---|---|---|
| 本次安装测试产生的安装目录 | `%LOCALAPPDATA%\WEN Audio Bus` | 每次测试后由卸载器移除 |
| HKCU 卸载登记项 | `HKCU:\...\Uninstall\WENAudioBus` | 已移除（含首轮失败后手工清除的残留） |
| 隔离数据目录 | `E:\WEN Audio Bus Data`（临时态） | 已删除，原目录已恢复 |
| 本次测试产生的自启快捷方式 | `...\Startup\WEN Audio Bus.lnk` | 已删除；**用户原有的**已恢复并校验 SHA-256 |
| 探测用临时快捷方式 | `...\Programs\zz-*.lnk` | 已删除 |
| 构建输出 | 全部位于 `E:\Temp\` 与 `E:\WEN Audio Bus Releases\` | **仓库内无构建产物** |

### H.2 保留（如实说明）

| 项 | 位置 | 原因 |
|---|---|---|
| **开始菜单快捷方式残留** | `%APPDATA%\...\Start Menu\Programs\WEN Audio Bus.lnk` | **无法删除** —— 宿主级 `ACCESS_DENIED`（见 §E.4）。这是**本阶段唯一未能清理的自产残留**。用户可**重启资源管理器或重启电脑后**直接删除；该文件仅是一个指向安装目录的快捷方式，不指向任何危险目标 |
| 数据目录与备份 | `E:\WEN Audio Bus Data\`（含 `backup\` 两份 pre-s7 备份） | 用户数据与回滚副本，**必须保留** |
| 用户原有自启快捷方式 | `...\Startup\WEN Audio Bus.lnk`（1566 字节） | 用户既有资产，已原样恢复 |
| 仓库外测试证据 | `E:\Temp\wenbusverify\s7run2\`、`s7resident\`、`s7static\`；`E:\Temp\s7probe\*.log` / `*.json` | 原始日志与可复核证据 |
| 发布包 | `E:\WEN Audio Bus Releases\` | 正式交付物 |
| 旧版本 payload | `E:\Temp\v1build\s7\payload-legacy\`（0.7.0）、`src-s6\` | 升级测试证据 |
| 回收站 | — | **未触碰**（未清空、未读取、未恢复） |

---

## I. 已知限制与 V2 候选

### I.1 未验证 / 受限制事项（完整清单）

| # | 事项 | 状态 | 说明 |
|---|---|---|---|
| 1 | 托盘真实人工交互（单击 / 右键 / 开合 / 隐藏后存活 / 托盘退出释放） | **BLOCKED**（`S3-RUN-003`） | 需人工操作真实实例；测试期间受 C-6 保护未结束用户进程。交付后由用户按用户说明第 4 / 11 节操作。**→ 其主题已由最终验收补充自动覆盖（见 §K）：托盘交互 23/23 PASS；仅「真实鼠标手感」等 4 项仍为人工验收** |
| 2 | 真实切换系统默认输出设备 | **BLOCKED**（`S4-RUN-004`） | 会修改用户真实音频配置，V1 测试纪律禁止。**→ 仍 BLOCKED（§K 未改判）** |
| 3 | 主音量**写**路径的破坏性验证 | **NOT VERIFIED** → **PASS（§K 闭环）** | 写入会改变可听系统音量。最终验收补充中已用**可恢复、不可闻、双向可证**的方式在真实设备上完成 **11/11 PASS**，原音量与静音状态已恢复并复核（见 §K 与 `V1-S7_Final_Acceptance_Supplement.md` §2） |
| 4 | **真实 WEN Audio Platform 双向联调** | **PENDING** | `Real Platform Integration: PENDING`，留待 **Stage 8**。**Mock 验证不等于真实集成** |
| 5 | 三产品联合测试 | 未做 | V1 范围外 |
| 6 | 开始菜单快捷方式创建/覆写/删除 | **BLOCKED（宿主）** | 见 §E.4 / §H.2。**→ 最终验收补充中复核：`SHFileOperationW`（带撤销 / 永久）与 `DeleteFileW` 仍全部被拒绝（`DE_ACCESSDENIEDSRC` / Win32 5），保留并记录，已给出重启后清理步骤（§K）** |
| 7 | 代码签名 | 未做 | 无证书；如实声明，**未伪造签名** |

### I.2 产品范围限制（刻意不做）

不提供输出设备选择 · 不提供应用级输出路由 · 不提供电平表（Meter）· 不提供完整设备热插拔框架 · 不提供设备列表管理界面 · 不支持增益 > 100% · 不做多 Session 聚合/平均/猜测 · 不做音频处理（无 Loopback / DSP / EQ / 压缩器）· 不安装虚拟音频驱动 · Snapshot 不含系统主音量。

### I.3 行为限制（用户可感知）

| # | 限制 |
|---|---|
| **B-1** | **同一应用存在多个音频会话时不可控**（如本机 `System Sounds` 有 3 个会话）→ 显示 `--` 并禁用控件。**WEN 绝不聚合、绝不平均、绝不猜测**。记录为 **Q-1，待用户裁决**，本阶段**未擅自放宽** |
| B-2 | 紧凑面板最多显示 6 个应用 |
| B-3 | 只有正在发声的应用出现在紧凑面板 |
| B-4 | 启动后头 60 秒内所有已知应用都会显示（设计行为） |
| B-5 | 设备友好名读取失败时回退为「默认输出设备」，音量控制不受影响 |
| B-6 | 设置数据目录固定为 `E:\WEN Audio Bus Data` |
| B-7 | 仅支持 Windows x64 |

### I.4 V2 候选（`docs/release/V1-V2候选清单.md`）

优先级 A：输出设备选择（需公开 API 或受控驱动）· 电平表 · 完整热插拔框架 · 应用级输出路由。
优先级 B：多 Session 聚合（需先解决 Q-1）· 配置文件/预设 · 全局热键 · 主题 · 多语言 · 数据目录可配置。
优先级 C（产品决策）：Q-1 的处置 · 是否支持增益 > 100% · 是否引入签名与自动更新 · 是否提供 MSI。
明确不做：DSP、Loopback 持续采集、自动音量平衡、动态范围压缩/限制器、常驻音频处理线程。

### I.5 与 Platform 相关的边界（防止误读）

- Bus 的 `Capabilities` 为**空集**（Platform 的 15 个 Capability 全为音频**资产**操作）。
- Bus **不引用** Platform 程序集，仅镜像公开契约；两者**可独立运行**（`S6-RUN-013` 实测）。
- 身份体系**正交**，**不存在**任何映射。
- Platform 不可用时 Bus **完全正常工作**（硬性要求，已验证）。
- **Stage 7 未修改 Platform 1.0 的任何文件，未修改冻结协议，未把 Platform 源码复制进本仓库，未合并两个仓库。**

---

## J. 普通用户使用指南（摘要）

> 完整版见包内 `V1-用户使用说明.md`（中文）与 `README.txt`（英文）。

### J.1 安装

1. 解压 `WEN-Audio-Bus-1.0.0-Setup.zip`。
2. 双击 **`Install.cmd`**。
3. **不需要管理员权限**，不会弹出 UAC。
4. 程序安装到 `%LOCALAPPDATA%\WEN Audio Bus`，只写当前用户的开始菜单与 `HKCU`。
5. 如果提示快捷方式无法创建：**安装仍然成功**，可从安装目录直接运行 `WENAudioBus.exe`。

### J.2 第一次启动

从开始菜单（或安装目录）启动 WEN。**它不会弹出窗口** —— 而是安静地待在通知区域（托盘，时钟旁边）。

### J.3 日常使用

| 操作 | 结果 |
|---|---|
| 单击托盘图标 | 打开**紧凑面板** |
| 面板顶部主控条 | **默认输出设备**名称 + 连接状态 + **系统主音量** + 主静音 |
| 拖动某个应用的滑块 | 改变**该应用**的音量 |
| 点击应用旁的喇叭按钮 | 静音 / 取消静音该应用 |
| 点击「完整 Mixer」 | 打开大窗口，看到 WEN 知道的所有应用 |
| 点击面板以外任何地方 | 面板收起 |
| 关闭窗口 | **只是隐藏**，WEN 仍在运行 |

退出：**右键托盘图标 → 退出**。

### J.4 我的设置在哪里

```
E:\WEN Audio Bus Data
```

安装与卸载**永远不会**碰这个文件夹。每个应用的音量/静音值在卸载后仍然保留，重装后会原样读回。

### J.5 升级 / 卸载

- **升级**：直接运行新版 `Install.cmd` 覆盖安装即可，设置、快照与应用记录都会保留。
- **卸载**：双击 `Uninstall.cmd`，或「设置 → 应用 → 已安装的应用 → WEN Audio Bus」。
  卸载会删除程序目录、开始菜单快捷方式与注册表项，**不会删除你的个人数据**。

### J.6 遇到问题时

| 现象 | 处理 |
|---|---|
| 托盘找不到图标 | 展开通知区域的隐藏图标；或重新启动 WEN |
| 某个应用显示 `--` | 该应用同时有多个音频会话，WEN 刻意不猜测（见 §I.3 B-1） |
| 看不到某个应用 | 它当前没有发声；打开「完整 Mixer」查看只读列表 |
| 设置好像丢了 | 打开 `E:\WEN Audio Bus Data`，WEN 会用 `settings.backup.json` 自动恢复损坏的主文件 |
| 想彻底重置 | 手动删除 `E:\WEN Audio Bus Data` 文件夹（**这会删除你的全部设置**） |
| 安装时提示程序正在运行 | 先从托盘退出 WEN，再重新运行安装程序 |

---

## K. 最终验收补充（2026-10-13，提交 `8199ee9` 起）

按《WEN Audio Bus Stage 7 — 最终验收补充工单》执行，**只做验收补充，未重新施工**。
完整内容见 **`docs/stage-reports/V1-S7_Final_Acceptance_Supplement.md`**。要点：

| 工单项 | 结果 |
|---|---|
| ① 主音量真实功能验证 | **11 / 11 PASS** —— 真实设备 `Out 1-2 (MOTU M Series)` 上完成写入 / 回读 / 静音 / 取消静音 / **双向不串**（主→应用 6 会话无变化；应用→主 主音量与主静音均未动）/ 原值恢复 / 默认设备 id 前后一致。**本报告 §I.1 中「主音量写路径 NOT VERIFIED」由此闭环为 PASS** |
| ② 托盘人工交互验收 | **自动部分 23 / 23 PASS**（单击开合、双击、关闭后驻留、最小化后恢复、二次启动交接、右键菜单、「退出」真正结束进程并注销图标、无重复托盘图标、设置前后一致）；**4 项需人眼/人手，明确标人工验收，未伪造 PASS** |
| ③ 快捷方式残留 | 只读复核 + 删除尝试（Shell 带撤销 / Shell 永久 / `DeleteFileW`）**仍全部被拒绝**（`DE_ACCESSDENIEDSRC` / Win32 5）→ **保留并记录**，已给出**重启后清理步骤**（只删这一条，不触碰其他开始菜单项） |
| ④ 完整验收报告 | 见补充报告（13 项必需内容全部覆盖，**分套件、分阶段统计，并声明无重复用例**） |
| ⑤ 执行边界 9 条 | 逐条遵守；`src/` 产品代码**零改动**；`4feb620` / `86ff6bb` **未被修改**；单独提交 |

**分阶段回归（工单要求分别统计）**：Stage 1–5 = **100**（97 PASS / 3 BLOCKED）、
Stage 6 = **30**（28 PASS / 1 SKIP / 1 BLOCKED）、Stage 7 = **15**（15 PASS），合计 **145**，
**重复用例 0**（各 Stage 用例 Id 前缀互不重叠）。

**Stage 8 未被启动；WEN Audio Platform 1.0 未被修改。**

---

## 附：本阶段证据索引（仓库外）

| 证据 | 路径 |
|---|---|
| 全量回归 JSON | `E:\Temp\wenbusverify\s7run2\verify-report.json` |
| 驻留实例 Runtime JSON | `E:\Temp\wenbusverify\s7resident\verify-report.json` |
| 静态/模型 JSON | `E:\Temp\wenbusverify\s7static\verify-report.json` |
| 端到端安装日志 | `E:\Temp\s7probe\e2e-install.log` |
| 稳定性测量 | `E:\Temp\s7probe\stability.log`、`stability.json` |
| 模块枚举 | `E:\Temp\s7probe\modules.json` |
| 发布包 | `E:\WEN Audio Bus Releases\WEN-Audio-Bus-1.0.0-Setup\` + `.zip` + `SHA256SUMS.txt` |
| 构建信息 | `E:\WEN Audio Bus Releases\WEN-Audio-Bus-1.0.0-Setup\BUILD-INFO.txt` |
| 用户数据备份 | `E:\WEN Audio Bus Data\backup\settings{,.backup}.json.pre-s7-20261013-204654`、`E:\Temp\s7backup\` |
| **最终验收补充：主音量真实验证** | `E:\Temp\wenbusverify\s7mv\master-volume-check.json`（+ `.recovery.json`） |
| **最终验收补充：托盘交互验收** | `E:\Temp\s7probe\tray-verify.json`、`E:\Temp\s7probe\compact-panel.png` |
| **最终验收补充：静态重跑** | `E:\Temp\wenbusverify\s7static2\verify-report.json` |
| **最终验收补充：发布包烟测** | `E:\Temp\s7probe\smoke-1.0.0.log`（14/14，数据目录 `equal=True`） |

**报告结束。Stage 7 全部安全可执行工作已完成。Stage 8 未被启动。**

> 后续：《`V1-S7_Final_Acceptance_Supplement.md`》（最终验收补充报告，提交 `8199ee9` 起）为**加法**补充，
> 不改写本报告结论，详见 §K。
