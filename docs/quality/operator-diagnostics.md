# 操作员诊断与异常排查落地台账

> 日期：2026-12-16
> 范围：P1 追溯 / 报警 / 配方，P2 质量 / 交接班，P3 趋势观察提示。
> 结论：本机可验证项全部完成并通过门禁；真机、现场数据与人工试用另列为外部依赖，未计入闭环。

## 1. 建议与状态

| 建议 | 状态 | 主要实现 | 门槛与留证 |
|---|---|---|---|
| P1 追溯：扫码查不到，直接显示卡在哪一步 | 已完成 | `TraceabilityHistoryService` 增加 `Diagnosis`（`NoScanReceived` / `ScanReceivedNotTriggered` / `DuplicateBlocked` / `SavedAwaitingPlc` / `CaptureFailed` / `RecordFound` / `UnableToDetermine`）；`TraceabilityView.vue` 诊断卡；新增 `TraceabilityScanEvent` 扫码接收/触发/过期/清除流水；`GET /api/traceability/pending-scans` 全局待触发扫码 | `TraceabilityTests.ScanLifecycleIsWrittenToDurableScanEventLog`；`TraceabilityTests.ExpiredPendingScanIsWrittenToScanEventLog`（过期流水）；`TraceabilityApiTests.SnHistoryDiagnosisDistinguishesNoScanFromInsufficientVisibility`；迁移 `20261216064128_AddTraceabilityScanEvents`；前端 `trace-diagnosis` 与既有追溯 E2E |
| P1 报警：一排红灯先查哪个 | 已完成 | `AlarmIncidentService` 同设备 + 时间窗聚合，首发 + 后续事件 + 通讯根因提示（仅诊断类早于 ≥2 条同设备非诊断报警）；`GET /api/alarms/incidents`；`AlarmIncidentDrawer.vue` 分组视图；原始报警、已确认/已恢复分列不变 | `AlarmIncidentApiTests.GroupsSameDeviceWithinWindowAndHintsCommunicationRootCauseWithoutChangingKpi`（含正反例、KPI 不变性、区域可见性）；`AlarmIncidentApiTests.WindowsSplitOnlyWhenGapExceedsConfiguredWindow`（时间窗边界）；`alarm-usability.spec.ts` 打开分组排查 |
| P1 配方：下装前发现问题 | 已完成 | 确认页增加偏差/容差列、超容差高亮、上次下装基线列；`RecipeService.CheckAsync` 返回 `lastDownload/lastValue/refusalItems`；`ControlCommandService` 拒绝项结构化（设备/挂牌/质量/限值/许可/其他）；确认期变化重确认与无回执未知不重发保持 | `RecipeTests.CheckExposesToleranceLastDownloadAndStructuredRefusals`；`RecipeTests.DownloadsAttentionFilterReturnsOnlyPartialOrFailedWrites`；`recipes.spec.ts` 断言偏差/容差与上次下装 |
| P2 质量：合格率下降，问题出在哪 | 已完成 | `summary` 分开 `firstPassYield`（排除复检）与 `finalYield`；新增 `byProcessUnit`；记录页工位筛选与列；新增 `GET /api/quality/inspections/{id}/context`（工位、缺陷、经生产批次关联的配方版本、同设备前后 10 分钟报警、趋势窗口） | `QualityInsightTests.SummarySeparatesFirstPassFromFinalAndAddsProcessUnitDimension`；`QualityInsightTests.InspectionContextLinksProcessUnitRecipeAlarmsAndTrend`；`quality-workflow.spec.ts` 断言首检卡、工位表、上下文抽屉 |
| P2 交接班：接班先看什么 | 已完成 | `HandoverView.vue` 增加未解决采集异常、待处置不合格批次；配方异常改为 `attentionOnly` 结构化查询（`PartiallyApplied` 或失败/中止且有写入），不再按 message 文本匹配；配方/质量/采集异常均带记录级深链；帮助页与任务卡同步 | `handover.spec.ts` 断言两个新分项；`RecipeTests.DownloadsAttentionFilterReturnsOnlyPartialOrFailedWrites`；前端深链：`/traceability?tab=attempts&attemptSn=`、`/quality?tab=records&sn=`、`/recipes?downloadId=#downloads` |
| P3 趋势：在越限前发现变化 | 已完成（观察提示） | `HistoryAnalysis` 增加标准差、线性回归斜率、最大变化率；`TrendDriftService` 按持续时间 ≥10 分钟、偏离 ≥2σ、斜率方向一致生成 Observation；有 ≥2 个生产批次时使用批次池化基线，否则回退前置时间窗；`/api/history/drift` 与 `/api/history/drift/validation`；`TrendDriftPanel.vue` 观察列表、指标明细、影子校验；不写 `AlarmEvent`、不进声光/KPI | `TrendDriftTests.FindsSustainedDeviationAndReportsPotentialFalsePositiveProxy`；`TrendDriftTests.SustainedThresholdRequiresTenMinutes`（9 分钟不提示、10 分钟提示）；`HistoryAnalysisTests.AddsStandardDeviationSlopeAndMaximumRate`；`trends-usability.spec.ts` 打开漂移观察并断言观察提示 |

