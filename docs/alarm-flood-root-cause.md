# 报警洪水分析与根因定位（改进项 11）

面向维修人员的只读分析能力：在现有报警引擎、边沿回放与洪水抑制之上，把短时间内的密集报警按设备上下游关系聚合成关联组，优先给出**可能的首发原因**，同时完整保留每一条原始报警。

## 1. 数据模型（配置库）

迁移：`20261222003338_AddAlarmFloodAnalysis`（`src/Scada.Data/Migrations/Config`）。

| 表 | 实体 | 关键字段 | 说明 |
|---|---|---|---|
| `DeviceDependencies` | `DeviceDependency` | `UpstreamDeviceId`、`DownstreamDeviceId`、`Relation`、`Note`、`Enabled`、`UpdatedTs`、`UpdatedBy` | 设备上下游依赖。`(Upstream, Downstream)` 唯一索引；写入时校验设备存在、禁止自依赖、禁止重复、DFS 环检测；删除设备不级联、依赖保留，分析时忽略不存在设备。 |
| `MaintenanceKnowledge` | `MaintenanceKnowledge` | `Title`、`DeviceId?`、`RuleId?`、`Keywords`、`Cause`、`Action`、`Reference`、`Enabled`、`UpdatedTs`、`UpdatedBy` | 维修知识。匹配口径为 AND：填写了的设备、规则、关键词（逗号/分号拆分，任一命中消息即算关键词命中）必须全部匹配；至少填写设备、规则、关键词之一，且 `Cause`/`Action` 至少一项。 |

两者均实现 `IAuditedEntity`，通过配置审计记录变更；写接口同时标记 `MarkConfigurationWrite()` 并执行 `Permission.Configure`（设备依赖要求上下游设备都可配置，维修知识绑定设备时要求该设备可配置）。

## 2. 分析算法

核心为纯函数 `AlarmFloodAnalyzer.Analyze`（`src/Scada.Engine/Alarms/AlarmFloodAnalysis.cs`），服务 `AlarmFloodAnalysisService` 负责从运行库/配置库取数，不修改任何原始报警。

1. **取数与过滤**：按 `StartTs ∈ [from, to)` 读取报警事件，默认排除 `Simulated`（可显式包含），最多 `AlarmAnalyticsMaxRows`（限制在 1000–20000）条，超出标记 `Truncated`；按既有区域/等级/规则/类别可见性过滤。关联组分析与抖动统计不受 `deviceId`/`groupId` 二次裁剪影响，保证组内上下文完整。
2. **关联组**：事件按 `StartTs, Id` 排序；新事件与已有组内**时间窗内**（默认 10 分钟，1–120 分钟可调）的任一成员设备相同，或在依赖图中存在上下游可达路径（无向）时并入最近一组。组 ID 为 `g-{首条事件ID}`。
3. **首发与根因候选**：组内每台设备取最早事件（同设备后续报警为衍生）；**根设备**是组内没有上游设备（祖先）出现的设备；根设备的最早事件为根因候选，其中优先 `FirstOut`，其次 `FirstUp`，否则取最早一条作为 `PrimaryRootCause`。定位依据 `rootCauseBasis` 取值：`single`（单条）、`same_device_earliest`（同设备最早）、`upstream_earliest`（上游设备最早）、`earliest`（多根/无依赖时最早）。
4. **衍生关系**：同设备后续报警指向该设备前一条报警；跨设备报警指向最近上游设备的前一条事件（无则取主根因），生成 `links` 与 `derivedFromEventId`；`chainEventIds` 按“主根因在前，其余按时间/ID”排列因果链。
5. **停机时间**：每条报警 `durationMs = (endTs ?? now) - startTs`；若存在已确认且关联该报警的 OEE 停机事件（`DowntimeEvents.AlarmEventId`），`downtimeMs` 取 OEE 关联停机时长并标记 `oeeDowntimeMs`，否则回退为自身持续时长；关联组 `downtimeMs = 组末事件结束时间 - 首条事件开始时间`，未恢复则以查询时刻计并标记 `ongoing`。
6. **频繁抖动统计**：按规则、测点、设备或消息归并同一报警源，复用 `AlarmAnalytics.ChatterEpisodes`（`chatterCount` 次 / `chatterWindowSec` 秒，阈值取报警分析阈值配置），输出触发次数、抖动次数、窗口内最大次数、已有 `Chattering` 标记数及 `frequent`。
7. **处理建议**：根因候选事件附带规则自身 `Cause/Action`、匹配的启用维修知识、以及根因设备已完成且带 `Resolution` 的历史工单（最多 3 条）；普通事件返回规则与知识建议。
8. **洪水标记**：`eventCount > floodThreshold`（`Scada:AlarmFloodThreshold`，默认 10）的多人关联组标记 `isFlood`；`criticalCount`、`suppressedCount` 独立统计，被抑制事件与关键报警始终保留在 `events` 明细中，不会被聚合隐藏。

## 3. API

