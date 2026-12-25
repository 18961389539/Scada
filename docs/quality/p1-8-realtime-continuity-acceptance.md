# P1-8 SignalR 断线恢复与数据连续性验收记录

> 对应评审项「六、实时数据、报警和控制 / P1-8 SignalR 增加断线恢复和数据连续性」。
> 目标：实时连接不仅解决“连得上”，还要保证断线期间与重连之后的数据一致性、权限边界、资源上限与慢客户端隔离。

## 1. 交付总览

| 方向 | 实现 |
|---|---|
| 事件序列号 | 每个逻辑会话（用户 + 页面标签页 `clientId`）单调递增 `sequence`；`RealtimeValueEvent.Sequence` 随每次推送与补发事件下发 |
| 订阅版本 | `RealtimeContinuityStore` 维护 `SubscriptionVersion`，仅在订阅集合真实变化（新增/移除、无权限清理、空闲回收、断线释放）时推进；重复订阅幂等不推进版本 |
| 最后确认序列号 | 客户端 `Ack(sequence)` 上报已处理序号，服务端保存 `LastAcknowledgedSequence`；重连 `Resume` 以客户端已交付序号为补发起点 |
| 断线重连后补发 | 带 `clientId` 的连接断线后保留停放订阅索引与有界补发环形缓冲（默认 4096 条），推送侧继续记录断线期间事件但不发送；恢复窗口内重连迁移订阅、版本不跳变并补发缺失事件；缓冲淘汰或版本不一致返回 `replayTruncated=true` 并回退 Snapshot 对齐 |
| 数据质量标识 | `RealtimeValueEvent.Quality`（Good/Uncertain/Bad）同时携带 `Error`、`Text`、`Simulated`、`Source`、`SourceGeneration`、`DefinitionRevision` 等既有字段 |
| 数据时间戳 | `timestamp`（采样时间）与 `serverTimestamp`（服务端生成事件时间）并存；保留 `ts` 别名兼容既有客户端；客户端按采样时间与服务端时钟偏移判定数据过期 |
| 心跳状态 | 服务端周期推送 `heartbeat`（`serverTimestamp/lastSequence/subscriptionVersion/activeSubscriptions`）；`Heartbeat()` 返回心跳参数；客户端维护 `healthy/delayed/lost/disabled/idle` 状态、心跳超时自动重连，并提供 `hubHeartbeat()` 与诊断字段 |
| 订阅数量限制 | 单客户端订阅总量上限 `RealtimeMaxSubscriptionsPerClient`（默认 5000）；超出的新测点不生效、不出现在 `Subscribe` 返回值中（客户端标记 denied），已订阅测点重复申请仍允许，释放后可再申请 |
| 客户端速率限制 | 每客户端令牌桶 `RealtimeClientRateLimitPerSecond`（默认 50）/`RealtimeClientRateLimitBurst`（默认 200）；超限抛 `HubException("realtime_rate_limited: ... 请在 Nms 后重试")` 且不改变订阅状态；心跳/确认不占业务令牌；客户端对限流错误按建议时间退避重试 |
| 背压策略 | `RealtimeOutboundDispatcher` 每连接独立有界出站泵：待发值按测点合并只保留最新，单连接同一时刻一个在途批次；单次发送超时（`RealtimeSlowClientSendTimeoutMs`，默认 10s）即取消并断开慢客户端、清空待发队列；广播循环只做非阻塞入队，不会被任何慢客户端拖住 |
| 无权限订阅清理 | 订阅时过滤并移除无权测点；重连搬运订阅与 `Resume` 补发前按最新权限清理；推送前发现权限撤销即跳过本次推送、从服务端订阅表清除并推进版本；巡检周期继续清理运行中无权订阅；补发绝不包含无权测点 |
| 长时间未使用订阅回收 | `RealtimeSubscriptionJanitor` 周期巡检：连接超过 `RealtimeSubscriptionIdleTimeoutMs`（默认 300s）没有任何订阅/快照/确认/心跳活动时清空订阅、推进订阅版本并推送 `session(reason=idle_reclaim)`；断线会话超过恢复窗口连同停放订阅索引与补发缓冲回收 |