## 2. 本机门禁结果（2026-12-16）

| 门禁 | 结果 |
|---|---|
| `dotnet test tests/Scada.Engine.Tests -c Release` | 600 / 600 通过 |
| `dotnet test tests/Scada.Server.Tests -c Release` | 825 / 825 通过 |
| `dotnet test tests/Scada.Core.Tests -c Release` | 203 / 203 通过 |
| `dotnet test tests/Scada.Data.Tests -c Release` | 35 / 35 通过 |
| `npm run build` | 通过（含 bundle 预算） |
| `npm run test:unit` | 239 个 Vitest + 脚本门禁通过，`mock-contract` 566 处路由通过 |
| E2E `handover / recipes / quality-workflow / trends-usability` | 12 / 12 通过 |
| E2E `alarm-analytics / handover / quality-workflow / trends-usability` | 25 / 25 通过 |
| E2E `alarm-usability` | 3 / 3 通过 |
| `npm run lint` | 0 errors（71 条既有 warning） |
| `npm run check:hygiene` | any 0/0、console.log 0/0、token colors 0/0、超长模板行 15/15 |
| `npm run i18n:check` | 4826 keys / 320 files 通过 |
| `npm run api:types:check` | 契约一致，66 个同名手写 DTO 均登记漂移检查 |
| 后端英译门禁 | `LocalizationTests.EveryUserFacingBackendMessageHasAnEnglishTranslation` 通过 |

## 3. 决策与边界

- 报警根因提示是保守启发式：只覆盖“通讯/诊断报警先于同设备多个点位报警”的正例；条件不成立显示“无法判断首因”，不自动改报警。
- 趋势观察提示与正式报警严格分离；`/api/history/drift/validation` 的 `potentialFalsePositiveRate` 是“未关联报警”比例，不是有人工标注的真误报率，转正式规则前必须现场复核。
- “同工况基线”当前按生产批次池化；配方/班次维度的基线未实现，避免在缺少班次/配方历史标签时伪造同工况。
- 交接班仍是只读摘要，不含电子签字；本批只补齐数据源、结构化判定与记录级深链。
- 追溯扫码流水新增运行表，按运行痕迹保留；删除任务不清理该流水。

## 4. 外部依赖（未计入闭环）

1. 真实扫码枪 / TCP / 串口扫码到达与断线场景验证。
2. 真实 PLC 通讯中断演练，用于标定报警根因提示准确率。
3. 现场历史数据回放，用于确认趋势漂移阈值与误报率。
4. 值班人员试用交接班清单与诊断卡文案。
## 5. 现场/外部验证计划（未闭环）

| 证据编号 | 验证项 | 主责 | 验收门槛 | 状态 |
|---|---|---|---|---|
| EV-EXT-01 | 真实扫码枪 TCP/串口到达与断线 | 现场自动化 | 扫码到达、待触发、过期、清除各有流水；断开后重连不丢未过期 SN | 待现场 |
| EV-EXT-02 | 真实 PLC 通讯中断演练 | 现场电气 + 自动化 | 通讯中断先于 ≥2 个同设备点位报警时命中根因提示；无关报警不误归因 | 待现场 |
| EV-EXT-03 | 现场历史数据回放确认漂移阈值 | 工艺 + 质量 | 观察提示误报率与漏报率达到现场约定阈值，且每条提示可回溯基线 | 待现场 |
| EV-EXT-04 | 值班人员试用交接班清单与诊断卡 | 值班主管 | 四类必看项均能打开原记录；无“查不到但无解释”场景 | 待试用 |

## 6. 验证口径说明

- `ModelConfigurationTests` 的配置类计数保持 106/45：扫码流水表配置并入既有 `TraceabilityAttemptConfiguration`，没有通过改断言让数量测试变绿。
- 未发布配方下装契约：从未发布过（所有版本均为草稿）的 `version=0` 返回 400，提示先发布；已发布后停用/回退返回 409。`ControlConfirmationTests` 的确认凭据流程需先发布配方，属于测试夹具对齐产品契约（配方必须先发布才能检查/下装），不是放宽断言。
- 首轮 Server 全量测试中的 `AlarmAnalyticsApiTests.ReportTemplateWithAlarmKpiColumns` 与 `RecipeTests.CheckExposesToleranceLastDownloadAndStructuredRefusals` 在独立复跑时通过，属全量并行下的隔离/时序波动；最终 Server 全量为 825/825。

### 现场验证执行步骤

