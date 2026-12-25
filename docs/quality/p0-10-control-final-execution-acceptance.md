# P0-10 控制操作最终执行校验验收记录

> 对应评审项「六、实时数据、报警和控制 / P0-10 控制操作增加最终执行校验」。
> 目标：权限与条件不能只在 HTTP 入口判断；命令在真正下发到现场前（本机队列出队、网关授权）必须重新核对用户、权限、设备在线与状态、控制模式、急停、联锁、期限、幂等、目标值和设备占用，并给出稳定结果码与三阶段审计。

## 1. 统一命令模型 `ControlCommand`

运行库新增 `ControlCommand` 表（实体 `Scada.Core.Entities.ControlCommand`），由 `ControlCommandStore` 统一推进：

| 字段 | 含义 |
|---|---|
| `Id` | `CommandId`，一次命令的唯一编号，与 HTTP `requestId/commandId`、本机账本、网关命令共用 |
| `IdempotencyKey` / `IdempotencyScope` | 幂等键与操作者范围（`user:{id}` 或 `service:{name}`），唯一索引保证同键只占位一次 |
| `UserId` / `UserName` | 请求操作者；服务/脚本账号可无 `UserId`，仍保留来源名 |
| `DeviceId` / `TagId` | 目标设备和测点（以请求时为准，执行前重新确认测点仍属于该设备） |
| `PayloadType` / `RequestedValue` / `RequestedText` | 数值或文本载荷 |
| `RequestedAt` / `ExpireAt` | 请求时间与命令失效时间；未显式指定时默认 300 秒，可在请求中用 `expireAt`/`expiresInMs` 指定（上限 1 小时） |
| `ExpectedDeviceState` | 请求时或客户端指定的期望现场状态（`设备状态|控制模式`） |
| `InterlockSnapshot` | 请求时联锁/许可表达式、引用测点值、质量、时间、仿真标识与满足性 JSON 快照 |
| `Status` | `Pending / Executing / Completed / Failed / Rejected / Expired / Unknown` |
| `ExecutedAt` / `CompletedAt` | 真正开始下发时间与终态时间 |
| `ResultCode` / `ResultMessage` | 稳定结果码与说明；成功时为空（回执 `Outcome=Confirmed`） |
| `ResultJson` | 首次完整回执，供同幂等键重放，不重新下发 |
| `CorrelationId` | 贯穿 REST/审计/网关/追踪的关联号 |
| `ExecutionSlot` | 执行槽位（设备编号），唯一索引使同一设备同一时刻最多一条 `Executing` 命令 |

请求侧扩展（`POST /api/commands`）：`idempotencyKey`、`expireAt`、`expiresInMs`、`expectedDeviceState`；响应扩展 `resultCode`、`executedAt`、`status`、`idempotentReplay`。`GET /api/commands/{id}` 与 `GET /api/commands/trace/{correlationId}` 可查询仅落到统一账本的最终校验拒绝命令（`source=Control`）。

## 2. 最终执行校验与结果码

`Scada.Engine.Control.ControlExecutionGuard` 是唯一最终校验实现，读取最新配置库、运行库与实时缓存/采集状态（不以入口缓存为准）：

| 校验条件 | 拒绝结果码 |
|---|---|
| 节点非主机 | `control.standby` |
| 用户不存在 / 已停用 | `control.user_invalid` / `control.user_disabled` |
| 用户已无该设备区域控制权限（直接查库，不走授权缓存） | `control.permission_revoked` |
| 测点删除 / 非物理 / 不可写 / 设备变化 | `control.tag_not_found` / `control.tag_not_physical` / `control.tag_not_writable` / `control.device_state_changed` |
| 设备不存在或已停用 | `control.device_unavailable` |
| 设备离线（显式离线，或采集器报告了其他设备但缺失目标状态） | `control.device_offline` |
| 设备统一状态不允许控制（`Disabled/Faulted` 等） | `control.device_state_blocked` |
| 设备进入就地控制 | `control.device_local` |
| 主动急停挂牌 / 急停测点为动作状态 | `control.emergency_stop` |
| 急停测点无有效值或数据质量异常 | `control.emergency_stop_unknown` |
| 联锁/许可表达式不满足 | `control.interlock_unmet` |
| 参考值不可用/过期/仿真不可判定 | `control.reference_unavailable` |
| 显式/捕获的期望设备状态发生变化 | `control.device_state_changed` |
| 命令超过 `ExpireAt` | `control.command_expired` |
| 目标值类型/量程无效、限幅或变化率不满足 | `control.value_invalid` / `control.limit_exceeded` / `control.rate_exceeded` |
| 禁止操作牌 / 非挂牌人检修中 | `control.lockout_no_operate` / `control.lockout_maintenance` |
| 设备被另一执行中命令、点动租约占用 | `control.device_busy` |
| 同编号/幂等键执行中、已完成或载荷不一致 | `control.command.in_progress` / `control.command.already_terminal` / `control.command.payload_conflict` |
| 校验依赖不可用（fail-closed） | `control.validation_unavailable` |
| 执行审计无法持久化 | `control.audit_unavailable` |

