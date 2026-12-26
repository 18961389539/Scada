# OpenTelemetry 接入与验收（P1-04）

## 1. 组合根与配置

- `Scada.Server` 的 `ScadaResilience.AddTelemetry` 注册 ASP.NET Core、HttpClient、
  EF Core（可选）与全部业务 `ActivitySource` / `Meter`。
- `Scada.Gateway.Host` 通过 `GatewayHostTelemetry.AddGatewayTelemetry` 注册
  HttpClient、Collector 与 Gateway 的 trace/meter，使网关侧命令执行和遥测上传也能导出；
  网关同样读取 `Scada:Telemetry`，并兼容旧的 `Telemetry:*` 配置键，未显式配置时服务名为
  `scada-gateway`、采样率为 1。
- `Scada:Telemetry` 配置：`Enabled`（默认 true）、`Endpoint`（OTLP/gRPC）、`ServiceName`、
  `SamplingRatio`、`EntityFrameworkCore`。也可使用标准 `OTEL_EXPORTER_OTLP_ENDPOINT`、
  `OTEL_SERVICE_NAME` 与 `OTEL_SDK_DISABLED`。
- `SamplingRatio` 只决定是否导出 span：未命中的根 trace 仍以 `RecordOnly` 保留
  Activity 与 W3C TraceId，保证日志关联不会因采样而丢失。
- 未配置 OTLP 接收端时仍注册 instrumentation 与进程内指标（保证本地 TraceId 关联与 `/metrics`），
  仅不挂 OTLP 导出器，避免默认 `localhost:4317` 导出失败刷日志。

## 2. Trace 链路

| 链路 | Source / Span |
|---|---|
| API 入口 | ASP.NET Core instrumentation（自动），过滤 `/health/live`、`/metrics`、`/assets` |
| 外部 HTTP | HttpClient instrumentation（自动注入 W3C `traceparent`） |
| 控制操作 | `Scada.Engine`：`engine.control.write` |
| Collector 协议调用 | `Scada.Collector`：`collector.poll`、`collector.read`、`collector.probe`、`collector.command`、`collector.write`、`collector.readback` |
| 历史写入 | `Scada.History`：`history.write`、`history.recover.write`、`history.spool` |
| 网关 | `Scada.Gateway`：`gateway.command.dispatch`、`gateway.command.offer`、`gateway.command.authorize`、`gateway.command.receipt`、`gateway.command.execute`、`gateway.command.report`、`gateway.upload`、`gateway.inbox.accept` |
| 脚本任务 | `Scada.Script`：`script.task.csharp`、`script.task.expression`、`script.worker.compile`、`script.worker.run` |
| 数据库 | `Scada.Database` / `Microsoft.EntityFrameworkCore`（可选） |

一次控制操作的关联方式：

1. 请求进入时 ASP.NET Core 创建 W3C Activity；`CorrelationMiddleware` 在没有显式关联头时
   直接用当前 Activity 的 32 位 TraceId 作为 `CorrelationId`。
2. Engine 的 `ControlCommandService` 在父 Activity 下创建控制 span，并把 `CorrelationId`
   带入本机采集队列或网关命令表。
3. Collector 在从队列执行命令时保存并恢复父 `ActivityContext` 与 `CorrelationId`，在
   `collector.command` → `collector.write` / `collector.readback` 下继续同一条 trace。
4. 网关命令通过 `GatewayCommand.CorrelationId` 传递；Gateway.Host 用该 TraceId 恢复远端
   父上下文执行 `gateway.command.execute`，再接回 Collector，并使用 HttpClient 的
   `traceparent` 把授权/回执请求关联回中心 API。

## 3. 日志与 TraceId

`Program.cs` 的 Serilog 注册 `ActivityLogEnricher`，每条日志写入 `TraceId` 与 `SpanId`
（无 Activity 时为 `-`），文件模板显式输出 `[{TraceId}]`。`/api/logs?traceId=...` 与
`/api/commands/trace/{correlationId}` 可在服务端日志、审计与命令跟踪中按同一关联号回查链路。

## 4. 指标与抓取约束

