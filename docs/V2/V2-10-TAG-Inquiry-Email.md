# V2-10 — Thin Audio Gateway OEM 询价函（**未发送**）

> **状态**：**DRAFT — NOT SENT**
> **原因**：本会话无可用邮件通道（未安装任何 connector，无 agent-mail 工具）。按纪律不伪造发送记录。
> **收件人**（厂商官网公布）：`software@muzychenko.net`
> **参考**：`https://software.muzychenko.net/en/thin-audio-gateway/`
> **日期**：2026-10-18

---

## 发送方式

将下面 `--- BEGIN EMAIL ---` 与 `--- END EMAIL ---` 之间的内容复制到任一邮件客户端发送即可。发送后请把回执或截图存档，以便在 Stage 3 的许可审查中作为证据。

---

--- BEGIN EMAIL ---

**Subject:** Thin Audio Gateway — OEM licensing and redistribution inquiry (commercial audio routing product)

Dear Mr. Muzychenko,

I am developing **WEN Audio Bus**, a commercial Windows application for per-application audio routing and DSP (VST3 hosting), aimed at musicians and audio professionals. We are evaluating Thin Audio Gateway as the virtual device layer for our product, and we would like to ask about OEM licensing.

For context: our architecture uses a long-lived user-mode "router" process that acts as the host application for the gateway. Applications are routed to the gateway endpoint by the user through the standard Windows volume mixer, and our router captures the stream and renders it to a physical audio interface. We are **not** asking for any additional functionality — only for the standard product under a custom name.

Our questions:

1. **OEM price** — What is the pricing model for an OEM/custom version (one-time, per-seat, per-product, or royalty)? Is there a minimum quantity?

2. **Commercial redistribution** — Are we permitted to redistribute the custom driver **bundled inside our installer** (including silent installation), to end users who have not purchased a license from you directly? If so, under what terms?

3. **Custom device naming** — We understand the driver and its pins/endpoints are named at the customer's choice. Can the names be fully rebranded (e.g. "WEN Audio Bus Virtual Device"), and can they be changed between releases?

4. **Source code licence** — Is a source code licence available for Thin Audio Gateway? If so, what is the scope (full source, build system, rights to modify and redistribute binaries) and the price range?

5. **Driver signing and certificate responsibility** — Who signs the shipped driver? Do you sign it with your own EV certificate and Microsoft attestation/WHQL submission, or do we need to obtain our own certificate and submission? Who owns the resulting driver package identity?

6. **Install / upgrade / uninstall and support** — Who is responsible for the installer, for upgrades across Windows feature updates, for uninstall cleanliness, and for end-user technical support? Do you provide a documented uninstall procedure and a rollback path?

7. **Bundling** — Does your OEM licence explicitly permit bundling with a commercial closed-source application, and are there any restrictions on the markets or platforms where it may be distributed?

Additional technical questions, if convenient:

8. What happens on the client side when the host application stops unexpectedly — are the pins marked "unplugged", and does the Windows audio engine then invalidate the streams of applications already playing to the endpoint? We would like to document this behaviour accurately for our users.

9. Is there a supported way for a **second** process to observe the same pin concurrently (for monitoring or failover), or is a pin exclusively bound to a single host process?

10. Do you have a recommended minimum host-side buffer/period for stable operation at 48 kHz / 2 channels?

We are at the evaluation stage and would be glad to sign an NDA if that helps you share pricing and technical details.

Thank you for your time.

Best regards,

[Name]
[Company]
[Email]
[Country]

--- END EMAIL ---

---

## 待回复后需要归档的信息

| 项 | 用途 |
|---|---|
| OEM 报价与计价方式 | 决定 R-D（专业档）是否可行 |
| 再分发许可原文 | Stage 3 分发审查的必需证据 |
| 签名责任归属 | 决定我们是否需要自建 EV 证书 + Partner Center 账号 |
| 源码授权报价 | 决定"改行为"这条路是否现实 |
| 第 8/9 问的技术答复 | 直接补充 H-U4（端点 unplugged 时应用行为）与 C-17（双客户端） |