## 2. 推荐消息结构与协议

### 2.1 推送事件（`values`）

```json
{
  "sequence": 10245,
  "tagId": 1001,
  "value": 23.5,
  "quality": "Good",
  "timestamp": 1760000000000,
  "serverTimestamp": 1760000000010,
  "subscriptionVersion": 4,
  "ts": 1760000000000,
  "sampleSequence": 10245,
  "source": "device:1",
  "sourceGeneration": 2,
  "sourceTs": 1760000000000,
  "error": null,
  "text": null,
  "simulated": false,
  "dataType": "Float",
  "unit": "℃",
  "definitionRevision": null,
  "isText": false
}
```

- `sequence`：服务端事件序号（每逻辑会话单调递增，重连补发沿用同一序列）；`sampleSequence` 是既有每测点样本序号；`ts` 是 `timestamp` 的兼容别名。
- `quality`：按 SignalR JSON 配置序列化为字符串（`Good`/`Uncertain`/`Bad`），保留既有质量码语义。
- `serverTimestamp`：服务端生成推送事件的时间（UTC 毫秒），用于客户端估算服务端时钟偏移、识别过期数据。

### 2.2 会话与心跳事件

- `session`（服务端 → 客户端）：连接建立（`connected`/`resumed`）、订阅变化（`subscribe`/`unsubscribe`/`resync`）、无权限清理（`unauthorized_cleanup`）、空闲回收（`idle_reclaim`）时下发：
  `clientId, subscriptionVersion, lastSequence, lastAcknowledgedSequence, activeSubscriptions, serverTimestamp, heartbeatIntervalMs, heartbeatTimeoutMs, subscriptionIdleTimeoutMs, maxSubscriptions, maxClientRequestsPerSecond, reason`。
- `heartbeat`（服务端 → 客户端）：按 `RealtimeHeartbeatMs` 周期下发 `serverTimestamp, lastSequence, subscriptionVersion, activeSubscriptions`。
- Hub 新增/扩展方法：
  - `Resume(lastAcknowledgedSequence, knownSubscriptionVersion, desiredTagIds?)`：返回 `subscriptionVersion, lastAcknowledgedSequence, lastSequence, serverTimestamp, replayAvailable, replayTruncated, oldestAvailableSequence, replay[], heartbeatIntervalMs, heartbeatTimeoutMs, subscriptionIdleTimeoutMs, maxSubscriptions, maxClientRequestsPerSecond`。
  - `Ack(sequence)`：更新并返回服务端记录的最后确认序号（不超过已产生最大序号）。
  - `Heartbeat()`：刷新最后活跃/心跳时间，返回 `serverTimestamp, lastSequence, subscriptionVersion, lastAcknowledgedSequence, activeSubscriptions, heartbeatIntervalMs, heartbeatTimeoutMs, subscriptionIdleTimeoutMs, maxSubscriptions, maxClientRequestsPerSecond`。
- 旧客户端（无 `clientId`、不调用新方法）保持兼容：`Subscribe/Unsubscribe/Snapshot` 返回与语义不变，断线立即清理订阅；新事件额外字段不影响旧字段读取。

## 3. 服务端实现位置

