# P1-9 报警模块完整状态机验收记录

> 对应评审项「六、实时数据、报警和控制 / P1-9 报警模块增加完整状态机」。
> 目标：统一报警生命周期状态，补齐确认信息、升级、抑制/搁置、维护自动屏蔽、洪水系统告警、合并/关联、声光策略与通知渠道状态；保证同一报警不重复产生未关闭记录、恢复后状态清晰、抑制期间不误发通知、解除后可查完整历史、通知失败可重试与死信处理。

## 1. 统一 9 态状态机

`AlarmStatus`（`Scada.Core.Models`）统一状态：

| 状态 | 含义 | 推导/进入条件 |
|---|---|---|
| `Normal` | 无活动报警（状态机静息态） | 无报警/规则恢复投运后下一次新建前 |
| `Active` | 活动未确认 | `EndTs=null, AckTs=null, Escalated=false` 且未暂挂/抑制 |
| `Acknowledged` | 活动已确认 | 活动且 `AckTs != null`，未暂挂/抑制 |
| `Shelved` | 暂挂中 | 活动且 `Shelved=true`（优先于抑制/确认显示） |
| `Suppressed` | 抑制中 | 活动且 `Suppressed=true`（来源 Condition/Flood/Manual/Maintenance） |
| `OutOfService` | 规则停用结束且未确认 | `EndTs != null, OutOfService=true, AckTs=null` |
| `Returned` | 报警恢复但未确认 | `EndTs != null, AckTs=null, OutOfService=false` |
| `Escalated` | 未确认已升级 | 活动未确认且 `Escalated=true`，未暂挂/抑制 |
| `Closed` | 恢复且已确认，归档关闭 | `EndTs != null, AckTs != null` |

状态转换由 `AlarmStateMachine.StatusOf(alarm)` 与 `AlarmStateMachine.DecideStatus(from, event, acknowledged, recovered)` 单一来源提供；`UnifiedTable` 机械生成 9 态 × 全部事件（含 `Raise/Recover/Ack/Shelve/Unshelve/ShelveExpire/Suppress/Unsuppress/Escalate/OutOfService/ReturnToService/Close` 及引擎事件）的显式转换行与稳定拒绝码（`alarm.already_active`、`alarm.already_acknowledged`、`alarm.escalation_blocked`、`alarm.not_close_ready`、`alarm.not_active` 等）。原有 ISA-18.2 四态字段 `state`（`Unack/Acked/RtnUnack/Normal`）保持兼容，新增 `status` 输出统一状态；`/api/state-machines/alarm` 与 `/api/alarms/summary`（`stateMachine.unifiedStates/unifiedTable`、`statusCounts`）同源暴露。

## 2. 能力落地