1. EV-EXT-01：选一台已启用 WebScan/TCP/串口任务，扫码后不触发，记录 `GET /api/traceability/pending-scans` 与 SN 履历中的“扫码到达”；在有效期内断开扫码枪再重连，确认待用 SN 未丢；等待过期，确认履历出现“扫码过期”；人工清除，确认出现“人工清除”。留证：接口响应、SN 履历截图、扫码器日志。
2. EV-EXT-02：在非生产时段断开一台 PLC 或停掉网关，制造通讯中断，再让同设备至少两个点位超时；打开报警页“分组排查”，确认首发为通讯/诊断报警且提示“优先检查通讯”，无关设备不出现该提示。留证：分组截图、原始报警 ID、时间差。
3. EV-EXT-03：选一条稳定工况的测点，导入至少 30 天历史；运行 `GET /api/history/drift` 与 `/api/history/drift/validation`；人工抽查观察提示，记录关联报警/未关联报警数量，与工艺、质量共同确认阈值后再决定是否转正式规则。留证：回放区间、基线样本数、误报/漏报清单。
4. EV-EXT-04：由值班主管按交接班清单逐项打开严重活动报警、采集异常、下装未知配方、待处置不合格批次；确认每条能打开原记录且文案可理解。留证：试用记录、问题清单、修订后的文案。

## 7. 网关离线补传恢复排查（改进项 10）

- 页面查看：网关列表“补传”列给出状态/待传批数/预计恢复时间；详情“离线缓存与容量”区显示补传进度、剩余队列表/剩余磁盘/剩余可暂存字节、实时/补传预算与中心负载、最近 60 秒分流、本地隔离数与恢复报告 `notes`；可点击“刷新恢复报告”重新拉取 `GET /api/gateways/{id}/recovery-report`。
- 中心负载为 `Busy`/`Overloaded` 时，网关会自动放大历史补传间隔并压低补传字节预算，优先保障实时上传；页面“上传预算”会显示是否已降速及生效间隔/字节预算。中心收件箱压力下降后（1 秒缓存刷新）下一次心跳回执会自动恢复。
- 网关本地异常隔离：命令行执行 `--Quarantine=list` 查看隔离项的序号、摘要、错误原因与时间；确认可废弃后执行 `--Quarantine=resolve --QuarantineId=<编号> --QuarantineResolution="<人工说明>"` 标记处理，原流编号与序号不变。
- 恢复报告提示“暂无可用的确认吞吐”时说明最近 60 秒没有补传确认流量且补传预算为 0，待有成功确认后会按实测吞吐给出 ETA。
- 与既有验收项的关系：改进项 10 在评审项 37（离线缓存容量、暂停区间、批次轨迹）基础上增加恢复轮次、隔离人工处理、负载调速与恢复报告；详细配置与验收对照见 `docs/gateway-offline-recovery.md`。

## 8. SLO、阈值告警与处理手册（2026-12-26，任务 7）

> 目标：异常发生时自动给出**结构化告警 + TraceId + 处理手册 + 处置建议 + 诊断包**，值班工程师按接口即可定位与处置，无需登录数据库。
> 自动化验收记录见 `docs/quality/slo-alerting-acceptance-2026-12-26.md`，实现入口：`SloCatalog`、`OperationalRunbooks`、`MetricAlertService`、`MetricThresholdStore`、`MetricsReport`、`MetricsEndpoints`、`WorkerHealthRegistry`。

### 8.1 现场入口

| 入口 | 权限 | 用途 |
|---|---|---|
| `GET /api/health` | 登录 | `warnings[]` 每条含 `code`、`message`、`severity`、`runbookId`、`runbookUrl`、`suggestedAction`、`traceId`、`diagnosticBundleUrl` |
| `GET /api/metrics/slos` | 系统权限（GlobalSystem） | 8 项 SLO 当前状态、SLI 值、错误预算、手册与诊断入口（`SloReport`） |
| `GET /api/metrics/alerts` | 系统权限（GlobalSystem） | 最近一次阈值评估：`findings[]`、`slos[]`、`evaluationTraceId`、`diagnosticBundleUrl` |
| `GET /api/metrics/thresholds` / `PUT /api/metrics/thresholds` | 系统权限 | 查看/更新阈值规则（修订号乐观锁；规则可绑定 `runbookId`） |
| `GET /api/metrics/runbooks`、`GET /api/metrics/runbooks/{id}` | 登录用户（含值班操作员） | 处理手册目录/单条手册（`steps`、`suggestedAction`、`relatedMetrics`）；未知 ID 返回 404 `runbook_not_found` |
| `GET /api/logs?traceId={traceId}` | 登录（按日志权限） | 按 TraceId 查同链路日志（模板见 `OperationalRunbooks.TraceLookupUrlTemplate`） |
| `GET /api/workers/health` | 登录 | Worker 健康快照，含 `runbookId`、`runbookUrl`、`suggestedAction`、`traceId`（最近失败链路） |
| `POST /api/maintenance/diagnostics` | 系统权限 | 导出诊断包 ZIP（响应头 `X-Trace-Id`） |
| `GET /metrics` | 指标令牌或系统权限 | Prometheus 文本（含 `scada_slo_*` 与 `scada_collector_poll_timeouts_total`） |