急停支持两种现场约定：有效的 `ControlLockoutKind.EmergencyStop` 挂牌，或同一设备上名称/描述含 `急停`、`Emergency Stop`、`E-stop`、`Estop` 的测点（通过既有条件校验确认质量与新鲜度，非 0 视为动作）。仿真设备与真实设备走同一函数，仅按设备 `SimulationEnabled` 决定仿真条件值是否可参与判断。

## 3. 执行链路防线

1. **HTTP 入口**：原有授权策略与 `ControlCommandService.CheckAsync` 保留，负责快速拒绝确认/双人复核/限幅等入口问题；同时由 `ControlCommandStore.BeginAsync` 占位，先按 `(scope, 幂等键)` 判断重放/冲突。
2. **服务层最终校验**：写入意图审计后、调用 `ICollectorControl` 前，`ControlExecutionGuard.ValidateForExecutionAsync` 再核对全部现场条件；失败标记 `Rejected/Expired` 并写明确结果码，不进入下发。
3. **本机持久账本**：`LocalCommandLedger` 在占位后立即调用守卫；通过 `CollectorCommandContext` 携带 `ExpireAt/IdempotencyKey/ExpectedDeviceState/InterlockSnapshot/FinalValidation` 进入 `CollectorEngine`。
4. **DeviceWorker 出队前**：命令从有界队列取出后再次检查取消、显式过期、设备在线，并执行 `FinalValidation` 回调；失败返回 `NotSent` 与结果码，绝不写入设备。回读/写入结果再回到账本与统一模型。
5. **网关路径**：`GatewayCenterService.CommandOffersAsync` 预留命令前与 `AuthorizeCommandAsync` 生成执行令牌前均调用同一守卫；模式、挂牌、急停、联锁、权限或在线状态变化时，未授权命令收口为 `NotSent` 且记录 `control.*` 结果码（已发令牌的重复授权仍按 `Unknown` 收口，不自动重发）。
6. **旧命令不排队补发**：离线时入口/最终校验直接拒绝；已在队内的命令在出队前因离线或过期返回 `NotSent`，不会在设备恢复后自动执行。

## 4. 幂等与并发

- HTTP 统一幂等中间件保留按 `Idempotency-Key` 的第一响应重放；服务层 `ControlCommandStore` 的唯一索引 `(IdempotencyScope, IdempotencyKey)` 再保证绕过 HTTP 的直接调用/并发多实例同键只占位一次。
- `ControlCommand.ExecutionSlot` 唯一索引保证同一设备同一时刻只有一个执行槽；`LocalCommandLedger` 与 `GatewayCommands` 也分别对 `(UserId, IdempotencyKey)` 建唯一索引。
- 同命令号/同幂等键同内容返回首次结果（`IdempotentReplay=true`），不再次调用采集器；同键不同内容返回 `control.command.payload_conflict`；执行中返回 `control.command.in_progress` / `Unknown`。
- 结果未知（超时、进程中断）由既有账本清理与 `ControlCommandStore.ReconcileStaleAsync` 收口为 `Unknown`，不自动重发。

## 5. 审计三阶段

`ControlAuditPhases` 新增 `Execution`（`operation_logs.event_phase` 与 `(CommandId, EventPhase)` 幂等键不变）：

- `Intent`：请求/控制意图，记录操作者、载荷、幂等键、期限、期望状态与联锁快照；
- `Execution`：最终校验通过、占据执行槽后、设备写入前持久化（审计不可写则拒绝下发）；
- `Result`：写入/拒绝/超时/未知结果与 `resultCode`、回读、反馈、关联号。

`ControlAuditService` 的本地补偿队列、异常退出补 `Unknown` 与幂等补写继续覆盖三阶段；`ControlAuditOutbox` 排序更新为 `ApprovalRequest → Intent → Execution → Result`。

## 6. 数据模型与迁移

