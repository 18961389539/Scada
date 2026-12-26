# 内部 API 与外部系统集成语义

本文档是评审项 33 的接口语义基线，覆盖界面实时链路、内部 REST、外部 REST v1、外部 TCP、OPC UA、Modbus TCP 从站、IEC 104 从站与 MCP。各通道在**读、写、审批、质量码、空值与过期值**上的实现必须与本文一致；新增端点或协议时同步更新本表。

## 1. 通用约定

- **内部 REST**：`/api/*`，JWT 会话 + 区域/资源权限。请求可选声明 `X-Scada-Api-Version: 1`，未声明按 1 处理；不支持的版本返回 `400 ProblemDetails`（`code=unsupported_api_version`），已过 `Sunset` 的版本返回 `410 api_version_sunset`；所有 `/api` 响应回写 `X-Scada-Api-Version: 1`。v1 最低支持承诺至 2027-12-31；正式兼容周期、180 天弃用公告、变更日志与期次见 `docs/api-changelog.md`，机读元数据见匿名 `GET /api/system/api-compatibility`。
- **内部兼容约定**：单资源配置响应自动带强 ETag `"rev-<revision>"`，支持 `If-None-Match`→304 与 `If-Match` 写入前置条件（版本冲突映射 `409 config_revision_conflict`，畸形/冲突头返回 `400 invalid_precondition`）；新分页端点统一 `{ items, nextCursor, hasMore }` 与 `cursor`+`limit`（旧数组+响应头形态在 v1 保留）；写端点统一 `Idempotency-Key`（同键重放、冲突/进行中/无效键均有稳定错误码）。稳定错误码目录版本 1，只追加不改名。
- **外部 REST**：`/api/v1/*`，路径版本；`X-Api-Key`、`Authorization: Bearer`（API Key 或允许 JWT）认证，按 Key Scope 与区域裁剪数据。请求受密钥级限流（响应带 `X-RateLimit-*`；超限 `429`，`Retry-After`）；写请求支持 `Idempotency-Key`；请求追踪 `X-Trace-Id`；请求/响应上限超限返回 `413`。
- **统一错误体**：`application/problem+json`（RFC 9457），包含 `status`、`title`、`detail`、`code`、`category`、`message`、`traceId`、`retryable` 与 `details` 对象，可带 `issues` 及兼容扩展字段；`message` 保留给旧客户端。`traceId` 与 `X-Trace-Id`、Serilog `TraceId` 一致；前端按 `code`/`category`/`retryable`/`details` 判断逻辑，不依赖中文文本。常用端点在 OpenAPI 中同时声明成功响应与 `ProblemDetails` 失败响应。
- **内部错误码**：参数错误 `bad_request` / `invalid_cursor` / `validation_failed`；未认证 `unauthorized` / `invalid_credentials`；权限不足 `forbidden` / `csrf_invalid` / `license_blocked`；不存在 `not_found` / `route_not_found`；状态与版本冲突 `conflict` / `config_revision_conflict` / `version_conflict` / `concurrency_conflict`；限流 `rate_limited`；数据库 `database_unavailable` / `database_timeout`；设备超时 `external_device_timeout` / `control.feedback_timeout`（`category=communication`、`retryable=true` 且 `details.requiresReconciliation=true`）；业务拒绝 `control_interlock_failed` / `control.device_local`（`category=business`、`retryable=false`）；并发预算耗尽 `query_budget_exhausted`；历史查询 `history_query_busy` / `history_query_timeout`。完整目录与现场处理见 `docs/api-errors.md`。
- **质量码**：`Good` / `Uncertain` / `Bad` 三态，与 `Scada.Core.Enums.TagQuality` 一致；原始采样码不因传输层丢失。仅 OPC UA 与从站按各自协议表达（见第 2 节）。
- **过期口径**：`StaleAfterMs = max(15000, 3 × 有效扫描/计算周期)`（`TagFreshness.StaleAfterMs`），与报警引擎、周期归档共用。`now - ts > StaleAfterMs` 即过期；过期值不再视为有效当前值。

## 2. 通道语义矩阵

