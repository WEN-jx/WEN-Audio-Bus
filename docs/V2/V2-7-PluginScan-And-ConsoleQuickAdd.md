# V2-7 追加：插件扫描能用了，调音台能直接插插件

- 起点：`f13d2b3`（把完整 Mixer 画成调音台）
- 结论文档对应的工作树：`E:\Visualstudio\WENAudioBus`（本次提交）
- 验证：`tools/WenBusVerify`，产品用 `build-abi7`，报告在
  `E:\WEN Audio Bus Releases\MIGRATION\verify-final\verify-report.json`
- **全量：291 PASS / 0 FAIL / 0 SKIP / 5 BLOCKED**（5 条都是既有的环境禁区：
  改默认输出设备、改系统缩放、需要手工驱动常驻进程、以及没有录制版端到端记录）
- 构建：0 警告 / 0 错误

---

## 1. 这一轮修的是什么

用户报的两件事，其实是三个问题：

1. **插件扫描扫不出东西** —— 点「扫描 VST3」之后列表是空的，或者只有零星几个。
2. **调音台上没有插插件的地方** —— 想给某一列加插件必须跑去机架，调音台只是"看"。
3. **推子不动，而且不告诉为什么** —— 灰掉就灰掉了，没有任何文字解释。

第 2、3 是界面问题，第 1 是 ABI 问题，后者是根。

---

## 2. 根因：三处 VST3 标识符编码错误（有证据）

VST3 用 `FIDString` 传类 ID 和接口 ID。`FIDString` 是 `const char*`，
但它指向的是**16 个原始字节**（`TUID`），不是 32 个十六进制字符。产品原来有三处错：

| # | 位置 | 原来 | 正确 |
|---|---|---|---|
| 1 | `Tuid.From` 的字节布局 | 四个 32 位字**各自**小端写 | Windows GUID 布局：第 1 字小端，第 2 字的两个 16 位半字各自小端，第 3、4 字**大端** |
| 2 | `IComponent` 的接口 ID | `0x8C6E2F2F, 0x7D4E2C7F`（错常量） | `0xE831FF31, 0xF2D54301, 0x928EBBEE, 0x25697802` |
| 3 | `createInstance` 的参数 | 传 32 字符 hex 字符串 | 传 16 字节 `TUID` |

后果：`queryInterface(IPluginFactory)` 对所有真实插件返回 `0x80004001` / `0x80004002`，
扫描结果 **0/70**。

### 怎么确认的

在 `E:\Temp\opencode\probe` 写了探针，用产品自己的宿主逐项试：

- `--qi`：分别用两种字节布局查 `IPluginFactory`。只有
  `1C 81 4D 7A 11 52 1F 4A AE D9 D2 EE 0B 43 BF 9F`（GUID 布局）被接受。
- `--create`：同一个模块，传 16 原始字节成功，传 32 字符 hex 失败。
- `--raw` / `--dump`：把 `PClassInfo` 的偏移量定死为
  `cid[16]`、`cardinality`、`category[32]`（+20）、`name[64]`（+52）。

真实插件的实例化成功：`ValhallaFreqEcho`、`AirMusic` 都返回了
`instance : created Vst3ProcessorInstance`。

> 这条错误的代价不只是扫不出插件：原来的测试插件 `WenMiniPlugin` 是**按同样的错**写的，
> 所以 V2-3 的 7 条运行时检查一直是绿的。测试在验证一个镜像出来的 bug。
> 这次把测试插件也改成字节布局（`E:\V2Lab\src\CppVst3Mini`），改完之后
> V2-3-RUN-001..006 和 BRG-004..008 **先红后绿**，说明这些检查确实在看编码。

---

## 3. 扫描放进子进程：坏插件只能弄死自己

修好编码之后，70 个模块里：

- **57 个能读**（厂商、类名、音频模块类都对）
- **3 个拒绝**（`uaudio_pure_plate`、`uaudio_teletronix_la-2a_tc`、
  `uaudio_verve_essentials`，工厂接口没给出来）
- **10 个把进程读崩**（WaveShell1-VST3 14.12 / 14.15 / 14.17 / 14.18 / 14.19 /
  14.21 / 14.22 / 14.25 / 14.28 / 14.31_x64，退出码 `0xC0000005`）

后面这 13 个如果还在 UI 进程里读，WEN 会跟着一起死。所以扫描改成：

- 新增 `Core\Plugins\PluginScanPayload.cs`：子进程的 JSON 契约，
  参数是 `--plugin-scan-module <bundle>`。
- 新增 `Core\Plugins\IsolatedPluginScanner.cs`：遍历目录，**一个模块一个子进程**，
  单个模块 20 秒超时；崩溃记成
  `the module crashed the scanner (0x…); it is isolated`，然后继续下一个。
  同时最多 3 个子进程（`MaxParallel = 3`），所以 70 个模块从约两分钟降到 **两次实测 31.6 秒 / 44.4 秒**。
- `PluginHostRole.TryRunScanModule` 在 `App.OnStartup` 里、互斥量之前处理这个角色，
  所以子进程不建托盘、不抢单实例。
- `PluginRackPanel.OnScan` 改成 `BeginScan()`；扫描在工作线程里跑，
  进度（`scanning 69/70 名字`）回 UI 线程显示。

代价是每个模块都要启动一次完整的产品 exe（约 0.4 秒），换成的是
**任何单个插件都杀不死 WEN**。这一点是实测的：10 次崩溃全部被包住。

---

## 4. 调音台直接插插件