| 文件 | 内容 |
|---|---|
| `src/Scada.Server/Hubs/RealtimeContracts.cs` | `RealtimeValueEvent`、`RealtimeSessionEvent`、`RealtimeHeartbeatEvent`、`RealtimeHeartbeatInfo`、`RealtimeResumeResult` 协议模型 |
| `src/Scada.Server/Services/RealtimeContinuityStore.cs` | 逻辑会话绑定/停放、事件序号与有界环形补发缓冲、订阅版本、最后确认序号、令牌桶限流、恢复查询、过期回收 |
| `src/Scada.Server/Services/RealtimeSubscriptionStore.cs` | 订阅表返回真实变更 `SubscriptionChange`；`Subscribe` 支持总量上限原子检查；新增 `Clear/Transfer/TagsOf/CountOf` |
| `src/Scada.Server/Services/RealtimeOutboundDispatcher.cs` | 每连接有界出站泵、按测点合并、发送超时断开慢客户端、出站指标 |
| `src/Scada.Server/Services/RealtimeSubscriptionJanitor.cs` | 空闲订阅回收、运行中无权限订阅清理、过期断线会话及停放索引回收 |
| `src/Scada.Server/Hubs/RealtimeHub.cs` | 连接绑定/迁移与权限清理、`Subscribe` 上限与幂等、`Resume/Ack/Heartbeat`、`session` 事件推送、旧客户端断线兼容清理 |
| `src/Scada.Server/Services/SignalRRealtimeBroadcaster.cs` | 为事件分配序号/版本并写入补发缓冲、停放连接继续记录补发事件、非阻塞交给出站泵、周期 `heartbeat` 事件、推送前无权限清理 |
| `src/Scada.Server/Services/SessionRegistry.cs` | 新增 `AbortConnection(connectionId)` 供慢客户端保护/旧连接接管主动断开 |
| `src/Scada.Server/Startup/ScadaSecurityServices.cs` | 注册 `RealtimeContinuityStore`、`RealtimeOutboundDispatcher` 单例与 `RealtimeSubscriptionJanitor` 托管服务 |
| `src/Scada.Core/Options/ScadaSettings.cs` / `ScadaSettingsValidation.cs` | 连续性配置项与范围校验 |

## 4. 前端实现位置（`web/src/realtime/hub.ts`）

- 稳定 `HUB_CLIENT_ID`（随机 UUID 去连字符）随 `/hubs/realtime?clientId=...` 传递，跨传输重连与 `HubConnection` 重建保持不变；`resetHub()`（登出/切换账号）重置连续性状态。
- 自定义自动重连策略 `nextReconnectDelay`：退避序列 `0/1/2/3/5/5/5/10/10/10/15` 秒，5 分钟窗口内持续重试，之后交回 `onclose` 的 5 秒兜底重试；浏览器 `online` 事件触发 `nudgeRealtimeReconnect` 立即重连。
- 重连恢复顺序：进入对齐态（实时增量按测点合并且不推进交付序号）→ 恢复订阅 → `Resume(最后交付序号, 已知版本, 当前期望订阅)` 补发断线期间事件（到达即按事件序号去重交付）→ `Snapshot` 对齐最新关键状态 → 回放对齐期间合并的增量 → 通知 `onHubReconnected`。补发截断/版本不一致/失败不阻断恢复，由快照兜底；服务端 `session` 清理/回收事件触发本地订阅重新同步。
- 事件归一化：兼容新消息（`timestamp/serverTimestamp/subscriptionVersion/sequence` + `sampleSequence`）与旧消息（`ts` + `sequence` 作为样本序号）；同测点同毫秒更新按更高事件序号接受，重复事件序号直接丢弃并计数。
- 心跳循环：周期调用 `Heartbeat()`、对未确认序号调用 `Ack()`；依据服务端心跳事件/响应计算 `healthy/delayed/lost`；超过 `heartbeatTimeoutMs` 主动断开重建；对旧服务端不支持的 `Heartbeat`/`Resume` 自动降级（不发送额外调用）。
- 数据过期识别：`tagDataFreshness(tagId, staleAfterMs = 15000)` 综合连接状态、本地接收年龄与按 `serverClockOffsetMs` 校正后的采样年龄返回 `state/stale/sampleAgeMs/receivedAt/...`；`hubDiagnostics()` 增加 `staleTagCount/staleAfterMs/heartbeatStatus/lastSequence/acknowledgedSequence/subscriptionVersion/lastReplayCount/replayTruncatedCount/sequenceGapCount/duplicateEventsDropped/staleEventsDropped` 等字段。
- `hubHeartbeat()` 返回心跳快照（状态、最近接收时间、间隔/超时、往返耗时、服务端时钟偏移、服务端序号/版本、已确认序号与收发计数）。

## 5. 新增配置（`Scada:Realtime*`）

