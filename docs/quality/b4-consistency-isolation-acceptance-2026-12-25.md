# B4 阶段实施与验收记录（2026-12-25）

> 对应 `docs/quality/landing-plan-2026-12-25.md` 第 5 阶段（P0-7 跨库一致性、P0-8 后台服务故障隔离）。
> 只写已实际执行并取得三层证据的结果；长稳三档与真机 SAT 仍属 B5/B6。

## 1. 任务与结果总览

| 任务 | 状态 | 结果 |
|---|---|---|
| B4-T1 WorkerHealthRegistry | 完成 | 59 个既有托管服务自动按核心安全/核心数据/非核心分级登记；失败计数、重试上限、熔断冷却、队列深度、最后成功时间、安全停止、readiness 降级；`/api/workers/health` 只读诊断 |
| B4-T2 统一 CorrelationId 与幂等键 | 已有基础并复用 | `CorrelationMiddleware` + `CorrelationContext` 贯通请求；一致性修复审计以 `CommandId + EventPhase` 唯一索引 + `CorrelationId` 幂等 |
| B4-T3 一致性状态与对账修复 | 完成 | `ConsistencyChecks` 表 + 迁移 `20261225145004_AddConsistencyChecks`；3 类只读检查、后台周期对账、只读检查 API、授权修复 API、审计留痕且幂等 |
| B4-T4 故障注入演练 | 完成（自动化范围） | 6 个新用例覆盖 Worker 隔离、队列满告警、readiness 503/恢复、审计发件箱积压补投、网关序号缺口、孤立控制命令修复与幂等；耐力回归另行执行 |

## 2. 代码审查证据（file:line）

| 位置 | 审查结论 |
|---|---|
| `src/Scada.Server/Services/WorkerHealthRegistry.cs:1-190` | 三级 `WorkerTier`、四种状态、`RetryLimit` 熔断与 30s 半开冷却、安全停止回调只触发一次、`RunTickAsync` 监督包装、`IHealthContributor` 告警；`IsCoreReady` 仅受核心安全/核心数据熔断影响 |
| `src/Scada.Server/Services/WorkerCatalog.cs`（同文件 `:169-186`） | 既有核心/非核心服务分级表；新增未登记 Worker 默认非核心，避免误触发摘流 |
| `src/Scada.Server/Program.cs:131-133` | 启动时从 `IHostedService` 集合自动登记全部托管服务，不改动 59 处既有注册 |
| `src/Scada.Server/Endpoints/HealthEndpoints.cs:28-53` | 匿名 `/ready`、`/api/ready` 在核心熔断时 503；`/api/workers/health` 只读诊断按现有健康鉴权策略 |
| `src/Scada.Server/Startup/ScadaResilience.cs:207-213,278-283` | `/ready` 纳入限流与遥测豁免，避免探针自身被 429 或产生噪声 span |
| `src/Scada.Core/Entities/ConsistencyCheckRecord.cs`、`src/Scada.Data/RuntimeDbContext.cs:79,207-219`、`RuntimeCleanupCatalog.cs:82` | 每 `(CheckKind, Scope)` 唯一索引，重复对账与修复不产生重复行；登记为 Retain |
| `src/Scada.Server/Services/ConsistencyService.cs:1-200` | 三类检查：`AuditOutboxStale`（Config→Runtime 发件箱超时积压）、`GatewayInboxSequenceGap`（网关 Outbox 序号连续性）、`ControlCommandOrphan`（超时 Pending 控制命令）；修复幂等并写 `OperationLog`（`CommandId + EventPhase` 唯一索引）；网关缺口不补造数据 |
| `src/Scada.Server/Services/ConsistencyReconciliationWorker.cs:1-65` | 60 秒只读对账，由 `WorkerHealthRegistry.RunTickAsync` 监督，状态变化才写库 |
| `src/Scada.Server/Endpoints/ConsistencyEndpoints.cs:1-38`、`EndpointRegistration.cs:111` | `GET /api/consistency/checks` 只读、`POST /api/consistency/repair` 需 `GlobalSystem` 权限并写审计 |
| `docs/architecture.md:97-98` | 补充跨库一致性对账与故障隔离约定 |

## 3. 独立 probe 回放（`tests/Scada.Server.Tests/ConsistencyAndWorkerIsolationTests.cs`）

| 场景 | 用例 | 观测结果 |
|---|---|---|
| AI/报表卡死不影响采集控制 | `NonCoreFailureDoesNotDegradeReadinessButCoreFailureDoesAndSafeStops` | 非核心连续 4 次失败熔断，`IsCoreReady` 仍为真；核心安全连续失败触发安全停止回调（仅 1 次）并产出 error 级告警 |
| 监督异常隔离 | `SupervisedTickIsolatesExceptionAndRecordsFailure` | `RunTickAsync` 吞掉异常并记录 3 次失败、进入熔断，核心就绪不受影响 |
| 历史队列满明确报警 | `QueueFullEmitsWarningWithoutDegradingCoreReadiness` | 队列达容量产出 `worker_historywriterservice_queue_full` 告警，不误摘流 |
| readiness 降级与恢复 | `ReadinessEndpointReturns503OnCoreWorkerCircuitOpenAndRecovers` | 核心熔断后 `/ready` 返回 503 + `failedWorkers`，复位后恢复 200 |
| 审计发件箱积压 / 网关序号缺口 / 控制命令孤立 | `ConsistencyChecksDetectSeededFaultsAndRepairsAreIdempotent` | 注入三类故障后 3/3 检出；孤立命令修复为 `Failed(orphan_timeout)` 且不重复下发；发件箱补投成功；网关缺口仅报告等待重传；同 `CorrelationId` 重复修复审计仅 1 行、`ConsistencyChecks` 每类仅 1 行 |

## 4. 回归证据

| 命令 | 结果 |
|---|---|
| `dotnet build Scada.sln -c Release` | 0 错误 |
| `dotnet ef migrations has-pending-model-changes`（三上下文） | 无待迁移模型变更 |
| `dotnet test tests/Scada.Server.Tests --filter "ConsistencyAndWorkerIsolationTests\|CrossNodeSessionTests\|LinuxPlatformCapabilityTests\|BrowserSessionSecurityTests\|SecurityConfigurationTests"` | **29/29 通过** |
| `dotnet test tests/Scada.Data.Tests`（全量） | **51/51 通过** |
| 耐力故障注入回归 `pwsh tools/ci/run-endurance.ps1 -Scale regression -Configuration Release` | **37/37 通过**（回归冒烟，非正式长稳） |
| `manifest.py --check`、`check_compatibility.py`、`check-architecture.mjs`、`check-workflows.py` | 全部通过；迁移清单同步为 31/31/1（共 63 条） |

> 过程记录：首轮 readiness 用例失败是断言按 `retryLimit=2` 而启动时目录登记的默认上限为 3（Test 修正为 3 次失败后全绿），非实现缺陷。

## 5. 边界与后续

- 当前一致性检查覆盖三类可确定性判定的跨库约束；配置版本 vs 运行时生效版本、历史写入 vs 聚合状态等约束需接入对应状态表后按同一 `ConsistencyService` 注册新检查器，不在此轮虚报。
- 60 个既存 Worker 中核心安全/数据路径多数尚未逐个调用 `RecordSuccess/RecordFailure`；`WorkerCatalog` 已实现全量登记与 `/ready` 降级，逐 Worker 埋点随 B7 监控体系完善。
- Server 全量 1356 用例仍由主分支 CI 执行，本轮不宣称 Server 全量测试全绿。
