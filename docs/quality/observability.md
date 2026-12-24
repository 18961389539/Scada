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