| 方法与路径 | 权限 | 说明 |
|---|---|---|
| `GET /api/alarms/flood-analysis` | `View` | 查询参数：`from`、`to`（默认最近 24h，最长 366 天）、`deviceId`、`groupId`、`windowMinutes`（1–120，默认 10）、`includeSimulated`。返回 `AlarmFloodAnalysisResult`：`summary`、`groups`（含 `events`、`links`、`chainEventIds`、首发字段、停机时长）、`chatter`。占用 MES 查询预算。`deviceId` 过滤保留组内其它设备上下文事件；`groupId` 精确查看单个关联组。 |
| `GET /api/alarms/flood-dependencies` | `View` | 仅返回两端设备均可见的依赖（附设备名）。 |
| `POST/PUT/DELETE /api/alarms/flood-dependencies[/{id}]` | `Configure` | 新增/修改/删除设备依赖，写配置审计。 |
| `GET /api/alarms/maintenance-knowledge` | `View` | 按设备/规则/关键词的区域可见性过滤维修知识（附设备名、规则消息）。 |
| `POST/PUT/DELETE /api/alarms/maintenance-knowledge[/{id}]` | `Configure` | 维护维修知识，写配置审计。 |

## 4. 前端

- `web/src/api/alarmFlood.ts`：分析、依赖、维修知识的类型与请求封装。
- `web/src/components/AlarmFloodPanel.vue`：独立筛选（时间范围、设备、关联组、时间窗、是否含仿真）；顶部汇总卡片；**关联组表默认优先展示“可能的首发原因”**，下方选中组详情依次为根因卡片（消息/设备/等级/依据/停机时长）、因果链、处理建议（规则/维修知识/历史工单）以及该组全部原始报警明细（角色标签、是否已确认、抑制/首发等原始标记、持续与停机时长）；另有“全部原始报警”平铺表与“频繁抖动统计”表；配置权限用户可打开设备依赖与维修知识管理对话框。
- 入口：报警分析页（`AlarmAnalyticsView.vue`）新增“洪水根因”页签，懒加载该面板，不改变现有页签请求行为。

## 5. 验收对照

| 验收标准 | 实现/验证 |
|---|---|
| 10 秒内产生 1000 条报警，系统无崩溃 | `tests/Scada.Endurance.Tests/AlarmFloodEnduranceTests.cs` 新增 `ThousandAlarmsWithinTenSeconds_AreAllTraceableAndSurviveFloodAnalysis`：10 设备 × 100 规则一次发布 1000 条报警，`Stopwatch ≤ 10s`、事件/审计/报警活动各 1000 条且 ID 一一对应，洪水抑制生效且 Critical 未被抑制，分析器保留全部事件并完成统计。 |
| 所有应记录的报警事件均可追溯 | 原始 `AlarmEvents` 与 `AlarmActivities(raise)` 一一对应；分析输出 `events` 原样带出每条事件 ID、状态、抑制/确认/首发标记；分析只读不修改数据库。 |
| 可按设备、时间和关联组查看 | `GET /api/alarms/flood-analysis` 的 `from/to`、`deviceId`（保留组内上下文）、`groupId` 过滤；`AlarmFloodApiTests.AnalysisEndpointLocatesRootCauseFiltersByDeviceTimeAndGroupAndKeepsAllRawAlarms` 覆盖按时间截断后首发随窗口变化、按设备与按组查询。 |
| 聚合不会自动确认原始报警 | 分析器不写库；`AlarmFloodAnalysisTests` 与 Server 测试断言分析前后 `AckTs` 均为空、状态保持未确认；页面显示“未确认（保留原始）”。 |
| 高优先级报警不能因聚合而被隐藏 | 被抑制事件与 Critical 事件均保留在组明细和全部原始报警表中；测试断言 `Critical` 计数与 `suppressed` 明细。 |
| 预设因果关系测试场景正确定位首发报警 | 5 级因果链“气源压力不足 → 气缸动作超时 → 夹具夹紧失败 → 工站运行中断 → 整线停止”：`AlarmFloodAnalysisTests` 纯分析器测试、`AlarmFloodEngineAnalysisTests`（真实 `AlarmEngine` + 边沿总线 + 洪水抑制）与 `AlarmFloodApiTests` 均断言首发为“气源压力不足”、`rootCauseBasis=upstream_earliest`、`chainEventIds` 顺序正确、其余 4 条为衍生。 |
| 维修知识关联与处理建议 | `AlarmFloodApiTests.MaintenanceKnowledgeCrudAttachesAdviceAndRespectsPermissions` 覆盖知识 CRUD、区域权限、分析结果建议附带维修知识与 400/403 校验。 |

## 6. 边界与说明

- 仅分析 `[from, to)` 内的事件；跨查询区间边界的关联需要扩大查询范围。
- 依赖关系是配置声明，不做设备拓扑自动发现；多根因（多个互不依赖的根设备）时全部标为 `rootCandidate`，页面按 FirstOut/FirstUp/最早时间选主根因并保留其它候选。
- 单组事件数受全局 `maxRows` 上限影响，超限在结果中明确 `truncated=true`，不会静默丢弃统计信息。
- `Scada:AlarmFloodThreshold` 可在站点设置中调整洪水关联组阈值；抖动阈值复用报警分析阈值。