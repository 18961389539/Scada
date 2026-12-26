# SLO 与现场告警验收记录（任务 7，2026-12-26）

> 结论：**本机自动化验收通过**。注入一条必定命中的阈值规则后，系统生成结构化告警、TraceId、处理手册链接、明确处置建议与诊断包（含 `metric-alerts.json`、`runbooks.json`、`metrics.prom`、`health.json`），工程师无需登录数据库即可排查。
> 现场真实磁盘写满、证书到期替换、网关长时间断网等破坏性演练不在本次自动化范围，按 `docs/quality/operator-diagnostics.md` §8.9 与第 5 节外部验证流程另行留证。

## 1. 改动清单

| 位置 | 改动 |
|---|---|
| `src/Scada.Engine/Maintenance/SystemWatch.cs` | `SystemWarning` 追加可选 `RunbookId / RunbookUrl / SuggestedAction / TraceId / DiagnosticBundleUrl`（旧调用兼容） |
| `src/Scada.Server/Services/OperationalRunbooks.cs`（新增） | 13 条处理手册目录（ID/标题/URL/文档锚点/摘要/处置建议/步骤/关联指标）、SLO/规则/Worker 映射、诊断包 `runbooks.json` 贡献器 |
| `src/Scada.Server/Services/SloCatalog.cs`（新增） | 8 项 SLO 定义（5 核心 + 网关补传积压/磁盘可用天数/证书剩余有效期）、状态机 `healthy/at-risk/breached/no-data`、错误预算、手册/诊断富化 |
| `src/Scada.Server/Services/MetricThresholdStore.cs` | `MetricThresholdRule` 追加 `RunbookId` 与格式校验；原 9 条默认规则补 `runbookId`；新增 10 条 SLO/阈值默认规则 |
| `src/Scada.Server/Services/MetricAlertService.cs` | 评估生成/沿用 TraceId；finding 富化 `runbookId/runbookUrl/suggestedAction/traceId/diagnosticBundleUrl`；`Slos` 纳入评估；SLO 风险/违约生成 `slo_{id}_{status}` 健康告警；`GetSlosAsync` |
| `src/Scada.Server/Reports/MetricsReport.cs` | 新增 `scada_slo_device_online_ratio`、`scada_slo_collection_timeout_rate`、`scada_slo_history_write_latency_ms`、`scada_slo_alarm_ack_delay_seconds`、`scada_slo_control_success_rate`、`scada_collector_poll_timeouts_total{protocol}`；无证书时证书剩余天数改为 `NaN` 防止误报 |
| `src/Scada.Collector/Observability/CollectorMetrics.cs` | 协议可靠性快照增加 `PollTimeouts`（按 `CollectorErrorKind.Timeout` 统计） |
| `src/Scada.Server/Services/WorkerHealthRegistry.cs` | `WorkerHealthEntry` 追加手册/处置建议/TraceId/诊断包字段；熔断/队列满警告结构化并带最近失败 TraceId |
| `src/Scada.Server/Endpoints/MetricsEndpoints.cs` | 新增 `GET /api/metrics/slos`（系统权限）、`GET /api/metrics/runbooks`、`GET /api/metrics/runbooks/{id}`（登录可读，404 `runbook_not_found`），均 `MarkReadOnlyQuery()` |
| `src/Scada.Server/Startup/ScadaWiring.cs` | 注册 `OperationalRunbookDiagnosticContributor`（诊断包 `runbooks.json`） |
| `tests/Scada.Server.Tests/SloAlertingTests.cs`（新增） | `SloCatalogTests` 3 个 Fact + `SloAlertingApiTests` 1 个 Fact |
| `docs/quality/operator-diagnostics.md` | 新增 §8：入口、SLO 口径、默认规则、结构化告警字段、手册目录（含 13 个锚点）、现场排查流程、诊断包、故障注入验收、边界 |
| `docs/quality/observability.md` | §6.2 增补 SLO 指标行；§6.3/§6.4 补充 SLO/runbook 与 `runbooks.json` 说明 |

## 2. 建议项与验收标准对照