| 能力 | 实现 |
|---|---|
| 报警确认人/确认时间/处理说明 | `AlarmEvent.AckUser/AckTs/AckNote`；`AlarmService.AckAsync` 首次确认写入三者并追加 `AlarmActivity(ack)` 与 `OperationLog`；重复确认只追加备注不改首次确认信息；严重报警确认仍要求填写处理说明（端点既有约束） |
| 报警升级 | `AlarmEvent.Escalated/EscalatedTs/EscalationCount`；`POST /api/alarms/{id}/escalate` 人工升级；`AlarmNotificationDispatcher.ScanEscalationsAsync` 在升级通知实际入队后置位 `Escalated` 并累加次数（重复扫描不重复发送/不重复累加）；已确认/暂挂/抑制/恢复报警拒绝升级 |
| 报警抑制 | `AlarmService.SuppressAsync/UnsuppressAsync` 与 `POST /api/alarms/{id}/suppress|unsuppress`：原因必填、可限时（到期由引擎自动解除）、记录 `SuppressSource=Manual/SuppressedBy/SuppressedTs/SuppressUntilTs`、活动时间线、操作审计与 `suppress/unsuppress` 发件箱事件；条件抑制、洪水抑制、维护抑制与人工抑制来源可区分，人工抑制优先级最高 |
| 报警搁置 | 既有规则级暂挂 `AlarmShelfService`（限时、原因、到期自动解除）继续生效，统一状态投影为 `Shelved`，暂挂期间不声光/不外发 |
| 设备维护期间自动屏蔽 | `AlarmEngine.RefreshMaintenanceAsync` 读取配置库进行中/挂起维护工单（`InProgress/OnHold`）及资产 `Maintenance` 状态；新报警创建即标记 `Suppressed(Maintenance)` 原因含工单号，已有活动报警由巡检补标记；工单完成/取消后自动解除并恢复条件抑制/发声；维护抑制期间不声光/不外发 |
| 报警洪水检测与系统级告警 | 既有 `AlarmFloodGuard` 区域阈值/滞回/首出/低等级自动抑制保留；`AlarmEngine.EnsureFloodSystemAlarmAsync` 在进入洪水时创建无测点/无设备的 `Critical + Diagnostic` 系统报警（`FloodAreaId` 标识区域，同一区域未恢复去重），写发件箱并推送 `system` 事件；洪水退出或引擎重启自动 `recover` 关闭并推送 `system-recover` |
| 报警合并 | `AlarmEvent.MergedCount`；同一规则重复触发（主备接管/边沿重放/重复 Raise）复用既有未关闭事件并累加合并次数、写 `merge` 活动，不新建未关闭记录；`AlarmSink.RaiseDeviceOfflineAsync` 同一设备离线区间重复触发同样合并到既有记录 |
| 报警关联 | `AlarmIncidentService.GetRelatedAsync` 与 `GET /api/alarms/{id}/related?windowMinutes=` 按设备与时间窗返回关联报警组（`correlationGroup`、`rootEventId`、`related[]`、`rootCause`、`mergedCount`）；`AlarmIncidentEvent` 增加统一状态 `status`、升级、合并次数、确认信息；首出/首因 `FirstOut/FirstUp` 继续用于根因定位 |
| 报警恢复 | 旧四态转换保持（未确认恢复进入 `Returned` 等价 `RtnUnack`，已确认恢复进入 `Closed` 等价 `Normal`）；停用结束置 `OutOfService`；恢复后可通过 `/api/alarms?from&to` 与 `/api/alarms/{id}/timeline` 查询完整历史、确认信息、活动与通知记录 |
| 声光报警策略 | `AlarmStates.Annunciated` 与 `AnnunciatorLogic.IsAnnunciable` 统一排除 `Shelved/Suppressed/OutOfService/Chattering/Simulated` 及已恢复/已确认状态；`AlarmEndpoints.View` 输出 `annunciated`；前端 `alarmAudio`/`useAlarmSession` 将系统级洪水告警按 `raise` 发声并排除停用报警 |
| 通知渠道状态与重试/死信 | 既有 `AlarmNotificationDispatcher` 持久化发件箱退避重试、最终失败 `Failed`（死信）、人工重试 `/api/notification-outbox/retry`、死信知悉 `/acknowledge`、健康告警保留；新增 `GET /api/notification-outbox/summary`（待发/重试中/24h 发送/最终失败/死信/知悉/转交/重试策略）与 `GET /api/notification-channels/status`（按通道统计 pending/retrying/sent24h/failed24h/deadLetter/reassigned、最近成功/失败/错误、路由数，状态 `healthy/retrying/degraded/dead-letter/disabled`） |

## 3. 数据模型与迁移

- `Scada.Core/Entities/AlarmEvent.cs` 新增列：`AckNote, SuppressSource, SuppressedBy, SuppressedTs, SuppressUntilTs, Escalated, EscalatedTs, EscalationCount, OutOfService, MergedCount, FloodAreaId, CorrelationId`。
- `AlarmEventConfiguration` 声明长度上限（`AckNote` 1000、`SuppressReason` 200、`SuppressSource` 30、`SuppressedBy`/`CorrelationId` 100）。
- 迁移 `src/Scada.Data/Migrations/Runtime/20261225170655_AddAlarmUnifiedState.cs`（Designer + ModelSnapshot 同步）；`tools/migration-baseline/manifest.json`、`compatibility.json` 与 `docs/quality/migration-baseline.md` 已更新，`manifest.py --check` 通过。

## 4. 接口清单新增

