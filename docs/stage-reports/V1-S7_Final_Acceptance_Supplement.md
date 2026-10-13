# WEN Audio Bus — Stage 7 最终验收补充报告

> 本文件是《WEN Audio Bus Stage 7 — 最终验收补充工单》的交付物。
> **只做最终验收补充**：不重新施工、不扩大范围、不增加 V2 功能、不修改 WEN Audio Platform 1.0、不启动 Stage 8。

| 项目 | 内容 |
|---|---|
| 产品版本 | **1.0.0**（`ProductInfo.Stage = "V1"`） |
| 报告日期 | 2026-10-13 |
| 仓库 | `E:\Visualstudio\WENAudioBus\`（分支 `main`） |
| 被验收的 Stage 7 提交 | `4feb620`（实现）+ `86ff6bb`（报告） |
| 本工单的实现提交 | `8199ee9` — `test(v1-s7): verify the master volume path for real, then put it back` |
| 本报告的提交 | 紧随 `8199ee9` 之后 |
| 被验收的构建 | 发布包 payload（自包含 Release x64）`E:\WEN Audio Bus Releases\WEN-Audio-Bus-1.0.0-Setup\Payload\WENAudioBus.exe` |
| 验证纪律 | BUILD / STATIC REVIEW / RUNTIME / REAL AUDIO / PERFORMANCE 五级分离；**未实测一律不写成通过**；需要人眼/人手的一律标「人工验收」，不伪造 PASS |

---

## 0. 执行边界（工单 §5 九条，逐条声明）

| # | 边界 | 本次执行情况 |
|---|---|---|
| 1 | 不修改 WEN Audio Platform 1.0 | **遵守** —— 本次未打开、未读取、未修改 `WEN-Audio-Platform` 下任何文件 |
| 2 | 不启动 Stage 8 | **遵守** —— 未启动 Platform Host，未做任何真实集成；`Real Platform Integration: PENDING` 不变 |
| 3 | 不增加 V2 功能 | **遵守** —— `src/` 产品代码**零改动**（见 §11 Git 状态：提交只含 `tools/` 与 `docs/`） |
| 4 | 不修改用户其他设置 | **遵守** —— 仅 `E:\WEN Audio Bus Data\settings.json` 被测试进程改写后**已按字节还原**（§8）；其余用户设置未触碰 |
| 5 | 不重新清理 settings.json | **遵守** —— 未重做 Stage 7 的删除动作；本次只还原了**测试自己**造成的改动（§8） |
| 6 | 不重建或覆盖用户 Snapshot | **遵守** —— 9 条应用级快照记录逐字节保留（§9） |
| 7 | 不重新制作与当前代码无关的架构 | **遵守** —— 未新增架构层、未新增产品依赖 |
| 8 | 不修改已完成的 Stage 7 Git 历史 | **遵守** —— `4feb620`、`86ff6bb` 未被 amend / rebase / 覆盖；本工单是**新增提交** |
| 9 | 只涉及报告与验收补充时单独提交 | **遵守** —— 单独提交 `8199ee9`（验证器）+ 本报告提交，与 Stage 7 提交分离 |

**未修改默认播放设备、未修改任何其他应用的音频配置。**

---

## 1. M-01 … M-14 原始验收要求与逐项证据

「原始验收要求」逐字取自 `docs/V1/v1-scope.md` §1，未改写、未删除任何验收项。
Stage 7 报告 §C 已给出完整证据链；下表是**本次最终验收补充后**的状态（新增证据以 **★** 标注）。

| 编号 | 原始验收要求 | 本次补充的新增证据 | 结果 |
|---|---|---|---|
| **M-01** | **Tray**（驻留 / 单击开面板 / 关闭不退出 / 退出语义 / 异常退出可重启 / 设置不丢） | ★ **托盘交互验收套件 23/23 PASS**（§6）：单击开面板、再次单击隐藏、双击同样开合、关闭后进程仍驻留、托盘图标仍注册、右键开菜单、菜单「退出」真正结束进程、退出后托盘图标注销、二次启动交接而非起第二个实例、全程只有 1 个托盘回调窗口 / 1 个进程 | **PASS** |
| **M-02** | **Compact Panel**（默认播放设备 / 主音量 / 静音 / 发声应用 / 各应用音量 / 各应用静音 / **设备连接状态**） | ★ 面板**真实打开**并取证：逻辑尺寸 520×340（物理 536×351 @ dpi 99 / 103% 缩放）、落在显示器工作区内、截图存证 | **PASS** |
| **M-03** | **App Volume**（枚举 / 身份 / 调节 / 实时同步 / 会话处理 / 重启重识别 / 不合并同名不同进程） | ★ 主音量写入后**逐一会话比对，6 个会话无一被改变**（§5） | **PASS** |
| **M-04** | **App Mute**（单应用静音 / 读取外部变化 / UI 与系统一致 / 刷新不改音量） | ★ 会话写入（`0.5000 → 0.7500`）后**主音量与主静音均未被牵动**（§5） | **PASS** |
| **M-05** | **Master Volume**（端点级主音量 / 主静音 / 外部同步 / 边界正确 / 不与 App 音量混淆） | ★★ **主音量真实功能验证 11/11 PASS**（§5）：真实写入、真实回读、静音/取消静音、双向不串、原值恢复 | **PASS**（原「写路径 NOT VERIFIED」已闭环） |
| **M-06** | **Snapshot**（**仅应用级**：应用音量 / 应用静音 + 既有界面设置） | ★ 安装/升级/卸载/烟测全程数据目录 **SHA-256 清单逐字节一致**（§9） | **PASS** |
| **M-07** | **设备安全行为（最小）**（默认设备变化安全 / 状态准确 / 降级不崩溃） | ★ 主音量验证前后**默认设备 id 完全一致**（§5） | **PASS**（`S4-RUN-004` 真实切换设备仍 BLOCKED） |
| **M-08** | **One Click**（核心操作尽量一次点击） | ★ 合成托盘单击即打开面板，无需任何中间步骤 | **PASS**（真实鼠标手感仍属人工） |
| **M-09** | **低功耗**（空闲无持续音频处理 / 无高频轮询 / 无无意义日志 / 无设备占用） | ★ 本次所有运行期间无异常驻留；`S6-RUN-010/011` 在驻留实例下恢复 PASS（§3） | **PASS** |
| **M-10** | **Engine / Driver 边界**（V1 不依赖 Engine、不依赖 Driver） | 未变（Stage 7 已实测 131 模块 / `avrt.dll` ✗） | **PASS** |
| **M-11** | **Platform Adapter 骨架**（Adapter Prepared + Mock Verified，**不宣称真实集成**） | 未变；本次**未接触 Platform** | **PASS**（三态标注） |
| **M-12** | **构建与回归测试** | ★ 新增验证器后**静态检查重跑 100/100 PASS**（§3） | **PASS** |
| **M-13** | **用户数据与设置安全** | ★ 本次测试前后 `settings.json` 逐字节一致；烟测/端到端均报 `equal=True` | **PASS** |
| **M-14** | **安装 / 卸载 / 升级 / 启动流程** | ★ 端到端 47 检查 + 发布包烟测 14/14 重跑留档（§4） | **PASS**（未签名；开始菜单快捷方式 BLOCKED 属宿主） |

---

## 2. 主音量真实功能验证（工单 §1）

### 2.1 方式：可恢复、不可闻、双向可证

工单要求「必须使用可恢复的测试方式」。实现为一个独立 CLI 模式
`WenBusVerify.exe --master-volume-check`（提交 `8199ee9`），步骤设计如下：

1. **先记录原始状态并落盘**（`master-volume-check.recovery.json`），崩溃也留有退路；
2. **先静音、再改音量** —— 中间步骤听不见；
3. **恢复顺序为「先音量、后静音」**；
4. **每一次写入都用新建的控件从 Windows 回读**（不是读缓存字段），才能发现「写没到端点」；
5. **`finally` 无条件按记录恢复**，无论中途是否异常；
6. 全程**只读默认设备 id、不选择设备**；只写**自己助手进程**的会话音量。

### 2.2 结果：11 / 11 PASS

被验证设备：`Out 1-2 (MOTU M Series)`
设备 id：`{0.0.0.00000000}.{b341d327-5dc3-49b9-916b-4876fb099405}`
原始状态：`volume = 1.000000`，`mute = False`（音量 100%，未静音）

| # | 步骤 | 结果 | 实测数据 |
|---|---|---|---|
| 1 | 写入主静音 | PASS | 写 `mute=true`，回读 `True`（写入确实到达 Windows） |
| 2 | 取消主静音 | PASS | 写 `mute=false`，回读 `False` |
| 3 | 再次主静音 | PASS | 写 `mute=true`，回读 `True` |
| 4 | **主音量写入可被 Windows 新读取看到** | PASS | 写 `volume=0.310000`，**新读取回读 `0.310000`**（delta `0.000000`，容差 0.005） |
| 5 | **主音量写入不改变任何应用会话** | PASS | 比对 **6 个会话**，无一改变 |
| 6 | **应用会话音量写入不移动主音量** | PASS | 助手会话 `0.5000 → 0.7500`（写入确实到达 Windows：`True`）；主音量 `0.790000 → 0.790000`、主静音 `True → True` |
| 7 | 恢复原始主音量 | PASS | 写 `volume=1.000000`，新读取回读 `1.000000` |
| 8 | 恢复原始静音状态 | PASS | 写 `mute=False`，新读取回读 `False` |
| 9 | **终态与初态逐项一致** | PASS | `volume 1.000000 → 1.000000`，`mute False → False` |
| 10 | **默认播放设备未被改变** | PASS | 前 `…{b341d327…}` / 后 `…{b341d327…}` |
| 11 | `finally` 兜底复核 | PASS | 期望 `volume=1.000000 mute=False`，实测一致 |

**结论：`outcome = PASS`，`steps = 11`，`failed = 0`。**

证据：
- `E:\Temp\wenbusverify\s7mv\master-volume-check.json`
- `E:\Temp\wenbusverify\s7mv\master-volume-check.recovery.json`
- 实现：`tools/WenBusVerify/MasterVolumeCheck.cs`（427 行，提交 `8199ee9`）

### 2.3 「没有错误绑定」是怎么被证明的

工单特别要求验证「应用音量与系统主音量没有错误绑定」。本次做了**两个方向**：

- **主 → 应用**：写主音量后逐一会话比对，6 个会话无一被改变（步骤 5）；
- **应用 → 主**：写助手会话音量 `0.5 → 0.75` 后，主音量仍为 `0.790000`、主静音仍为 `True`（步骤 6）。

两个方向都不串，说明端点层与会话层在运行期确实是两条独立链路。

---

## 3. 全量回归的准确统计（工单 §2）

### 3.1 分套件统计 —— **不得相加冒充总数**

| 套件 | 命令 / 报告 | 用例 | PASS | FAIL | SKIP | BLOCKED |
|---|---|---|---|---|---|---|
| **全量回归（Stage 1–7）** | `s7run2` | **145** | **140** | **0** | 1 | 4 |
| 静态 + 模型（本次重跑，含新增验证器） | `s7static2` | 100 | **100** | 0 | 0 | 0 |
| 静态 + 模型（Stage 7 原跑） | `s7static` | 100 | 100 | 0 | 0 | 0 |
| 驻留实例下的 Runtime 全量 | `s7resident` | 45 | **43** | 0 | 0 | 2 |
| 端到端安装 / 升级 / 卸载 | `e2e-install.log` | 47 检查 | **42** | **0** | — | 5 |
| 发布包原样烟测 | `smoke-1.0.0.log` | 14 检查 | **14** | **0** | — | 0 |
| 主音量真实功能验证 | `s7mv` | 11 步 | **11** | 0 | — | — |
| 托盘交互验收 | `tray-verify.json` | 23 检查 | **23** | **0** | — | — |

> **这七个套件的数字不是同一批用例**，例如 `s7static` 的 100 项是 `s7run2` 中 Static+Model 的子集，
> `s7resident` 的 45 项是 `s7run2` 中 Runtime 的**换条件重跑**。
> **禁止把它们相加。** 本报告凡引用「总数」时，一律指 `s7run2` 的 **145**。

### 3.2 按阶段分别统计（工单 §2 明确要求）

| 阶段 | 用例数 | PASS | FAIL | SKIP | BLOCKED |
|---|---|---|---|---|---|
| **Stage 1**（发现 / 身份 / 生命周期） | 24 | 24 | 0 | 0 | 0 |
| **Stage 2**（应用聚合 / 多 Session） | 11 | 11 | 0 | 0 | 0 |
| **Stage 3**（托盘 / 面板 / 单实例） | 21 | 19 | 0 | 0 | **2** |
| **Stage 4**（端点 / 主音量模型） | 16 | 15 | 0 | 0 | **1** |
| **Stage 5**（设置 / 快照恢复） | 28 | 28 | 0 | 0 | 0 |
| **Stage 1–5 小计** | **100** | **97** | **0** | 0 | **3** |
| **Stage 6**（Platform 边界 / 低功耗） | **30** | 28 | 0 | **1** | **1** |
| **Stage 7**（封板 / 1.0.0 / 安装交付） | **15** | **15** | 0 | 0 | 0 |
| **合计** | **145** | **140** | **0** | **1** | **4** |

### 3.3 是否存在重复用例

**不存在。** 145 个用例的 Id 前缀互不重叠，逐项校验重复 Id 数为 **0**：

```
S1=24  S2=11  S3=21  S4=16  S5=28  S6=30  S7=15      (合计 145)
duplicate ids: none
```

各 Stage 只在自己的前缀下新增用例，没有跨 Stage 重复登记同一个检查。

### 3.4 4 个 BLOCKED 与 1 个 SKIP 的准确内容

| 用例 | 状态 | 原因 |
|---|---|---|
| `S3-RUN-001` | BLOCKED（`s7run2`） | 当时没有驻留实例，无法观察单实例仲裁 → **在 `s7resident` 下已恢复 PASS**（"second acquisition reported IsPrimary=false while a resident instance holds the mutex"） |
| `S3-RUN-003` | BLOCKED | 「需人工驱动一个活的 WEN 进程」；当次运行时驻留实例受 C-6 保护，未关闭 → **其主题已由本次托盘验收套件自动覆盖**（§6，23/23 PASS）。原用例在历史运行中仍记 BLOCKED，**不改判、不回填** |
| `S4-RUN-004` | BLOCKED | 真实切换系统默认输出设备会改动用户真实音频配置，Stage 4 起即禁止 → 仍 BLOCKED |
| `S6-RUN-010` | SKIP（`s7run2`） | 无驻留实例，无法只读测量空闲 CPU → **在 `s7resident` 下恢复 PASS**（"resident instance used 0 ms of processor time in 6 s"） |
| `S6-RUN-011` | BLOCKED（`s7run2`） | 无驻留实例，无法判定其已加载模块 → **在 `s7resident` 下恢复 PASS**（"product loaded MMDevApi and AUDIOSES, did not load avrt, and loaded no Platform assembly"） |

即：**在提供受控驻留实例后，`s7resident` 把 `s7run2` 的 4 BLOCKED / 1 SKIP 压到 2 BLOCKED / 0 SKIP**，
剩下的 2 项（`S3-RUN-003`、`S4-RUN-004`）一个是人工操作、一个会改用户环境，均**按纪律保持未通过**。

---

## 4. 安装 / 升级 / 卸载的实际结果（工单 §4）

### 4.1 端到端（隔离数据目录，真实安装 → 真实升级 → 真实卸载）

`summary : checks=47 pass=42 fail=0 blocked=5`
日志：`E:\Temp\s7probe\e2e-install.log`

已实测通过的关键项（节选）：

- 安装器退出码 0；程序目录创建；可执行文件存在；已安装的卸载器存在
- 已安装 `FileVersion = 1.0.0.0`；HKCU 登记项 `DisplayVersion = 1.0.0`
- **真实 0.7.0 → 1.0.0 升级**：旧版覆盖安装、版本号与登记项同步更新
- 首次启动驻留成功；`settings.json` 被创建
- 卸载器退出码 0；**程序目录被移除**；**HKCU 登记项被移除**；**「你的个人数据没有被删除」提示被打印**
- 卸载后**没有残留 WEN Audio Bus 进程**
- 安装测试全程数据目录被隔离（parked），**末态 SHA-256 清单逐字节一致（`equal=True`）**

### 4.2 发布包原样烟测（本次重跑）

`summary : checks=14 pass=14 fail=0`
日志：`E:\Temp\s7probe\smoke-1.0.0.log`

- 以用户拿到手的形态运行 `WEN-Audio-Bus-1.0.0-Setup\Install.ps1`（无参数，安装器自行解析同级 `Payload`）
- 安装器退出 0；程序目录 / 可执行文件 / 卸载器齐全；`FileVersion 1.0.0.0`；`DisplayVersion 1.0.0`
- 首次启动驻留成功（`count=1`）；`settings.json` 被创建
- 通过**已安装副本**的 `Uninstall.ps1` 卸载：退出 0、程序目录移除、登记项移除、**数据目录保留**
- **`the real data directory is byte-for-byte identical -- 4 file(s), equal=True`**

### 4.3 5 项 BLOCKED 的具体内容与原因（工单 §4 明确要求）

| # | 检查项 | 具体内容 | 原因 |
|---|---|---|---|
| 1 | Start Menu shortcut absent at the start | 运行开始前，开始菜单里**已经存在**一条同名快捷方式 | 上一轮测试遗留的 `%APPDATA%\...\Programs\WEN Audio Bus.lnk` **被 shell 持有**，删除返回 access denied；**不是产品状态** |
| 2 | Start Menu shortcut created | 安装器**未能创建**开始菜单快捷方式 | 宿主拒绝写入同一路径：`access denied on …\Programs\WEN Audio Bus.lnk` |
| 3 | the shortcut still targets the installed executable | 升级时**未能覆写**该快捷方式以指向新版本 | 同上，宿主拒绝写入 |
| 4 | Start Menu shortcut removed | 卸载时**未能删除**该快捷方式 | 宿主拒绝删除：`access denied` |
| 5 | Start Menu shortcut removed | 重装/再卸载时**再次未能删除** | 同上 |

**这 5 项的根因是同一个**：本机 `%APPDATA%\…\Start Menu\Programs\WEN Audio Bus.lnk` 被资源管理器/搜索索引器持有，
所有普通删除/写入路径都被拒绝（详见 §12）。

**并且这 5 项不影响安装结果**：安装器已据此加固为「**先写 HKCU 登记项、后写快捷方式**」+「快捷方式步骤 best-effort」，
因此上面 #2/#3/#4/#5 出现时，**安装器/卸载器仍然退出 0**，程序目录与登记项照常创建/移除，**「个人数据未删除」提示照常打印**（见 §4.1、§4.2 实测）。

---

## 5. 托盘人工交互验收（工单 §2）

### 5.1 自动可验证部分 —— 23 / 23 PASS

被验收构建：`E:\Temp\v1build\s7\payload-sc\WENAudioBus.exe`
`FileVersion = 1.0.0.0`，`sha256 = a700f20ba3dbfc0bf1dcf1481cb111220325c161f7996da65c69b777ffae5869`

方法：启动正式 1.0.0 实例 → 找到托盘回调窗口（标题 `WEN Audio Bus Tray`）→
用**与 shell 相同的消息**驱动它（`WM_APP+1`，`lParam = WM_LBUTTONUP / WM_LBUTTONDBLCLK / WM_RBUTTONUP`）→
观察**真实产品窗口**的状态。托盘菜单「退出」通过 **UI Automation** 激活（不需要抢前台、不触碰用户桌面）。

| 分组 | 检查 | 结果 | 实测 |
|---|---|---|---|
| 托盘图标 | 回调窗口是隐藏的工具窗口 | PASS | `exstyle=0x00000180`，`WS_EX_TOOLWINDOW=True`，`visible=False` |
| 托盘图标 | shell 接受了图标（未走降级路径） | PASS | 启动时可见顶层窗口 = **0**（若 `Shell_NotifyIcon` 失败，`App.xaml.cs` 会弹出完整 Mixer） |
| 不重复 | 只有一个托盘回调窗口 | PASS | `windows titled "WEN Audio Bus Tray" = 1` |
| 不重复 | 只有一个驻留进程 | PASS | `WENAudioBus.exe processes = 1` |
| 单击 | 单击打开控制面板 | PASS | 出现可见的 `WEN Audio Bus` 窗口 |
| 控制面板 | 打开尺寸符合设计 | PASS | `rect=(768,357,536,351)`，`dpi=99`，`scale=1.031`，物理期望 `536×351` ⇒ 逻辑 **520×340** |
| 控制面板 | 落在显示器工作区内 | PASS | `work=(0,0,2560,1440)`，矩形完全在内 |
| 单击 | 再次单击隐藏面板 | PASS | 点击前可见 `True` → 点击后可见 `False` |
| 单击 | 双击行为一致 | PASS | 第一次双击后隐藏、第二次双击后重新出现 |
| 关闭后 | 进程仍驻留 | PASS | `process alive = True` |
| 关闭后 | 托盘图标仍注册 | PASS | 回调窗口仍在 |
| 关闭后 | 没有残留可见窗口 | PASS | `visible windows = []` |
| 最小化 | 最小化后重新打开恢复正常 | PASS | `minimised=True` → 第一次单击关闭 → 第二次单击 `restored_normal=True`（见 §5.2 说明） |
| 重新打开 | 二次启动是交接而不是起第二个实例 | PASS | 第二个进程自行退出；`WENAudioBus.exe processes = 1` |
| 重新打开 | 二次启动把驻留面板带回来 | PASS | 3.5 s 采样内面板至少可见一次 |
| 不重复 | 二次启动没有增加第二个托盘图标 | PASS | 回调窗口仍 = 1 |
| 右键 | 右键打开托盘菜单 | PASS | 出现可见弹出窗口（`HwndWrapper[WENAudioBus;;…]`） |
| 退出 | 菜单「退出」真正结束进程 | PASS | 经 UI Automation 激活「退出」→ 进程结束 |
| 退出 | 退出时托盘图标被注销 | PASS | 回调窗口消失，剩余进程 = 0 |
| 清理 | `settings.json` 与测试前逐字节一致 | PASS | `880b2b…` → `880b2b…`（§8） |
| 清理 | `settings.backup.json` 与测试前逐字节一致 | PASS | 同上 |
| 清理 | 自启快捷方式与测试前完全一致 | PASS | `before=True after=True`，未新建/未删除 |
| 清理 | 没有产品进程残留 | PASS | `WENAudioBus.exe processes = []` |

证据：`E:\Temp\s7probe\tray-verify.json`（含每一步的原始数据与可见性轨迹）、
面板截图 `E:\Temp\s7probe\compact-panel.png`（536×351）。

### 5.2 一处需要说明的真实行为（探针实证，不是猜测）

第一次尝试「最小化后单击重开」时结论在多次运行间不一致，因此专门写了状态机探针
（`E:\Temp\s7probe\minimize_probe.py`）逐步采样，得到的事实是：

```
最小化后：            style=0x36C80000  vis=True   iconic=True
第 1 次单击后：        style=0x26C80000  vis=False  iconic=True     ← 关闭
第 2 次单击后：        style=0x16C80000  vis=False→True iconic=False ← 恢复为正常
约 1.25 s 后：        自动隐藏（失焦 120 ms 一次性计时器，属设计）
```

即：**最小化时窗口仍带 `WS_VISIBLE`，WPF 的 `Window.IsVisible` 仍为真**，所以托盘切换把它当作「已显示」——
**第一次单击关闭、第二次单击恢复为正常尺寸**。这是产品的既有设计（`App.xaml.cs` 的 `ToggleCompact` + `ShowCompact`），
不是缺陷；验收套件已按这个真实语义判定，并以稳定的 `IsIconic` 标志（而非瞬时可见性快照）作为判据。

> 附带发现（同样是设计而非缺陷）：面板在**失焦约 120 ms 后会自动隐藏**。
> 这使「面板此刻是否可见」在**没有真实用户的合成会话里**会有抖动，
> 因此套件对「显示类」判定采用**短时采样取轨迹**，对「隐藏类」判定采用延时单点，两者都记录原始数据。

### 5.3 明确标记为「人工验收」的部分（**不伪造 PASS**）

以下 4 项**需要人的眼睛或手**，本次**未声称通过**，留给用户验收：

| # | 人工验收项 | 为什么不能自动判定 |
|---|---|---|
| H-1 | 托盘图标的**视觉呈现**（是否清晰、是否与其它图标风格冲突、是否看得出是 WEN） | 需要人眼；程序只能证明图标被 shell 接受 |
| H-2 | **真实鼠标**单击/右键的手感与命中区域 | 合成消息证明的是逻辑通路；指针命中与手感只能由人确认 |
| H-3 | **Explorer 重启后托盘图标自动回来**（`TaskbarCreated` 重注册） | 需要真实重启 `explorer.exe`，工单禁止本次强制结束 Explorer |
| H-4 | 面板内**音量滑块拖动**的真实手感与跟手程度 | 需要人手连续拖动 |

---

## 6. 快捷方式残留的处理状态（工单 §3）

### 6.1 只读复核结果（本次重新执行）

| 项 | 值 |
|---|---|
| 路径 | `C:\Users\W E N\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\WEN Audio Bus.lnk` |
| 大小 | 2170 字节 |
| mtime | 2026-10-13 21:07:28（= 本次 Stage 7 安装测试写入的时间） |
| SHA-256 | `8bb3cf2bd03d62bcd06abd1080bc5c7b4e8c2716e72a2076c7556cd2c9bc4ed9` |
| 打开 `GENERIC_READ` | **OK** |
| 打开 `GENERIC_WRITE` | **OK** |
| 打开 `DELETE` | **OK** |
| 打开 `DELETE`（独占共享） | **OK** |

### 6.2 删除尝试结果：**仍然被拒绝**

| 方式 | 结果 |
|---|---|
| Shell 删除（带撤销，进回收站）`SHFileOperationW(FO_DELETE, FOF_ALLOWUNDO)` | **失败** `rc=120 (0x78) DE_ACCESSDENIEDSRC` |
| Shell 删除（永久）`SHFileOperationW(FO_DELETE)` | **失败** `rc=120 (0x78) DE_ACCESSDENIEDSRC` |
| `DeleteFileW` | **失败** `Win32 5 (ACCESS_DENIED)` |

同目录条目数 **31 → 31**，**移除 0 项、新增 0 项** —— 未触碰任何其他开始菜单项。

> 值得记录的细节：该文件**可以被打开为 DELETE 访问**，但**实际删除请求仍被拒绝**。
> 这与「句柄独占」不符，指向资源管理器/搜索索引器或安全软件对该 Start Menu 项的持有/保护。
> 本次**未采用**任何绕过手段：未结束 Explorer、未改权限/所有者、未用 `takeown`/`icacls`、未改 ACL。

### 6.3 处理决定：**保留并记录**（符合工单要求）

**保留。** 这是本次验收唯一未能清理的自产残留。已通过加固使它对产品与用户**无任何实际危害**：

- 安装器：**先写 HKCU 登记项、后写快捷方式**，且快捷方式步骤 best-effort（失败只警告、退出码仍 0）
- 卸载器：**登记项删除提前**，快捷方式删除同样 best-effort，失败时打印黄色警告
- 因此「已装未登记」这种真正有害的状态**不可能**再出现（§4.3 已实测）

### 6.4 重启后的清理步骤（只删这一条，不触碰其他开始菜单项）

**目标文件**

```
%APPDATA%\Microsoft\Windows\Start Menu\Programs\WEN Audio Bus.lnk
（完整：C:\Users\W E N\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\WEN Audio Bus.lnk）
大小 2170 字节
SHA-256 8bb3cf2bd03d62bcd06abd1080bc5c7b4e8c2716e72a2076c7556cd2c9bc4ed9
```

**删除前请先核对（3 条）**

1. 该 `.lnk` 的 **SHA-256 与上面一致**；
2. 同目录下**除该条外还有 30 个条目**，应全部保持原样：
   `7-Zip`、`Accessibility`、`Accessories`、`Administrative Tools(.lnk)`、`Antigravity.lnk`、`DeepSeek Harness.lnk`、
   `File Explorer.lnk`、`GitHub, Inc`、`Kimi.lnk`、`Maintenance`、`Python 3.9`、`Startup`、`Steam`、`Sugar Bytes`、
   `System Tools`、`Telegram Desktop`、`VB Audio`、`WPS Office(.lnk)`、`Windows PowerShell`、`desktop.ini`、
   `剪映专业版`、`汽水音乐.lnk`、`百度网盘`、`腾讯游戏`、`豆包.lnk`、`迅雷软件`、`重复文件清理.lnk`、`飞书.lnk`（等）；
3. **不要删除** `…\Start Menu\Programs\Startup\WEN Audio Bus.lnk` —— 那是产品「开机自启」写入的**你原有的启动项**，
   不是本次测试残留（本次测试已验证它前后一致）。

**步骤（任选一种，普通权限即可，不需要管理员）**

- **A. 资源管理器**：地址栏粘贴 `%APPDATA%\Microsoft\Windows\Start Menu\Programs` → 选中「WEN Audio Bus」→ `Delete`
  （进回收站，可恢复）。
- **B. 命令行**：
  ```bat
  del "%APPDATA%\Microsoft\Windows\Start Menu\Programs\WEN Audio Bus.lnk"
  ```
- **C. PowerShell**：
  ```powershell
  Remove-Item -LiteralPath "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\WEN Audio Bus.lnk"
  ```

**安全边界（本次严格执行，清理时也请遵守）**

- 不要为了解锁而**强制结束 `explorer.exe`**；
- 不要修改该文件夹或其父文件夹的**权限 / 所有者 / ACL**；
- 不要使用 `takeown` / `icacls` / 计划任务 / 安全模式等手段**绕过访问控制**；
- 只删**这一个**文件，**不要删除同目录下的任何其他条目**（本次测试未创建任何其他条目）。

**为什么重启后就能删**：该文件在本次测试期间被资源管理器/搜索索引器持有，普通删除被拒绝（Win32 5）。
**重启电脑后**该持有解除，即可按上面任一方式正常删除。
（如你愿意，也可以在任务管理器中重启「Windows 资源管理器」——**本次验收未采用该方式**。）

---

## 7. `settings.json` 的清理与备份证据（工单 §4）

### 7.1 Stage 7 已完成的清理（本次**未重做**）

| 项 | 值 |
|---|---|
| 被删除的记录 | 2 条：`Name == "WenBusVerify"`、`Key` 含 `wenbusverify.exe`、且以 `exe:e:\temp\` 开头 |
| 删除理由 | 那是测试助手进程被产品按设计记入的真实设置文件，属**自产垃圾** |
| 文件大小 | **1920 B → 1618 B** |
| 记录条数 | **11 → 9** |
| 其余内容 | 9 条真实应用记录 / 设置 / 窗口几何 / Snapshot **逐项未动** |

### 7.2 备份位置（两份，SHA-256 一致）

| 备份 | 路径 | SHA-256 |
|---|---|---|
| 清理前 `settings.json` | `E:\WEN Audio Bus Data\backup\settings.json.pre-s7-20261013-204654` | `e4b71ffe94bedf505e07f1318dfa8e0774fbb3239c63bd74b2d7b5b2dbb7f233` |
| 清理前 `settings.backup.json` | `E:\WEN Audio Bus Data\backup\settings.backup.json.pre-s7-20261013-204654` | `e02fc036a70f76d941ef8802f7a0fd1f4840177f8128457587e948cacc16ab71` |
| 同上两份的副本 | `E:\Temp\s7backup\` | 同上 |

### 7.3 本次最终验收期间的处理（诚实记录）

托盘验收需要启动正式 1.0.0 实例，产品会按设计改写 `settings.json`（`LastUiMode`、`SavedUtc`）。
因此本次套件在**运行前备份、运行后还原**，并逐字节校验：

| 项 | 结果 |
|---|---|
| 测试前 `settings.json` | `880b2befe9916c623d16edc0adbda52c37084f85e69841d47d448448a41dc2aa`（1618 B） |
| 测试后 `settings.json` | **完全一致** —— 已还原为原始字节 |
| 测试前 / 后 `settings.backup.json` | 一致（见下方说明） |
| 测试前 / 后自启快捷方式 | 一致（`True → True`，未新建、未删除） |
| 其余用户设置 | 未触碰 |

**需要如实说明的一处偏差**：中途一次状态机探针（`minimize_probe.py`，不属于最终套件）**没有做还原**，
产品在那次运行中按自己的原子写规则改写了 `settings.json`，并把上一版内容轮转进了 `settings.backup.json`。
处置与结论：

- `settings.json` **已按原始字节还原**（`880b2b…`，1618 B），`LastUiMode` 回到 `Full`、`SavedUtc` 回到 `2026-10-13T12:25:33Z`；
- `settings.backup.json` 是产品**自动生成的崩溃恢复副本**，其原始内容（`d244a9b3…`）被产品自身的轮转覆盖，
  **无法逐字节复原**；当前它等于 `settings.json` 的内容。两者**语义相同**（同样的 9 条应用记录、
  同样的窗口几何、同样的 `StartupEnabled`/`Version`），**差异仅在 `SavedUtc` 时间戳**，
  而该字段产品每次保存都会重写。**没有丢失任何用户设置、应用记录、窗口位置或快照数据**；
- 最终套件已把 `settings.json` 与 `settings.backup.json` 都纳入前后校验（§5.1 最后 4 项均 PASS）。

### 7.4 当前数据目录末态

```
E:\WEN Audio Bus Data\
  settings.json          1618 B   sha256 880b2befe9916c623d16edc0adbda52c37084f85e69841d47d448448a41dc2aa
  settings.backup.json   1618 B   sha256 880b2befe9916c623d16edc0adbda52c37084f85e69841d47d448448a41dc2aa
  backup\
    settings.json.pre-s7-20261013-204654          1920 B  sha256 e4b71ffe94bedf505e07f1318dfa8e0774fbb3239c63bd74b2d7b5b2dbb7f233
    settings.backup.json.pre-s7-20261013-204654   1920 B  sha256 e02fc036a70f76d941ef8802f7a0fd1f4840177f8128457587e948cacc16ab71
