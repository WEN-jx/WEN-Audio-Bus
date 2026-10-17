# V2-9H 附录 C — 成熟方案候选清单与许可证证据

> **阶段**：V2-9H（技术路线裁决调查）
> **基线**：`fdf14c5`
> **性质**：**只读**。未下载、未安装、未运行、未联系任何厂商。
> **日期**：2026-10-18
> **取证方式**：直接抓取厂商官网许可页与 Microsoft Learn 原文，引号内为原文摘录（英文原样保留）。
> **本轮局限**：无法验证任何驱动在本机的实际签名状态、安装行为与运行时表现（安装被明令禁止）。凡属此类，一律标 `NOT VERIFIED`，**不以厂商声明代替实测**。

---

## 0. 证据等级

| 标记 | 含义 |
|---|---|
| `[LICENSE]` | 厂商许可页原文（本轮亲自抓取，附 URL） |
| `[VENDOR]` | 厂商技术页/手册原文（本轮亲自抓取） |
| `[VENDOR·前轮]` | 前轮（V2-9E，`c358033`）记录的厂商声明，本轮**未复核** |
| `[MSDOC]` | Microsoft 官方文档原文（本轮亲自抓取） |
| `[INFER]` | 工程推断（由已知事实推出，非文档明写） |
| `[NOT VERIFIED]` | 未能验证 |

---

## 1. 候选总表

| # | 候选 | 类型 | 许可模式 | 可否随产品分发 | 可否修改 | 本轮结论 |
|---|---|---|---|---|---|---|
| C-1 | **VB-CABLE（标准版）** | 用户态组件 + 已签名内核驱动（闭源） | Donationware | **可以（附条件）** | **否**（闭源，无源码授权） | **推荐（低成本档）** |
| C-2 | **Virtual Audio Cable 4（VAC）** | 同上（闭源） | 商业，$30/$50 永久 | **不可以**（需谈 custom/OEM） | 可购**源码授权** | **技术备选** |
| C-3 | **Thin Audio Gateway** | **WDM/KS 内核驱动**，按客户定制 | 商业 OEM（按客户定制） | **推测可以（需询价确认）** `[NOT VERIFIED]` | 可购**源码授权** | **★ 新发现，推荐调研** |
| C-4 | **VoiceMeeter（Std/Banana）** | 虚拟混音台 + 驱动 | Donationware | **可以（附条件）** | 否 | 不采用（产品定位冲突） |
| C-5 | **Synchronous Audio Router（SAR）** | 开源驱动 | GPL 系（`COPYING.txt`） | 与闭源产品不兼容 | 可以（但须开源） | **否决** |
| C-6 | **APO 路线**（自研 APO） | 音频引擎内 COM 组件 | 需自研 + 签名 | 不适用 | 不适用 | **否决**（见 §7） |
| C-7 | **自研虚拟驱动** | 内核驱动 | 自有 | 可以 | 可以 | **不推荐**（见主报告 §5） |

---

## 2. C-1 VB-CABLE（标准版）

**许可来源**：`https://vb-audio.com/Services/licensing.htm` `[LICENSE]`

### 2.1 分发权原文

> **VB-CABLE Distribution with other product**
>
> "[1] We allow to distribute VB-CABLE package (available one www.vb-cable.com) with your Application (free or commercial) and possibly embed it in your installation package (VB-CABLE silent installation) if our donationware model is applicable."
>
> "'Donationware model is applicable', means the End User can see and identify VB-CABLE as VB-Audio application AND this End User must be in a position to donate/pay license if finding it useful. You will have to communicate on this and make it clear for your clients by mentioning at least:
> The origin of VB-CABLE : www.vb-cable.com.
> VB-CABLE is a donationware, all participations are welcome."
>
> "In this case we encourage distributors (if they are a significant company) to make a significant donation as licensing fee (e.g 500, 1000, 2000 USD ...). Then we generate the related invoice, mentioning the rights to distribute and sub license VB-CABLE in the defined context or for an estimated number of licenses."
>
> "[2] If you distribute VB-CABLE in a professional domain (to companies, institutions, organizations) where users / employees are not in position to see VB-CABLE and pay for a license, then you will have to buy the requested number of VB-CABLE licenses directly on our webshop (quantity can be set in cart summary)."
>
> "**Other VB-CABLEs like VB-CABLE A+B or C+D cannot be distributed or bundled with other product.**"