| 要求 | 实现 | 验证 |
|---|---|---|
| 设备在线率 SLO | `SloCatalog` `device-online-rate`：`scada_slo_device_online_ratio` ≥ 0.99，风险线 0.995 | `SloCatalogTests.EvaluatesHealthyAtRiskBreachedAndNoDataWithBudgetsAndRunbooks`（0.985 → breached、错误预算 0.5） |
| 采集超时率 SLO | `collection-timeout-rate`：`scada_slo_collection_timeout_rate` ≤ 0.01；明细 `scada_collector_poll_timeouts_total{protocol}` | 同上（0.002 → healthy）；`MetricsReportTests` / 诊断包 `metrics.prom` 指标存在性断言 |
| 历史写入延迟 SLO | `history-write-latency`：`scada_slo_history_write_latency_ms` ≤ 1000ms，风险线 500ms | 同上（650ms → at-risk） |
| 报警确认延迟 SLO | `alarm-ack-delay`：`scada_slo_alarm_ack_delay_seconds` ≤ 60s，风险线 30s | 同上（75s → breached） |
| 控制命令成功率 SLO | `control-success-rate`：`scada_slo_control_success_rate` ≥ 0.98，风险线 0.995 | 同上（0.97 → breached） |
| 网关补传积压阈值 | `gateway-backlog` SLO ≤1000 批；默认规则 `gateway-pending-batches` `>1000` warning | `DefaultThresholdRulesCoverSloBacklogDiskAndCertificateAndEnrichFindings`（1500 → 命中） |
| 磁盘预计可用天数阈值 | `disk-days-until-warn` SLO ≥14 天；默认规则 `<14` warning、`<7` critical | 同上（5 天 → 同时命中 warning/critical finding 与 SLO breached） |
| 证书剩余有效期阈值 | `certificate-expiry-days` SLO ≥30 天；默认规则 `<30` warning、`<7` critical | 同上（3 天 → critical 命中）；无证书时指标为 `NaN` 不误报 |
| 每条告警对应处理手册链接 | finding / SLO / `SystemWarning` / Worker 告警统一带 `runbookId`+`runbookUrl`；`/api/metrics/runbooks/{id}` 登录可读 | `EveryRuleAndWorkerWarningResolvesToAConcreteRunbook`：19 条默认规则与 Worker 熔断告警均可解析到非通用手册且有步骤；API 测试断言 `runbookUrl=/api/metrics/runbooks/gateway-backlog` |
| 注入故障后生成结构化告警、TraceId、诊断包与处置建议 | `MetricAlertService` 评估 + `/api/health` 结构化 `warnings[]` + `/api/metrics/alerts` + 诊断包 | `SloAlertingApiTests.InjectedFaultProducesStructuredAlertTraceRunbookDiagnosticBundleAndStructuredHealthWarning`：注入 `fault-gateway-backlog`（`gte 0` critical）→ 校验 finding、warning、health JSON、alerts、slos、runbooks、ZIP 内容 |
| 工程师无需登录数据库排查 | 告警消息/字段内含处置建议与手册 URL；诊断包含告警/阈值/手册/指标/健康/日志 | 同上（`SuggestedAction` 非空、`metric-alerts.json` `runbookUrl/suggestedAction/evaluationTraceId/slos[8]`、`runbooks.json` 含手册与关联指标） |

## 3. 故障注入走查（自动化）

测试：`tests/Scada.Server.Tests/SloAlertingTests.cs::SloAlertingApiTests`

1. 管理员 `PUT /api/metrics/thresholds` 注入规则 `fault-gateway-backlog`：`scada_gateway_pending_batches_total gte 0`、`critical`、`runbookId=gateway-backlog`。
2. `MetricAlertService.EvaluateAsync()` 返回 `EvaluationTraceId`（32 位 hex）；对应 finding：
   - `ruleId=fault-gateway-backlog`、`traceId=EvaluationTraceId`；
   - `runbookId=gateway-backlog`、`runbookUrl=/api/metrics/runbooks/gateway-backlog`；
   - `suggestedAction` 非空、`diagnosticBundleUrl=/api/maintenance/diagnostics`；
   - `message` 同时包含“处置建议”与“处理手册”。