| 通道 | 读 | 写 | 审批 / 确认 | 质量码 | 空值（无缓存/无样本） | 过期值 |
| --- | --- | --- | --- | --- | --- | --- |
| 界面（SignalR + `/api/realtime`） | `/api/realtime` 返回快照，SignalR 推送变化；按区域权限过滤 | 通过 `/api/control/check` + `/api/commands`，见控制闭环 | 支持 `confirmed`、检查授权、双人复核（`pending=true` + `approvalId`） | 原样显示原始 `quality`，同时附 `simulated` 标签 | 未缓存测点不出现在快照/推送中；历史无样本为缺点，不补零 | 界面用 `/api/realtime/freshness` 返回的 `staleAfterMs` 本地判定，过期后以“过期”状态覆盖显示；保留最后数值与原始质量码 |
| 内部 REST `/api/history*`、`/api/alarms*` | 按权限与时间窗查询；历史原始/降采样、报警列表/分页 | 仅报警确认/备注等专用端点写运行库 | 报警确认走 `AckAlarm` 权限与控制会话；严重报警强制说明 | 历史点逐点保留 `quality` 与 `simulated`；报警视图带 `state` | 无样本不补零；`/api/history/snapshot` 对无数据测点给 `value=null, quality=null` 与原因；`gaps` 单列缺口 | 历史是归档事实，不因当前时间变“过期”；实时看板按新鲜度标记 |
| 外部 REST `/api/v1/*` | `tags`、`tags/page`、`realtime`、`realtime/batch`、`history`、`alarms`、`alarms/page`，按 Scope + 区域权限过滤；游标分页带 `X-Scada-More`/`X-Scada-Next` | `POST /commands` 走 `ControlCommandService`；`exports` 异步历史导出；`webhooks` 复用通知通道/发件箱 | `confirmed` + 检查授权；双人复核返回 `pending=true` 与 `approvalId`；`requestId`/`Idempotency-Key` 幂等 | 与内部原始质量一致；过期时 `quality` 降为 `Bad` 且 `stale=true`；仿真点保留 `simulated=true` 与原质量 | 未缓存测点从 `realtime` 结果中省略；历史无样本不补零 | 复用 `TagFreshness`：`quality=Bad`、`stale=true`，保留最后数值、`ts` 与 `error` |
| 外部 TCP | `subscribe` 后由服务端推送并可用 `poll` 拉快照；按区域过滤 | `write` 走 `ControlCommandService` | 同外部 REST：`confirmed` + 检查授权；双人复核返回 `pending=true` | 原始质量 + `simulated`；过期按 `TagFreshness` 降为 `Bad` | 未缓存测点不出现在 `snapshot` 中 | 同外部 REST，复用 `TagFreshness` |
| OPC UA | `Scada/Area*/...` 地址空间读取；每次读/订阅刷新取缓存；按身份与区域权限过滤 | 仅 `tag.Writable && External:OpcUa:AllowWrite` 的变量可写，写入走 `ControlCommandService` | 控制策略中的确认/双人复核/互锁由控制服务执行；拒绝原因放在 StatusCode 消息中 | `Good→Good`、`Uncertain→Uncertain`、`Bad→Bad`；仿真值按 `Uncertain` 上送；无缓存/无质量→`BadNoData` | 读取 StatusCode=`BadNoData`，值 Variant 为空；不伪造 0 | 复用 `TagFreshness`，StatusCode 为 `Bad`，Variant 为空 |
| Modbus TCP 从站 | 线圈/离散输入/保持/输入寄存器；未映射地址读 0 | 仅 `AllowWrite=true` 且点表槽位 `Writable=true`；所有写入交 `ExportWriteRouter` → `ControlCommandService` | 从站写入视为自动化指令（`Confirmed=true`），双人复核点会被控制层拒绝，主站收到异常码 `0x04` | Modbus 无质量位：默认可配置坏质量替代值（`BadQualityValue`），未配置时保持最后正式好值；仿真点默认按 `Uncertain` 替代上送（`SimulationExportQuality`） | 未缓存测点按坏质量处理（替代值/最后好值/0，时标取当前时间）；未映射地址读 0 | 复用 `TagFreshness`；按坏质量处理，不把冻结值当作当前有效值送出 |
| IEC 104 从站 | 总召唤 / 变化上送单点与短浮点；按公共地址与点表过滤 | 单/双点命令走 `ExportWriteRouter` → `ControlCommandService` | `AllowControl=true` 才受理；支持选择-执行（Select/Execute）；拒绝返回否定确认 `COT=7` | 品质描述词置 `IV`（bit7）表示无效，保留原始值；仿真点按 `SimulationExportQuality`（默认 `Uncertain` 也置 `IV`） | 未缓存测点以 `CommFailure`/无效质量上送，值 0，时标取当前时间 | 复用 `TagFreshness`，置无效位，不把过期值当作有效值 |
| MCP | 只读工具；按区域权限与参数上限返回；游标为 `beforeId` / `afterId` / `nextBeforeId` | 写工具按四项独立授权项（`production-record-write` / `master-data-write` / `engineering-publish` / `field-control`）判定：无名调用方走 `Mcp:Allow*Writes` 开关，外部 API 密钥走 `Mcp*` 授权项；首次调用只返回影响/差异预览，同参携带 `confirmToken` 确认后才执行 | 预览令牌绑定调用方、工具、参数指纹、对象版本与有效期（默认 300s）；权限撤销/对象版本变化/过期返回 `forbidden`/`preview_stale`/`preview_expired`；同令牌重复确认返回首次结果，`requestId` 幂等只产生一次业务变更 | 与数据源一致，不另造质量码 | 缺失聚合不补零；缺失对象报 `not_found` | 生产查询按底层口径；历史查询预算超时返回 `query_timeout` |