`/metrics` 为 Prometheus 文本格式；OTLP 指标同时通过 `Scada.Collector` 与
`Scada.Observability` Meter 导出。关键指标：

- 采集延迟：`scada_collector_latency_p50_ms`、`scada_collector_latency_p95_ms`、
  `scada_collector_latency_p99_ms`（按 `protocol` 固定枚举标签；OTel：
  `scada.collector.latency.p50/p95/p99`）；设备诊断同时给出 `WindowP50Ms/P95Ms/P99Ms`。
- 网关积压：`scada_gateway_pending_batches` / `scada_gateway_pending_bytes`（按 `gateway_id`）、
  `scada_gateway_pending_batches_total` / `scada_gateway_pending_bytes_total`；
  OTel 观测 `scada.gateway.backlog.batches/bytes`。
- 历史写入失败：`scada_history_writer_db_failures_total`、兼容别名
  `scada_history_write_failures_total`，以及 OTel `scada.history.write.failures` /
  `scada.db.operations{operation="history.write",result="failure"}`。
- 报警队列拒收：`scada_bus_alarm_rejected_total`、`scada_alarm_queue_rejected_total`、
  `scada_alarm_engine_subscription_dropped_total`，以及 OTel `scada.alarm.queue.rejected`。
- 数据库关键操作：`scada_db_operations_total{operation,result}`、`scada_db_failures_total`、
  `scada_db_operation_duration_ms_total`、`scada_db_operation_duration_last_ms`
  （迁移、历史写入、网关收件箱、控制审计）。
- 迁移矩阵耗时：`scada_migrations_applied/total/duration_seconds`（兼容配置库总览）以及
  `scada_migration_run_pending/applied/total/duration_seconds{database}`、
  `scada_migration_step_duration_ms{database,migration}`（配置/运行/历史库按单条迁移记录）。

标签约束：指标标签只允许固定协议枚举、固定操作名、`success/failure`、网关/设备编号等
有界值；禁止使用测点名称（`tag_name`/`tag`）或原始地址作为标签。`OpsTests` 同时校验
`/metrics` 单次抓取耗时小于 500 ms，并断言测点名称不出现在指标输出中。

## 5. 自动化验证

- `TelemetryTests`：无 OTLP 端点时仍注册 trace/meter；用 TestServer 验证 ASP.NET Core
  请求产生 W3C TraceId；用本地回环 HTTP 端点验证 HttpClient 自动注入 `traceparent`；
  采样率为 0 时仍保留日志关联 TraceId；验证 Serilog Enricher 写入 TraceId/SpanId。
- `GatewayHostTelemetryTests`：验证网关宿主注册 TracerProvider/MeterProvider 与
  Collector/Gateway ActivitySource，并验证 `Scada:Telemetry:Enabled` 与旧
  `Telemetry:Enabled` 关闭开关。
- `TelemetryCoreTests` / `CollectorMetricsTests`：通过 `MeterListener` 验证
  `scada.alarm.queue.rejected`、`scada.history.write.failures`、网关积压、数据库操作及
  采集延迟 P50/P95/P99 实际发出，且标签仅使用固定允许字段。
- `ControlAuditRecoveryTests`、`CollectorCommandTests`、`GatewayCommandTests`、
  `GatewayCommandRunnerTests`、`GatewayTelemetryUploaderTests`、`CSharpScriptTests`：
  分别验证 API→Engine、Collector 队列恢复父上下文、API→Gateway 受理/授权/回执、
  持久化 CorrelationId 恢复网关命令链，以及上传与脚本任务 Activity。

## 6. P1-20 统一指标体系与阈值告警

### 6.1 每个请求都有 TraceId

- 管道最外层新增 `TraceIdMiddleware`：优先沿用当前 OTel Activity 的 W3C TraceId；关闭遥测时依次解析
  `traceparent`、`X-Trace-Id`，否则生成随机 128 位十六进制 TraceId。所有响应（含 `/health/live`、
  401/403/404/500）都回写 `X-Trace-Id`。