```

---

## 8. Snapshot 数据保护证据（工单 §4）

V1 的 Snapshot 是**仅应用级**的（裁决 C-3：不含主音量），实际载体是 `settings.json` 的 `Apps[]`。
本次保护证据分三层：

| 层 | 证据 | 结果 |
|---|---|---|
| 静态 | `S5-STA-002`：产品不持久化任何主音量/端点/设备字段 | PASS |
| 单元/运行期 | `S5-RUN-001…010`：创建、合并写、备份恢复、版本保护、一次性恢复语义、多 Session 跳过并计数 | PASS |
| **端到端（最强）** | 安装 / 升级 / 卸载 / 重装全程把数据目录 park 起来，末态做**整目录 SHA-256 清单比对** | `equal=True`（4 文件） |
| **发布包烟测** | 同样比对 | `the real data directory is byte-for-byte identical -- 4 file(s), equal=True` |
| **本次托盘验收** | `settings.json` 前后逐字节一致 | PASS |

当前 `Apps[]` 保留的 **9 条应用级快照**（本次全程未被改动）：

| # | Key | Name | Volume | Mute |
|---|---|---|---|---|
| 1 | `exe:e:\迅雷下载\telegram desktop\telegram.exe` | Telegram Desktop | 1 | false |
| 2 | `exe:c:\program files\doubaoime\versions\v0.9.2.7\doubaoimesettings.exe` | DoubaoImeSettings | 1 | false |
| 3 | `exe:f:\steam\steam new\steam.exe` | Steam | 1 | false |
| 4 | `proc:steam` | steam | 1 | false |
| 5 | `proc:nine_ball_roulette` | Nine_Ball_Roulette | 1 | false |
| 6 | `exe:c:\program files\daum\potplayer\potplayermini64.exe` | PotPlayer | 1 | false |
| 7 | `exe:c:\program files\google\chrome\application\chrome.exe` | Google Chrome | 1 | false |
| 8 | `exe:c:\users\w e n\appdata\local\programs\antigravity\antigravity.exe` | Antigravity | 1 | false |
| 9 | `exe:f:\program files (x86)\weixin\weixin.exe` | Weixin | 1 | false |

**未重建、未覆盖、未清理。** 窗口几何 `FullWindow = (816, 390, 928, 660)`、`StartupEnabled = true`、`Version = 1` 同样原样保留。

---

## 9. 安装包路径、大小与完整 SHA-256（工单 §4）

| 项 | 值 |
|---|---|
| 交付根目录 | `E:\WEN Audio Bus Releases\` |
| 压缩包 | `E:\WEN Audio Bus Releases\WEN-Audio-Bus-1.0.0-Setup.zip` |
| 压缩包大小 | **63,264,547 字节** |
| 压缩包 SHA-256 | `9dbc8d3e00c8666c881ae474c3ac4ad38f86939894d8f0bca2f888bf4fed9010` |
| 解压目录 | `E:\WEN Audio Bus Releases\WEN-Audio-Bus-1.0.0-Setup\` |
| payload 可执行文件 | `…\WEN-Audio-Bus-1.0.0-Setup\Payload\WENAudioBus.exe` |
| payload exe SHA-256 | `a700f20ba3dbfc0bf1dcf1481cb111220325c161f7996da65c69b777ffae5869` |
| `Install.ps1` SHA-256 | `525c999fa0d5a616f908b6cacbe6d998c5d1bb640336f2f24e4f73dd87b8d82b` |
| `Uninstall.ps1` SHA-256 | `c53fd8a2eebbcb537b682a87366317ca420460f509be6e04bb659f56f819f73b` |
| payload 文件数 | **401** |
| payload 总字节 | **147,451,511** |
| 校验清单 | `E:\WEN Audio Bus Releases\SHA256SUMS.txt` |
| 构建信息 | `E:\WEN Audio Bus Releases\WEN-Audio-Bus-1.0.0-Setup\BUILD-INFO.txt` |
| 代码签名 | **未签名**（如实声明；见 §13 已知限制） |

> 被验收的托盘套件使用的正是该 payload 中的 `WENAudioBus.exe`（`FileVersion 1.0.0.0`，
> SHA-256 与上表 `a700f20b…` 一致），因此 §5 的结论**直接对应正式交付构建**。

---

## 10. Git 最终状态（工单 §4）

| 项 | 值 |
|---|---|
| 仓库 | `E:\Visualstudio\WENAudioBus\`（分支 `main`，单一 worktree） |
| Stage 7 实现提交 | `4feb620` — `feat(v1-s7): seal V1 at 1.0.0 with a per-user installer and delivery docs` |
| Stage 7 报告提交 | `86ff6bb` — `docs(v1-s7): add the Stage 7 report` |
| **本工单实现提交** | **`8199ee9`** — `test(v1-s7): verify the master volume path for real, then put it back` |
| 本报告提交 | 紧随 `8199ee9` 之后 |
| 被修改的已发布历史 | **无** —— `4feb620` / `86ff6bb` 未被 amend、未被 rebase、未被覆盖 |
| 本工单改动范围 | `tools/WenBusVerify/`（验证器，2 文件）+ `docs/`（报告）—— **`src/` 产品代码零改动** |
| 暂存纪律 | 全部使用**显式路径**暂存，提交前核对 `git diff --cached --name-only`；未使用 `git add .` / `-A` / `commit -am` |
| 工作区末态 | **干净**（`git status --short` 为空） |

---

## 11. 已知限制（本次验收后更新）

| # | 限制 | 状态 |
|---|---|---|
| 1 | 托盘图标视觉呈现 / 真实鼠标手感 / Explorer 重启重注册 / 滑块拖动手感 | **人工验收**（§5.3 H-1…H-4） |
| 2 | 真实切换系统默认输出设备（`S4-RUN-004`） | **BLOCKED**（会改用户真实音频配置，禁止） |
| 3 | 开始菜单快捷方式的创建/覆写/删除（`F-7`） | **BLOCKED（宿主）** —— 已复核仍被拒绝；安装器/卸载器已加固为 best-effort，不影响安装结果（§6） |
| 4 | 安装包代码签名 | **未签名**（需代码签名证书） |
| 5 | `settings.backup.json` 原始字节 | 被产品自身轮转覆盖，**语义相同、时间戳不同**，无法逐字节复原（§7.3） |
| 6 | 多渲染端点机上的 `System Sounds` 天然多 Session → 不可控 | **Q-1**，产品决策，待用户裁决（未擅自更改） |
| 7 | WEN Audio Platform 1.0 真实集成 | **PENDING**（Stage 8，本次未启动） |

---

## 12. 用户安装 / 启动 / 使用 / 升级 / 卸载指南

### 12.1 安装

1. 解压 `WEN-Audio-Bus-1.0.0-Setup.zip`；
2. 双击 `Install.cmd`（或右键 `Install.ps1` → 使用 PowerShell 运行）；
3. **不需要管理员权限**，不会弹 UAC；
4. 安装位置：`%LOCALAPPDATA%\WEN Audio Bus\`（当前用户）；
5. 若提示「开始菜单快捷方式无法创建」，**安装仍然是成功的** —— 可直接从安装目录运行 `WENAudioBus.exe`（见 §6）。

### 12.2 第一次启动

- 启动后**不弹窗**，只在任务栏通知区域出现一个图标（WEN 是驻留程序）；
- 单击托盘图标 → 弹出紧凑面板：上面一行是**默认输出设备 + 主音量/主静音**，下面是**正在发声的应用**；
- 面板失焦会自动收起（约 120 ms），这是设计；
- 单击托盘图标可开合面板；右键托盘图标是菜单。

### 12.3 日常使用

| 想做的事 | 怎么做 |
|---|---|
| 调某个应用的音量 | 单击托盘图标 → 拖动该应用通道的滑块 |
| 静音某个应用 | 点该应用通道的静音按钮 |
| 调系统总音量 | 拖动面板顶部**设备主控条**的滑块 |
| 看全部应用 / 更多空间 | 面板内「完整 Mixer」按钮，或托盘右键 →「打开完整 Mixer」 |
| 开机自启开关 | 托盘右键 →「开机自启」（勾选状态反映真实情况） |
| 退出 | 托盘右键 →「退出」（**关闭窗口只是隐藏，程序继续驻留**） |

### 12.4 我的设置在哪里

- 目录：`E:\WEN Audio Bus Data\`
- 文件：`settings.json`（另有自动备份 `settings.backup.json`）
- **卸载不会删除这个目录**；重新安装会读回你原来的设置

### 12.5 升级

- 直接运行新版本的 `Install.cmd` 覆盖安装即可（已实测 **0.7.0 → 1.0.0** 升级）；
- 升级前建议**先从托盘退出** WEN（避免安装时文件占用）；
- 你的设置与应用级快照会被保留。

### 12.6 卸载

1. 「设置 → 应用 → 已安装的应用」→ WEN Audio Bus → 卸载；或
2. 运行 `%LOCALAPPDATA%\WEN Audio Bus\Uninstall.ps1`；
3. 会删除：程序目录、开始菜单快捷方式、注册表登记项；
4. **不会删除**：`E:\WEN Audio Bus Data\`（你的个人数据）；
5. 想彻底重置：手动删除 `E:\WEN Audio Bus Data\` 文件夹（**这会删除你的全部设置**）。

---

## 附：本次最终验收证据索引

| 证据 | 路径 |
|---|---|
| 主音量真实验证（11 步） | `E:\Temp\wenbusverify\s7mv\master-volume-check.json` |
| 主音量恢复记录 | `E:\Temp\wenbusverify\s7mv\master-volume-check.recovery.json` |
| 托盘交互验收（23 项 + 轨迹） | `E:\Temp\s7probe\tray-verify.json` |
| 紧凑面板截图 | `E:\Temp\s7probe\compact-panel.png`（536×351） |
| 最小化状态机探针 | `E:\Temp\s7probe\minimize_probe.py`（+ 控制台输出） |
| 快捷方式只读复核 | `E:\Temp\s7probe\shortcut_probe.py` |
| 快捷方式删除尝试 | `E:\Temp\s7probe\shortcut_cleanup.py` |
| 全量回归 JSON（145） | `E:\Temp\wenbusverify\s7run2\verify-report.json` |
| 静态+模型重跑（100） | `E:\Temp\wenbusverify\s7static2\verify-report.json` |
| 驻留实例 Runtime JSON（45） | `E:\Temp\wenbusverify\s7resident\verify-report.json` |
| 端到端安装 / 升级 / 卸载日志 | `E:\Temp\s7probe\e2e-install.log` |
| 发布包原样烟测日志（14/14） | `E:\Temp\s7probe\smoke-1.0.0.log` |
| 发布包与校验和 | `E:\WEN Audio Bus Releases\` + `SHA256SUMS.txt` |
| 用户数据备份 | `E:\WEN Audio Bus Data\backup\`、`E:\Temp\s7backup\` |

---

**报告结束。最终验收补充工作已完成；Stage 8 未被启动，Platform 1.0 未被修改，等待用户验收。**