### 2.1 禁止写入的点在各通道的结果

`tag.Writable == false`（或非物理测点）时，所有通道都**拒绝且不改变缓存/设备值**，但协议表达不同：

| 通道 | 结果 |
| --- | --- |
| 界面 / 内部 `POST /api/commands` | `200`，`success=false`，`refusals` 含 `tag.notWritable` 对应提示（`测点不可写`）；/api/control/check 同样在 `refusals` 中返回，不授予检查令牌 |
| 外部 REST `POST /api/v1/commands` | 同内部闭环：`200`，`success=false`，`message`/`refusals` 说明不可写 |
| 外部 TCP `write` | `writeResult`：`success=false`，`message`/`refusals` 说明不可写 |
| OPC UA | 变量 AccessLevel 为只读，写请求返回 `BadNotWritable`（若变量可写但身份无控制权限则 `BadUserAccessDenied`；控制闭环拒绝则 `Bad` + 原因） |
| Modbus TCP 从站 | 异常响应 `0x83/0x86/0x8F` + `0x03 IllegalDataValue`（槽位不可写）；控制链路拒绝为 `0x04 ServerDeviceFailure`；未启用写为 `0x01 IllegalFunction` |
| IEC 104 从站 | 否定确认（`COT=7`），不执行命令 |

## 3. 常见端点响应类型

| 端点 | 成功响应 | 失败响应（`ProblemDetails`） |
| --- | --- | --- |
| `GET /api/realtime` | `200 IReadOnlyList<TagValue>` | 400 / 401 / 403 |
| `GET /api/realtime/freshness` | `200 List<RealtimeFreshness>` | 400 / 401 / 403 |
| `GET /api/history` | `200 HistoryRangeResponse` / `202 HistoryJobAcceptedResponse`（大范围自动转后台） | 400 / 401 / 403 / 429 / 503 / 504 |
| `GET /api/history/snapshot` | `200 HistorySnapshotResponse` | 400 / 401 / 403 |
| `GET /api/history/analysis` | `200 HistoryAnalysisResult` | 400 / 401 / 403 |
| `POST /api/commands` | `200 CommandResultResponse` | 400 / 401 / 403 / 409 / 429 |
| `GET /api/commands/{id}` | `200 GatewayCommandStatus` | 401 / 403 / 404 |
| `GET /api/commands?correlationId=...`、`GET /api/commands/trace/{correlationId}` | `200 CommandTraceStatus`（按权限过滤命令、审批、顺控、审计与报警活动） | 400 / 401 / 403 / 404 |
| `GET /api/state-machines`、`GET /api/state-machines/{name}` | `200 IStateMachineCatalogEntry`（状态、事件、转换表与拒绝码） | 401 / 403 / 404 |
| `POST /api/control/check`、`/check-text` | `200 ControlCheck` | 400 / 401 / 403 / 404 |
| `GET /api/alarms`、`/api/alarms/page` | `200 IReadOnlyList<object>` / `AlarmPageResponse` | 400 / 401 / 403 / 429 |
| `GET /api/traceability/records`、`/attempts`、`/manual-records` | `200 Traceability*PageResponse` | 400 / 401 / 403 / 429 / 503 |
| `GET /api/quality/inspections` | `200 QualityInspectionPageResponse` | 400 / 401 / 403 / 429 / 503 |
| `GET /api/quality/summary` | `200 QualitySummaryView` | 400 / 401 / 403 / 429 / 503 |
| `GET /api/v1/health`、`/tags`、`/tags/{id}` | `200 External*View` | 401 / 403 / 404 / 429 |
| `GET /api/v1/meta`、`/tags/page`、`/alarms/page` | `200` 元数据 / `ExternalCursorPage<T>` | 400 / 401 / 403 / 404 / 429 / 413 |
| `GET /api/v1/realtime`、`POST /realtime/batch` | `200 IReadOnlyList<ExternalValueView>`（含 `stale`） | 400 / 401 / 403 / 429 |
| `GET /api/v1/history` | `200 ExternalHistoryView` | 400 / 401 / 403 / 429 / 503 / 504 |
| `GET /api/v1/alarms` | `200 IReadOnlyList<object>` | 400 / 401 / 403 / 429 |
| `POST /api/v1/commands` | `200 ExternalCommandView` | 400 / 401 / 403 / 409 / 429 |
| `POST /api/v1/exports`、`GET /api/v1/exports/{id}`、`.../result`、`.../cancel` | `202 ExternalExportView` / `200` 结果（JSON 或 CSV） | 400 / 401 / 403 / 404 / 409 / 413 / 429 |
| `POST/GET/DELETE /api/v1/webhooks*` | `201`（仅创建返回一次密钥）/ `200` / `204` | 400 / 401 / 403 / 404 |
| `GET /api/quality/export`、`/api/oee/export`、`/api/alarm-analytics/export`、`/api/reports/export` | `200` PDF/XLSX 二进制 | 400 / 401 / 403 / 429 / 503 / 504 |

