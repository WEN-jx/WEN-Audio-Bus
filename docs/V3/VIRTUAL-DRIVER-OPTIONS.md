# 虚拟音频设备：能不能不自己签名

> 核查日期：2026-10-30。所有价格、条款、签名状态都取自厂商页面或仓库原文，不取自我记忆。
> 本文回答一个问题：**如果不自建签名链路，Windows 上还有没有"免费、能直接装、能随产品分发"的虚拟声卡？**
> 结论：**三者交集为空。** 免费能直接装的，都是别人已经签好的成品；源码免费的，签名那关一样要过。

---

## 1. 先把"签名"这件事说清楚，它决定了后面所有选项

Windows 10 1607 之后，内核驱动（`.sys`）的签名链必须终结于**微软签发的证书**。不是"某个受信任 CA"，是微软。
所以下面四条路，只有两条能给终端用户用：

| 路线 | 做法 | 真实成本 | 能否给普通用户 |
|---|---|---|---|
| **测试签名** | `bcdedit /set testsigning on` + 自签证书 | 0 元 | **不能**。桌面右下角挂水印、要关 Secure Boot、反作弊（EAC/VAC/BattlEye）会把机器判成不可信环境 |
| **交叉签名** | 2015 年前签发的证书 | — | **已失效**。2015-07-29 之后签发的证书不再被接受 |
| **SignPath Foundation** | 开源项目免费拿证书，CI 里签 | 0 元 | **不能**。它签的是用户模式二进制；内核驱动不认。而且它不是 EV 证书，连 Partner Center 都注册不了 |
| **EV + 微软 attestation** | 买 EV 证书 → Partner Center 提交 → 微软重新签 CAT/SYS | **证书 ¥2500–6600/年**；提交本身免费，几小时到一天出结果 | **能**。这是唯一正常路径 |

EV 证书 2026 年的国内报价（安信 SSL，2026-08）：Certum ¥2500、GlobalSign ¥4000、Sectigo ¥4200、DigiCert ¥6600。
境外报价普遍在 $300–700/年。注意：**每次改驱动都要重新提交**，attestation 是免费的，但流程要走一遍。

> 有一份别人的实测记录把这条写得最干净（WinHookAudio 的 `docs/signing.md`）：
> 「Windows 10 1607+ / 11 load only Microsoft-signed kernel drivers. Any other signature, SignPath's too, still needs Test Mode.」
> 这句话可以直接当作判据用。

---

## 2. 免费、且现在就能装的成品

| 方案 | 授权 | 驱动已签 | 能否随 WEN 分发 | 说明 |
|---|---|---|---|---|
| **VB-CABLE** | donationware | 是 | **可以，而且要得明确** | 官方 licensing 页原话：允许把 VB-CABLE 打进你的安装包（含静默安装），条件是终端用户能识别它是 VB-Audio 的产品、能看到 `www.vb-cable.com`、并且**有能力付费**。它明确建议"有分量的分发方"捐 $500/1000/2000 换一张写明分发权的发票。体积小、只有一对 CABLE Input/Output、装完重启即可 |
| **VoiceMeeter（标准/Banana）** | donationware | 是 | 需按其条款谈 | 它是"整台混音台"，不是"一根线"。要它自己的 GUI 常驻，和 WEN 的定位冲突。**Potato 明确禁止捆绑**，只能预装 |
| **HiFi-CABLE** | donationware | 是 | 未明确 | 多声道版本。licensing 页只对 **VB-CABLE** 写了显式分发许可，HiFi-CABLE 要单独联系 |
| **Virtual Audio Cable（Muzychenko）** | 商业 | 是 | 否 | 家用 $30 / 商业 $50（1 份）。试用版会周期性插入提示音。**但作者提供 custom version：可以换成你的产品名、绑定你的程序**，另有源码授权可谈——这是唯一"能贴自己品牌"的现成商业路径 |
| **SteelSeries Sonar / Elgato Wave Link / NVIDIA Broadcast** | 免费但闭源 | 是 | 否 | 免费是真的，但它们要账号 / 硬件生态，EULA 明确不许你把自己的产品架在它们的设备层上。只能当竞品参考 |

**这一栏里唯一"今天就能发"的答案是 VB-CABLE**：签字画押式的分发许可、静默安装、驱动已签、用户装完不用改任何系统设置。
代价是设备名是 `CABLE Input`，不是 `WEN Bus`——显示名可以在安装后用 endpoint 的 `PKEY_Device_FriendlyName` 改成你的，
但设备属性页里的厂商仍是 VB-Audio，这是条款要求的，不能抹。