### 8.2 SLO 定义与判定口径

| SLO ID | 名称 | SLI（Prometheus 指标） | 统计口径 / 窗口 | 目标（达标线） | 风险线（at-risk） | 处理手册 |
|---|---|---|---|---|---|---|
| `device-online-rate` | 设备在线率 | `scada_slo_device_online_ratio` | 在线设备 / 设备总数；当前快照；无设备时为 NaN | ≥ 0.99（99%） | < 0.995（错误预算消耗过半） | `device-online-rate` |
| `collection-timeout-rate` | 采集超时率 | `scada_slo_collection_timeout_rate`（明细 `scada_collector_poll_timeouts_total{protocol}`） | 超时失败轮次 /（polls + failures）；进程启动以来累计；无样本 NaN | ≤ 0.01（1%） | > 0.005 | `collection-timeout` |
| `history-write-latency` | 历史写入延迟 | `scada_slo_history_write_latency_ms` | 最近一次 `history.write` 耗时（`scada_db_operation_duration_last_ms{operation="history.write"}`）；无样本 NaN | ≤ 1000 ms | > 500 ms | `history-write-latency` |
| `alarm-ack-delay` | 报警确认延迟 | `scada_slo_alarm_ack_delay_seconds` | 最近 24 小时已确认非演练报警平均延迟（最多采样 1000 条）；无样本 NaN | ≤ 60 s | > 30 s | `alarm-ack-delay` |
| `control-success-rate` | 控制命令成功率 | `scada_slo_control_success_rate` | 控制成功 / 控制请求总数；进程启动以来累计；无请求 NaN | ≥ 0.98（98%） | < 0.995 | `control-success-rate` |
| `gateway-backlog` | 网关补传积压阈值 | `scada_gateway_pending_batches_total` | 所有网关心跳上报待上传批次数合计；当前快照 | ≤ 1000 批 | > 500 批 | `gateway-backlog` |
| `disk-days-until-warn` | 磁盘预计可用天数阈值 | `scada_history_days_until_disk_warn` | 按近期历史净增长预测的距磁盘告警阈值天数；预测不可用 NaN | ≥ 14 天 | < 30 天 | `disk-capacity` |
| `certificate-expiry-days` | 证书剩余有效期阈值 | `scada_certificate_min_days_to_expiry` | 纳管证书最小剩余天数；无证书/无扫描为 NaN（不告警） | ≥ 30 天 | < 60 天 | `certificate-expiry` |

- 状态：`healthy`（达标且未进风险线）、`at-risk`（达标但进入风险线，即错误预算消耗过半）、`breached`（未达标）、`no-data`（指标缺失或 NaN，不误报、不伪造 0）。
- 错误预算剩余比例 `errorBudgetRemainingRatio`：`gte` 型 = `1 - (target - value) / (1 - target)`；`lte` 型 = `1 - (value - target) / target`，截断到 `[0,1]`，保留 4 位小数。
- `GET /api/metrics/slos` 返回 `evaluatedTs / traceId / diagnosticBundleUrl / slos[] / statusLabels`；每项含 `id`、`name`、`description`、`sliMetric`、`sliUnit`、`sliValue`、`targetComparator`、`target`、`status`、`errorBudgetRemainingRatio`、`window`、`runbookId`、`runbookUrl`、`docAnchor`、`suggestedAction`、`diagnosticBundleUrl`、`relatedMetrics`、`evaluatedTs`、`traceId`。
- 告警联动：SLO 为 `at-risk`/`breached` 且同一 SLI 未被阈值规则命中时，`/api/health` 额外生成 `code=slo_{sloId}_{status}` 的结构化告警（`at-risk` 为 `warning`、`breached` 为 `critical`），同样携带手册、处置建议、TraceId 与诊断包 URL。
- 无证书时 `scada_certificate_min_days_to_expiry` 输出 `NaN`（不再用 `-1` 哨兵），避免“未纳管证书”被 `<30 天/<7 天` 默认规则误报。

### 8.3 默认阈值规则（新增 10 条，全部规则绑定处理手册）

默认规则共 19 条（原 9 条 + 现场 SLO/阈值 10 条），保存在 `{ConfigDbPath 同目录}/metric-thresholds.json`；每条规则带 `runbookId`（以字母/数字开头、≤64 位字母/数字/下划线/连字符，非法值 400 `metric_threshold_invalid`；评估时未知 ID 回退 `metric-threshold-generic`）。