- `RequestTrace.Resolve` 把同一编号存入 `HttpContext.Items`，`CorrelationMiddleware` 在无显式关联头时沿用该
  TraceId 作为 `CorrelationId`；统一错误体 `ApiProblem.traceId` 与响应头一致。

### 6.2 统一指标矩阵

Prometheus 文本接口 `/metrics` 与 OTLP Meter（`Scada.Collector`、`Scada.Observability`）保持同源；
`MetricsReport` 直接读取各域诊断快照，不额外持久化测点名或设备地址。

| 域 | 关键指标（Prometheus 名） | 说明 |
|---|---|---|
| 采集 | `scada_devices_connected` / `scada_devices_offline` / `scada_devices_total` | 设备连接与离线总数 |
| 采集 | `scada_device_reconnects_total`、`scada_device_cycle_ms`、`scada_collector_latency_p50/p95/p99_ms` | 重连、最近周期与读取耗时分位数 |
| 采集 | `scada_collector_polls_total{protocol}`、`scada_collector_poll_failures_total{protocol}`、`scada_collector_read_failure_ratio{protocol}` | 读取失败率 |
| 采集 | `scada_collector_write_duration_avg_ms{protocol}`、`scada_collector_write_duration_count{protocol}`、`scada_collector_commands_total{protocol}` / `..._failures_total` | 写入耗时与失败 |
| 采集 | `scada_driver_queue_length{device_id,device}`、`scada_collector_lost_points_total{device_id}`、`scada_collector_points_lost_total{protocol}` | 驱动队列长度与丢失点数 |
| 采集 | `scada_data_quality_points{quality}`、`scada_data_quality_points_total` | 实时缓存质量分布 |
| 历史 | `scada_history_write_rate_per_second`、`scada_history_writer_stored_samples_total`、`scada_history_writer_db_failures_total` | 写入速率与失败数 |
| 历史 | `scada_history_spool_pending_bytes`、`scada_history_spool_pending_samples`、`scada_history_writer_retry_attempts_total` | 暂存大小与重试 |
| 历史 | `scada_history_aggregation_lag_ms`、`scada_history_aggregation_last_duration_ms`、`scada_history_aggregation_pending_windows_observed`、`scada_history_aggregation_failures_total` | 聚合延迟/待办/失败 |
| 历史 | `scada_history_queries_active`、`..._rejected_total`、`..._timed_out_total`、`scada_history_query_duration_avg_ms` / `_max_ms` | 查询并发、拒绝与耗时 |
| 历史 | `scada_history_gap_windows`、`scada_history_gap_pending`、`scada_history_gap_windows_by_kind{kind}`、`scada_history_lost_samples_total` | 缺口数；诊断包 `history-gaps.json` 保留 TagId/From/To/Kind/Detail |
| 报警 | `scada_alarms_active{level}`、`scada_alarms_unacknowledged`、`scada_alarm_ack_delay_seconds_avg/max` | 活动报警与确认延迟 |
| 报警 | `scada_alarm_flood_active_areas`、`scada_alarm_flood_suppressed`、`scada_alarm_flood_raises{area}` | 报警洪水 |
| 报警 | `scada_alarm_notifications_failed_total`、`scada_alarm_notifications_sent_total`、`scada_notification_outbox_failed`、`scada_gateway_dead_letters`、`scada_audit_dead_letters` | 通知失败与死信 |
| 报警/升级 | `scada_gateway_upgrades_total`、`scada_gateway_rollbacks_total`、`scada_gateway_upgrades_pending`、`scada_gateway_upgrades_failed` | 网关升级/回退次数 |
| 控制 | `scada_control_requests_total`、`..._success_total`、`..._failed_total`、`..._rejected_total`、`scada_control_success_rate` | 请求/成功率/拒绝 |
| 控制 | `scada_control_interlock_failures_total`、`scada_control_device_timeouts_total`、`scada_control_duplicate_commands_total`、`scada_control_avg_response_ms` | 联锁失败、超时、重复命令、平均响应 |
| 系统 | `scada_process_cpu_usage_ratio`、`scada_process_working_set_bytes`、`scada_process_private_memory_bytes`、`scada_process_managed_memory_bytes`、`scada_process_gc_heap_bytes` | CPU/内存/GC |
| 系统 | `scada_process_gc_gen0/1/2_total`、`scada_process_gc_pause_seconds_total`、`scada_threadpool_threads`、`scada_threadpool_queue_length`、`scada_threadpool_completed_total` | GC 与线程池 |
| 系统 | `scada_db_connection_pool_max_connections`、`scada_db_operations_total` | 数据库连接池配置与关键操作 |
| 系统 | `scada_signalr_connections`、`scada_signalr_websocket_messages_in/out_total`、`..._per_second` | SignalR 连接与消息速率（Hub filter + 实际出站发送） |
| 系统 | `scada_disk_free_bytes`、`scada_disk_total_bytes`、`scada_disk_free_ratio`、`scada_backup_last_success_timestamp_seconds`、`scada_backup_last_drill_ok`、`scada_certificate_min_days_to_expiry`、`scada_certificates_expiring/expired` | 磁盘、备份、证书 |
| SLO | `scada_slo_device_online_ratio`、`scada_slo_collection_timeout_rate`（明细 `scada_collector_poll_timeouts_total{protocol}`）、`scada_slo_history_write_latency_ms`、`scada_slo_alarm_ack_delay_seconds`、`scada_slo_control_success_rate`、`scada_gateway_pending_batches_total`、`scada_history_days_until_disk_warn`、`scada_certificate_min_days_to_expiry` | 现场 SLO / 阈值 SLI；无样本为 `NaN`；详见 `operator-diagnostics.md` §8 |

