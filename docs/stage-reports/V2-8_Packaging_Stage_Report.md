# Stage V2-8 — 安装包与发布系统 · 阶段报告

| 项目 | 内容 |
|---|---|
| 阶段 | **V2-8 安装包与发布系统** |
| 产品版本 | **2.0.0**（阶段 `V2`） |
| 完成日期 | 2026-10-17 |
| 依据 | `docs/Product Constitution.md`、`docs/Product Constitution V2 Amendment.md`（A-V2-1）、`E:\V2Lab\deliverables\09-Stage施工路线.md` §10、`10-Stage交付物与验收标准.md` §10 |
| 结论 | **DONE**：7 项交付物齐备；A-8.1…A-8.9 逐条有结论（A-8.1 的「托盘可见」子项标 `NOT VERIFIED`）；全量 **288 例 → 285 PASS / 0 FAIL / 3 BLOCKED**；端到端 **18/18 PASS** |

---

## 1. 范围与落点

### 1.1 新增

| 文件 | 作用 |
|---|---|
| `packaging/Verify-Release.ps1` | **端到端验证器**：装一份命名隔离的副本 → 检查注册表/快捷方式/版本 → 启动 → 卸载 → 逐项核对数据目录与用户原有安装未被触碰 → 写 `V2-8-e2e.json` |
| `tools/WenBusVerify/ReleaseIdentity.cs` | 发布身份单一来源（版本 / 四段版本 / 阶段 / 产品名），供所有版本断言引用 |
| `tools/WenBusVerify/V28PackagingChecks.cs` | 9 个用例：7 静态 + 2 模型（模型用例读端到端证据，缺证据报 `BLOCKED` 而非 PASS） |
| `docs/release/V2-Release-Notes.md` | 2.0.0 发布说明（含「没有做到的事」） |
| `docs/release/V2-用户使用说明.md` | 插件机架使用说明 + 常见问题 |
| `docs/release/V2-安装升级卸载与数据保护.md` | 安装 / 升级 / 卸载 / 数据位置 / 回退到 1.0.0 |
| `docs/release/V2-已知限制.md` | 13 条插件限制、13 条未验证项、V1 遗留限制现状、安全边界 |
| `docs/release/V2-虚拟音频设备接入指引.md` | D-8.3：驱动安装流程（**独立授权步骤**），并如实写明 2.0.0 不启用该能力 |
| `docs/release/README.md` | 发布文档索引（区分 V2 当前文档与 V1 历史文档） |
| `docs/stage-reports/V2-8_Packaging_Stage_Report.md` | 本报告 |

### 1.2 修改

| 文件 | 改动 |
|---|---|
| `src/WenAudioBus/WenAudioBus.csproj` | `Version` 2.0.0 / `AssemblyVersion` `FileVersion` 2.0.0.0 / `InformationalVersion` 2.0.0 |
| `src/WenAudioBus/app.manifest` | `assemblyIdentity version` 2.0.0.0 |
| `src/WenAudioBus/Core/ProductInfo.cs` | `Version` 2.0.0、`Stage` **V1 → V2**（界面 `StageText` 随之显示 V2） |
| `packaging/Install.ps1` | 版本 2.0.0；`-TestNamespace`；运行中判定改为**按目标路径**；显示名/快捷方式名/卸载键统一由三个变量派生 |
| `packaging/Uninstall.ps1` | 同上（`-TestNamespace` + 按目标路径判定 + 名字派生） |
| `packaging/Build-Release.ps1` | 版本 2.0.0；**两份 `SHA256SUMS.txt`**（包内一份、zip 旁一份） |
| `packaging/README.txt` | 2.0.0 快速上手：新增插件机架一节、虚拟设备一节、校验一节 |
| `tools/WenBusVerify/Stage7Checks.cs` | 版本断言改为引用 `ReleaseIdentity`（**强度不变**，见 §3.1） |
| `tools/WenBusVerify/V27UiChecks.cs` | 三处 `slot.Stage` 强转补 `!`，消除 6 个可空警告（此前报告「0 警告」有误，见 §2.3） |
| `tools/WenBusVerify/VerifyFramework.cs` | 注册 `V28PackagingChecks` |
| `docs/Stage Records.md` | V2-8 → DONE + 记录 |

### 1.3 WBS 对照