### 2.2 分发权矩阵（据此推出，`[INFER]`）

| 场景 | 可否 | 附加义务 |
|---|---|---|
| 随 WEN 安装包内嵌（静默安装） | **可以** | 必须让用户看得到 "VB-CABLE" 与 `www.vb-cable.com`；必须提供捐赠途径；必须明示 donationware |
| 规模分发（公司/机构） | 需**付费许可** | 按数量购买，或按 500/1k/2k USD 级别捐赠换发票 |
| 换成 VB-CABLE A+B / C+D | **不可以** | 明令禁止 |
| 改名 / 二次品牌 | **不可以** | 未授予；A+B/C+D 的禁止条款表明厂商对品牌敏感 |

### 2.3 批量价格原文 `[LICENSE]`

> "Volume licensing base prices range for VB-CABLE: 100 Licenses: 3.61 EUR / unit; 1000 Licenses: 2.92 EUR / unit; 10.000 Licenses: 2.50 EUR/ unit"

### 2.4 修改权

**无。** 许可页只授予"分发 + 内嵌安装"，**未授予**修改、逆向、衍生作品、源码获取权。闭源二进制。

⇒ **我们不可能通过改 VB-CABLE 来实现 fail-open 或双客户端支持。** 它的行为边界就是我们能用的全部边界。

### 2.5 技术规格（`[VENDOR·前轮]`，本轮未复核）

1 条线、2 声道、16/24 bit、44.1/48/96 kHz、Multi-Format Engine。**是否支持多客户端同时读捕获端：`NOT VERIFIED`（C-17）**。

### 2.6 对本项目的意义

- 优点：**唯一**明确允许"内嵌静默安装 + 随产品分发"的成熟线缆；成本近零。
- 缺点：单条线、2 声道、**无任何故障旁路**（无人读即丢弃）、**无时钟校正**、单人维护。
- 定位：**低成本档首发方案**。

---

## 3. C-2 Virtual Audio Cable 4（VAC）

**来源**：`https://software.muzychenko.net/eng/vac.htm`、`https://vac.muzychenko.net/en/purchase.htm` `[VENDOR]`

### 3.1 多客户端（对 Router 架构关键）`[VENDOR]`

> "Each side of any Virtual Cable can be used by several audio apps at the same time. If two or more apps play sounds to the same playback endpoint, these sounds are mixed, and the result is transmitted to the recording side. It two or more apps record from the same endpoint, each app gets a copy of the sound."

⇒ **VAC 明确支持多客户端同时读取同一捕获端**（每个 app 得到一份拷贝）。这正是 C-17 想确认的能力。
⇒ 对 Router 的意义：WEN 与 Router 可同时持有捕获流，切换只需换混音源，**不必重建流**。

### 3.2 价格 `[VENDOR]`

> "One license for the full-featured version of VAC costs 15-50 USD, depending on the type and quantity."
> "1 license: Home $30 / Business $50"
> "Home license permits to use the product only in a private home environment that is not associated with income generation. Business license permits any kind of commercial usage."
> "License payment is **one-time**. No further payments and/or subscriptions are assumed, all licenses are **perpetual**."

### 3.3 再分发权

**未授予。** 许可页只卖"使用许可"，**没有**任何允许随第三方产品分发或内嵌安装的条款。`[INFER]`：默认保留全部再分发权。

### 3.4 修改权 / 源码 `[VENDOR]`