| 规则 ID | 指标 | 条件 | 级别 | 处理手册 |
|---|---|---|---|---|
| `slo-device-online-rate` | `scada_slo_device_online_ratio` | `< 0.99` | critical | `device-online-rate` |
| `slo-collection-timeout-rate` | `scada_slo_collection_timeout_rate` | `> 0.01` | critical | `collection-timeout` |
| `slo-history-write-latency` | `scada_slo_history_write_latency_ms` | `> 1000` | warning | `history-write-latency` |
| `slo-alarm-ack-delay` | `scada_slo_alarm_ack_delay_seconds` | `> 60` | warning | `alarm-ack-delay` |
| `slo-control-success-rate` | `scada_slo_control_success_rate` | `< 0.98` | critical | `control-success-rate` |
| `gateway-pending-batches` | `scada_gateway_pending_batches_total` | `> 1000` | warning | `gateway-backlog` |
| `disk-days-until-warn` | `scada_history_days_until_disk_warn` | `< 14` | warning | `disk-capacity` |
| `disk-days-until-warn-critical` | `scada_history_days_until_disk_warn` | `< 7` | critical | `disk-capacity` |
| `certificate-min-days` | `scada_certificate_min_days_to_expiry` | `< 30` | warning | `certificate-expiry` |
| `certificate-min-days-critical` | `scada_certificate_min_days_to_expiry` | `< 7` | critical | `certificate-expiry` |

原有 9 条默认规则的 `runbookId` 映射：`control-failures` / `control-interlock-failures` → `control-failure`；`history-write-failures` / `history-spool-bytes` → `history-write-failure`；`history-query-rejected` → `history-write-latency`；`alarm-flood-active` → `alarm-flood`；`gateway-dead-letters` / `gateway-pending-bytes` → `gateway-backlog`；`disk-free-ratio` → `disk-capacity`。

### 8.4 结构化告警字段

`/api/health` 的 `warnings[]`（同一结构也用于 `MetricAlertService.HealthWarnings()`、`SystemWarning`、诊断包 `health.json`）：

```json
{
  "code": "metric_threshold_gateway-pending-batches",
  "message": "指标阈值告警：…；处置建议：…；处理手册：/api/metrics/runbooks/gateway-backlog",
  "severity": "warning",
  "runbookId": "gateway-backlog",
  "runbookUrl": "/api/metrics/runbooks/gateway-backlog",
  "suggestedAction": "查看网关恢复报告、中心收件箱与上行带宽，优先保障实时上传并处理死信。",
  "traceId": "0123456789abcdef0123456789abcdef",
  "diagnosticBundleUrl": "/api/maintenance/diagnostics"
}
```

- `code` 约定：`metric_threshold_{ruleId}` 阈值规则命中；`slo_{sloId}_{status}` SLO 风险/违约；`worker_{name}_circuit_open` / `worker_{name}_queue_full` Worker 熔断/队列满（队列满映射到 `gateway-backlog` 手册，其余为 `worker-circuit-open`）。旧调用方不传新字段时保持兼容（字段为 `null`）。
- `GET /api/metrics/alerts` 返回 `MetricAlertEvaluation`：`evaluatedTs`、`revision`、`samples`、`rulesEvaluated`、`findings[]`、`evaluationTraceId`、`slos[]`、`diagnosticBundleUrl`；每条 `MetricAlertFinding` 含 `ruleId`、`metric`、`labels`、`value`、`comparator`、`threshold`、`severity`、`message`（内含“处置建议”与“处理手册”）、`runbookId`、`runbookUrl`、`suggestedAction`、`traceId`、`diagnosticBundleUrl`。
- 每次评估生成一个 32 位十六进制 TraceId（沿用当前 Activity TraceId，否则随机），同一次评估的 `evaluationTraceId` 与全部 findings / SLO 告警一致；`MetricAlertService` 命中时写 Warning 日志，日志含 `traceId` 与诊断包地址。
- `/api/workers/health` 的 `workers[]` 在 `WorkerHealthEntry` 末尾追加 `runbookId`、`runbookUrl`、`suggestedAction`、`traceId`、`diagnosticBundleUrl`；`traceId` 为最近一次失败链路（沿用当前 Activity 或随机生成）。

### 8.5 处理手册目录（`/api/metrics/runbooks/{id}`，共 13 条）

每条手册含 `id/title/url/docAnchor/category/summary/suggestedAction/steps/relatedMetrics`；接口不可用时可按下方锚点在文档中查阅（步骤与代码 `OperationalRunbooks` 同步维护）。相关告警中的 `runbookUrl` 直接指向 API。