### 6.3 可配置阈值告警

- 阈值保存在 `{ConfigDbPath 同目录}/metric-thresholds.json`，支持 `gt/gte/lt/lte/eq/ne`、级别
  `warning/critical`、启用开关与说明，带修订号乐观锁和校验（指标名须为 `scada_*`、规则最多 100 条）。
- API（系统权限）：
  - `GET /api/metrics/thresholds` 查看当前规则与修订；
  - `PUT /api/metrics/thresholds` 更新（并发修改返回 409 `metric_threshold_revision_conflict`，写审计
    `TargetType=MetricThreshold`）；
  - `GET /api/metrics/alerts` 查看最近一次评估结果。
- `MetricAlertService` 每 15 秒渲染一次 `/metrics` 文本并逐条套用规则，最多保留 500 条命中；命中写入
  `IHealthContributor`（`/health` 告警 code=`metric_threshold_{ruleId}`）。默认规则覆盖控制失败、
  联锁拒绝、历史写入/查询异常、报警洪水、网关死信/积压、缓存积压与磁盘低水位，正常空载不误报。
- 现场 SLO 与告警增强（任务 7）：`GET /api/metrics/slos` 返回 8 项 SLO 状态/错误预算；每条默认规则与
  SLO/Worker 告警均绑定处理手册（`runbookId`/`runbookUrl`/`suggestedAction`），并携带评估 TraceId 与
  `diagnosticBundleUrl`；`GET /api/metrics/runbooks`、`GET /api/metrics/runbooks/{id}` 登录可读。
  结构化字段、SLO 口径、默认规则表与现场排查流程见 `docs/quality/operator-diagnostics.md` §8。

### 6.4 现场诊断包

`POST /api/maintenance/diagnostics` 仍由系统权限导出 ZIP；除原有 `manifest.json`、`health.json`、
`db-check.json`、`notifications.json`、`alarms.json`、脱敏日志外，新增：

- `metrics.prom`：导出瞬间完整 Prometheus 指标文本；
- `metric-thresholds.json`：当前阈值配置与修订；
- `metric-alerts.json`：最近一次阈值评估与命中项；
- `runbooks.json`：处理手册目录与逐步处置（`steps`/`suggestedAction`/`relatedMetrics`），与 `metric-alerts.json` 中的 `runbookUrl` 对应；
- `history-gaps.json`：缺口汇总及逐窗口 `TagId/From/To/Kind/Detail/LostSamples`；
- 日志读取改为共享读写模式，活动中的 Serilog 日志文件被写句柄占用时不再导致整个诊断包导出失败。