OpenAPI 文档由 `/openapi/v1.json` 输出（全量）；外部集成专用文档为 `/openapi/external-v1.json`（仅 `/api/v1/*`，含 API Key/Bearer 安全方案与弃用策略）。前端契约由 `npm run api:types` 生成，覆盖门禁记录在 `web/contract-coverage.json`。

## 4. 并发预算与稳定游标

### 4.1 独立并发预算

配置节 `QueryBudget`（`src/Scada.Server/appsettings.json`）：

| 项 | 默认 | 说明 |
| --- | --- | --- |
| `MesMaxConcurrent` | 2 | MES/生产分析类大查询并发槽位数 |
| `ExportMaxConcurrent` | 1 | 文件导出并发槽位数 |
| `MesTimeoutSeconds` | 30 | MCP 生产查询在 MES 槽位内的执行超时 |
| `ExportTimeoutSeconds` | 120 | MCP/后台导出调用在导出槽位内的执行超时 |
| `RetryAfterSeconds` | 5 | 预算耗尽响应的 `Retry-After` |

- **MES 大查询槽位**：`/api/traceability/records`、`/attempts`、`/manual-records`、`/api/quality/inspections`、`/api/quality/summary`、`/api/oee/analytics`、`/api/alarm-analytics`（根、`/trend`、`/events`）、`/api/reports`，以及 MCP 的生产分析工具（`query_oee`、`query_downtimes`、`query_traceability`、`query_report`）。
- **导出槽位**：`/api/quality/export`、`/api/oee/export`、`/api/alarm-analytics/export`、`/api/reports/export`。
- 两类槽位互不共享；实时端点（`/api/realtime`、SignalR）、报警列表/分页、控制检查与命令、历史查询（使用自身历史查询预算）都不占用这两类槽位。
- 槽位已满时立即拒绝、不排队：HTTP 返回 `503`、`Content-Type: application/problem+json`、`code=query_budget_exhausted`、`detail` 明确说明 MES/导出预算已满、扩展字段 `lane` / `limit` / `active` / `retryAfterSeconds`，并带 `Retry-After` 与 `X-Scada-Query-Budget` 响应头。MCP 映射为 `query_busy`（可重试）。
- 端点过滤器在 `finally` 中释放槽位，客户端取消/异常不会泄漏槽位。

### 4.2 稳定游标

适用于高频业务表：`/api/traceability/records`、`/api/traceability/attempts`、`/api/traceability/manual-records`、`/api/quality/inspections`。

