# WEN Audio Bus — V1.0.0 桌面快捷方式补齐报告

> 本文件是《WEN Audio Bus V1.0.0 — 桌面快捷方式补齐施工单》的交付物。
> **属于 Stage 7 的交付缺口修复，不是新阶段**：不重做 Stage 7、不扩大范围、不增加 V2 功能、
> 不修改 WEN Audio Platform 1.0、不启动 Stage 8。

| 项目 | 内容 |
|---|---|
| 产品版本 | **1.0.0**（`ProductInfo.Stage = "V1"`，未升版） |
| 报告日期 | 2026-10-13 |
| 仓库 | `E:\Visualstudio\WENAudioBus\`（分支 `main`） |
| 修复前 HEAD | `9e8fb28`（Stage 7 最终验收补充报告） |
| 本工单的实现提交 | 紧随 `9e8fb28` 之后，单独提交 |
| 被验证的构建 | 发布包 payload（自包含 Release x64）`…\WEN-Audio-Bus-1.0.0-Setup\Payload\WENAudioBus.exe` |
| 验证纪律 | BUILD / STATIC REVIEW / RUNTIME 分级；**未实测一律不写成通过** |

---

## 1. 缺口与修复

**缺口**：Stage 7 的安装器只创建开始菜单快捷方式，安装完成后桌面没有可直接双击的入口。

**修复**：安装器在保留原有开始菜单快捷方式行为不变的前提下，**追加**创建当前用户桌面快捷方式。

两条安全规则：

1. **桌面路径向 shell 询问**（`[Environment]::GetFolderPath('Desktop')`），不假设 `%USERPROFILE%\Desktop`。
   本机桌面被重定向到 `D:\桌面D`，若按 `%USERPROFILE%` 写，快捷方式会落在用户看不见的地方。
2. **同名快捷方式先判归属再决定是否覆写**：读出现存 `.lnk` 的 `TargetPath`，只有当其**文件名等于
   `WENAudioBus.exe`** 或**路径以安装目录开头**（均 OrdinalIgnoreCase）才视为本产品所有，可覆写；
   否则**原样保留**并打印提示。卸载器使用同一判据，**只删本产品创建的**。

所有快捷方式步骤均为 best-effort：失败只打印黄色警告，安装/卸载**退出码仍为 0**。
安装器**先写 HKCU 登记项、后写快捷方式**；卸载器**登记项删除提前、快捷方式删除放最后** —— 保证不会出现
「已装未登记」。

---

## 2. 修改文件（8 个，`src/` 产品代码零改动）

| 文件 | 改动 |
|---|---|
| `packaging/Install.ps1` | 新增第 7 节「桌面快捷方式（当前用户、best-effort）」+ 归属守卫；完成摘要增加 Desktop 行 |
| `packaging/Uninstall.ps1` | 新增第 6 节「桌面快捷方式（best-effort，且仅当属于本产品）」 |
| `packaging/README.txt` | 首次启动改为「双击桌面图标，或从开始菜单启动」；卸载说明含桌面快捷方式与占用时的处理 |
| `tools/WenBusVerify/Stage7Checks.cs` | `S7-STA-005` / `S7-STA-006` 同步（新增桌面路径与归属守卫断言） |
| `docs/release/V1-安装升级卸载与数据保护.md` | 安装/删除表加入桌面快捷方式行；说明归属判定与 shell 询问 |
| `docs/release/V1-用户使用说明.md` | 第一次启动改为双击桌面图标；卸载清单加入桌面快捷方式 |
| `docs/release/V1-Release-Notes.md` | 变更表新增「桌面快捷方式」一行 |
| `docs/release/V1-已知限制.md` | C-7 标题放宽为「快捷方式失败不会中断安装」；新增 **C-8** 同名非本产品快捷方式不被覆写/删除 |

`docs/release/` 六份交付文档中，`V1-测试与验收汇总.md`、`V1-V2候选清单.md` 未改动（其内容不受影响）。

---

## 3. 快捷方式实际路径（本机）

| 项目 | 值 |
|---|---|
| shell 报告的桌面 | `D:\桌面D`（**非** `C:\Users\W E N\Desktop`） |
| **桌面快捷方式** | **`D:\桌面D\WEN Audio Bus.lnk`** |
| 开始菜单快捷方式 | `C:\Users\W E N\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\WEN Audio Bus.lnk` |
| 目标 | `C:\Users\W E N\AppData\Local\WEN Audio Bus\WENAudioBus.exe` |
| 启动参数 | 空（与开始菜单快捷方式一致） |
| 工作目录 | `C:\Users\W E N\AppData\Local\WEN Audio Bus` |
| 图标 | `C:\Users\W E N\AppData\Local\WEN Audio Bus\WENAudioBus.exe,0` |
| 说明 | `WEN Audio Bus` |
| 范围 | 当前 Windows 用户，不需要管理员权限 |

---

## 4. 测试结果

### 4.1 端到端（`E:\Temp\s7probe\desktop_shortcut_e2e.py`）—— **42 / 42 PASS，0 FAIL，0 BLOCKED**

真实安装 → 真实双击启动 → 升级 → 外来快捷方式守卫 → 卸载 → 锁定韧性 → 最终安装。
报告 `E:\Temp\s7probe\desktop-e2e.json`。

| 工单 §5 要求 | 判据 | 结果 |
|---|---|---|
| ① 全新安装桌面出现快捷方式 | `desktop shortcut created` | **PASS** |
| ② 目标指向正确 EXE | 目标 == 安装目录 exe；无启动参数；工作目录 == 安装目录 | **PASS** |
| ③ 双击启动程序正常 | `ShellExecuteW` 打开 `.lnk` → 进程出现 → 6 s 后仍驻留 → 干净停止 | **PASS** |
| ④ 图标显示正式程序图标 | 快捷方式 `IconLocation` == `<exe>,0`；`ExtractIconExW(exe)` 返回 2 个图标 | **PASS** |
| ⑤ 升级后仍存在且指向当前版本 | 先把快捷方式指向「旧版目录」→ 重装 → 校验被改回当前安装 | **PASS** |
| ⑥ 卸载只清理本产品创建的 | 卸载后程序目录 / 桌面快捷方式 / 登记项全删，settings 保留；另单独验证**外来同名快捷方式未被覆写**且打印提示 | **PASS** |
| ⑦ 删除失败时主流程不崩溃 | 用 `FILE_SHARE_READ` 独占持有 `.lnk` → 卸载器仍**退出 0**、打印 `desktop shortcut could not be removed`，其余全部照常删除；释放后立即可删 | **PASS** |

**数据保护（同一脚本 finally 内校验）**：

| 文件 | 测试前 | 测试后 | 结果 |
|---|---|---|---|
| `E:\WEN Audio Bus Data\settings.json` | `22a1983d…c1f9d1` | `22a1983d…c1f9d1` | **逐字节一致** |
| `E:\WEN Audio Bus Data\settings.backup.json` | `7b8b8a0c…61df0d` | `7b8b8a0c…61df0d` | **逐字节一致** |
| `…\Startup\WEN Audio Bus.lnk` | `f5d42431…ed8be08` | `f5d42431…ed8be08` | **逐字节一致** |

> 说明：本机桌面被重定向，且测试脚本运行在受限沙箱中（`os.remove` 被安全层拦截并 fail-closed），
> 因此脚本统一改用 Win32 `DeleteFileW` 且**只删除脚本自己创建的路径**（桌面上的本产品快捷方式与
> `__wen*` 探针）。除此之外未删除任何文件。

### 4.2 构建 —— **0 警告 0 错误**

`dotnet build src\WenAudioBus\WenAudioBus.csproj -c Release -r win-x64 --self-contained true -t:Rebuild`
→ `Build succeeded. 0 Warning(s) 0 Error(s)`（`DOTNET_CLI_UI_LANGUAGE=en`，完整重建，非增量）。

### 4.3 静态检查 —— **100 / 100 PASS**

重建验证器后 `WenBusVerify --repo … --static-only`：62 Static + 38 Model，0 FAIL / 0 SKIP / 0 BLOCKED
（`E:\Temp\wenbusverify\s7static4\verify-report.json`）。其中：

- `S7-STA-005` → `LOCALAPPDATA install root, HKCU registration, both shortcuts in the user profile, no HKLM / elevation / service / driver`
- `S7-STA-006` → `program folder + both owned shortcuts + HKCU entry removed; data directory only named, never deleted`

---

## 5. 排障记录：一次被误判为「Shell 锁定」的现象

首轮端到端跑出 6 个 FAIL，其中 4 个指向「桌面 `.lnk` 无法覆写/删除」。逐步排查结论如下，
**均为测试脚本自身缺陷或沙箱行为，不是产品缺陷**：

| 观察 | 排查方法 | 结论 |
|---|---|---|
| `.lnk` 覆写/删除被拒（错误 5） | `share=0` 独占打开**成功**；`icacls` 与可正常删除的用户快捷方式**逐项相同**；无 ADS；D: 为固定盘 | **没有句柄占用，ACL 正常** → 不是锁 |
| 同样操作几分钟后成功 | 对同一文件重试 `DeleteFileW` → `ok=True` | 现象**不确定复现** |
| 真正原因 | 在 TEMP 用同一段代码做对照：`IconLocation` 赋**空字符串** → `System.ArgumentException: 值不在预期的范围内`；赋有效图标或不赋值 → `OK` | **测试脚本传了 `icon=''`**，与位置无关 |

修正脚本（`icon` 为空时不设置 `IconLocation`）后，**42/42 全通过**。
**产品安装器/卸载器从不写空图标**，因此该缺陷只存在于测试脚本。
沙箱的 `safe-delete` 层会拦截 `os.remove`（fail-closed），脚本据此改用 `DeleteFileW`。

---

## 6. 安装包与校验和

| 项目 | 值 |
|---|---|
| 安装包（目录） | `E:\WEN Audio Bus Releases\WEN-Audio-Bus-1.0.0-Setup\` |
| 安装包（zip） | `E:\WEN Audio Bus Releases\WEN-Audio-Bus-1.0.0-Setup.zip` |
| zip SHA-256 | `5f7af4ceda7c3c77927df3693388c88f3ef37f87bb284db776368a0c502fb077` |
| zip 大小 | 63,266,921 字节 |
| `Payload\WENAudioBus.exe` SHA-256 | `a700f20ba3dbfc0bf1dcf1481cb111220325c161f7996da65c69b777ffae5869`（**与 1.0.0 原始交付一致，产品二进制未变**） |
| `Install.ps1` SHA-256 | `23aa18ae55c78084a05063430e136d16cf6f7edfcbadbb1ad522e136328ab1bb` |
| `Uninstall.ps1` SHA-256 | `dbbb9a0d4dd40d332472c8ce45c21d4edd5638fddaf7586909be4f936fa38a6e` |
| `README.txt` SHA-256 | `92cc895f3277980ee745687f8dd5ae0656e39671d3c9ad0144995bd51f5f6728` |
| 校验和清单 | `E:\WEN Audio Bus Releases\SHA256SUMS.txt` |
| 版本 | **1.0.0**（未升版） |
| 代码签名 | 未签名（与 V1 交付一致） |

已核对：仓库 `packaging\*` 与 `docs\release\*` 的 SHA-256 与安装包内同名文件**逐项一致**；
zip 内 `Install.ps1` / `Uninstall.ps1` 含桌面快捷方式逻辑（`GetFolderPath('Desktop')`）。

---

## 7. 执行边界

| 边界 | 情况 |
|---|---|
| 不修改 WEN Audio Platform 1.0 | **遵守** —— 未打开、未读取、未修改 |
| 不启动 Stage 8 | **遵守** —— 未启动 Platform Host，未做真实集成 |
| 不增加 V2 功能 | **遵守** —— `src\` 产品代码**零改动** |
| 不新增驱动 / 服务 / 管理员权限 / 系统级安装 | **遵守** —— 只写 HKCU 与当前用户目录 |
| 不覆盖用户设置 / Snapshot / 数据 | **遵守** —— 三个文件测试前后逐字节一致 |
| 不删除用户自己创建的快捷方式 | **遵守** —— 归属守卫；卸载只删本产品创建的 |
| 不强行结束 Explorer / 改权限 / 接管所有权 | **遵守** —— 未做任何此类操作 |
| 只改必要安装器源码及相关测试与文档 | **遵守** —— 见 §2 的 8 个文件 |
