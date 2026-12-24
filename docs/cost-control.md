# 成本限制（AI / 脚本 / 历史查询 / 报表导出）

> 评审项 09：为 AI 查询、脚本执行、历史分析与报表导出增加统一的成本限制，保证重型任务不会挤占实时采集、实时画面与控制链路。

## 1. 目标与原则

- **实时链路不参与预算**：`/api/realtime`、SignalR 推送、报警分页、控制检查与命令不经过成本限制服务，AI/导出/历史/脚本无论怎样饱和或超限，都不会拖慢实时采集与控制。
- **先拒绝、不排队（同步请求）**：并发已满时立即返回 `429` + 稳定错误码 + `Retry-After`，不占用请求线程等待。
- **后台任务低优先级**：大范围历史查询、AI 诊断任务、报表任务以后台方式运行，默认 `Low` 优先级；前台请求为 `Normal`；高优先级（`High`）可占用预留槽位。
- **超限有明确错误**：所有限制都有稳定错误码、中文/英文提示与可操作建议（缩小范围、减少测点、稍后重试等）。

## 2. 配置

配置节 `CostControl`（默认值见 `src/Scada.Server/appsettings.json`）：

| 配置项 | 默认 | 说明 |
| --- | --- | --- |
| `SiteMaxConcurrent` | 6 | 单站点全部重型任务总并发上限 |
| `UserMaxConcurrent` | 2 | 单用户（登录用户 / API 密钥 / 来源 IP）同时运行的重型任务上限 |
| `HighPriorityReservedSlots` | 1 | 预留站点槽位，仅 `High` 优先级可用，避免后台任务占满导致交互请求排队 |
| `AiMaxConcurrent` | 2 | AI 查询分区并发（同步 `/api/ai/*` 与 AI 诊断后台任务共用） |
| `HistoryMaxConcurrent` | 2 | 历史查询分区并发（同步与后台历史作业共用） |
| `ExportMaxConcurrent` | 1 | 导出分区并发（与 `QueryBudget:ExportMaxConcurrent` 同时生效） |
| `ReportMaxConcurrent` | 1 | 报表生成分区并发 |
| `ScriptMaxConcurrent` | 2 | 脚本执行分区并发 |
| `AnalysisMaxConcurrent` | 2 | MES/分析查询分区并发 |
| `AiTimeoutSeconds` | 20 | 单次 AI 查询时间预算，超出返回 `504 time_budget_exceeded` |
| `HistoryJobTimeoutSeconds` | 120 | 后台历史作业单次执行时间预算 |
| `HistoryJobWorkers` | 1 | 后台历史作业并发工作数（同时受 History 分区/单用户/单站点约束） |
| `AiMaxResponseBytes` | 2097152 | AI 响应 JSON 最大字节数，超出返回 `413 output_limit_exceeded` |
| `HistoryJobMaxResultBytes` | 16777216 | 后台历史作业结果 JSON 最大字节数 |
| `MaxResultRows` | 200000 | 单次查询结果最大数据点数/行数 |
| `HistoryBackgroundThresholdDays` | 7 | 历史查询跨度超过该天数自动转后台作业 |
| `HistoryBackgroundThresholdRows` | 500000 | 估算源数据行数超过该值也自动转后台（0 = 仅按天数） |
| `ExportMaxRows` | 20000 | 单次报表导出最大行数 |
| `ExportMemoryBudgetMb` | 128 | 单次报表导出估算内存预算（MB） |
| `ExportBytesPerRowEstimate` | 6144 | 每行（6 列单元格 + 样式）内存估算字节数 |
| `UserDailyTaskQuota` | 1000 | 单用户每日重型任务配额（UTC 日重置、落盘持久化） |
| `UserDailyAiQuota` | 5000 | 单用户每日 AI 调用配额（单独封顶） |
| `UserMaxQueuedJobs` | 4 | 单用户同时排队/执行中的后台作业上限（历史查询与 AI 诊断分别计数） |
| `MaxQueuedJobs` | 32 | 全站排队/执行中的后台作业上限 |
| `RetryAfterSeconds` | 5 | 并发/配额拒绝时的 `Retry-After` 秒数 |
| `QuotaStatePath` | 空 | 配额计数文件路径；空则落到配置库同目录 `cost-control/quotas.json` |

脚本 Worker 自身还有两项限制（`Scada:CSharpScripts`）：