- 原有 `page` / `pageSize` 偏移分页保留兼容；同时支持 `cursor=<不透明游标>` 与 `limit`（等价 `pageSize`，默认 50，范围 1～200）。
- 排序键：记录/人工补录/质量检验为 `(`Ts` DESC, `Id` DESC)`；采集尝试为 `(`StartedTs` DESC, `Id` ASC)`。游标封装最后一条记录的排序键（Base64Url），下一页条件为严格小于（或尝试的同一时间戳内 Guid 大于）该键，新数据插入或旧数据删除不会造成重复/漏行。
- 响应体新增 `nextCursor`（还有下一页时非空）与 `hasMore`；响应头 `X-Scada-More: 1|0` 与 `X-Scada-Next: <游标>` 同步给出。游标模式返回的 `total` 仍是符合筛选条件的总数；`page` 保留原偏移页码，游标模式仅作展示。
- 非法/损坏游标返回 `400 ProblemDetails`，`code=invalid_cursor`，提示从第一页重新查询。
- 使用 `cursor` 时忽略 `page`（两者同时出现以 `cursor` 为准）。

### 4.3 成本限制（AI / 脚本 / 历史查询 / 报表导出）

配置节 `CostControl`（完整字段、默认值与错误码见 `docs/cost-control.md`）：

- **单用户并发上限**（`UserMaxConcurrent`，默认 2）：登录用户按用户 ID、外部密钥按密钥 ID、匿名按来源地址分桶；超限 `429 user_concurrency_limit`（`scope=user`）。
- **单站点并发上限**（`SiteMaxConcurrent`，默认 6）：全部重型任务总和；预留 `HighPriorityReservedSlots` 个槽位仅 `High` 优先级可用，`Normal/Low` 不能占用，超限 `429 site_concurrency_limit`（`scope=site`）。
- **分区并发上限**：`ai`（同步 `/api/ai/*` 与 AI 诊断后台任务）、`history`（同步与后台历史作业）、`export`、`report`、`script`、`analysis`；超限 `429 lane_concurrency_limit`（`scope=lane`）。实时端点 `/api/realtime`、SignalR、报警分页、控制命令不经过成本限制。
- **优先级**：`High > Normal > Low`；交互请求为 `Normal`，后台作业（自动转后台的历史查询、AI 诊断、定时报表）为 `Low`，高优先级等待者存在时低优先级等待者让行。
- **每日配额**：`UserDailyTaskQuota` 与 `UserDailyAiQuota` 按 UTC 日计数并落盘 `cost-control/quotas.json`；耗尽 `429 daily_quota_exceeded`。排队/执行中的后台作业上限 `UserMaxQueuedJobs` / `MaxQueuedJobs`，超限 `429 queue_limit_exceeded`。
- **时间/内存/输出/行数预算**：AI 查询超过 `AiTimeoutSeconds` 返回 `504 time_budget_exceeded`、响应超过 `AiMaxResponseBytes` 返回 `413 output_limit_exceeded`；报表导出超行数/内存预算返回 `400 export_row_limit_exceeded` / `export_memory_budget_exceeded`；后台历史作业结果超行数/大小上限以 `failed + errorCode=row_limit_exceeded|output_limit_exceeded` 结束；脚本 CPU 时间超限抛出 `cpu_limit`，输出超限返回 `limits`。
- **大范围历史查询自动转后台**：`GET /api/history` 跨度 > `HistoryBackgroundThresholdDays`（默认 7 天）或估算源行数 > `HistoryBackgroundThresholdRows`（默认 50 万）时返回 `202` + `jobId/statusUrl/resultUrl`（`Location` 头 + `Retry-After: 2`）。作业端点：`GET /api/history/jobs`、`GET /api/history/jobs/{id}`、`GET /api/history/jobs/{id}/result`、`POST /api/history/jobs/{id}/cancel`。前端 `historyApi.query/queryRaw` 自动轮询并返回 `HistoryResult`。
- **状态查询**：`GET /api/cost-control/status`（系统管理或配置权限）返回各分区/站点/用户并发、配额与最近拒绝记录。
- 429 拒绝响应带 `Retry-After`、`X-Scada-Cost-Limit: <code>` 与扩展字段 `lane/scope/limit/active/retryAfterSeconds`。

### 4.4 统一写操作幂等