- 运行库迁移 `src/Scada.Data/Migrations/Runtime/20261225175516_AddControlCommandFinalValidation.cs`：新增 `ControlCommand` 表；为 `LocalControlCommand` 增加 `IdempotencyKey/ExpireAt/ExpectedDeviceState/InterlockSnapshot/ExecutedAt/ResultCode`；为 `GatewayCommand` 增加 `IdempotencyKey/RequestedAt/ExpectedDeviceState/InterlockSnapshot/ExecutedAt/ResultCode`；建立幂等键唯一索引与执行槽唯一索引。
- `RuntimeDbContext` 内联配置 `ControlCommand`（不新增 `IEntityTypeConfiguration` 类，保持配置发现计数门禁不变）；`RuntimeCleanupCatalog` 登记为 `Retain`（命令留痕供重放与审计）。
- `tools/migration-baseline/manifest.json`、`compatibility.json` 与 `docs/quality/migration-baseline.md` 已更新（Runtime 34 条，末迁移 `20261225175516_AddControlCommandFinalValidation`）。
- OpenAPI/前端契约已用 `npm run api:types:update` 重建（59 个契约文件，响应覆盖 506/916）。

## 7. 验收标准对照

| 验收标准 | 实现与自动化验证 |
|---|---|
| 重复提交相同幂等键只执行一次 | `ControlFinalExecutionGuardTests.DuplicateIdempotencyKeyAcrossDifferentCommandIdsExecutesOnceAndConflictsOnDifferentPayload`（不同 `CommandId` 同键只写一次、回放原 `CommandId`、不同载荷 `payload_conflict`）；既有 `UnifiedIdempotencyTests` 100 路并发同键与 `CommandTrackingTests` 同编号并发回归通过 |
| 设备离线时命令不会继续排队执行 | `ControlFinalExecutionGuardTests.OfflineCommandIsRejectedAtExecutionAndNeverQueuedForLater`（在线状态显式离线拒绝、恢复后写入数仍 0、无 Pending 遗留）；`CollectorCommandTests.ExplicitCommandExpiryIsCheckedWhenDequeuedEvenIfEnqueueSawOnline` / `FinalValidationCallbackRunsAtExecutionAndDeniedCommandNeverWrites` 验证出队前拒绝；既有 `CommandThatExpiresInQueue_IsNotWrittenLater` 通过 |
| 权限被撤销后旧命令不能执行 | `ControlFinalExecutionGuardTests.FinalCheckRejectsDisabledUserAndRevokedPermission` 在真正写入回调前停用用户/删除区域授权，分别返回 `control.user_disabled` / `control.permission_revoked` 且零写入；既有网关 `AReservedCommandCannotExecuteAfterItsConditionsChange` 回归通过 |
| 设备模式改变后旧命令自动失效 | `ControlFinalExecutionGuardTests.FinalCheckRejectsModeChangeInterlockValueChangeAndBusyDeviceWithDistinctCodes`（执行前切换 Local → `control.device_local`）；`GatewayCenterTests.GatewayAuthorizationRechecksModeLockoutAndInterlockAfterReservation` 验证网关授权前同样拒绝；`SimulationAndRealDevicesUseTheSameFinalGuard` 证明仿真/真实返回同一码 |
| 控制失败有明确结果码 | `ControlResultCodes` 统一码表（见 §2），API `errorCode/resultCode`、命令追踪 `resultCode`、本机/网关账本 `ResultCode` 与审计详情同步记录；`ExpiredEmergencyStopAndDeviceStateBlockedProduceExplicitResultCodes` 覆盖过期/急停/故障状态；`ControlFinalExecutionGuardTests` 覆盖限幅变化、联锁不满足、设备占用、载荷冲突 |
| 控制审计记录请求、执行和结果 | `SimulationAndRealDevicesUseTheSameFinalGuardAndAuditRequestExecutionResult` 断言 OperationLogs 中存在 `Intent/Execution/Result` 三阶段；`ControlAuditRecoveryTests` 验证运行库不可写时三阶段进入补偿队列、恢复后幂等补写恰好一次，设备不因补偿重发 |
| 仿真模式和真实模式行为一致 | `SimulationAndRealDevicesUseTheSameFinalGuardAndAuditRequestExecutionResult` 对同一设备分别切换 `SimulationEnabled=false/true`，均在真正写入前因就地模式返回 `control.device_local` 且零写入；守卫本身不按仿真/真实分支，仅条件引用按 `SimulationEnabled` 判断仿真值可用性 |
| 网络重试不会导致重复动作 | 统一 `ControlCommandStore` 幂等索引 + `LocalCommandLedger`/`GatewayCommands` 既有命令号幂等 + `ExecutionSlot` 单飞；`UnifiedIdempotencyTests`（100 并发同键/请求体别名）、`CommandTrackingTests`（本机文本/数值重启重放与崩溃 Unknown 不重发）、`GatewayCommandTrackingTests`（网关命令与回执幂等）回归通过 |

