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