---

## 3. 源码免费、但装不上去的开源项目

| 项目 | 授权 | 状态 | 能拿来干什么 |
|---|---|---|---|
| **SysVAD**（微软官方样例） | MIT（部分 MS-PL） | 编译得出来，签名要自己搞 | **所有自研方案的起点**。WaveRT、多端点、offload 都是现成的 |
| **Virtual-Audio-Driver**（MikeTheTech，425★） | MIT + MS-PL 派生 | 仓库首行就写着 *"This software is in beta and requires test signing to be enabled"* | **最值得 fork 的代码基座**。虚拟扬声器 + 虚拟麦克风、Win Sonic、独占模式、每应用音量都有。但那个"SignPath 签名"是用户模式证书，对内核加载没有帮助，装的时候照样要 test mode |
| **Scream**（duncanthrax，1.9k★） | MS-PL | Win10 靠交叉签名，**Win11 必须 test mode** | 内核里直接把 PCM 丢 UDP，延迟极低。架构值得读，产品不能用 |
| **SynchronousAudioRouter**（1.1k★） | **GPL-3.0** | 内核驱动 + 用户态 ASIO 桥；README 直接写 *Secure Boot is not supported* | 双重不可用：协议 GPL（WEN 闭源），签名过不去。只能读它的"虚拟端点按需生成"设计 |
| **SweetlyAudioDrivers** | MIT-0 | 自签，仅开发 | 一个干净的"环形缓冲把 Render 接到 Capture"的最小实现，200 行级别的参考 |

一句话：**开源世界里没有一个"签好名、能直接装"的虚拟声卡。** 有 star 的那几个，README 里都诚实地写着要 test mode 或关 Secure Boot。

---

## 4. 第三条路：根本不要驱动

这一条容易被忽略，但它是目前唯一"零成本、零安装、零签名、不和反作弊打架"的方案：

- **进程级回环捕获**（`AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK`）。系统自带，Win10 2004+ / Win11 可用。
  OBS 的「应用音频捕获」就是它。免费，不用装任何东西，不用重启。
- **共享内存 / 插件**。已经在做：`MasterTap` 把 bus 0 以 `WEN.AudioBus.Master.v1` 暴露给 DAW、脚本、未来的 OBS 源插件。
- **系统级每应用路由**。Win11 的音量合成器原生支持"把某个 App 送到指定输出设备"，WEN 不需要替它做。

WEN 现在的架构（D-1 路线 A）已经站在这里：`Wasapi/WasapiInterop.cs` 里进程回环的激活参数是齐的，
`MasterTap` 的共享内存协议也已经写死并带版本号。**虚拟驱动对 WEN 不是必需品，是可选件。**

真正的代价只有三条，都要在文档里对用户说清楚：
1. 被捕获的那一路要静音（否则同一个声音会听到两遍）；
2. 独占模式（Exclusive Mode）的 App 抓不到；
3. 受保护进程（反作弊游戏）要 WEN 提权才抓得到。

而"别的软件能不能看到 WEN 这个设备"——只有这一条必须靠驱动，其他都不需要。

---

## 5. 给 WEN 的建议：三档，按代价排

| 档 | 做法 | 代价 | 什么时候用 |
|---|---|---|---|
| **A（现状，推荐）** | 进程回环 + 共享内存 + 系统每应用路由 | 0 | 现在。V3 剩余阶段都够用 |
| **B（要真设备，但不想自研）** | 随包分发 **VB-CABLE**，署名 + 捐赠换授权发票，装完把 endpoint 显示名改成 `WEN Bus` | 一次 $500–2000 级的捐赠 + 安装器多一步 + 用户要重启一次 | 当用户明确要求"DAW / Discord 里能看到 WEN 这个设备" |
| **C（要自己的设备，且要品牌）** | fork **Virtual-Audio-Driver**（MIT+MS-PL，已含虚拟扬声器/麦克风）→ 买 EV 证书 → Partner Center attestation | ¥2500–6600/年 + 每次改驱动重新提交流程（几小时） | 产品化到 V4，且确定要长期维护驱动 |

**明确不要做的**：让用户开 test mode。它不是"技术妥协"，是把用户推进一个反作弊会误判、Secure Boot 会报警的状态。

---

## 6. 还没核实完的

- VB-CABLE 静默安装的确切参数（官方只说"支持嵌入安装包"，参数要联系 VB-Audio 拿）。
- HiFi-CABLE 是否允许捆绑（licensing 页没写）。
- VAC 的 custom version 报价（需询价，官网只写"contact the author"）。