| WBS | 交付 | 状态 |
|---|---|---|
| 1. 安装器（每用户 / 免管理员 / 只写 HKCU / 不装驱动服务任务 / 从不碰数据目录） | `packaging/Install.ps1` | ✅ 且新增按路径的运行中判定 |
| 2. 驱动安装流程（若采用虚拟设备，**独立授权步骤**） | `docs/release/V2-虚拟音频设备接入指引.md` | ✅ 文档化；**不含**任何自动安装（见 §6 U-37） |
| 3. 发布包 + `SHA256SUMS.txt` | `E:\WEN Audio Bus Releases\` | ✅ 包内 + 包外两份，自动生成 |
| 4. 桌面快捷方式用 `GetFolderPath('Desktop')` | 沿用并实测 | ✅ 本机桌面确为 `D:\桌面D`，e2e 在**重定向后的真实桌面**上验证通过 |
| 5. 快捷方式归属判定 | 沿用并实测 | ✅ 同名第三方 `.lnk` 安装不覆盖、卸载不删除（E2E-17） |
| 6. `IconLocation` 赋空字符串会抛异常 | 未新增该路径（图标恒为 `exe,0`） | ✅ 保持不赋空值 |

---

## 2. 本阶段发现与修正

### 2.1 ★★ 安装器的「运行中」判定过宽（真缺陷，非本次引入但本次必须修）

1.0.0 的判定是：**只要存在任意 `WENAudioBus` 进程就拒绝安装/卸载**。
这与它真正关心的事情（「我要覆盖/删除的那个文件是不是正被占用」）不是一回事：

- 从别的目录运行的副本与本次安装无关，却被当成阻塞；
- 本阶段必须在**用户的产品正在运行**的机器上验证安装流程，而 `C-6` 明令不得结束用户进程 ——
  旧判定让「既不结束用户进程、又要验证安装」在逻辑上不可能。

修正：逐个进程取 `Path`，与**目标安装目录里的 exe** 比对；只有相同才拒绝。
路径读不到（属于别的用户）时**仍然拒绝** —— 无法证明文件空闲就不动。

### 2.2 ★ `-TestNamespace`：让端到端验证可以在真实机器上做，而不碰用户的安装

本机 `%LOCALAPPDATA%\WEN Audio Bus` 里装的是 **1.0.0**，而且正在运行。
直接跑安装器会覆盖它，跑卸载器会删掉它 —— 都不能做。

做法：两个脚本接受 `-TestNamespace <name>`（严格 `^[A-Za-z0-9-]{1,24}$`），
把**显示名、两个快捷方式名、卸载登记键**都变成命名隔离的版本
（`WEN Audio Bus (verify)` / `...\Uninstall\WENAudioBus-verify`），安装目录由 `-InstallDir` 指定。

三条边界保证它不是后门：

1. 它只改**名字**，不改任何安全行为（仍拒绝系统目录、仍只写 HKCU、仍不装驱动/服务）；
2. 终端用户不需要它，文档中明确标注「发布验证专用」；
3. 脚本是纯文本，任何人都能逐行审阅 —— 这一点与 V1 的交付承诺一致。

### 2.3 ★ 上一阶段报告里的「0 警告」不准确（自我更正）

V2-7 报告写「两个工程均 0 警告 0 错误」。本阶段首次构建验证器时出现 **6 个 CS8600/CS8602**，
全部在 `V27UiChecks.cs`（`((RackStage)slot.Stage)` 把 `DspStage?` 直接强转）。
成因：V2-7 最后一次构建用了增量输出，警告没有被重新打印，我据此写了「0 警告」。
修正：三处补 `!`，现在确实 **0 警告 0 错误**。
**教训：构建结论要看完整输出，不能看增量构建的沉默。**

### 2.4 `V2-8-STA-007` 首跑 FAIL —— 是文档不够明确，不是断言太严

首跑报 `V2-已知限制.md does not mention '未签名'`。文档当时写的是「未做代码签名」，
意思对但没有把「未签名」这个词写出来。**改文档，不改断言** ——
「未签名」是用户最需要一眼看到的事实。

### 2.5 用例自身的设计要点

- `V2-8-MOD-001/002` 读 `V2-8-e2e.json`，**文件不存在时返回 `BLOCKED` 而不是 PASS**：
  「没有记录就等于没有验证」，这正是本阶段要防的事。
- `V2-8-MOD-002` 断言 **E2E-01…E2E-18 全部出现且不重复**：只断言「都 PASS」时，
  少跑几项也会 PASS（V2-4 的教训：必须同时断言总数与内容）。
- `V2-8-STA-002` 不只断言「有校验和」，还断言**写包内校验和的语句出现在压缩之前** ——
  顺序错了，zip 里就会有一个无法就地核对的包。

---

## 3. 设计要点

### 3.1 版本号只有一个来源，断言强度不变

路线要求「版本号五处一致」。实际需要一致的位置有 **9 个**：
csproj 四个属性、`app.manifest`、`ProductInfo.Version`、`ProductInfo.Stage`、
`Install.ps1`、`Build-Release.ps1`、`README.txt`，加上**装出来的 exe 的版本资源**。

`Stage7Checks` 原先把这串数字写死在断言里。现在改为引用 `ReleaseIdentity.Version` /
`.FileVersion` / `.Stage`：**断言的项目一个没少，比较方式完全没变**，只是数字只写一处。
这是「参数化」，不是「放宽」—— 反证：把 `ReleaseIdentity` 改成 1.0.0，`V2-8-STA-001` 立刻 FAIL。

### 3.2 校验和两份，各有各的用途

| 文件 | 覆盖范围 | 用在哪 |
|---|---|---|
| `<包>\SHA256SUMS.txt` | 包内每个文件（相对路径） | 解压后**就地**核对，不需要网络与工具 |
| `<发布目录>\SHA256SUMS.txt` | zip 本身 + 包内每个文件（带包名前缀） | 下载后**解压前**就能核对 |

包内那份在**压缩之前**写，所以它自己在 zip 里；包外那份在压缩之后写，所以它能覆盖 zip 的哈希。

### 3.3 端到端验证器只做真实动作，不模拟

`Verify-Release.ps1` 调用的是**发布包里那份** `Install.ps1` / `Uninstall.ps1`，
不是仓库里的副本 —— 验证对象必须是最终交付物。它检查的东西全部来自操作系统：
注册表实际值、`.lnk` 的实际目标、进程的实际退出码、目录的实际内容。

---

## 4. 验收标准逐条对照

| # | 标准 | 判定方式 | 结论 |
|---|---|---|---|
| A-8.1 | 端到端安装 | 全新环境安装 → 启动 | ✅ 安装成功、装出的 exe 启动并以 0 退出（E2E-01/02/03/09）。**子项「托盘出现」标 `NOT VERIFIED`**：本机已有驻留实例持有单实例互斥体，新进程按设计转交后退出，托盘图标无法在无交互会话中观测 |
| A-8.2 | 端到端卸载 | 卸载后检查 | ✅ 程序目录、HKCU 键、两个快捷方式全清（E2E-13/14/15）；**数据目录逐字节未变**（E2E-16） |
| A-8.3 | 无管理员 | 标准用户执行 | ✅ 以非提升进程运行（`host.elevated = false`），安装器退出码 0，未出现 UAC |
| A-8.4 | 无服务 / 无任务 | 检查 | ✅ 无匹配服务、无匹配计划任务（E2E-06）；无 HKLM 项（E2E-05） |
| A-8.5 | 版本号一致 | 多源比对 | ✅ 9 个来源 + 装出的二进制全部 2.0.0 / 2.0.0.0（E2E-18、`V2-8-STA-001`） |
| A-8.6 | 快捷方式归属 | 同名第三方 `.lnk` | ✅ 安装不覆盖、卸载不删除，仍指向原目标（E2E-17） |
| A-8.7 | 空图标不崩 | 无图标场景 | ✅ 未引入赋空值的路径；图标恒为 `<exe>,0`，e2e 断言实际值 |
| A-8.8 | 回退可用 | 安装 1.0.0 | ⚠️ **结构性验证**：1.0.0 包仍在发布目录；两份安装器的安装目录、卸载键、快捷方式名**逐字相同**，故可互相覆盖。**实际降级未在本机执行**（会覆盖用户正在运行的 1.0.0），见 U-38 |
| A-8.9 | G-1…G-8 | — | ✅ 见 §5.3 |

---

## 5. 实测证据

### 5.1 端到端（`E:\Temp\wenbusverify\v2s8\V2-8-e2e.json`）

运行环境（记录在 JSON 的 `host` 段）：`Microsoft Windows NT 10.0.22621.0`、PowerShell `5.1.22621.3672`、
`elevated = false`、`desktop = D:\桌面D`（**重定向后的真实桌面**）、
包 `E:\WEN Audio Bus Releases\WEN-Audio-Bus-2.0.0-Setup`、payload **401 文件 / 147 688 791 B**。

| 步骤 | 结论 | 实测 |
|---|---|---|
| E2E-01 | PASS | 标准用户运行，退出码 0 |
| E2E-02 | PASS | 402 个文件 / 147 697 061 B 到位（比 payload 多 1 个 = 复制进来的卸载器） |
| E2E-03 | PASS | 装出的 exe `FileVersion 2.0.0.0` / `ProductVersion 2.0.0` |
| E2E-04 | PASS | HKCU 项 7 个值齐全，`DisplayVersion 2.0.0`，`InstallLocation` = 目标目录 |
| E2E-05 | PASS | 无 HKLM 项 |
| E2E-06 | PASS | 无匹配服务、无匹配计划任务 |
| E2E-07 | PASS | 开始菜单快捷方式：目标 / 工作目录正确、**无启动参数** |
| E2E-08 | PASS | 桌面快捷方式落在 `D:\桌面D` |
| E2E-09 | PASS | 启动后 **1854 ms** 以 0 退出（驻留实例应答单实例交接） |
| E2E-10 | PASS | 安装后数据目录**未变** |
| E2E-11 | PASS | 用户自己的安装：程序目录、注册表项、桌面快捷方式**全部未变** |
| E2E-17 | PASS | 同名第三方 `.lnk` 安装未覆盖、卸载未删除，仍指向 `notepad.exe` |
| E2E-12 | PASS | 卸载退出码 0 |
| E2E-13/14/15 | PASS | 目录 / 键 / 两个快捷方式全部移除 |
| E2E-16 | PASS | 卸载后数据目录**未变** |
| E2E-18 | PASS | 9 个来源 + 二进制一致 |

### 5.2 自动化用例（`E:\Temp\wenbusverify\v2s8\verify-report.json`）

```
total 288 · pass 285 · fail 0 · skip 0 · blocked 3
Static  102 / 102
Model   125 / 125
Runtime  61 → 58 pass + 3 BLOCKED