| 配置项 | 默认 | 说明 |
| --- | --- | --- |
| `CpuTimeMs` | 1500 | 单次脚本 CPU 时间上限（50～60000 ms） |
| `MaxOutputBytes` | 65536 | 单次脚本输出（输出/写点/日志/轨迹/串口遥测序列化后）字节上限（1024～122880） |
| `MemoryLimitMb` | 512 | 单次脚本工作进程内存上限（既有） |
| `TimeoutMs` | 3000 | 单次脚本墙钟超时（既有硬上限，始终兜底） |

## 3. 并发、优先级与配额模型

### 3.1 准入顺序

`CostControlService.TryAcquire` 在单个锁内按顺序检查：

1. 单用户并发上限（返回 `user_concurrency_limit`）
2. 更高优先级等待者让行（仅后台队列等待者，`priority_deferred`）
3. 分区并发上限（`lane_concurrency_limit`）
4. 单站点并发上限：`Normal/Low` 只能使用 `SiteMaxConcurrent - HighPriorityReservedSlots` 个槽位，`High` 可使用全部（`site_concurrency_limit`）
5. 每日任务配额 / AI 配额（`daily_quota_exceeded`，准入成功时才扣减；并发被拒绝不扣配额）

租约 `CostTaskLease.Dispose()` 在 `finally` 中归还全部计数，重复 Dispose 安全。

### 3.2 优先级

- `High`：可占用预留站点槽位；等待队列中最先放行。
- `Normal`：交互式请求（`/api/ai/*`、同步历史查询、导出、MES 分析、脚本预览）。
- `Low`：后台历史作业（自动转入）、AI 诊断后台任务、定时报表；只在没有更高优先级等待者时启动。

`GET /api/history` 自动转后台时默认 `Low`；显式 `priority=normal` 可用于交互式大查询；`priority=high` 仅系统/配置管理员可指定。

### 3.3 后台队列与配额持久化

- 历史查询作业定义：`HistoryJobService`，持久化到 `{配置目录}/history-jobs/{jobId}.json`；入队时校验单用户/全站排队上限及每日任务配额并扣减，执行时只做并发准入（不重复扣配额）。
- AI 诊断作业定义：`AiDiagnosisJobService`，提交时同样校验排队上限与 AI 配额；诊断执行与同步 AI 查询共用 `Ai` 分区，低优先级让行前台查询。
- 配额计数文件：`{配置目录}/cost-control/quotas.json`（`{ date, users: { key: { tasks, aiCalls } } }`），临时文件 + 原子替换写入；跨 UTC 日自动归零；磁盘不可写时退化为纯内存计数，不阻断主业务。

## 4. 历史查询自动转后台

`GET /api/history` 在以下任一条件满足时不再同步执行，而是入队后台作业并返回 `202 Accepted`：

- 查询跨度 > `HistoryBackgroundThresholdDays`（默认 7 天）；
- 按分辨率估算的源数据行数 > `HistoryBackgroundThresholdRows`（Raw 按 1Hz 保守估算，5 分钟聚合按 288 点/天/测点，小时聚合按 24 点/天/测点）。

响应示例：

```http
HTTP/1.1 202 Accepted
Location: /api/history/jobs/HJ-3f2a...
Retry-After: 2
Content-Type: application/json

{
  "jobId": "HJ-3f2a...",
  "status": "queued",
  "statusUrl": "/api/history/jobs/HJ-3f2a...",
  "resultUrl": "/api/history/jobs/HJ-3f2a.../result",
  "estimatedSourceRows": 864000,
  "priority": "Low",
  "message": "大范围历史查询已自动转为后台任务，请通过 statusUrl 轮询结果"
}
```

作业端点：

| 方法 | 路径 | 说明 |
| --- | --- | --- |
| `GET` | `/api/history/jobs?limit=50` | 当前调用者的后台作业列表（系统/配置管理员可见全部） |
| `GET` | `/api/history/jobs/{id}` | 作业状态；成功时附带 `result`（`HistoryRangeResponse`） |
| `GET` | `/api/history/jobs/{id}/result` | 仅取结果：`200` 结果；排队/运行中 `202`；失败/取消 `409`（`code` 为失败错误码） |
| `POST` | `/api/history/jobs/{id}/cancel` | 取消排队或运行中的作业；已结束返回 `409 history_job_not_cancellable` |

状态机：`queued → running → succeeded | failed | cancelled`。失败时 `errorCode` 为稳定错误码（`time_budget_exceeded`、`row_limit_exceeded`、`output_limit_exceeded`、`daily_quota_exceeded`、`history_query_*` 等），`failureReason` 为明确中文提示；服务重启后 `queued` 作业自动重新入队，`running` 作业标记 `failed / interrupted`。