- 所有组态/现场写端点统一接受 `Idempotency-Key` 请求头；控制类请求同时兼容 `CommandId`、`RequestId` 请求头或请求体字段，MCP 写工具使用 `requestId` 工具参数。资产、工单、库存、AI 诊断任务与 MCP 继续使用各自已有的持久化幂等记录，其余写端点由统一中间件处理。
- 幂等记录落在配置库 `IdempotencyRecord`，以（用户 + 方法 + 路径，Key）唯一约束；执行前先写入 `StatusCode=0` 占位，成功后回写首次状态码、内容类型、Location 与响应体并保留 7 天。服务重启后直接重放首次结果（响应头 `Idempotency-Replayed: true` / `Idempotent-Replayed: true`）。
- 同键同请求体（方法、路径、查询串与请求体/表单内容一致）重试只执行一次；同键携带不同请求体返回 `409 idempotency_key_conflict`。单测覆盖同一键 100 次并发/重试只产生一次业务结果、重启重放与两个服务实例共享数据库并发只写入一次。
- 失败不缓存：非 2xx 响应、抛出异常或响应体标明 `success=false`/`ok=false`/`isError=true` 时释放占位，同键可在条件满足后重新执行。
- 控制命令由 `Idempotency-Key`/`CommandId`/`RequestId` 解析出的原始命令号（GUID，或按用户+路径+键确定性派生的稳定 GUID）贯穿本机账本、网关命令表与控制审计 `OperationLog.CommandId`；`GET /api/commands/{id}` 可按该命令号查询最终反馈与未知状态。
- 只读计算端点（`POST /api/control/check`、各类 `/preview`、`/validate`）与已被自有幂等机制覆盖的端点不在统一中间件重复包装；备份演练/历史归档恢复等写入口同样适用上述幂等规则。

### 4.5 显式状态机与 CorrelationId 追踪

- 六类运行时状态统一由显式状态机表达，状态、事件、转换、拒绝原因、发起者与关联号使用同一模型；目录 `GET /api/state-machines`（及 `/api/state-machines/{name}`）返回全部状态、事件、转换行与拒绝码：
  - **设备连接** `device-connection`：`Created/Connecting/Connected/Degraded/Disconnected/Recovering/Disabled/Faulted`，`DeviceStateTracker` 以单调事件序号拒绝乱序旧事件（`device.stale_event`）与重复序号（`device.duplicate_event`），同状态事件不产生第二条状态变更；状态历史 `DeviceStateTransitions` 保存 `CorrelationId`、原因、前后状态、错误、恢复动作与操作者，重启后可查询恢复。
  - **报警** `alarm`：`Normal/Unack/Acked/RtnUnack` 与 `Active/Standby` 角色转换；重复 `Raise` 复用未结束事件（`alarm.already_active`），同一规则旧时刻或同类重复边沿被忽略（`alarm.stale_event`），状态不回退；确认、恢复、暂挂/解除/到期、停用与主备切换都经转换表判定，`AlarmActivity` 保存关联号；重复确认只追加备注，不改首次确认人和时间。
  - **控制命令** `control-command`：本机账本 `Pending/Running/Completed/Unknown`、复核 `Pending/Executing/Executed/Failed/Rejected/Expired/Cancelled` 与顺控运行 `Running/Completed/Failed/Aborted` 共用一张转换表；`Unknown` 后的迟到完成回执被拒绝（`control.command.result_unknown`），终态不接受重复占位，明确未下发的账本记录才允许同编号重试；双人复核、顺控启动与结果收口不再直接改裸状态。
  - **网关命令** `gateway-command`：`Queued/Reserved/Authorized/Completed/Unknown`；未授权过期/取消/路径变更收口为未下发，已授权过期/取消/路径变更收口为 `Unknown` 且不自动重发；迟到但验签通过的回执只细化结果为 `Completed`，不重新执行；已完成命令的不同回执返回 `gateway.receipt.conflict`（409），相同回执幂等。
  - **工程发布** `project-publish`：`Saved/ScenariosPassed/AlarmsClosed/RuntimeLoaded/Published/Blocked/Failed`；场景门禁、报警收口、运行时重载逐阶段推进，失败可显式 `Retry`，已发布后的迟到阶段事件不能回退；状态、错误码与关联号持久化在 `ConfigVersions.PublishState/PublishErrorCode/PublishCorrelationId`，服务重启后从版本恢复，重复重试保持首次发布结果。
  - **脚本任务** `script-task`：`Idle/Running/Completed/Failed/Cancelled/Disabled`；每次执行以 `Start` 推进，成功/失败/取消写明确终止原因与错误码，终态拒绝迟到完成覆盖（`script.task.stale_result`）；`CalcJobState` 保存任务状态、终止原因、错误码与关联号，崩溃遗留的 `Running` 在重启时按 Worker 退出收口为 `Failed`，不会继续显示运行中。