| 方法与路径 | 权限 | 说明 |
|---|---|---|
| `POST /api/alarms/{id}/suppress` | `AckAlarm` + 控制会话 | 人工抑制，请求 `{ reason, minutes? }`，返回 `{ success, alarm }` |
| `POST /api/alarms/{id}/unsuppress` | `AckAlarm` + 控制会话 | 解除抑制，请求 `{ note? }` |
| `POST /api/alarms/{id}/escalate` | `AckAlarm` + 控制会话 | 人工升级，请求 `{ note? }` |
| `GET /api/alarms/{id}/related` | `View` | 同设备时间窗关联报警组与根因候选 |
| `GET /api/notification-outbox/summary` | `Configure` | 发件箱重试/死信/转交汇总与策略参数 |
| `GET /api/notification-channels/status` | `Configure` | 通知渠道（邮件/短信/Webhook 含企业微信机器人）运行状态与死信/重试计数 |

既有 `/api/alarms`、`/page`、`/summary`、`/{id}/ack`、`/{id}/timeline` 的响应兼容扩展 `status/ackNote/escalated/escalationCount/suppressSource/outOfService/mergedCount/annunciated` 等字段；`/api/alarms/page?state=` 支持 `escalated/outOfService/returned/closed` 筛选。OpenAPI 契约已通过 `npm run api:types:update` 重新生成（505/915 响应覆盖，新增端点声明 `Produces<T>`）。

## 5. 验收标准对照

| 验收标准 | 实现与自动化验证 |
|---|---|
| 同一报警不会重复产生多条未关闭记录 | `AlarmEngine` 已存在活动事件复用并新增 `MergedCount/merge` 活动；`AlarmSink` 同设备离线区间重复触发复用并累加合并次数；`DuplicateDeviceOfflineRaiseMergesIntoOneOpenRecordAndRecoveryClosesIt` 验证三次触发只有一条未关闭记录、`MergedCount=2`、恢复后再次离线才新建第二条；`UnifiedStateMachineDefinesNineStatesAndCompleteTransitions` 验证活动状态 `Raise` 被拒绝并返回 `alarm.already_active` |
| 报警恢复后状态清晰 | 统一状态投影：活动已确认恢复→`Closed`、活动未确认恢复→`Returned`、暂挂恢复按确认状态进入 `Closed/Returned`、停用结束→`OutOfService`（确认后 `Closed`）；`AlarmServiceSuppressUnsuppressEscalateAckAndHistoryKeepOperatorTimeAndNote` 验证恢复后统一状态与历史状态过滤；`AlarmFlood...` 验证系统级洪水告警关闭后进入 `Returned` 并写恢复事件 |
| 抑制期间不会误发通知 | `AlarmEventOutboxWriter`/`AlarmNotificationDispatcher.EnqueueMatchingCoreAsync` 仅在 `AlarmStates.Annunciated` 为真时入队 raise/recover 通知；`AlarmStates.Annunciated` 与 `AnnunciatorLogic.IsAnnunciable` 排除 `Shelved/Suppressed/OutOfService/Chattering/Simulated`；人工抑制写入 `Suppressed` 后 `annunciated=false`（API 测试）；维护自动屏蔽测试验证期间 `Suppressed=true/Annunciated=false`；洪水抑制沿用既有测试 `Flood_MarksFirstOut_SupressesLowLevel...` 且无通知入队 |
| 报警解除后可以查询完整历史 | `AlarmServiceSuppressUnsuppressEscalateAckAndHistoryKeepOperatorTimeAndNote` 验证恢复后 `QueryAsync(State=Closed)` 返回事件及 `AckUser/AckNote`，`TimelineAsync` 按序包含 `suppress/unsuppress/escalate/ack` 且每条人工操作均有用户与时间；`AlarmLifecycleEndpointsPersistSuppressEscalateAckAndExposeUnifiedHistory` 通过 REST 验证 `GET /api/alarms?from&to`、`GET /api/alarms/{id}/timeline` 完整可查 |
| 任何人工确认都记录用户和时间 | `AlarmService.AckAsync` 首次确认写 `AckUser/AckTs/AckNote` + `AlarmActivity(ack, User, Ts)` + `OperationLog(AlarmEvent)`；`AlarmCompleteStateMachineTests` 与 `AlarmCompleteApiTests` 验证确认人/时间/说明；既有 `AlarmManagementApiTests` 确认/时间线/审计用例回归通过 |
| 报警洪水会触发系统级告警 | `FloodRaisesSystemLevelAlarmAndClosesItWhenFloodEnds`：阈值触发后生成唯一 `TagId=null/DeviceId=null/RuleId=null/FloodAreaId=1/Category=Diagnostic/Level=Critical` 系统报警，含“报警洪水”消息、`raise` 发件箱/活动与 `system` 推送；`CloseFloodSystemAlarmAsync` 关闭后写入 `EndTs/EndReason/恢复活动/发件箱/ system-recover` |
| 通知失败后具备重试和死信处理 | 既有 `AlarmNotificationDispatcher` 指数退避重试（`NotificationRetryBaseSec/MaxSec/MaxAttempts`）、租约续发、跨班转交、最终 `Failed` 死信、`POST /api/notification-outbox/retry` 重试死信、`POST /acknowledge` 知悉并停止健康告警；新增 `NotificationChannelStatusAndOutboxSummaryExposeRetryAndDeadLetterState` 验证渠道 `dead-letter/disabled` 状态、死信计数、最近错误与发件箱汇总重试策略参数 |