## 8. 验证记录

```powershell
# 后端构建与迁移模型一致性
dotnet build src/Scada.Server/Scada.Server.csproj -c Release --no-restore
dotnet build tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Release --no-restore
dotnet ef migrations has-pending-model-changes --project src/Scada.Data --startup-project src/Scada.Data --context RuntimeDbContext --configuration Release --no-build
py -3 tools/migration-baseline/manifest.py --check
py -3 tools/config-doc/generate.py --check

# 新增与关键回归
dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Release --no-build --no-restore `
  --filter "FullyQualifiedName~ControlFinalExecutionGuardTests|FullyQualifiedName~GatewayAuthorizationRechecksModeLockoutAndInterlockAfterReservation|FullyQualifiedName~CommandTrackingTests"
dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Release --no-build --no-restore `
  --filter "FullyQualifiedName~ControlTests|FullyQualifiedName~ControlConditionValidationTests|FullyQualifiedName~ControlConfirmationTests|FullyQualifiedName~ControlExecutionTimelineTests|FullyQualifiedName~ControlLockoutCommandDualEntryTests|FullyQualifiedName~ControlOpsTests|FullyQualifiedName~CommandTrackingTests|FullyQualifiedName~StateMachineAcceptanceTests|FullyQualifiedName~LocalCommandLedgerTests|FullyQualifiedName~GatewayCommandTests|FullyQualifiedName~GatewayCommandTrackingTests|FullyQualifiedName~GatewayAcquisitionPathTests|FullyQualifiedName~UnifiedIdempotencyTests|FullyQualifiedName~ControlFinalExecutionGuardTests|FullyQualifiedName~GatewayAuthorizationRechecksModeLockoutAndInterlockAfterReservation|FullyQualifiedName~ClientControlPolicyTests"
dotnet test tests/Scada.Engine.Tests/Scada.Engine.Tests.csproj -c Release --no-build --no-restore `
  --filter "FullyQualifiedName~Momentary|FullyQualifiedName~ControlAuditRecoveryTests|FullyQualifiedName~ControlFeedbackTimeoutTests|FullyQualifiedName~ControlSimulationWriteTests|FullyQualifiedName~ControlQualityCheckTests"
dotnet test tests/Scada.Collector.Tests/Scada.Collector.Tests.csproj -c Release --no-build --no-restore `
  --filter "FullyQualifiedName~FinalValidationCallbackRunsAtExecutionAndDeniedCommandNeverWrites|FullyQualifiedName~ExplicitCommandExpiryIsCheckedWhenDequeuedEvenIfEnqueueSawOnline"
dotnet test tests/Scada.Data.Tests/Scada.Data.Tests.csproj -c Release --no-build --no-restore `
  --filter "FullyQualifiedName~ModelConfigurationTests|FullyQualifiedName~RuntimeCleanupCatalogTests"

# 前端契约
cd web
npm run api:types:update
npm run api:types:check
npx vue-tsc --noEmit -p tsconfig.app.json
```

结果：

- 控制最终校验/网关授权/命令追踪新增与关键回归：11/11 通过；
- Server 控制/命令/网关/幂等/状态机回归：72/72 通过；
- Engine Momentary/控制审计/控制反馈/仿真/质量回归：69/69 通过；
- Collector 最终回调与显式过期出队用例：2/2 通过；
- Data 模型配置计数与运行表清理目录门禁：6/6 通过；
- `RuntimeDbContext` 无待迁移模型变更；迁移清单/文档/兼容矩阵一致性检查通过（Runtime 34 条）；
- 契约更新 59 个文件，响应覆盖 506/916；`api:types:check` 与 `vue-tsc` 均通过。

## 9. 边界与说明

- 点动释放（失电优先）继续跳过用户/权限/模式/急停/联锁与最终校验，以便现场失电安全释放；点动按下仍走完整检查与最终校验，且其自身租约（`MomentaryLeases.Id == 命令号`）不会被误判为“设备占用”。
- 声光输出按既有安全通道策略跳过互锁/限幅/确认，但仍受就绪、证书/输出许可、设备模式/急停与审计约束；本次未改变其既有语义。
- 网关已签发执行令牌后发生的现场变化无法再阻止设备侧已开始的执行；服务器在授权前已执行最终校验，回执结果与 `control.*` 结果码仍完整落账，并坚持不自动重发。