<a id="runbook-device-online-rate"></a>
**`device-online-rate` — 设备在线率低于 SLO**
1. 打开 `/api/health` 或设备诊断，确认 offline 设备列表、最近错误与最后成功采集时间。
2. 按协议检查链路：网线/交换机、PLC 是否运行、串口/USB 转 RS485 是否松动；网关设备查看恢复报告与离线队列。
3. 对单台设备执行诊断探测，核对 `scada_device_online`、`scada_device_comm_failures_total`、`scada_collector_poll_timeouts_total`。
4. 恢复后确认设备回到 online 且连续采集正常；仅个别点位异常时转入测点质量与地址排查。

<a id="runbook-collection-timeout"></a>
**`collection-timeout` — 采集超时率超过 SLO**
1. 查看 `/api/health` 中设备离线/错误与设备诊断的通信耗时 P95、超时次数、总线等待。
2. 核对 `scada_collector_poll_timeouts_total{protocol}`、`scada_collector_poll_failures_total`、`scada_collector_read_failure_ratio`。
3. 检查串口参数（波特率/校验/站号）、共享通道是否被慢设备占用、设备 `TimeoutMs` 是否过短。
4. 修复后观察超时率回落；单设备慢响应时确认自适应降速与慢设备隔离生效。

<a id="runbook-history-write-latency"></a>
**`history-write-latency` — 历史写入延迟超过 SLO**
1. 查看 `scada_slo_history_write_latency_ms`、`scada_db_operation_duration_last_ms{operation="history.write"}` 与 `scada_history_writer_*`。
2. 检查 `/api/health` 的 historySpool、historyWriter 降级标记与磁盘可用空间，确认是否已自动溢写暂存。
3. 确认数据库后端（SQLite/PostgreSQL）进程与连接池状态，排查备份/迁移/杀毒软件是否占用磁盘 IO。
4. 持续降级时保持采集与暂存运行，按 `docs/history-backends.md` 处理数据库后观察自动补传与恢复耗时。

<a id="runbook-alarm-ack-delay"></a>
**`alarm-ack-delay` — 报警确认延迟超过 SLO**
1. 查看 `scada_slo_alarm_ack_delay_seconds`、`scada_alarms_unacknowledged` 与按等级的 `scada_alarms_active`。
2. 检查报警页/声光通知/通知发件箱是否失败（`scada_notification_outbox_failed`、`scada_alarm_notifications_failed_total`）。
3. 处于报警洪水时按报警洪水分析先处理根因报警并核对被抑制清单。
4. 恢复值班或通知后确认平均确认延迟回落，并在交接班记录未确认报警处置。

<a id="runbook-control-success-rate"></a>
**`control-success-rate` — 控制命令成功率低于 SLO**
1. 查看 `scada_slo_control_success_rate`、`scada_control_failed_total`、`scada_control_rejected_total`、`scada_control_device_timeouts_total`。
2. 在控制页/命令跟踪按 CorrelationId/TraceId 查看单条命令的预检查拒绝、挂牌、模式与回执。
3. 核对设备控制权（Local/Remote）、挂牌（NoOperate/Maintenance）、联锁许可与现场设备状态。
4. 对结果未知的命令先核对设备实际状态，**禁止直接重发**；排除现场原因后确认成功率回升。

<a id="runbook-gateway-backlog"></a>
**`gateway-backlog` — 网关补传积压超过阈值**
1. 查看 `scada_gateway_pending_batches_total`、`scada_gateway_pending_bytes_total`、`scada_gateway_dead_letters`。
2. 打开网关详情查看补传状态/预计恢复时间，或调用 `GET /api/gateways/{id}/recovery-report`。
3. 检查中心收件箱积压与死信、网络链路与网关磁盘容量，确认是否需要扩容或排查上传预算限速。
4. 确认积压持续下降；死信按网关隔离与死信处置流程恢复，不要直接清空队列。

<a id="runbook-disk-capacity"></a>
**`disk-capacity` — 磁盘预计可用天数不足**
1. 查看 `scada_history_days_until_disk_warn`、`scada_disk_free_bytes` / `scada_disk_free_ratio`、`scada_history_growth_bytes_per_day`。
2. 查看 `/api/health` 的 historyCapacity 与磁盘告警，确认占用来自历史库、归档包、暂存还是备份。
3. 按保留策略执行历史清理/归档或扩容磁盘；**不要在服务运行时手工删除 SQLite/PostgreSQL 数据文件**。
4. 处理后在系统健康页确认预计天数回升且历史写入未降级。

<a id="runbook-certificate-expiry"></a>
**`certificate-expiry` — 证书剩余有效期不足**
1. 查看 `scada_certificate_min_days_to_expiry`、`scada_certificates_expiring` / `scada_certificates_expired` 与 `/api/health` 证书告警。
2. 在系统/安全页确认到期证书的主体、用途与路径，按证书管理流程生成或续签。
3. 替换服务证书或网关证书并重载/重启相关组件，确认客户端与网关握手成功。
4. 确认 `scada_certificate_min_days_to_expiry` 恢复到预警天数以上、过期证书数归零。