| 配置键 | 默认值 | 说明 |
|---|---:|---|
| `RealtimeMaxSubscriptionsPerClient` | `5000` | 单客户端订阅总量上限 |
| `RealtimeClientRateLimitPerSecond` | `50` | 客户端请求令牌桶每秒补充令牌数 |
| `RealtimeClientRateLimitBurst` | `200` | 令牌桶突发容量（覆盖大批量重连快照/订阅请求） |
| `RealtimeEventBufferCapacity` | `4096` | 每逻辑会话补发环形缓冲事件条数上限 |
| `RealtimeResumeWindowMs` | `120000` | 断线后保留停放订阅与补发缓冲的恢复窗口 |
| `RealtimeSubscriptionIdleTimeoutMs` | `300000` | 长时间无活动订阅回收阈值 |
| `RealtimeSlowClientSendTimeoutMs` | `10000` | 慢客户端单次发送超时（超时断开并清空待发队列） |
| `RealtimeOutboundMaxPendingValues` | `4096` | 每连接待发合并值兜底上限（实际取与订阅上限的较大值） |
| `RealtimeOutboundBatchSize` | `256` | 单次出站消息最多携带的测点值条数 |
| `RealtimeSubscriptionSweepIntervalMs` | `5000` | 巡检周期（空闲回收/无权限清理/过期会话回收） |

`docs/configuration.md` 已由 `tools/config-doc/generate.py` 重新生成并校验一致。

## 6. 验收标准对照

| 验收标准 | 实现与自动化验证 |
|---|---|
| 网络中断 30 秒后自动恢复 | 自动重连策略在 30 秒内持续重试（`hub-continuity.spec.ts` 验证策略 0..11 次退避均有值、30 秒时仍返回 10000/15000ms、5 分钟后才交回兜底）；模拟 `reconnecting` 持续 30 秒后 `reconnected` 恢复并补发（`30 second network interruption...`）；心跳无响应时 4 秒内判 `lost` 并 5 秒兜底重连（`heartbeat reports healthy, delayed, lost...`） |
| 重连后可以补齐关键状态 | 断线期间服务端继续为停放会话记录事件；重连 `Resume` 按最后确认序号补发（`ReconnectWithinResumeWindowReplaysMissedEvents...` 验证 seq 2、3 补发与质量/时间戳；`hub-continuity.spec.ts` 验证补发后 Snapshot 水位对齐不重复交付）；缓冲淘汰/版本不一致时 `replayTruncated=true` 并由 `Snapshot` 补齐（`ReplayEvictionAndUnauthorizedCleanup...`、`replayMissed` 逻辑） |
| 事件不会因为重复订阅而重复发送 | 服务端 `Subscribe` 幂等：重复/重叠请求不新增订阅、不推进订阅版本、不重复发送 `session`；推送按连接订阅集合去重（`PushEventsCarrySequence...`、`SubscriptionLimit...`）；客户端共享连接引用计数 + 事件序号去重（`reconnect replays missed events...` 重复投递 seq 3 被丢弃且 `duplicateEventsDropped=1`；既有 `hub-recovery.spec.ts` 18 例全部通过） |
| 客户端能识别数据过期 | 客户端 `tagDataFreshness` 按采样时间戳/服务端时钟/连接状态判定：`heartbeat reports healthy, delayed, lost...` 验证连接与心跳正常但采样超过 15 秒时 `stale=true, state='stale', sampleAgeMs>15000`，新样本到达恢复 fresh；`hubDiagnostics().staleTagCount/staleAfterMs` 暴露统计；服务端 `RealtimeValueEvent.timestamp/serverTimestamp/quality` 提供判定依据 |
| 无权限标签不会在重连后继续推送 | `RealtimeContinuityTests`：`ReplayEvictionAndUnauthorizedCleanupNeverLeakDeniedTags` 验证断线期间撤销权限后重连搬运即清理 tag2、版本推进、`Resume` 不补发 tag2；`Janitor...` 验证运行中权限撤销后巡检清除订阅并推送 `unauthorized_cleanup`；前端 `server idle-reclaim and unauthorized-cleanup...` 验证收到事件后重新同步、tag4002 进入 `denied`、迟到推送不交付；既有 `hub-recovery.spec.ts` 权限撤销/拒绝用例回归通过 |
| 单个客户端订阅过多时会被限制 | `SubscriptionLimitCapsTotalPerClientAndAllowsNewSubscriptionsAfterRelease`：上限 3 时申请 5 个仅返回前 3 个、重复/超限申请不推进版本、`SubscribersOf(4/5)` 为空、释放 1 个后可补入 1 个且总数不超过 3 |
| 服务器不会因为单个慢客户端堆积大量消息 | `SlowClientBackpressureBoundsPendingValuesCoalescesAndAbortsWithoutBlockingOtherClients`：伪造慢连接 `SendAsync` 阻塞期间持续 20 轮×5 测点推送，待发测点数 ≤5（在途 2 + 待发 5，峰值 ≤7）、同测点合并 `CoalescedValues>0`、快客户端同刻照常收到推送；超时 150ms 后 `AbortConnection` 被调用、`Closed=true`、`PendingValues=0`、`SendTimeouts=1`；`RealtimeOutboundDispatcher` 队列上限同时受订阅上限与配置兜底约束，内存不随发送次数增长 |

