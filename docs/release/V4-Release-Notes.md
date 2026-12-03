# WEN Audio Bus 4.0.0 — Release Notes

| 项 | 值 |
|---|---|
| 版本 | **4.0.0** |
| 上一版本 | 3.0.32（阶段 V3） |
| 协议 | Platform 1.4（客户端注册版本 `1.4`） |
| 构建 | .NET 10 / Windows x64 |

## 这一版是什么

**4.0.0 是平台接入的版本，不是音频引擎的版本。** 音频路径、DSP、混音、路由的代码与 3.0.32 相同，
没有改一个采样。改的是"WEN Audio Bus 在 WEN 音频生态里是谁、能告诉平台什么"。

## 实质变更

1. **注册身份从 `Tool`(6) 更正为 `AudioBus`(7)**
   此前 Host 按类型查找"谁是音频设备/会话权威"时找不到本产品，`ListApplications` 也会把它过滤掉。

2. **客户端协议版本 1.0 → 1.4**，并在注册报文里补上 `protocolVersion` 与
   `capabilityDeclarations`（声明 `platform.capability.verify`）。
   没有这条声明，下面的探测上报会被 Host 以 `CAPABILITY_DENIED` 拒绝，而不是静默丢弃。

3. **新增插件探测上报 `ReportPluginProbe`**
   隔离试加载结束后，把 `(cid, name, load, audioProcessed, notes)` 上报给 Platform 的能力说明书。
   `Load=Loaded` 会让该插件的 `host-load` 能力从 `Discovered` 升到 `Invocable`；
   `CrashedHost` 则写入"加载时导致宿主崩溃，不要在同一进程内重试"。
   调用是 fire-and-forget：不阻塞音频线程与 UI，未连接时静默失败。

4. **验收工具同步**
   `PlatformMock` 的兼容性判定原写死只接受 `"1.0"`/`"1.5"`，与真实 Host 的规则
   （同 major 且不低于最低版本）不符；客户端一升到 1.4 就有 6 个运行时用例误报"版本不支持"。
   已改为镜像真实规则。

## 验证

```
WENAudioBus.slnx                      0 错误 0 警告
tools/WenBusVerify/WenBusVerify.csproj 0 错误（1 条既有 CS8600，非本次改动）
Stage 6（--id S6）                     28 通过 / 0 失败 / 2 阻塞
```

2 个阻塞项（`S6-RUN-010`/`011`）需要先退出正在运行的本产品实例才能采样，不是失败。

全仓库静态验收 357 通过 / 1 失败 / 2 阻塞；那 1 个失败是 `V2-5-MIX-012`（64 轨混音吞吐
19.3x < 50x 阈值），已用 `git stash` 退回上一版本复跑确认**同样失败**，属既有环境性能问题。

## 没有变的东西

- 与 Platform 之间没有任何程序集依赖，仍只走命名管道 + 镜像线格式协议。
- 不在 Host 进程内加载任何插件；隔离仍在子进程里做。
- 本地混音、路由、快照、主题、语言——行为不变。

## 已知边界

- 真机联调（同时运行 Platform Host 与本产品）尚未执行：需要占用一次桌面会话。
  两侧各自已验证（Platform 侧集成测试、Bus 侧 Stage 6），但没有一次"两个真进程同时跑"的记录。