按来源：V1（S1…S7）145 例 → 143 PASS / 0 FAIL / 2 BLOCKED
        V2（V2-*）143 例 → 142 PASS / 0 FAIL / 1 BLOCKED
```

V2-8 新增 9 例全部 PASS（`STA-001..007` + `MOD-001/002`）。
3 项 BLOCKED 与上一阶段相同：`S3-RUN-003`（C-6 保护运行中进程）、
`S4-RUN-004`（改默认输出设备）、`V2-7-RUN-003`（改显示缩放至 103%）。

### 5.3 全局门禁 G-1…G-8

| # | 内容 | 结论 |
|---|---|---|
| G-1 | V1 零回归 | ✅ V1 的 145 例 → **143 PASS / 0 FAIL / 2 BLOCKED**，与 V1 封版时一致（唯一改动是版本断言改为引用常量，比较项未变） |
| G-2 | `git status --short` 为空 | ✅ 提交后确认 |
| G-3 | 无 `git add .` / `-A` / `commit -am` | ✅ 显式路径暂存 |
| G-4 | 冻结面未动 | ✅ `Core/Audio`、`Integration`、`Platform`、`archive` 均未修改 |
| G-5 | 零第三方依赖 | ✅ 两个工程仍无 `PackageReference` |
| G-6 | 证据落盘非空 | ✅ `V2-8-e2e.json` 18 KB / `verify-report.json` |
| G-7 | 未验证项标 `NOT VERIFIED` / `BLOCKED` | ✅ 见 §6 |
| G-8 | 版本号一致 | ✅ 9 源 + 二进制 |

### 5.4 发布产物

| 项目 | 值 |
|---|---|
| 包目录 | `E:\WEN Audio Bus Releases\WEN-Audio-Bus-2.0.0-Setup\` |
| zip | `E:\WEN Audio Bus Releases\WEN-Audio-Bus-2.0.0-Setup.zip`（60.5 MB） |
| zip SHA-256 | `FF7FE1552193860C4761D5296467EF3F7F592D39FBD891127AC249661770FDE9` |
| 校验和 | 包内 `SHA256SUMS.txt` + 发布目录 `SHA256SUMS.txt` |
| 签名 | **未签名**（如实声明） |

---

## 6. 未验证项与已知限制

| # | 项目 | 状态 |
|---|---|---|
| U-37 | **虚拟音频设备安装流程的实际执行** | `NOT VERIFIED`。2.0.0 **不含**把应用送到该端点的产品代码（V2-1 `BLOCKED`），因此不装驱动、不启用；流程只作为「独立授权步骤」写成文档（D-8.3） |
| U-38 | **真实降级到 1.0.0** | `NOT VERIFIED`。会覆盖用户正在运行的 1.0.0 安装，本阶段不得执行；只做了结构性核对（目录 / 键 / 快捷方式名逐字相同）+ 设置版本降级后果说明 |
| U-39 | 装出的副本**独立**驻留时托盘图标出现 | `NOT VERIFIED`（单实例互斥体被用户实例占用，无交互会话可观测）。列入人工验收清单 |
| U-40 | 缺失插件的条目在下次改动时被覆盖 | **已知限制**（`V2-已知限制.md` P-8），已如实记录，未修（修法涉及「占位行」UI，超出本阶段范围） |
| U-41 | SmartScreen 实际提示 | `NOT VERIFIED`（未签名包的提示依赖信誉与网络，本阶段不联网、不触发） |
| U-42 | 另一台"干净"机器上的首次安装 | `NOT VERIFIED`（本机已装 1.0.0 且运行；e2e 用命名隔离绕开，但"全新机器"这一前提本身没有第二台机器可验） |

**本阶段没有做的事**（边界遵守）：未安装/卸载任何驱动；未启用 Test Signing；未改 Secure Boot；
未改 Windows 默认音频设备；未改 MOTU / ASIO / Pro Tools 设置；**未结束任何用户进程**
（用户的产品 `pid 19364` 全程运行，安装验证走命名隔离 + 独立目录）；
未删除用户数据目录中的任何文件；未把验证器或测试产物放进发布包。

---

## 7. 回滚

| 层面 | 做法 |
|---|---|
| 版本号 | 把 `WenAudioBus.csproj`、`app.manifest`、`ProductInfo.cs`、`ReleaseIdentity.cs` 改回 1.0.0 / V1 |
| 安装器 | `Install.ps1` / `Uninstall.ps1` 的 `-TestNamespace` 与按路径判定可独立回退（删除三个变量派生段 + 恢复旧判定），不影响其它交付 |
| 端到端验证 | 删除 `packaging/Verify-Release.ps1` 与 `V28PackagingChecks.cs`（并在 `VerifyFramework` 去掉一行注册）即可，产品代码零影响 |
| 发布文档 | `docs/release/V2-*.md` 与 `README.md` 可整组删除，V1 文档不受影响 |
| 整个阶段 | 本阶段对产品的唯一改动是**版本字符串**与 `ProductInfo.Stage`，无行为改动 |

---

## 8. 取舍

1. **不追求「一个 exe 安装器」**：MSI / Inno 都要引入第三方工具链，违反零第三方依赖；PowerShell 脚本可逐行审计，与 V1 承诺一致。
2. **`-TestNamespace` 进入交付脚本**：宁可让脚本多一个只改名字的参数，也不愿在用户机器上覆盖真实安装、或伪造一次「安装成功」的记录。
3. **放宽运行中判定**：从「任意同名进程」改为「目标目录那份」。这是**收窄**到真正关心的事实，不是放宽安全边界。
4. **版本断言参数化**：把数字集中到 `ReleaseIdentity`，避免下次发布时「改断言而不是改产品」。
5. **两份校验和**：多一个文件，换来「解压前」和「解压后」都能自证。
6. **模型用例读证据文件**：让「端到端跑过」成为套件的一部分，缺证据即 `BLOCKED`。
7. **驱动流程只写文档**：V2-1 未启用，自动安装驱动既越权也误导用户。
8. **托盘可见性标 `NOT VERIFIED`**：能在无交互会话中证明的才写 PASS。
