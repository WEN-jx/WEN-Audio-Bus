# V2-10 Stage 1 — 基础环境与商业方案核实

> **阶段**：V2-10 / Stage 1（合并 H-1 + H-2）
> **基线**：`3b654e3`（V2-9H 提交，施工前已核实为真实 HEAD）
> **日期**：2026-10-18
> **性质**：许可与安装条件核实（只读）+ 隔离环境安装（**BLOCKED**）+ OEM 询价（**BLOCKED**）

---

## 0. 开工前状态核实

| 项 | 实测值 |
|---|---|
| HEAD | `3b654e3f52556fb7b5e8acbcb57326f4c3fce53a` |
| 分支 | `main`（无 remote） |
| 工作区 | **干净**（`git status --short` 为空） |
| 解决方案 | `WENAudioBus.slnx` 仅含 `src/WenAudioBus/WenAudioBus.csproj` |
| 现有工具工程 | `tools/WenBusVerify`（**故意不入 slnx**） |
| 运行中进程 | `WENAudioBus` pid 17956（**未结束**）、`MOTUMSeries` pid 17568、`audiodg` pid 3260 |
| Pro Tools | **未运行**（可安全使用 MOTU 共享模式） |

---

## 1. 任务 1：官方来源、许可证、安装要求、再分发限制

### 1.1 官方来源

| 项 | 结果 | 依据 |
|---|---|---|
| 官方站点 | `https://vb-audio.com/` 与 `https://vb-cable.com/`（同一厂商，同页） | `[VENDOR]` 本轮抓取 |
| 标准版（免费那条线） | 站点提供 donationware 下载；**A+B / C+D 为另外两个产品，需在 WebShop 购买** | `[VENDOR]` 原文：`"VB-CABLE A+B (or C+D) must be purchased on Webshop"` |
| 本阶段**未下载**任何安装包 | 安装被禁止，下载亦无意义 | — |

> 说明：本轮**没有**拿到标准版安装包的精确文件名与版本号（站点为脚本渲染，抓取到的文本未包含该区块）。这一点如实记录，不猜测。

### 1.2 安装要求

| 项 | 结果 | 依据 |
|---|---|---|
| 需要管理员权限 | **是** | `[VENDOR]` 同页 HIFI-CABLE 段落：`"Run Setup Program in Administrator Mode"` |
| 安装后需重启 | **是**（同一厂商安装器的一致行为） | `[VENDOR]` `"Reboot after installation or de-installation"` |
| 卸载后需重启 | **是** | 同上 |
| 是否需要关闭驱动签名强制 / `testsigning` | **未见任何此类要求** | `[VENDOR]` 页面无此说明 ⇒ 推断驱动已由厂商签名（`[INFER]`，**未在本机验证**） |

**这一点直接影响主力机风险评估**：安装与卸载**各需一次重启**，而重启会打断用户当前工作。

### 1.3 再分发限制（原文引用）

来源：`https://vb-audio.com/Services/licensing.htm` `[LICENSE]`

> "[1] We allow to distribute VB-CABLE package (available one www.vb-cable.com) with your Application (free or commercial) and possibly embed it in your installation package (VB-CABLE silent installation) **if our donationware model is applicable**."
>
> "'Donationware model is applicable', means the End User can see and identify VB-CABLE as VB-Audio application AND this End User must be in a position to donate/pay license if finding it useful."
>
> "**Other VB-CABLEs like VB-CABLE A+B or C+D cannot be distributed or bundled with other product.**"

| 结论 | 判定 |
|---|---|
| 可随 WEN 分发并内嵌静默安装 | **可以**（附署名 + 捐赠义务） |
| 可改名 / 二次品牌 | **不可以** |
| 可修改驱动行为 | **不可以**（未授予修改权，闭源） |
| 公司/机构场景 | **需按数量购买许可**（100 个 €3.61/个、1000 个 €2.92/个、10000 个 €2.50/个） |
| 规模分发建议捐赠 | €500 / 1000 / 2000 级别 |

**Stage 1 判据「许可证及分发边界有官方原文证据」：满足。**

---

## 2. 任务 2–5：隔离环境安装与基础验证 —— **BLOCKED**

### 2.1 为什么 BLOCKED

开工时重新核实了环境（不是沿用 V2-9B 的结论）：