前端 `historyApi.query` 与 `historyApi.queryRaw` 已内置 202 处理：收到 202 后按 `jobId` 轮询 `/api/history/jobs/{id}`（支持 `AbortSignal`），成功返回与同步查询一致的 `HistoryResult`，失败抛出后端 `failureReason`。

## 5. 报表导出内存预算

`GET /api/reports/export` 在生成工作簿之前执行两道预算检查：

1. 行数：`估算行数 = 测点数 × (跨度小时数 + 1)`，超过 `ExportMaxRows` 返回 `400 export_row_limit_exceeded`；
2. 内存：`估算内存 = 估算行数 × ExportBytesPerRowEstimate`，超过 `ExportMemoryBudgetMb` 返回 `400 export_memory_budget_exceeded`。

生成阶段按实际点数再次校验行数；工作簿直接 `SaveAs` 到临时文件（`{tmp}/scada-exports/report_*.xlsx`），以 `FileOptions.DeleteOnClose` 的 `FileStream` 流式返回，不再使用 `MemoryStream + ToArray` 的双份内存拷贝；响应结束或异常时临时文件自动清理。导出请求同时占用导出分区并发与单用户/单站点并发配额。

## 6. 脚本执行限制

- **CPU 时间**：Worker 内的看门狗每 20ms 采样进程 CPU 时间，超过 `CpuTimeMs` 后先取消脚本令牌；脚本配合取消则返回 `ErrorDetail.Code = cpu_limit`、`TerminationReason = CpuLimit`；忽略取消令牌（同步死循环）的脚本在 150ms 宽限后被结束 Worker 进程，宿主按进程 CPU 增量识别并抛出 `CSharpScriptException(Code="cpu_limit", TerminationReason="CpuLimit")`，提示包含实际 CPU 毫秒数与上限。
- **输出大小**：Worker 在返回前序列化 `Outputs/Writes/Logs/Trace/SerialUses`，超过 `MaxOutputBytes` 返回 `limits`（`TerminationReason = Limits`），提示包含实际/上限字节数；宿主再限制整帧大小（`MaxOutputBytes + 8KB` 协议余量）作为兜底。
- **内存**：既有 `MemoryLimitMb` 继续通过 `DOTNET_GCHeapHardLimit` 与 Windows Job Object `ProcessMemoryLimit`（`JOB_OBJECT_LIMIT_PROCESS_MEMORY`）生效。
- **墙钟超时**：`TimeoutMs` 仍是硬上限（宿主到点结束工作进程并回收槽位）。
- **并发与配额**：脚本预览/编译端点接入 `CostLane.Script`（单用户/单站点/分区并发 + 每日任务配额），执行并发受 `WorkerCount` 与 `ScriptMaxConcurrent` 限制。
- `GET /api/calc-jobs/csharp/capabilities` 新增返回 `cpuTimeMs`、`maxOutputBytes`、`memoryLimitMb`，前端可据此提示限制。

## 7. 错误码与状态码

| HTTP | `code` | 含义 | 处理建议 |
| --- | --- | --- | --- |
| 429 | `user_concurrency_limit` | 单用户并发已满 | 等待当前任务完成后重试 |
| 429 | `site_concurrency_limit` | 站点重型任务并发已满（含预留槽位规则） | 稍后重试 |
| 429 | `lane_concurrency_limit` | 对应分区（AI/历史/导出/脚本/分析）并发已满 | 稍后重试 |
| 429 | `daily_quota_exceeded` | 当日任务配额或 AI 调用配额用尽 | 明日再试或管理员调整配额 |
| 429 | `queue_limit_exceeded` | 单用户/全站排队或执行中的后台作业已达上限 | 等待现有作业完成 |
| 504 | `time_budget_exceeded` | AI 查询或后台历史作业超过时间预算 | 缩小时间范围/测点数或加大聚合粒度 |
| 413 | `output_limit_exceeded` | AI 响应或后台历史结果超过字节上限 | 缩小查询范围或减少测点 |
| 400 | `export_row_limit_exceeded` | 报表导出超过行数上限 | 缩小时间范围或减少测点 |
| 400 | `export_memory_budget_exceeded` | 报表导出估算内存超过预算 | 缩小时间范围或减少测点 |
| — | `row_limit_exceeded` | 查询结果点数超过 `MaxResultRows`（后台作业 `errorCode`） | 扩大聚合粒度或缩小范围 |
| — | `cpu_time_limit` / `memory_limit` | 脚本 CPU 时间或内存超限 | 优化脚本或调整 `Scada:CSharpScripts` |