补充验收：`HeartbeatReportsServerStateAndBroadcasterEmitsPeriodicHeartbeatEvents` 验证 `Heartbeat()` 返回序号/版本/心跳参数与广播器周期 `heartbeat` 事件；`LegacyClientsWithoutClientIdStillCleanSubscriptionsImmediatelyOnDisconnect` 验证旧客户端兼容路径；`PushEventsCarrySequenceQualityTimestampsAndSubscriptionVersionWithoutDuplicateOnResubscribe` 校验 JSON 字段 `sequence/tagId/value/quality/timestamp/serverTimestamp/subscriptionVersion` 齐全。

## 7. 验证记录

### 7.1 后端

```powershell
dotnet build src/Scada.Server/Scada.Server.csproj -c Release --no-restore
dotnet build tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Release --no-restore
dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Release --no-build --no-restore `
  --filter "FullyQualifiedName~RealtimeContinuityTests|FullyQualifiedName~RealtimeSubscriptionStoreTests"
```

结果：`RealtimeContinuityTests` 9/9 通过、`RealtimeSubscriptionStoreTests` 3/3 通过（合计 12/12，约 1 秒）。

### 7.2 前端

```powershell
cd web
npx vue-tsc --noEmit -p tsconfig.app.json
npx eslint src/realtime/hub.ts tests/hub-continuity.spec.ts
npx playwright test tests/hub-continuity.spec.ts
npx playwright test tests/hub-recovery.spec.ts tests/hub-reconnect-buffer.spec.ts tests/workspace-grid-hub-load.spec.ts tests/hub-continuity.spec.ts
```

结果：

- `vue-tsc --noEmit -p tsconfig.app.json`：通过（0 error）
- `eslint src/realtime/hub.ts tests/hub-continuity.spec.ts`：通过（0 error/0 warning）
- `hub-continuity.spec.ts`：4/4 通过
- 上述四个实时连接相关 Playwright 用例合计 34/34 通过（原有 `hub-recovery` 18、`hub-reconnect-buffer` 6、`workspace-grid-hub-load` 6 全部回归通过）

### 7.3 配置文档

```powershell
py -3 tools/config-doc/generate.py
py -3 tools/config-doc/generate.py --check
```

结果：`docs/configuration.md` 与 `ScadaSettings.cs` 新增配置项一致。

## 8. 边界与说明

- 补发缓冲按事件条数有界（默认 4096），高频点位在长时间断线后会触发淘汰（`replayTruncated=true`）；此时客户端以 `Snapshot` 补齐每个测点的最新值、质量与时间戳，不以补发中间历史替代关键状态对齐。
- 断线后的停放订阅只在恢复窗口（默认 120 秒）内保留；超时由巡检清除订阅索引与逻辑会话，客户端再次连接会按 `clientId` 建立新会话并重新订阅，权限仍按最新授权模型过滤。
- 慢客户端断开会主动触发其连接重建；若客户端带 `clientId`，重连时可恢复停放订阅并通过快照补齐最新状态。
- 心跳/确认请求不占用业务请求令牌桶，避免高负载时客户端无法续期/确认；`Subscribe/Unsubscribe/Snapshot/Resume` 共享每客户端令牌桶。