> "If you are an audio software developer and need audio transport from/to other audio applications, you may be interested in a custom (proprietary) version of VAC. Such version can be built with customized names and parameters, and can be used only together with a customer's application. Custom versions have the same functionality as the common version. **Customization assumes only unique names and unique key, not additional custom functionality.**"
>
> "To order VAC source code license, please contact the author."

⇒ **可以买源码授权**（需询价），但**定制版不增加功能**——所以买定制版**不会**带来 fail-open。
⇒ 若要改行为，只能走源码授权，且必须自行维护（等于自己养一个驱动分支）。

### 3.5 规格（`[VENDOR·前轮]`，本轮未复核）

≤256 条线、1000–384000 Hz、8–32 bit（**仅定点 PCM**）、≤32 声道、**带时钟校正**、中断间隔 1–20 ms。Vista–11。

### 3.6 定位

**技术备选。** 触发条件：VB-CABLE 不支持双客户端、或需要 >2 声道 / >96 kHz、或 VB-CABLE 在目标系统签名失败。
代价：**不可再分发** ⇒ 用户须自行购买安装，转化率下降。

---

## 4. C-3 Thin Audio Gateway（★ 本轮新发现）

**来源**：`https://software.muzychenko.net/en/thin-audio-gateway/` `[VENDOR]`

### 4.1 它是什么（原文）

> "Thin Audio Gateway is a virtual audio solution similar to Virtual Audio Cable (VAC). While VAC creates virtual audio 'pipes' called 'virtual cables' ... Thin Audio Gateway creates independent pins/endpoints and presents them to a host application from the 'back side' of normal Windows audio data exchange."
>
> "Thin Audio Gateway is a **WDM/KS (Kernel Streaming) kernel-mode driver**."
>
> "From the driver's point of view, **host application acts like a hardware audio adapter**. **If the host application is not running, driver pins are marked as 'unplugged'.** When the host application is started, it connects to the driver, and the pins become ready. For each pin, the driver creates a circular (ring) buffer and maps it into host application's address space."
>
> "Host application reads audio data from client's playback buffer or writes data to client's recording buffer directly, **with no intermediate buffering**."
>
> "**Data transfer timing is provided solely by the host application. The driver does not affect the data flow, nor the timing.**"
>
> "**For each application developer, a custom version of Thin Audio Gateway is created. The driver and its pins/endpoints are named at the customer's choice.**"
>
> "The product works in Windows Vista and later systems (Windows 7, 8, 8.1, 10 and 11)."

### 4.2 为什么这条值得单列

前几轮把「自研驱动」与「买第三方线缆」当成二选一。Thin Audio Gateway 提供了**第三条**：

> **买一个成熟厂商的内核驱动，按我们的产品命名定制，由我们的 Router 当 host。**
> 即：**拿到"自己的驱动"的产品形态，但不承担内核开发与签名维护。**

这直接命中裁决原则 3（优先成熟、稳定、可维护）与原则 5（降低长期维护成本）。

### 4.3 它的关键性质与本项目的匹配度

| 性质 | 对本项目 |
|---|---|
| 内核驱动由厂商开发并（应）已签名 | 我们不承担 BSOD 风险的**主要**来源，但仍承担"用了一个驱动"的风险 |
| 按客户定制命名 | 用户看到的是 WEN 的设备名，不是 "CABLE Input" |
| 共享内存环形缓冲、无中间缓冲 | 延迟低于 VB-CABLE 路径 |
| **时序完全由 host 应用决定** | Router 就是 host ⇒ **Router 死 = 音频停**（见 §4.5） |
| host 不在 ⇒ pins 标记 unplugged | 端点变"未插入"，见 §4.5 |

### 4.4 商务条款

**页面未公布价格、未公布分发权、未公布源码授权条款。** 全部 `NOT VERIFIED`。
⇒ 只能列为**待询价候选**，不能列为已确定方案。

### 4.5 两个必须正视的问题

**问题 1：它不提供 fail-open。**
> "Data transfer timing is provided solely by the host application."