<a id="runbook-history-write-failure"></a>
**`history-write-failure` — 历史写入失败**
1. 查看 `scada_history_writer_db_failures_total`、`scada_history_writer_degraded`、`scada_history_spool_pending_bytes`、`scada_history_lost_samples_total`。
2. 导出诊断包（`/api/maintenance/diagnostics`）查看 `health.json`、`db-check.json`、历史缺口与日志。
3. 确认磁盘空间、数据库文件完整性与数据库进程；磁盘满/损坏按对应告警处理，禁止直接覆盖损坏文件。
4. 修复后观察 `scada_history_write_rate_per_second` 与 `scada_history_writer_reconciliation_unaccounted` 归零。

<a id="runbook-control-failure"></a>
**`control-failure` — 控制失败或联锁拒绝**
1. 查看 `scada_control_failed_total`、`scada_control_interlock_failures_total`、`scada_control_device_timeouts_total` 与告警中的 TraceId。
2. 在控制页/命令跟踪按命令编号或 TraceId 查看拒绝原因、设备控制权、挂牌与联锁条件。
3. 现场核对设备实际位置与反馈；结果未知的命令不得直接重发，需人工确认后按流程处理。
4. 故障排除后确认控制成功率与失败计数不再增长，并在操作日志留痕。

<a id="runbook-alarm-flood"></a>
**`alarm-flood` — 报警洪水激活**
1. 查看 `scada_alarm_flood_active_areas`、`scada_alarm_flood_suppressed`、`scada_alarm_flood_raises{area}`。
2. 在报警分析页打开“洪水根因”面板，按首发报警与因果链处理根设备。
3. 核对被抑制/暂挂报警，确保 Critical 报警未被静默；根因消除后确认洪水状态退出。

<a id="runbook-worker-circuit-open"></a>
**`worker-circuit-open` — 后台服务熔断**
1. 查看 `/api/workers/health` 的 `LastError`、连续失败次数与队列深度，确认 `/ready` 是否 503。
2. 导出诊断包查看 `health.json`、`metrics.prom` 与同一 TraceId 的日志。
3. 针对根因处理数据库/磁盘/依赖服务或配置；核心安全路径故障时保持设备安全状态，不要重复下发控制。
4. 修复后确认 Worker 回到 Healthy、`/ready` 恢复 200。

<a id="runbook-metric-threshold-generic"></a>
**`metric-threshold-generic` — 通用指标阈值告警**
1. 记录告警中的指标名/标签/当前值与阈值，并复制 TraceId。
2. 调用 `GET /api/metrics` 或查看诊断包 `metrics.prom` 核对该指标趋势与关联指标。
3. 调用 `POST /api/maintenance/diagnostics` 获取诊断包，按 TraceId 在日志中检索同链路错误。
4. 按关联模块手册处理；阈值不合理时经评审后在 `PUT /api/metrics/thresholds` 调整规则。

### 8.6 现场排查流程（无需登录数据库）

1. **接收告警**：从 `/api/health` 的 `warnings[]`、监控转发或页面告警条目中记录 `code`、`traceId`、`runbookId`、`suggestedAction`、`diagnosticBundleUrl`。
2. **打开手册**：`GET /api/metrics/runbooks/{runbookId}`（或直接访问 `runbookUrl`），按 `steps` 逐条处置；若 `runbookUrl` 返回 404（ID 拼写错误），改用 `GET /api/metrics/runbooks` 目录查找；阈值规则中未知的 `runbookId` 在评估时自动回退 `metric-threshold-generic`。
3. **核对 SLO 与命中项**：`GET /api/metrics/slos` 看 8 项 SLO 的当前 SLI、状态与错误预算；`GET /api/metrics/alerts` 看命中规则的 `metric/labels/value/threshold/severity`。
4. **查同链路日志**：`GET /api/logs?traceId={traceId}`（或页面日志检索粘贴 TraceId），确认故障前因后果与是否同一进程/请求链路。
5. **导出诊断包留证/升级**：`POST /api/maintenance/diagnostics`，记录响应头 `X-Trace-Id`，将 ZIP 交二线/厂商。
6. **恢复确认**：处置后再次查看 `/api/health` 告警是否消失、`/api/metrics/slos` 对应 SLO 是否回到 `healthy`、`/ready` 是否 200；若为阈值不合理，经评审后在 `PUT /api/metrics/thresholds` 调整（写审计 `TargetType=MetricThreshold`）。

### 8.7 诊断包内容（`POST /api/maintenance/diagnostics`）

除原有 `manifest.json`、`health.json`、`db-check.json`、`notifications.json`、`alarms.json`、`history-gaps.json`、脱敏日志外，包含：