- 每个拒绝分支带稳定错误码；控制拒绝响应在 `CommandResultResponse`/`ControlSubmissionResult` 返回 `errorCode`，网关异常在 `ProblemDetails.code` 返回，工程发布在 `publish.status.errorCode`/`publish.errorCode` 返回，脚本状态在 `CalcJobStatus.errorCode` 返回。`tests/Scada.Engine.Tests/StateMachineEngineTests` 与 `tests/Scada.Server.Tests/StateMachineAcceptanceTests` 校验目录内所有不允许转换均有拒绝码。
- 请求关联号由 `X-Correlation-Id` / `X-Scada-Correlation-Id` / `Correlation-Id` / `X-Request-Id` 建立（写请求缺失时生成并回写），随 `CorrelationContext` 贯穿控制意图/结果审计、本机账本、网关命令、复核请求、顺控运行、报警确认与脚本执行。控制、审批、网关与脚本的写入均记录 `CorrelationId`；`GET /api/commands/{id}` 返回该命令最终状态、错误码、关联号与操作反馈，`GET /api/commands?correlationId=...` 或 `GET /api/commands/trace/{correlationId}` 聚合该关联号下的命令、审批、顺控、审计与报警活动（非管理员仅能看到自己参与且仍有测点/区域权限的记录）。验收用例覆盖重复提交只写一次、不同负载冲突、重启后回放、双实例并发、主备接管不重发与按关联号完整追踪。

## 5. 验收对照

| 验收项 | 核对方法 |
| --- | --- |
| 同一测点在界面、REST、OPC UA、已启用从站中数值与质量一致 | 构造同一缓存样本（见证值）：界面 `/api/realtime` 与 SignalR 显示原值/原质量；外部 REST 返回同值且过期时 `Bad+stale`；OPC UA 读取同值且同状态（无缓存 `BadNoData`、仿真 `Uncertain`）；Modbus/IEC 按点表编码同值且无效位只在坏质量/过期/仿真（按配置）时置位。设备层测试与外部接口测试覆盖 |
| 禁止写入的点在各通道结果一致 | 可写性统一由 `Tag.Writable` 判定：REST/TCP 返回 `success=false` 与拒绝原因，OPC UA 返回 `BadNotWritable`，Modbus 返回 `0x03` 异常，IEC 104 返回否定确认；所有路径均不改变缓存值与设备输出 |
| 查询超过预算时返回明确提示，正常画面仍能刷新 | 占满 MES 或导出槽位后，对应查询/导出返回 `503 query_budget_exhausted`（含中文/英文明确提示与 `Retry-After`）；同时 `/api/realtime`、`/api/alarms/page`、`/api/commands` 继续正常返回。释放槽位后下一次重查询成功 |
| 分页保持稳定游标 | 第一页取 `nextCursor` 后插入更新的记录，再以 `cursor` 取下一页：不重复、不跳过旧记录；非法游标返回 `400 invalid_cursor` |
| 一个 AI 查询不拖慢实时采集 | 占满 `ai` 分区后 `/api/ai/realtime` 返回 `429 lane_concurrency_limit`，`/api/realtime` 仍 200 且不超时；释放后恢复（`CostControlApiTests.SaturatedAiLaneReturnsExplicit429WithoutSlowingRealtime`） |
| 一个报表导出不占满内存 | 超 `ExportMaxRows` / `ExportMemoryBudgetMb` 返回 `400 export_row_limit_exceeded` / `export_memory_budget_exceeded`；预算内导出落盘临时文件并流式返回，xlsx 可正常打开（`CostControlApiTests.ReportExportRejectsOverLimitAndStreamsWorkbookWithinBudget`） |
| 大范围历史查询自动转后台任务 | 5 天历史查询返回 `202 HJ-*`，轮询 `/api/history/jobs/{id}` 至 `succeeded` 并取到结果；排队超限 `429 queue_limit_exceeded`；取消后为 `cancelled` 终态（`CostControlApiTests`） |
| 超过资源限制时返回明确错误 | 并发/配额 `429` + `code/scope/limit/Retry-After`；AI 响应超限 `413 output_limit_exceeded`；后台作业超限 `failed + errorCode + failureReason`；脚本 CPU/输出超限分别返回 `cpu_limit` / `limits`（`CostControlTests`、`CSharpScriptTests`） |