3. `HealthWarnings()` 产出 `metric_threshold_fault-gateway-backlog`，与 `/api/health` 的 `warnings[]` 字段一致（`traceId/runbookUrl/diagnosticBundleUrl` 均可读取）；`/api/metrics/alerts` 返回相同 finding；`/api/metrics/slos` 返回 8 项 SLO 且每项 `runbookUrl` 指向手册、`relatedMetrics` 非空。
4. 普通操作员 `opA`：`GET /api/metrics/runbooks/gateway-backlog` 200（含 `steps`）；`GET /api/metrics/runbooks` 200（≥10 条）；未知 ID 404。
5. 管理员 `POST /api/maintenance/diagnostics` 200，响应头 `X-Trace-Id` 为 32 位 hex；ZIP 条目含 `metric-alerts.json`、`metric-thresholds.json`、`runbooks.json`、`metrics.prom`：
   - `metric-alerts.json`：`evaluationTraceId` 一致、finding 含 `runbookUrl/suggestedAction`、`slos` 长度 8；
   - `runbooks.json`：含 `gateway-backlog`、`scada_gateway_pending_batches_total`、`/api/metrics/runbooks/`；
   - `metrics.prom`：含 5 个 `scada_slo_*` 指标名，`scada_slo_collection_timeout_rate` 输出数值或 `NaN`（不伪造 0）。

### SLO 状态机与预算断言（`SloCatalogTests`）

- 输入：设备在线率 0.985、超时率 0.002、写入延迟 650ms、确认延迟 75s、控制成功率 0.97、网关积压 200、磁盘天数 25、证书剩余 10 天。
- 结果：`device-online-rate=breached`（预算 0.5）、`collection-timeout-rate=healthy`、`history-write-latency=at-risk`、`alarm-ack-delay=breached`、`control-success-rate=breached`、`gateway-backlog=healthy`、`disk-days-until-warn=at-risk`、`certificate-expiry-days=breached`；全部带 `runbookUrl`、`suggestedAction`、`diagnosticBundleUrl` 与同一 `traceId`。
- 仅 `scada_up 1` 的空指标：8 项全部 `no-data` 且 `sliValue=null`（不误报）。
- `MetricAlertService.EvaluateText`（使用 `MetricThresholdStore.Defaults`）：8 项 SLO、`slo-device-online-rate`、`gateway-pending-batches`、`disk-days-until-warn-critical`、`certificate-min-days-critical` 均命中，所有 finding 满足 `^[0-9a-f]{32}$` TraceId、`runbookUrl=/api/metrics/runbooks/{runbookId}`、消息含“处置建议/处理手册”。

## 4. 本机执行结果

环境：Windows，PowerShell，.NET 10，`-c Debug`，`--no-restore`。

| 命令 | 结果 |
|---|---|
| `dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Debug --no-restore --filter "FullyQualifiedName~SloCatalogTests\|FullyQualifiedName~SloAlertingApiTests"` | **4 / 4 通过**（失败 0，约 25s） |
| `dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Debug --no-restore --filter "FullyQualifiedName~ObservabilityGovernanceTests\|FullyQualifiedName~MetricsReportTests\|FullyQualifiedName~ConsistencyAndWorkerIsolationTests\|FullyQualifiedName~DiagnosticServiceTests\|FullyQualifiedName~EndpointRegistrationTests\|FullyQualifiedName~EndpointArchitectureTests\|FullyQualifiedName~SloCatalogTests\|FullyQualifiedName~SloAlertingApiTests"` | **36 / 36 通过**（失败 0，约 58s） |

补充说明（与本任务无关的既有失败）：更大范围筛选包含 `EndpointWriteClassificationTests.EveryNonGetEndpointDeclaresWhetherItChangesTheField` 时该用例失败，原因是 `POST /api/alarms/{id:int}/suppress|unsuppress|escalate` 在基线 `HEAD` 已标注 `RequireControlSession()` 但 `LegacyFieldPaths` 清单未列入；`AlarmEndpoints.cs` 与 `EndpointWriteClassificationTests.cs` 本任务均未改动（`git diff HEAD` 为空），不属于任务 7 范围，未修改该清单。

## 5. 边界与后续现场验证

- SLO 为当前快照 / 进程累计口径（报警确认延迟为最近 24 小时），非多日滚动窗口；长期 SLO 由外部 Prometheus 对 `scada_slo_*` 做窗口计算。
- 指标缺失/`NaN` 统一为 `no-data` 且不告警；无纳管证书时 `scada_certificate_min_days_to_expiry=NaN`（变更自 `-1`，防止默认规则误报）。
- 本次验证为**进程内阈值规则注入**，未真实打满磁盘、不真实吊销/替换证书、不真实断网网关；此类现场演练需按 `operator-diagnostics.md` 第 5 节外部验证流程在测试环境执行并留证。
- 处理手册 URL 为服务相对路径，由网关/前端拼接站点基址；`runbooks` 登录可读，`slos/alerts/thresholds` 需系统权限。