host（= 我们的 Router）一旦停止，**数据流立刻停**，比 VB-CABLE 更直接（VB-CABLE 至少还有驱动侧缓冲可丢弃）。
⇒ **Thin Audio Gateway 把「必须有消费者」这条硬约束变成「必须有 host」，一点没有放松。**

**问题 2：「pins marked as unplugged」是否等于自动恢复？**
`[MSDOC]` 明确：端点失效时 WASAPI **关闭该会话的所有流**，恢复责任在应用（见主报告 §2.5 原文）。
因此"变 unplugged ⇒ Windows 自动把声音转到 MOTU"**没有文档支持**，属 `[INFER]` 且与文档语义相反。
⇒ **不能把它当成 fail-open。** 只能在隔离环境实测（H-U4）。

---

## 5. C-4 VoiceMeeter（Std / Banana / Potato）

**许可来源**：同 §2 页面 `[LICENSE]`

> "Voicemeeter Distribution Rules — [1] It's free to distribute or promote Voicemeeter (or Banana) AS IS to End Users if our donationware model stays applicable."
>
> "**Voicemeeter Potato package cannot be distributed or bundled with other product but can be pre-installed on PCs for free.**"

**技术定位**：它本身是常驻混音器（线缆输入 → 硬件输出）。WEN 死，它继续转发 ⇒ 表面上满足 D-2。
**否决理由**（产品层面，非技术）：
1. 用户要同时面对两个混音台，与 Audio Bus「增强型快速控制器」的定位直接冲突；
2. 它成为新的单点，且**不归我们控制**（崩溃/更新/UI 变更都不由我们决定）；
3. Potato 不可分发，Std/Banana 的分发附条件 ⇒ 商业模型受限。

---

## 6. C-5 Synchronous Audio Router（SAR）

**来源**：`https://github.com/eiz/SynchronousAudioRouter` `[VENDOR]`

| 项 | 事实 |
|---|---|
| 许可 | 仓库含 `COPYING.txt` / `COPYING-V2.txt`，提交说明 "Make tinyasio GPLv2" ⇒ **GPL 系**（本轮未能取到条款原文，标 `NOT VERIFIED` 具体版本） |
| 维护 | 2026-09 仍有提交（CI/打包管线），但无正式 Release 号 |
| 硬依赖 | **必须 ASIO** + **必须 DAW**（主要用 REAPER 测） |
| 签名 | 预发布版**未签名**，需 `testsigning`；README 称当前 Win10 **不支持 Secure Boot** |
| 端点有效性 | 端点**仅在 DAW 运行并启动 ASIO 时有效**，关闭即断开 |

**否决（三重）**：
1. 需开 `testsigning` / 关 Secure Boot ⇒ **直接违反用户禁令**；
2. 端点依赖 DAW 常驻 ⇒ 与本项目架构无关；
3. GPL ⇒ 与闭源商业产品不兼容（除非整体开源）。

---

## 7. C-6 APO 路线（官方"在路径内"机制，非虚拟设备）

**来源**：`https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/audio-processing-object-architecture` `[MSDOC]`

### 7.1 官方定义（原文）

> "Audio processing objects (APOs), provide customizable software based digital signal processing for Windows audio streams."
>
> "APOs are COM-based, real-time, **in-process** objects."
>
> "All of the APOs are COM based and **run in user mode**."
>
> "They do so by packaging their DSP algorithms as APOs and **modifying the standard INF file** to insert their APOs into the audio engine's signal processing graph."

### 7.2 三种作用域（原文）

> "A stream effect APO has an instance of the effect **for every stream**. Stream effects are **before the mix** (render) or after the tee (capture) for a given mode and can be used for changing channel count before the mixer."
>
> "Mode effects (MFX) are applied to all streams that are mapped to the same mode."
>
> "Endpoint Effect (EFX) are applied to **all streams that use the same endpoint**."

### 7.3 为什么这条曾被寄予希望