## 6. 验证记录

### 6.1 后端（Engine）

```powershell
dotnet test tests/Scada.Engine.Tests/Scada.Engine.Tests.csproj -c Release --filter "FullyQualifiedName~AlarmCompleteStateMachineTests"
```

结果：`AlarmCompleteStateMachineTests` 6/6 通过（统一 9 态转换、确认/抑制/升级/历史、设备离线合并、维护自动屏蔽与释放、洪水系统级告警与关闭、升级通知置位与幂等）。

既有报警回归（`AlarmFloodTests/AlarmResilienceTests/AlarmSinkTests/AnnunciatorLogicTests` 等）通过；`AlarmResilienceTests` 中一处“规则报警条数”断言已更新为排除新增的系统级洪水告警（`FloodAreaId == null`）。

> 说明：当前工作树存在并行会话在途修改的 `AccessModelProvider`（无版本源 loader 的 fail-closed 行为），导致 `NotificationDeliveryLifecycleTests` 与 `AlarmManagementTests.Dispatcher...` 等使用无版本源 loader 的既有通知路由用例出现空投递；本次新增的通知升级置位测试使用稳定版本源，6/6 通过。该问题不属于 P1-9 改动文件。

### 6.2 后端（Server API / 迁移）

```powershell
dotnet build src/Scada.Server/Scada.Server.csproj -c Release --no-restore
dotnet build tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Release --no-restore
dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Release --no-build --no-restore `
  --filter "FullyQualifiedName~AlarmCompleteApiTests|FullyQualifiedName~AlarmManagementApiTests|FullyQualifiedName~AlarmFloodApiTests|FullyQualifiedName~StateMachineAcceptanceTests"
py -3 tools/migration-baseline/manifest.py --check
```

结果：上述 Server 报警/状态机/新增 API 用例 28/28 通过；迁移清单/文档/兼容矩阵一致性检查通过（Runtime 33 条，末迁移 `20261225170655_AddAlarmUnifiedState`）。

### 6.3 前端与契约

```powershell
cd web
npm run api:types:update        # 生成契约并满足响应覆盖 505/915
npx vue-tsc --noEmit -p tsconfig.app.json
npx eslint src/types.ts src/composables/useAlarmSession.ts src/alarmAudio.ts src/realtime/hub.ts
npm run api:types:check
```

结果：契约更新成功（新增 `Produces<T>` 声明后覆盖 505/915）；前端类型检查与改动文件 ESLint 通过；`api:types:check` 契约一致。

## 7. 边界与说明

- 旧客户端仍读取 `state`（`Unack/Acked/RtnUnack/Normal`）与既有字段；新客户端使用 `status` 读取统一 9 态，不破坏既有页面/接口。
- 统一状态机同时保留旧 `AlarmStateMachine.Table/Decide` 兼容决策表与新增 `UnifiedTable/DecideStatus`；状态推导以实体字段为单一来源，避免重复维护。
- 维护自动屏蔽读取配置库工单/资产状态（1 秒节流），工单状态变化后最迟约 1 秒生效；人工抑制可带分钟数到期自动解除，未设置到期时间需人工解除或随报警恢复结束。
- 洪水系统级告警不参与规则报警计数；既有按规则/测点统计的报表与 KPI 通过 `FloodAreaId == null`/`RuleId != null` 区分。