- 每一列底部新增 **「插插件」**，输出那一列是 **「插插件到主链」**。
- 点开的是新窗口 `Views\PluginPickerWindow.xaml`：
  - 顶部写明插到哪条链（`插入到：System Sounds 的插件链`），目标不会搞错；
  - 搜索框按名字 / 文件名 / 厂商过滤；
  - 列表来自机架**同一份**目录（`PluginRackViewModel.Available`），不另扫一遍，
    两个界面永远看到同一批插件；
  - 窗口里也能点「扫描 VST3」，扫描进度也显示在这里；
  - 插入 / 双击 / 回车都能加，加不进去就留在窗口里显示原因。
- 插入走的是机架的同一条路（`AddPluginToChain` → `AddTo`），所以延迟重算、
  输出压缩器让位、链的保存**都只发生一次**。
- 列上新增一行**黄字**：推子不可用时显示 `ControlNote`
  （`多 Session（3）：本阶段不支持控制` / `无活动 Session` / 这个 Session 没有音量控制）。
  推子灰掉的时候，原因就在推子下面，不需要去开诊断。

改动文件：

| 文件 | 改动 |
|---|---|
| `Core\Plugins\Vst3Abi.cs` | `Tuid.From` 改为 GUID 布局；`IComponent` 常量改正；`ToPlainString`/`FromPlainString` 改为真实字节序 |
| `Core\Plugins\Vst3ProcessorInstance.cs` | component 和 controller 的 `createInstance` 改传原始 `TUID`（`AllocateTuid`） |
| `Core\Plugins\PluginScanner.cs` | 新增 `EnumerateCandidates(IEnumerable<string>)` |
| `Core\Plugins\PluginScanPayload.cs` / `IsolatedPluginScanner.cs` | 新增：子进程契约与逐模块扫描 |
| `PluginHostRole.cs` / `App.xaml.cs` | 新增 `--plugin-scan-module` 角色 |
| `ViewModels\PluginRackViewModel.cs` | `BeginScan`、`ApplyCatalog`、`AddPluginToChain`，`AddSelected` 与快速插入共用 `AddTo` |
| `ViewModels\PluginPickerViewModel.cs` / `Views\PluginPickerWindow.xaml(.cs)` | 新增：选择窗口 |
| `Views\MixerWindow.xaml(.cs)` | 列底「插插件」、输出列「插插件到主链」、推子黄字说明 |
| `docs\release\V2-用户使用说明.md` | 两条加插件的路、扫描慢与坏模块的说明 |

---

## 5. 实测（本机，真实插件）

| 步骤 | 结果 |
|---|---|
| 点「扫描 VST3」 | 70 个模块，**31.6 秒 / 44.4 秒（两次）**，57 个进列表，13 个记为读不了；**WEN 全程存活** |
| 调音台某列的「插插件」 | 窗口弹出，标题写明目标链；搜索 `Echo` 只剩 `ValhallaFreqEcho` |
| 选一个 + 「插入」 | 窗口关闭，那一列变成 `1 个插件` |
| 机架里看主链 | `ValhallaFreqEcho` 状态 `ready`（真实实例化成功） |
| 再给另一个应用的链插 `UVI SparkVerb` | 同上，`ready` |
| 移除 | 立即消失，链回到 `0 个插件`，无残留子进程 |
| 两个进程同时发声 | 该应用那列推子变灰，黄字写 `多 Session（2）· 不可控` |

以上两条测试插件（`ValhallaFreqEcho`、`SparkVerb`）在验证后已经移除，
只留下用户自己在扫描期间加进 System Sounds 的 `FabFilter Simplon`。

新增的 `V2-7-STA-007` 检查"插插件走的是机架同一条路、灰推子必须写原因"。
按本项目的规矩，它被**故意弄坏过一次**（把列底的 `Click="OnQuickAddPlugin"` 改掉），
确认它会 `FAIL`，然后才改回来。

截图（`E:\Temp\opencode`）：
`mixer-abi4.png`（调音台，列底有「插插件」）、`picker-open.png`、
`picker-filter.png`、`picker-selected.png`、`strip-after-insert.png`（列变 `1 个插件`）、
`rack-master3.png`（主链 `ValhallaFreqEcho` ready）、
`multi-session2.png`（多会话那列变灰并写明原因）。

---

## 6. 这一轮没有做到的（不许当成功）

- **声音还是不会被 WEN 处理。** WEN 没有采集和回放路径
  （`CoreAudioInterop.cs` 里没有 `IAudioClient` / `IAudioRenderClient`），
  没有任何代码调用 `MixGraph.BeginBlock` / `ProcessTrack`。
  所以：增益、插件、压缩器现在**能配置、能保存、能显示 ready，但听不见效果**。
  绿推子（Windows 会话音量）是真实生效的，它走的是系统 API。
- **多会话应用的推子仍然不动。** M3 规则是"恰好一个活动会话才可控"，
  本次没有改。要改需要产品层面拍板（见第 7 节）。
- **32 位 VST3、非标准安装位置不扫。** 本进程是 x64，32 位模块读进来也没有意义。
- **扫描结果不落盘。** 关掉 WEN 再开，插件列表是空的，要重新扫一次（约 30 秒）。
  缓存目录是下一步的事，没有做。

---

## 7. 留给用户的一个决定

一个应用同时有多个音频会话（比如浏览器多个标签页、或 DAW 多个输出）时，
现在这条通道的推子是灰的，黄字写「多 Session（N）· 不可控」。

选择只有两条，必须由产品/用户定：

1. **保持现状**：推子灰，写明原因。安全，但"一列一个推子"在这种应用上就是不能用的。
2. **改成"一个推子写所有会话"**：一条推子把该应用所有会话设成同一个值，
   取哪个值显示需要定（最新/最大/第一个）。这才符合调音台的直觉，
   但它**推翻了 M3**，需要重新写进产品宪法，并新增验证用例。

在得到明确同意之前，第 2 条没有实现。