429 响应为 `application/problem+json`，包含 `code`、`message`（中文/英文按请求语言本地化）、`traceId`，以及 `lane`、`scope`（`user`/`site`/`lane`）、`limit`、`active`、`retryAfterSeconds` 扩展字段，并带 `Retry-After` 与 `X-Scada-Cost-Limit` 响应头。

状态查看：`GET /api/cost-control/status`（系统管理或配置权限）返回 `siteLimit/siteActive/siteNormalLimit/reservedForHigh/userMaxConcurrent`、各分区 `limit/active/admitted/rejected/timedOut/completed`、当前活跃用户数、当日配额使用与最近 50 条拒绝记录。

## 8. 验收标准对照

| 验收标准 | 实现 | 自动化验证 |
| --- | --- | --- |
| 一个 AI 查询不能拖慢实时采集 | AI 分区独立限额（默认 2）与实时链路完全隔离；同步 AI 请求超限立即 429，不占用实时端点线程；AI 诊断后台任务低优先级让行前台 | `CostControlApiTests.SaturatedAiLaneReturnsExplicit429WithoutSlowingRealtime`：占满 AI 分区后 `/api/ai/realtime` 返回 `429 lane_concurrency_limit`，同时 `/api/realtime` 保持 200 且耗时 < 1.5s；释放后 AI 查询恢复 |
| 一个报表导出不能占满内存 | 导出前估算行数与内存预算并直接拒绝；导出分区与单用户/站点并发限制；工作簿直接落盘临时文件，以 `DeleteOnClose` 流式返回，无 `MemoryStream + ToArray` 拷贝 | `CostControlApiTests.ReportExportRejectsOverLimitAndStreamsWorkbookWithinBudget`（超行数 400 明确错误、预算内 200 且 xlsx 可正常打开）；`CostControlLimitErrorTests.ReportExportOverMemoryBudgetReturnsExplicitCode`（超内存预算 400） |
| 大范围历史查询自动转后台任务 | `GET /api/history` 跨度 > 7 天或估算源行数 > 50 万自动入队，返回 202 + `jobId/statusUrl/resultUrl`；后台低优先级持久化执行，提供状态/结果/取消/列表端点；前端 `historyApi` 自动轮询 | `CostControlApiTests.LargeHistoryQueryAutomaticallyRunsAsBackgroundJob`（5 天查询返回 202 → 轮询成功并取到结果）；`QueuedHistoryJobsRespectPerUserQueueLimitAndCanBeCancelled`（排队上限 429、取消后终态不被覆盖） |
| 超过资源限制时返回明确错误 | 统一 ProblemDetails + 稳定 `code` + 本地化消息 + `Retry-After`；后台作业失败写 `errorCode/failureReason` | 上述用例 + `CostControlLimitErrorTests.AiResponseOverSizeBudgetReturns413WithExplicitCode`、`BackgroundHistoryJobOverOutputBudgetFailsWithExplicitCode` + `CostControlServiceTests` 覆盖单用户/单站点/分区并发、预留槽位与优先级、每日配额持久化、后台不重复扣配额、转后台判定；`CSharpScriptTests.CpuTimeLimitStopsCpuHeavyScriptWithExplicitCpuLimitError`、`OutputSizeLimitRejectsOversizedScriptOutputWithExplicitLimitsError` |

## 9. 相关代码

- `src/Scada.Server/Services/CostControlOptions.cs`、`CostControlService.cs`、`CostQuotaStore.cs`
- `src/Scada.Server/Services/HistoryJobService.cs`
- `src/Scada.Server/Endpoints/CostControlEndpoints.cs`（状态端点、通用 `CostControlFilter`）
- `src/Scada.Server/Ai/AiFilters.cs`（`AiCostControlFilter`）、`AiDiagnosisJobService.cs`
- `src/Scada.Server/Endpoints/HistoryEndpoints.cs`、`ReportEndpoints.cs`、`CalcJobEndpoints.cs`
- `src/Scada.Server/Services/QueryConcurrencyBudget.cs`
- `src/Scada.Core/Scripting/CSharpScriptLimits.cs`、`CSharpScriptProtocol.cs`
- `src/Scada.Engine/Calculations/CSharpScriptHost.cs`、`CSharpScriptOptionsValidation.cs`
- `src/Scada.ScriptWorker/ScriptRunner.cs`、`Program.cs`
- 前端：`web/src/api/index.ts`（`historyApi` 202 轮询）、`web/src/types.ts`（`HistoryJobView` / `HistoryJobSnapshot`）
- 文档：`docs/quality/interface-semantics.md` §4.3、`docs/roadmap.md`
- 测试：`tests/Scada.Server.Tests/CostControlTests.cs`、`tests/Scada.Engine.Tests/CSharpScriptTests.cs`