- `metrics.prom`：导出瞬间完整 Prometheus 指标文本（含 5 个 `scada_slo_*` 核心 SLI、`scada_collector_poll_timeouts_total{protocol}`）；
- `metric-thresholds.json`：当前阈值配置与修订（含每条规则 `runbookId`）；
- `metric-alerts.json`：最近一次评估（`evaluationTraceId`、`findings[]` 含 `runbookId/runbookUrl/suggestedAction/diagnosticBundleUrl`、`slos[]` 8 项、`diagnosticBundleUrl`）；
- `runbooks.json`：`diagnosticBundleUrl`、`traceLookupUrlTemplate` 与 13 条处理手册全文（`steps`、`suggestedAction`、`relatedMetrics`）。

即：一次导出即包含告警、TraceId、SLO 状态与处理手册，工程师不需要登录数据库即可排查。

### 8.8 故障注入验收（自动化）

用例：`tests/Scada.Server.Tests/SloAlertingTests.cs`（`SloCatalogTests` 3 个 Fact + `SloAlertingApiTests` 1 个 Fact）。

1. 系统管理员 `PUT /api/metrics/thresholds` 注入必定命中的规则：`fault-gateway-backlog` → `scada_gateway_pending_batches_total gte 0`（critical，绑定 `runbookId=gateway-backlog`）。
2. 触发 `MetricAlertService.EvaluateAsync()`：断言 `MetricAlertFinding` 含 32 位 TraceId、`runbookUrl=/api/metrics/runbooks/gateway-backlog`、非空 `suggestedAction`、`diagnosticBundleUrl=/api/maintenance/diagnostics`，消息含“处置建议/处理手册”；`evaluation.Slos` 为 8 项。
3. 断言结构化健康告警 `metric_threshold_fault-gateway-backlog` 与 `/api/health` 的 `warnings[]` 条目携带同一 TraceId、`runbookUrl`、`diagnosticBundleUrl`；`/api/metrics/alerts` 与 `/api/metrics/slos` 返回一致结果。
4. 普通值班用户 `opA` 可读 `/api/metrics/runbooks/gateway-backlog`、`/api/metrics/runbooks`（≥10 条），未知 ID 返回 404。
5. 管理员 `POST /api/maintenance/diagnostics`：ZIP 含 `metric-alerts.json`、`metric-thresholds.json`、`runbooks.json`、`metrics.prom`；`metric-alerts.json` 的 `evaluationTraceId` 与 `findings` 富化字段、`slos` 数量（8）正确，`runbooks.json` 含 `gateway-backlog` 与 `scada_gateway_pending_batches_total`，`metrics.prom` 含 5 个核心 `scada_slo_*` SLI 且无样本时为 `NaN`。

本机执行结果（2026-12-26，Debug）：新增 4/4 通过；关联回归（`ObservabilityGovernanceTests`、`MetricsReportTests`、`ConsistencyAndWorkerIsolationTests`、`DiagnosticServiceTests`、`EndpointRegistrationTests`、`EndpointArchitectureTests` + 新增用例）36/36 通过。详见验收记录。

### 8.9 口径与边界

- SLO 评估为**当前快照 / 进程累计口径**（报警确认延迟为最近 24 小时样本均值），不是多日滚动 SLI 历史；需要长期窗口时由外部 Prometheus 对导出的 `scada_slo_*` 指标做 `avg_over_time`/`increase` 计算。
- 指标缺失/`NaN` 一律 `no-data` 且不生成告警，避免无设备、无采集样本、无证书、无历史写入样本时误报；无证书时证书剩余天数指标输出 `NaN` 而非 `-1`。
- 阈值规则与 SLO 告警可能指向同一故障：同一 SLI 被阈值规则命中时只保留阈值 finding 的告警，不重复生成 `slo_{id}_{status}`；`at-risk` 未达阈值时仍会生成 SLO 预警，提示错误预算已消耗过半。
- 本次故障注入为**测试内阈值规则注入**（不破坏真实磁盘、证书或数据库）；真实磁盘写满、证书到期替换、网关长时间断网等现场演练按第 5 节外部验证流程另行留证。
- 结构化手册字段覆盖**阈值告警（`metric_threshold_*`）、SLO 告警（`slo_*`）与 Worker 健康告警（`worker_*`）**；`SystemWatch` 既有的其他健康项保持原有 `code/message/severity` 结构不变（可选字段为 `null`）。
- 处理手册 URL 为服务相对路径（`/api/metrics/runbooks/{id}`、`/api/maintenance/diagnostics`、`/api/logs?traceId=...`），由前端/网关拼接站点基址；`runbooks` 接口要求登录，`slos/alerts/thresholds` 要求系统权限，未知 `runbooks/{id}` 返回 404 `runbook_not_found`。