APO 运行在音频引擎里（`audiodg.exe`），**不依赖 WEN 主进程** ⇒ 天然满足"WEN 退出后声音还在"。
且 SFX 是**逐流**的（混音前）⇒ 理论上可以做"逐流处理"。

### 7.4 为什么最终否决

| # | 原因 | 依据 |
|---|---|---|
| 1 | **APO 拿不到"这条流属于哪个应用"** | 文档通篇只描述按流/按模式/按端点，**没有任何**应用身份接口；`[INFER]` 实现上不可得 |
| 2 | 安装方式是**改目标设备的 INF** | 原文 "modifying the standard INF file" ⇒ 要改 **MOTU 的驱动 INF**，直接违反"不得改 MOTU 配置" |
| 3 | APO 跑在 `audiodg.exe` 内，**崩了就是全系统音频失效** | 引擎是单一宿主；这比 Router 崩溃严重得多（见故障矩阵 #3） |
| 4 | 仍需自研 + 签名 + 驱动包 | 成本结构与自研驱动同量级，收益却只有"整机混音处理"，不是逐应用 |

⇒ **APO 是"全局音效"的正道，不是"逐应用 DSP"的正道。**

---

## 8. 分发权结论表（决策用）

| 候选 | 内嵌静默安装 | 改名/品牌化 | 商业分发 | 修改行为 | 备注 |
|---|---|---|---|---|---|
| VB-CABLE 标准版 | **可以** | 不可以 | 可以（须署名 + 捐赠；公司场景需付费） | **不可以** | 首选低成本档 |
| VAC 4 | 不可以 | 需 custom 版（仅改名，不加功能） | 需谈 OEM | 需源码授权 | 用户自购 |
| Thin Audio Gateway | `NOT VERIFIED`（推测可以，因按客户定制） | **可以**（定制版按客户命名） | `NOT VERIFIED` | 需源码授权 | **待询价** |
| VoiceMeeter Std/Banana | 可以（附条件） | 不可以 | 可以（附条件） | 不可以 | 定位冲突 |
| VoiceMeeter Potato | **不可以**（仅可预装，不可捆绑） | 不可以 | 不可以 | 不可以 | 排除 |
| SAR | 不可以（GPL） | 不可以 | 不可以 | 可以但须开源 | 排除 |
| 自研驱动 | 可以 | 可以 | 可以 | 可以 | 成本见主报告 §5 |

---

## 9. 未验证清单（不得当作已验证）

| ID | 项 | 为什么没验证 |
|---|---|---|
| C-U1 | 任一候选在本机 22621 上的签名状态与端点注册 | 安装被禁止 |
| C-U2 | VB-CABLE 是否支持双客户端同时读捕获端（C-17） | 未安装 |
| C-U3 | Thin Audio Gateway 的价格、分发权、源码授权条款 | 需商务询价 |
| C-U4 | Thin Audio Gateway 的 host 缺席时，已播放应用的真实表现 | 未安装 |
| C-U5 | 各候选卸载后的残留（服务 / 驱动 / 端点 / 注册表） | 未安装 |
| C-U6 | 各候选与 MOTU / Pro Tools / ASIO 的共存 | 未安装 |
| C-U7 | SAR 的准确许可证版本 | 未取到 `COPYING.txt` 正文 |

---

## 10. 本附录结论

1. **没有任何候选自带 fail-open。** VB-CABLE / VAC / Thin Audio Gateway 三者都是"无人消费即无声"，差别只在"谁来当消费者"。
2. **VB-CABLE 是唯一明确允许内嵌分发的**，因此是低成本档唯一可行选择。
3. **Thin Audio Gateway 是本轮唯一改变结论的新信息**：它证明"不必自研也能拿到定制内核驱动"，但它同样**不解决**零静音问题。
4. **APO 路线被否决**：拿不到应用身份、要改 MOTU 的 INF、崩了全系统失声。
5. 因此，**"是否需要自研内核驱动"这个问题，答案不取决于驱动从哪来，而取决于"零静音"是不是硬指标**（见主报告 §5、§7）。