| 判据 | 实测 | 结论 |
|---|---|---|
| 是否有第二台电脑 | 否 | ✗ |
| 是否有虚拟机软件 | **无**（VirtualBox / VMware / Docker 均未安装） | ✗ |
| 是否有独立磁盘可装第二系统 | H: 剩 2.3 TB，但**无双系统** | ✗ |
| 主力机 C: 可用空间 | **2.1 GB / 140 GB（99% 满）** | ✗（不足以承担回滚镜像） |
| 是否已有虚拟音频端点 | **无**（注册表 Render/Capture 全表扫描，0 条匹配 CABLE/VB-Audio/Voicemeeter） | ✗ |
| 是否可回滚 | 无法确认（还原点/卷影副本查询需提权，此前已被拒） | ✗ |

⇒ **没有隔离测试环境。**

### 2.2 为什么不能"就地"装到主力机

| 理由 | 说明 |
|---|---|
| 超出授权 | 施工单 §三 明确要求"在**隔离测试环境**安装"；§七 规定"涉及主力机设备修改"须暂停申请批准 |
| 有真实回滚成本 | 安装与卸载**各需一次重启**，会打断 Pro Tools / MOTU 工作环境 |
| 违反 D-1 裁决 | V2-9 后续施工单裁决：**VB-CABLE 仅允许隔离测试机**，主力机禁止安装 |
| 无回滚保障 | 无法确认还原点可用 |

**因此任务 2、3、4、5 全部 `BLOCKED`，一步未执行**：未下载、未安装、未启用/停用任何设备、未修改默认设备、未修改任何应用路由。

### 2.3 解除条件（二选一）

| 方案 | 需要用户做什么 | 代价 |
|---|---|---|
| **A. 授权主力机安装** | 明确批准"在主力机安装 VB-CABLE 标准版 + 接受两次重启" | 需接受重启打断工作；需先建立可回滚手段 |
| **B. 提供隔离环境** | 第二台电脑 / 虚拟机 / 独立 SSD 任一 | 一次性准备成本 |

---

## 3. 任务 6：Thin Audio Gateway OEM 询价 —— **BLOCKED**

### 3.1 阻塞原因（客观）

| 项 | 状态 |
|---|---|
| 邮件发送能力 | **不可用**：本会话未安装任何 connector（`list_installed_plugins` 返回 "No connectors installed"），无 `agent-mail` 工具 |
| 询价是否已发送 | **否** |

### 3.2 已准备好的询价函

完整询价函已写入 `docs/V2/V2-10-TAG-Inquiry-Email.md`（英文，含 7 项必问内容），**可直接复制发送**。收件地址（厂商官网公布）：`software@muzychenko.net`。

覆盖的 7 项：
1. OEM 价格
2. 商业再分发许可
3. 自定义设备名称
4. 源码授权是否可购买
5. 驱动签名及证书责任
6. 安装 / 升级 / 卸载 / 技术支持责任
7. 是否允许商业软件捆绑分发

### 3.3 为什么不"先发出去再说"

外发邮件是对第三方的不可撤回动作，且涉及商务报价与产品路线。按"外部动作需谨慎"的边界，在无可用邮件通道的情况下，**不伪造发送记录**，也不声称已发送。

---

## 4. Stage 1 完成标准核对

| 标准 | 状态 |
|---|---|
| VB-CABLE 安装、识别和基础音频验证通过 | **BLOCKED**（无隔离环境，主力机未获授权） |
| 许可证及分发边界有官方原文证据 | **PASS**（§1.3，原文引用） |
| OEM 询价已发送，保留待回复状态 | **BLOCKED**（无邮件通道；询价函已备好） |
| 形成一份简洁的 Stage 1 报告 | **PASS**（本文） |

> **Stage 1 未完成**：2 项 PASS / 2 项 BLOCKED。不宣布 Stage 1 通过。

---

## 5. 本阶段对后续的影响

- Stage 2 的**代码**不受影响，可继续（已在同一轮完成，见 Stage 2 报告）。
- Stage 2 的**真实 VB-CABLE 链路验证**依赖 Stage 1，因此该部分 `BLOCKED`。
- Stage 3 的故障注入同样依赖线缆，`BLOCKED`。

**未修改任何产品代码，未安装任何东西，未修改任何设备配置。**
