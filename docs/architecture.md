# 架构说明

> 适用基线：`main` @ `faf45d8`（当前统一基线以 `build-info.json` 与 `docs/quality/status.md` 为准；迁移链与落地步骤见 `docs/quality/landing-plan-2026-12-25.md`）；随代码演进更新。本文只描述当前事实，不写未来设想（路线图见 `docs/roadmap.md`）。

## 1. 定位与运行形态

Scada 是一套单站点优先的工业监控平台，由以下进程/组件构成：

- **服务端进程**（`Scada.Server`）：承载 REST API、SignalR 实时推送、HMI、报警/计算/历史引擎、网关中心、主备协调与 MCP/AI 接口，默认监听 HTTP（`Kestrel`，常见端口 5080，生产需 TLS 或反向代理）。
- **网关进程**（`Scada.Gateway.Host`）：部署在现场边缘，采集本地设备并把数据暂存上传到服务端；支持 Windows Service 与 Linux systemd 部署脚本。
- **脚本工作进程**（`Scada.ScriptWorker`）：由服务端按需拉起的独立进程，通过匿名管道执行 C# 脚本的编译与运行。
- **桌面客户端**（`Scada.Desktop`）：Windows 启动器/托盘 + WebView2 壳，加载 Web 前端，负责心跳、单实例、版本门禁与主备切换提示。
- **Web 前端**（`web/`）：Vue 3 SPA 与 HMI 设计器，通过 `/api/*` 与 `/hubs/realtime` 与服务端交互。

## 2. 模块与职责

| 项目 | 职责 | 允许依赖 | 关键入口 |
|---|---|---|---|
| `Scada.Core` | 领域实体、枚举、模型、接口、配置校验、计算与脚本协议、安全/许可基础 | 无 | `Entities/`、`Models/`、`Interfaces/`、`Options/` |
| `Scada.Protocols` | 协议帧编解码与寄存器值转换 | Core | `Modbus/`、`S7/`、`Dnp3/`、`Iec104/` |
| `Scada.Data` | EF Core 上下文、迁移、审计、演示/初始化数据 | Core | `Configurations/`、`Migrations/`、`Auditing/` |
| `Scada.Collector` | 设备驱动（Modbus/S7/OPC UA/MQTT/BACnet/串口/厂商协议）、`DeviceWorker` 调度、写入校验、驱动插件 | Core、Protocols | `CollectorEngine.cs`、`DeviceWorker.cs` |
| `Scada.Engine` | 实时缓存与总线、报警、计算任务、历史写入与聚合、控制命令、OEE/SPC/报表/追溯、维护与诊断 | Core、Data | `Realtime/`、`Alarms/`、`Calculations/`、`History/`、`Control/` |
| `Scada.Server` | API 端点、授权、Hubs、HMI 画面、网关中心、主备、外部 REST、MCP、AI | Core、Protocols、Data、Collector、Engine | `Endpoints/`、`Auth/`、`Hubs/`、`Mcp/`、`Ha/` |
| `Scada.Gateway` | 网关本地 Outbox 暂存、遥测上传、命令日志 | Core | `GatewayAgentStore.cs`、`GatewayTelemetryUploader.cs` |
| `Scada.Gateway.Host` | 网关可执行宿主、配置校验、采集运行时 | Gateway、Collector | `Program.cs`、`GatewayAgentService.cs` |
| `Scada.ScriptWorker` | Roslyn 编译缓存、脚本策略与执行 | Core | `Program.cs`、`ScriptPolicy.cs` |
| `Scada.Desktop` | 桌面启动器、托盘、WebView2 宿主、心跳与故障切换 | Core | `Program.cs`、`App/`、`Runtime/` |

## 3. 依赖规则

- 依赖方向自上而下：`Server → Engine/Collector → Data/Protocols → Core`，`Core` 不引用任何项目或 NuGet 包（`Scada.Core.Tests.ArchitectureTests` 亦在守护）。
- `Gateway.Host → Gateway + Collector`；`ScriptWorker`、`Desktop` 只依赖 `Core`。
- 项目引用白名单由 `tools/ci/check-architecture.mjs` 在 CI 中强制；新增依赖必须同步修改脚本中的白名单并说明理由。
- **时间规则**：`Scada.Core`、`Scada.Data`、`Scada.Engine` 禁止 `DateTime.Now/Today`，统一使用 `ScadaTime.NowMs()`（UTC Unix 毫秒）或 `DateTime.UtcNow`；本地时间只出现在展示、日志、文件名等展示层。同一脚本在 CI 中校验该规则。

## 4. 数据流

1. **采集**：`CollectorEngine` 为每台设备创建独立 `DeviceWorker`（独立采集循环与有界命令/读取/探针通道）；驱动返回 `RawTagValue`，经工程量换算后由 `TagValueFactory` 统一产出 `TagValue`（含质量码、时间戳、数据类型、单位、来源 `device:{id}`、每测点单调递增序号与工作实例来源代次 `sourceGeneration`），写入 `IRealtimeCache`、发布到 `IRealtimeBus`，必要时写入 `ICollectorJournal`（网关离线暂存）。
2. **计算与报警**：`Engine` 订阅总线与缓存——计算测点产出 `TagValue`（来源 `calc-tag:{tagId}`），脚本/累加/能耗/运行时长等计算任务产出 `TagValue`（来源 `calc:{jobId}`），两者同样由 `TagValueFactory` 产出并携带运行实例代次与序号；`AlarmEngine` 按报警规则判定并写运行库；`HistoryWriterService` + `HistorySpool` 将实时值写入历史库（SQLite，按测点编号分文件/表结构由 `SqliteHistoryBackend` 实现），聚合任务由触发器与 `AggregationService` 推进。
3. **控制**：`ControlCommandService` / `ControlWorkflowService` 负责审批（含双人确认）、超时、回执与状态流转（`ControlRequestStatus`）；命令先写入统一 `ControlCommand` 模型并按 `(操作者范围, 幂等键)` 占位，经 `ControlExecutionGuard` 在入口、写入前、本机队列出队前与网关授权前反复核对用户有效性/权限、设备在线与统一状态、就地模式、急停、联锁、期限、幂等、目标值与设备占用（拒绝返回 `control.*` 稳定结果码）；之后经 `ICollectorControl` 下发到本机 `DeviceWorker` 或经网关中心转发，写入后由 `DeviceWriteVerifier` 回读校验。审计按 `Intent/Execution/Result` 三阶段记录，执行槽唯一索引与各账本幂等键保证同键/同设备不重复动作。
4. **网关**：`Gateway.Host` 在本地运行采集与 `GatewayAgentStore`（Outbox 有序号、容量上限、SHA-256 校验；命令日志支持中断恢复），与服务端 `GatewayCenterService` 会话/配置/命令/遥测接口交互；身份优先使用双向 TLS 客户端证书（与网关 ID 绑定），`Gateway {id}:{token}` 认证头保留为过渡方案（详见 5.2 节）。
5. **脚本**：`Scada.Server` 通过匿名管道拉起 `Scada.ScriptWorker` 进程，先握手（协议版本、执行器版本）再发送携带策略版本/部署授权的编译/执行请求；`ScriptPolicy` 在编译期禁止文件、网络、反射、DllImport 等 API 并叠加部署额外禁用项，运行时限制超时、内存、子进程、授权串口/写点与工作目录。
6. **接口与前端**：`Scada.Server` 暴露 `/api/*`（内部 UI，请求/响应头 `X-Scada-Api-Version: 1`，错误为 ProblemDetails + `message`/`issues` 兼容字段）、`/api/v1/*`（外部集成，API Key 认证）与 SignalR `RealtimeHub`（前端单一共享连接 `web/src/realtime/hub.ts`，引用计数订阅与断线重连）；`RealtimeBus` 按报警/界面/历史分通道计量队列深度、最老待处理时间与拒收数，重连后先取带时间戳的 `Snapshot` 对齐最新快照再按水位放行增量（旧连接迟到消息不会让时间回退）；对齐期间实时值按测点合并为 `Map<tagId, TagValue>`（每测点仅保留最新有效值，15 秒总时限超时自动重连并提示、缓存超限重拉快照，合并数量与恢复耗时写入 `hubDiagnostics()`，报警/操作事件仍走独立有序分发）。OpenAPI（`/openapi/v1.json`）生成 `web/src/api/contract.ts`，由 `npm run api:types:check` 校验漂移。`GET /api/system/build-info` 返回统一 `build-info.json` 的产品、版本、提交号、构建时间与三库 schema 版本，前端“关于”页直接读取展示。


**单点命令账本、统一追踪与人工核对**

- 本机数值与文本命令共用 `LocalCommandLedger`：`LocalControlCommand` 保存 `PayloadType`（`Number`/`Text`）、`Text` 与 `ContentHash`（数值按 `R` 格式、文本按 UTF-8 的 SHA-256）；迁移前的旧记录类型为空或 `Number` 且无内容标识，按数值解释。相同命令号再次提交时比对操作者（系统账号同时比对来源名）、设备、测点、载荷类型与内容标识，不一致返回 `NotSent` 且不新增下发；已有终态结果直接回放，`Running` 不重发，进程重启或超时由 `LocalCommandLedgerReconciler` 在启动受理请求前/定期收口为 `Unknown`。本机文本写入与数值写入一样经该账本落库后再调用采集器，回读文本 `ReadBackText` 随结果持久化。
- 网关命令表同样按编号持久去重（含服务账号来源名），受理与回执审计写入 `CommandId`。`GET /api/commands/{id}` 由 `CommandTrackingService` 统一返回 `CommandTrackingStatus`：按编号汇总本机账本、网关命令表、待/已复核 `ControlRequest` 与运行库操作反馈（含接管核对记录），保留管理员或操作者/复核人及测点区域权限；本机与网关结果未知（或无结果的 `Unknown`）时返回 `ManualCheckRequired=true` 与人工核对提示，要求核对现场状态后再决定是否以新命令号重新下发。

**顺控执行时间线与现场核对交接**

顺控每一步把前置条件、已发命令、回读值、反馈条件、超时和退出原因写入持久事件时间线。断线回执丢失、执行中切备、挂牌和反馈迟到会立即取消本步等待并标记为结果未知：停止在原地、不自动续跑、不自动重发，并在运行详情的交接面板列出停在哪一步、哪些动作已确认、谁有权继续。现场核对接口只登记结论与依据，不恢复运行。`ResponsibilityBoundary` 明确上位机仅提出控制请求，必要联锁由设备侧控制逻辑保持，失联后由现场核对并由授权人员发起新命令。

**C# 脚本策略、受限运行与发布审计**

- **受限运行与显式授权**：`Scada:CSharpScripts` 支持 `RunAsUser/RunAsPassword/RunAsDomain`（Windows 下以受限账户启动 Worker，`RequireRestrictedIdentity=true` 时缺配置启动期失败）、`WorkingDirectoryRoot`（每个 Worker 在其下创建独立 `scada-script-<guid>` 工作目录并作为 `TEMP/TMP/HOME`，回收时删除）、`AuthorizedSerialProfiles` 与 `AuthorizedWriteTags`（非空时只允许列出的串口配置与可写测点；Host 在调度前拒绝未授权写点，Worker 在串口调用与请求校验时再次拒绝）。部署时须为受限账户仅授予工作目录、授权串口与必要可执行文件的权限；`/api/calc-jobs/csharp/capabilities` 返回策略版本、执行器版本、身份类型与授权清单。
- **策略版本、执行器版本与缓存重校验**：`ScriptPolicyIdentity.Compose` 把配置的 `PolicyVersion`、基础策略表版本、额外 `DeniedTypes/DeniedNamespaces`、授权串口/写点组合成有效策略版本；Worker 握手报告其程序集 MVID 作为执行器版本。`CompileCache.Key` 显式包含模板/协议/Core 标识、执行器版本、策略版本、源码与库源码；Host 的 Worker 槽位缓存键与重启判断同样包含策略版本与执行器版本。只改策略（即使源码不变）时旧编译产物不会命中，首次调用必然重新编译并运行策略校验；Host 在策略变化后回收并重建 Worker。
- **执行隔离、终止原因与版本定位**：`CSharpScriptHost` 对超时（`timeout`/`Timeout`）与进程退出（`worker_exited`/`WorkerExited`）立即回收 Worker 并返回明确分类；`CalcJobEngine` 在 `_gate` 外异步执行脚本，主采集与其它计算任务不受阻塞，失败时错误信息带 `脚本版本 v{PublishedRevision}：…`。成功/失败（含超时、进程退出、策略拒绝、取消、编译错误）都写入运行库 `CalcJobExecutions`（每任务保留最近 50 条），关联 `PublicationId`、`ScriptRevision`、`LibraryVersions`、`PolicyVersion`、`ExecutorVersion`、`TerminationReason`、`ElapsedMs`、`Success` 与 `Error`；`CalcJobStatus` 同步暴露脚本版本、发布版本、终止原因、策略/执行器版本，`GET /api/calc-jobs/{id}/executions` 查询执行记录。
- **发布审计与回退复核**：配置库 `CalcJobPublications` 除脚本/库源码快照外，记录审批人与审批时间（`POST /api/calc-jobs/{id}/publish?revision=&approver=`，缺省为发布人）、所用脚本库版本快照（名称、修订号、SHA-256 的 JSON）、编译耗时 `CompileMs`、上一个发布版本 `PreviousPublicationId` 与上一个已知可用版本 `PreviousGoodPublicationId`（来自成功执行记录关联的发布版本）。回退会生成新的发布记录并恢复旧脚本/库源码快照及库版本元数据，再次执行的结果与旧版本一致且执行记录按新发布版本可复核；前端发布历史展示审批人/编译耗时/上一可用版本，计算任务页提供“执行记录”对话框。

**计算解释、历史对比与跨夜班结算**

- **计算结果解释**：`CalculationExplanationStore` 保存每个计算测点/任务输出的最新解释快照，并按公式版本保留最近 8 份、异常求值保留最近 20 份。解释包含公式版本（表达式测点取 `CalculationRevision`，任务输出取已发布/定义版本）、公式内容、求值时间与值/质量/仿真，以及每个输入的时间、单位、质量、仿真、年龄、允许有效期、新鲜度与异常原因；`CalculationExplanationService` 沿依赖链补齐上游节点并提供 `/api/calculations/explanations`、`/{tagId}`、`/{tagId}/versions`。三级计算链任一输入过期/坏质量/缺失时，经 `CalculationEvaluator` 逐级传播为 `Uncertain`，最终输出不会继续保持 `Good`，解释页可追到具体异常输入。引擎尚未产生快照（重启后）时按当前配置与实时缓存现场构造。
- **发布前历史对比**：`CalculationReplayService` 只读历史原始样本，在样本事件时刻按与实时引擎相同的规则重放旧配置与候选配置：表达式测点按依赖拓扑逐节点重算，计算任务支持累加/运行时长/能耗/受限脚本（C# 脚本不支持离线重放）。结果将“新旧输出差异（逐样本变化数、最大/平均偏差）”与“异常输入对下游的影响”分开展示：缺失、坏质量、过期、仿真输入按连续区间列窗，并统计每个受影响下游节点/输出的异常样本数与变化样本数。`POST /api/calculated-tags/compare` 与 `POST /api/calc-jobs/compare` 为前端编辑器的“历史对比”提供数据，不写缓存与现场。
- **跨午夜班次结算**：`FactoryCalendarService.CalendarVersion` 取自配置库 `SiteOperationsSettings.Revision` 并在实例重建后保持；`CalcJobMath.ShiftWindow(shiftStarts, at, zone)` 以半开时间窗 `[from,to)` 定位包含 `at` 的班次（如 `20:00,08:00` 在次日 02:00 归入前一日 20:00 班次）。结算时 `ShiftSettlementService` 把时区、日历版本、公式版本、任务配置快照、输入样本摘要、样本/异常计数与输出写入运行库 `ShiftSettlements`；重算只使用记录内冻结的时区/日历/配置与同一时间窗，因此同一班次重复重算产量与时间窗一致（工厂日历之后变化不影响已结算班次）。修改任务公式/配置后，`compare` 以同一冻结时间窗与新公式重放，逐输出列出差异并给出字段级差异来源（如系数/脚本变更、配置版本变化、结算后历史输入变化），同时保留异常输入下游影响。

**驱动能力、采集阶段与写后回读约定**

- 驱动能力：每个内置协议在 `DriverCapabilityCatalog` 声明 `DriverCapabilities`（读取上限 `MaxReadRegisters/MaxReadBits/MaxReadBytes`、`MaxReadTags`、文本能力 `SupportsText`、即时读取 `SupportsImmediateRead`、回读延迟窗口 `ReadBackDelayMs`、支持平台 `SupportedPlatforms`，以及能力矩阵 `SupportsBatchRead/SupportsBatchWrite/SupportsSubscription/SupportsTimestamp/SupportsQualityCode/SupportsReconnect/SupportsSimulation/SupportsDiagnostics`、`MaxAddressRange`、`MaxBatchPoints`、`RecommendedScanPeriodMs`、连接/读取/写入超时、重连策略、最大并发、最大批量、支持的数据类型与字节序），外部插件在 `IScadaDriverPlugin.Capabilities`（兼容旧 `IDeviceDriverProvider`）声明；`DriverPluginCatalog.Snapshot()` 的每条驱动注册都带能力声明、SDK/协议/插件版本、最小运行时、SHA-256 与签名验证状态，声明不支持当前平台的插件拒绝加载。`ScadaDriverPluginAdapter` 统一强制执行超时、取消、并发、批量、字节序、数据类型与质量码映射，SDK 协议见 `docs/protocols/driver-plugin-sdk.md`。`GET /api/protocols/capabilities` 与 `GET /api/protocols/capabilities/{protocol}` 返回当前有效驱动的能力矩阵；协议表单字段通过 `capability` 标记对订阅/时间戳能力的依赖，前端据此过滤字段并在保存前裁剪不支持的能力选项，`ConfigurationValidator.DeviceIssues` 同样按能力矩阵拒绝“驱动不支持却开启模拟/订阅/时间戳”的设备配置。`ReadPlanBuilder` 的分块上限、`ConfigurationValidator` 的字符串测点校验与 `TraceabilityAcquisition.SupportsImmediateRead` 均以同一份声明为准。
- 按设备阶段 P95：`DeviceDiagnostics` 为每台设备分别记录排队（到期/命令入队 → 驱动调用）、传输（`ReadAsync`/`WriteAsync` 调用）、解码（原始值 → 工程量/测点值）与回读（写后回读到拿到反馈，含只读复核窗口）耗时，快照 `metrics.stages` 给出四个阶段 P95 与样本数，同时写入 `scada.collector.stage.duration` 指标（按协议与阶段标记）。
- 写后只读复核：`DeviceWriteVerifier` 写一次后回读；若驱动声明了 `ReadBackDelayMs`（覆盖 PLC 扫描周期），回读不匹配/质量未到位时只在窗口内重复只读读取，绝不重发写；`CollectorEngine.WriteIdentifiedAsync`/`WriteTextIdentifiedAsync` 与 `LocalCommandLedger`、网关命令把同一条命令编号带到采集任务，复核事件（`CommandReadbackRecheck`）与命令结果沿用原编号。
- 旧工作实例退出保护：配置变化先停旧 `DeviceWorker`；旧任务卡在 I/O 时进入放弃名单，设备保持 `Stopping`/“旧采集 I/O 尚未退出”状态，不启动新实例，期间写命令与读取请求均以“旧采集 I/O 尚未退出”拒绝并保持写入保护，其他设备继续独立采集；旧任务退出后由 `SweepRetiredWorkers` 触发重建并恢复写入。

**测点值时间与身份约定**

- 时间：`Ts` 是采样时间（系统 UTC 毫秒），用于新鲜度、历史、显示与新旧排序；`SourceTs` 是设备/协议时间戳，仅用于溯源与计算源时间，不参与新旧判断；到达时间由接收侧另行记录（如网关收件箱处理时刻），不写入 `TagValue`，保证同一份样本在各节点身份不变。
- 身份：`Source`（`device:{id}` / `calc-tag:{tagId}` / `calc:{jobId}`）＋`SourceGeneration`＋`TagId`＋`Sequence` 辨识同一生产者代次内的一份样本。`SourceGeneration` 在采集工作实例/计算运行实例重建后严格递增，重启后的新代次从低序号重新计数仍能正常更新缓存；旧代次迟到值即使时间或序号更大也会被 `TagValueOrdering` 拒绝。
- 序号：同来源同代次内每测点单调递增，允许跳号（跳号不代表丢数）；同序号只有采样时间更新才接受，完全相同的“来源＋代次＋测点＋序号”视为重复样本。旧版不带这些字段的报文按旧语义兼容（无来源的裸值保持覆盖语义）。
- 质量异常：缓存配置修订降级与采集路径切换标记 `Uncertain` 都保留原样本的 `Source/SourceGeneration/Sequence`，便于定位来源。
- 新鲜度与漏边沿：常值点（数值/质量不变）不产生变更事件，由 `SignalRRealtimeBroadcaster` 按 `RealtimeHeartbeatMs` 周期把缓存中时间戳已推进的样本补发给界面校准新鲜度；采样冻结后时间戳不再推进，按 `TagFreshness` 的阈值标记过期。报警通道严格 FIFO，队列溢出拒收时按测点合并记录 `RealtimeMissedEdge`（测点、起止采样时间与条数），供 `AlarmEngine` 按当前缓存值重评以定位可能漏掉的边沿。
- 报警边沿与监控缺口：`RealtimeBus` 维护仅记录状态变化（值/质量/文本/仿真标志/定义修订）的环形边沿日志（默认 65,536 条），按单调序号回放并暴露 `EdgeEvictedThrough` 淘汰水位；`AlarmEngine` 以独立订阅 `IRealtimeSubscription`（`alarm-engine`，容量/积压/拒收单独计量）消费边沿，按原始采样 `Ts` 顺序评估并限制每轮条数/耗时，使延时报警、暂挂/搁置到期与洪水退出按时执行。订阅拒收且可回放时补放边沿并计入 `EdgesReplayedAfterDrop`；边沿被覆盖或总线不支持回放时写入 `AlarmMonitoringGaps`（丢失序号区间、拒收数、原因、区域与追平闭合说明），追平后闭合；旧式无回放总线仍按缓存当前值重评并保留缺口。引擎诊断与缺口经 `/api/alarms/summary`、`/metrics`（`scada_alarm_engine_*`）、诊断包 `alarms.json` 与健康告警暴露。
- 背压治理与容量配置：五个主要队列容量可由 `ScadaSettings` 配置（`RealtimeBusSubscriberCapacity=20000`、`RealtimeBusHistoryCapacity=100000`、`RealtimeBusHistoryGapCapacity=4096`、`RealtimeBusEdgeJournalCapacity=65536`、`RealtimeBusHistoryDeferralCapacity=4096`，旧配置缺省按默认值启动，≤0 在构造时兜底为 1）。`RealtimeLaneMetrics` 按报警/界面/历史通道给出深度、容量、使用率、10 秒滑动窗每秒生产/消费数、最老未处理时间与等待时长、按净流入速率预计占满秒数、累计拒收数与分级（`<60%` 正常、`60%~80%` 关注、`80%~95%` 警告、`≥95%` 严重），接入 `/metrics`（`scada_bus_<lane>_*`）、诊断包 `health.json` 与 `RealtimeBusCapacityMonitor`（500ms 检查，>80% 在 5 秒内写入日志并经 `IHealthContributor` 产生 `bus_capacity_<lane>_warning/critical` 告警，恢复即清除）。通道策略：界面合并订阅在队列满时挤掉同测点最旧的待读中间值（不再挤掉其他测点）、严格订阅满即拒收；报警严格 FIFO + 边沿日志回放；历史有界队列 + 缺口标记 + 可选延迟写入与 `HistorySpool` 磁盘暂存，发布方默认不等待数据库写入；控制命令队列满时由 `DeviceWorker` 返回 `NotSent` 并记入诊断（不静默丢弃，本机命令走 `LocalCommandLedger` 持久账本）；测点诊断采样为固定 100 条有界环形缓冲并按 TTL 会话合并。
- 报警状态机：`AlarmStateMachine` 以显式转换表定义状态（`Normal/Unack/Acked/RtnUnack`）与事件（`Raise/Recover/Ack/Shelve/Unshelve/ShelveExpire/OutOfService/ReturnToService/EnterStandby/BecomeActive/Restart`）的迁移、效果与拒绝原因；`AlarmEngine` 主备切换/恢复/停用、`AlarmService.AckAsync` 与 `AlarmShelfService` 搁置/到期/解除均经 `Decide`/`DecideMode` 判定。
- 报警完整状态机（P1-9）：在 ISA-18.2 兼容投影之外新增统一 9 态 `AlarmStatus`（`Normal/Active/Acknowledged/Shelved/Suppressed/OutOfService/Returned/Escalated/Closed`）及 `AlarmStateMachine.StatusOf/DecideStatus/UnifiedTable`（9 态 × 全部事件显式转换与稳定拒绝码，`/api/state-machines/alarm`、`/api/alarms/summary` 同源暴露）；`AlarmEvent` 新增确认处理说明 `AckNote`、抑制来源/抑制人/时间/到期（`Condition/Flood/Manual/Maintenance`）、升级标记/时间/次数、停用标记、重复触发合并次数 `MergedCount`、洪水系统告警区域 `FloodAreaId` 与 `CorrelationId`（迁移 `AddAlarmUnifiedState`）。能力落地：人工确认持久化确认人/时间/处理说明并写活动与操作审计；`POST /api/alarms/{id}/suppress|unsuppress|escalate` 支持人工抑制（限时自动到期）、解除与升级，`Escalate` 也由未确认超时升级路由触发并置位（重复扫描幂等）；设备维护工单 `InProgress/OnHold` 或资产 `Maintenance` 期间 `AlarmEngine` 自动标记 `Maintenance` 抑制、完工后自动解除，人工抑制优先级高于条件/洪水/维护抑制；报警洪水进入时创建无测点/无设备的 `Critical/Diagnostic` 系统级报警并写入发件箱，洪水退出自动恢复关闭；重复触发（引擎重放/设备离线 Sink）合并到同一条未关闭记录并累计 `MergedCount`，不新建未关闭事件；`AlarmIncidentService.GetRelatedAsync` 与 `GET /api/alarms/{id}/related` 给出同设备时间窗关联组、根因候选与合并数；声光策略 `AlarmStates.Annunciated`/`AnnunciatorLogic.IsAnnunciable` 统一排除 `Shelved/Suppressed/OutOfService/Chattering/Simulated/Closed`；通知侧保留退避重试与最终失败死信（`Failed` + 重试/知悉接口），新增 `GET /api/notification-outbox/summary` 与 `GET /api/notification-channels/status`（邮件/短信/Webhook（含企业微信机器人）通道 `healthy/retrying/degraded/dead-letter/disabled` 状态、待发/重试/死信计数与最近成功/失败/错误）。
- 设备与采集状态机（评审项 05）：`DeviceStateMachine` 统一采集任务、本机诊断、网关代采与主备接管后的设备状态为 `Created/Connecting/Connected/Degraded/Disconnected/Recovering/Disabled/Faulted`，转换表 `Table` 与 `Decide` 明确每个事件的效果与拒绝原因；`DeviceStateTracker` 只在状态实际变化时产出一条 `DeviceStateChange`（触发原因、前一状态、当前状态、发生时间、相关错误、自动恢复动作、操作者）。`DeviceDiagnostics`/`DeviceWorker`/`CollectorEngine` 与 `GatewayCenterService` 均写入同一状态，经 `/api/health` 的 `devices[].state`、`/api/devices/{id}/diagnostics` 的 `deviceState` 与 `/api/devices/{id}/state-history`、`/api/devices/state-changes`、`/api/devices/state-machine` 对外提供；状态变更由 `DeviceStateHistoryService` 写入运行库 `DeviceStateTransitions`（内联模型配置并登记 `RuntimeCleanupCatalog` 只追加保留）。前端统一由 `deviceRuntimeStatus` 按 `state` 展示（`deviceState.*` 文案），没有 `state` 的旧快照才回退到 `online/error`。`AlarmSink` 按设备串行化离线报警升起/恢复并复用未结束的离线报警，自动重连与任务重建不产生重复报警；本机控制命令仍由 `LocalCommandLedger` 按命令号只执行一次，主备代次变化只把上一代在途命令收口为 Unknown，不自动重发。
- 统一状态机与关联追踪（P1-02）：六类显式状态机目录（设备连接、报警、控制命令、网关命令、工程发布、脚本任务）统一返回状态、事件、转换、拒绝码与发起者；`StateMachineCatalog`/`/api/state-machines` 是单一描述来源。`ControlCommandStateMachine`、`GatewayCommandStateMachine`、`ProjectPublishStateMachine`、`ScriptTaskStateMachine` 与既有 `DeviceStateMachine`/`AlarmStateMachine` 共同约束服务层转换，重复/乱序事件不得回退状态，终态不接受迟到结果；`LocalCommandLedger`、网关命令表、`ControlRequest`/`ControlSequenceRun`、`ConfigVersion` 发布状态与 `CalcJobState` 保存关联号、错误码与恢复状态，服务重启和主备切换后从运行库恢复并拒绝重复执行。`CorrelationMiddleware` 贯穿请求级 `CorrelationId`，控制审计、网关回执、报警活动与脚本执行记录均可通过 `GET /api/commands/trace/{correlationId}` 串起完整链路。

- SignalR 断线恢复与数据连续性（P1-8）：`RealtimeContinuityStore` 以「用户 + 页面标签页 `clientId`」为逻辑会话，维护单调事件序号、订阅版本、最后确认序号、有界环形补发缓冲（`RealtimeEventBufferCapacity`，默认 4096）与恢复窗口（`RealtimeResumeWindowMs`，默认 120 秒）；推送事件 `RealtimeValueEvent` 携带推荐结构字段 `sequence/tagId/value/quality/timestamp/serverTimestamp/subscriptionVersion`，并保留 `ts`/`sampleSequence`/`source`/`sourceGeneration` 兼容既有前端。`RealtimeHub` 新增 `Resume(lastAcknowledgedSequence, knownSubscriptionVersion, desiredTagIds)`、`Ack(sequence)` 与返回心跳参数的 `Heartbeat()`，连接建立/订阅变化/清理时推送 `session` 事件；断线后停放订阅索引并在恢复窗口内继续把事件写入补发缓冲（不发送），重连时迁移订阅、订阅版本不跳变并补发缺失事件，超时由 `RealtimeSubscriptionJanitor` 连同停放索引回收。`RealtimeSubscriptionJanitor` 还按 `RealtimeSubscriptionIdleTimeoutMs`（默认 300 秒）回收长时间无订阅/快照/确认/心跳活动的订阅、按最新权限清理运行中无权订阅；`RealtimeHub` 以 `RealtimeMaxSubscriptionsPerClient`（默认 5000）限制单客户端订阅总量并用每客户端令牌桶（`RealtimeClientRateLimitPerSecond`/`RealtimeClientRateLimitBurst`）限流，超限返回稳定错误码 `realtime_rate_limited` 且不改变订阅状态。`RealtimeOutboundDispatcher` 为每连接维护独立有界出站泵：待发值按测点合并（仅保留最新）、单次发送超时 `RealtimeSlowClientSendTimeoutMs` 后断开慢客户端并清空待发队列，推送循环不等待任何慢连接；`SignalRRealtimeBroadcaster` 按 `RealtimeHeartbeatMs` 周期向每个活跃连接推送 `heartbeat` 事件（`serverTimestamp/lastSequence/subscriptionVersion/activeSubscriptions`）。前端 `hub.ts` 使用持续覆盖 30 秒以上中断的自动重连退避（0/1/2/3/5/5/5/10/10/10/15 秒，5 分钟后交回 5 秒兜底重试）、携带 `clientId` 建连、重连时按最后确认序号调用 `Resume` 补发并按 `heartbeat` 事件/超时维护心跳状态（`healthy/delayed/lost/disabled`）、周期 `Ack` 最后确认序号、按事件序号去重；`hubHeartbeat()` 暴露心跳快照，`tagDataFreshness(tagId, staleAfterMs)` 与 `hubDiagnostics().staleTagCount` 按采样时间戳与服务端时钟识别数据过期（即使连接和心跳正常）。

## 5. 存储与配置平面

- 三个 SQLite 库：配置库（`config.db`）、运行库、历史库；迁移分别由独立的 EF Core 上下文管理，迁移链基线与 squash 规则见 `docs/quality/migration-baseline.md`。CI 同时有两类不同检查：迁移条数体检（`tools/migration-baseline/analyze.py`）与三个上下文的 EF 模型漂移检查（`has-pending-model-changes`）。三个库有待应用迁移时先写迁移计划与 `pre-migrate-*` 在线备份，备份经 `PRAGMA integrity_check` 校验后才执行迁移；配置库/运行库迁移失败或进程中断会在下次启动从升级前副本自动恢复，历史月库文件迁移失败立即恢复。全过程写入 `BackupRoot/upgrade-journal.json` 与 `upgrade-logs/`，并记录运行库 `OperationLog`；升级 RPO=0、RTO 目标 15 分钟（自动回滚目标 5 分钟）。升级/恢复演练与跨版本验收矩阵见 `docs/quality/data-upgrade-drill.md`。
- 配置分三层（详见 `docs/configuration-planes.md`）：
  1. 部署平面：站点配置文件 `data/appsettings.Site.json`、环境变量、命令行（数据目录、JWT 密钥、监听地址、HA、备份口令等本机项，不进备份）。
  2. 厂级运营组态：配置库（测点/设备、报警规则、画面、计算任务、权限、工厂日历）。
  3. 运行时：运行库与历史库（报警事件、回执、审计、历史数据）。
- 备份恢复（P1-16）：`BackupService` 生成包含三库/历史/HMI/配方/脚本/驱动协议/模板/权限/证书引用、`manifest.json`、`checksums.sha256`、`restore-plan.json` 的完整包；恢复闭环执行版本与迁移兼容校验、文件完整性、预演、当前环境回滚点、迁移、数量/关键关系校验、自动健康检查与失败回滚。`BackupDrillScheduler` 独立执行周完整性校验与月度隔离恢复（恢复后抽查趋势/报警/报表/权限/追溯，记录 RPO/RTO，失败自动生成 `backup-issue-tickets.json` 问题单），`BackupOfflineRoot` 保存加密离线副本。`tools/Scada.BackupTool` 提供 `verify` / `plan` / `drill` / `restore`（`--replace` 原地替换）/ `keycheck` / `reencrypt`，在线接口提供只读 `POST /api/maintenance/backups/{fileName}/restore-plan`；详见 `docs/backup-recovery.md`。主备复制与密钥环说明见 `docs/high-availability.md`。
- 跨库约定：查询不做跨库 `JOIN`/`ATTACH`，分库取数后按稳定 ID 组合；跨库写操作保存阶段进度与可重试标识（审计发件箱 `SourceId` 幂等 + `Attempts/NextAttemptTs`、网关收件箱认领与 `ProcessedThrough`、历史 `(TagId,Ts)` 幂等）。审计发件箱暴露积压条数与最老待投递时间（`AuditOutboxHealthSnapshot.OldestPendingTs`，健康告警与 `/metrics` 的 `scada_audit_outbox_*`）。
- 一致性对账与故障隔离（P0-7/P0-8）：`ConsistencyService` 每 60 秒只读检查审计发件箱超时积压、网关 Outbox 序号连续性与孤立控制命令，结果落 `ConsistencyChecks`（每类唯一一行）；`/api/consistency/checks` 只读、`/api/consistency/repair` 需系统权限且按 `CorrelationId` 幂等并写 `OperationLog` 审计，网关序号缺口只报告等待重传、不补造数据。`WorkerHealthRegistry` 按核心安全/核心数据/非核心分级登记后台服务，`/ready` 在核心熔断时返回 503 摘流，非核心（AI/报表）失败不影响就绪。
- 工程变更（`ProjectService` / `ProjectPlanner` / `ProjectApplier`）：导出、导入、版本快照与回滚共用“预览 → 校验基准 → 事务应用 → 发布”流程；预览凭据绑定现场基线 SHA、目标包内容、方向与冲突策略，期间任何配置变化都返回 409 要求重新预览。发布结果把“配置已保存”（版本落库）、“运行时已加载”（重载成功）、“网关已应用”（各启用网关已确认当前配置修订）分为三个阶段展示。预览与回滚响应附 `ProjectImpactAnalyzer` 计算的影响面（受影响的可写点、在用配方、运行画面、报警规则、活动批次）；回滚完成后返回 `ProjectRollbackVerification`，核对运行快照版本、设备连接、网关应用状态，并确认站点级监听地址与本机凭据保持原值（部署平面与本机凭据不进入工程包、不被回滚覆盖）。
- 设备对象模板与行业包（`ObjectTemplateEndpoints` / `ObjectTemplateService` / `IndustryPackService`）：模板文档由测点、报警与面板绑定组成，支持草稿、发布版本、批量实例化（`/api/object-templates/{id}/instantiate`）与按版本升级预览；实例的基线保存在 `ObjectInstanceBaseline`，现场修改（如单台报警阈值）作为本地覆盖，升级出现基线/本地/新版三方差异时必须在预览中显式选择 `keepLocal` 或 `useTemplate`，未选择冲突不能提交。`packs/pump-station` 与 `packs/test-bench` 为示例包，test-bench 含测试台非标设备的 7 个只读寄存器测点（状态、节拍、真空度、流量、判定、故障码、SN）与 3 条报警；行业包清单声明 `source`（`<来源>/<名称>@版本`，必须与版本一致）、`minProductVersion`、附件与 SHA-256，安装/预览响应返回 `pack` 校验结果（来源、版本兼容、校验和与逐附件校验）；重复安装不重复建点，旧版本包不会把已升级的模板草稿降级。`tools/industry-pack/build.py` 可读取附件并生成 `.scadapack` 与校验和，`--verify` 仅校验。行业工程模板统一位于 `packs/<template-id>/`（`template.json` 为源，另有 `devices/`、`tags/`、`alarms/`、`screens/`、`reports/`、`recipes/`、`simulation/`、`acceptance/` 与 `README.md`），当前内置 `test-bench`、`vacuum-cleaner-test`、`assembly-line`、`vision-inspection`、`tightening`、`leak-test`、`burn-in-test` 7 个模板，全部为可仿真离线演示的 Modbus TCP 设备；模板参数 `stationName/productModel/tagPrefix/deviceIp/plcAddress/plcBaseAddress` 通过 payload 中的 `{{key}}` / `{{key±N}}` 占位符渲染（`IndustryPackService.ResolveParameters` 校验必填、格式与范围，`RenderPayload` 在安装前替换对象键、区域与全部字符串字段）；`tools/industry-pack/build.py --all` 生成 `packs/builtin-index.json` 并作为嵌入资源编入服务端程序集，提供 `GET /api/industry-packs/templates`（目录）、`GET /templates/{packId}`、`POST /templates/{packId}/preview|install` 与 `GET /{packId}/export`（导出 `.scadapack`）；`preview`/`install` 支持 `parameters`，同一模板可按不同工站名称、前缀与地址生成多个独立工站，安装使用 `ConflictResolution.Skip` 保留已有配置与现场修改；前端「行业模板」页 `/config/industry-templates` 支持选择模板新建、参数替换、导入 `.scadapack` 与导出已安装包到另一台电脑。模板静态验证器 `tools/industry-pack/validate.py` 覆盖 11 类检查（JSON Schema、测点 ID 重复、报警/画面/报表绑定、配方字段、模拟点覆盖、参数占位符、版本规则、附件 SHA-256、完整卸载/恢复），`build.py` 在写入任何产物前强制校验，错误模板无法打包；CI 的 `industry-packs` 作业执行 `validate.py --all --check-built` 与验证器测试。服务端 `IndustryPackService.ValidateAll`（`IndustryPackValidation.cs`）在预览/安装/模板校验端点返回完整 `{valid, errors, warnings, checks}`，`IndustryPackCompatibility.Compare`（`IndustryPackCompatibility.cs`）通过 `/api/industry-packs/compatibility` 与 `/templates/{packId}/upgrade-diff` 在升级前给出参数、对象、依赖差异及阻断项；预览/安装失败返回 HTTP 400 和完整 `errors` 数组，前端在打开模板或导入文件时展示错误列表与兼容性差异，存在阻断项时禁用安装。

## 5.1 AI / MCP 调用治理

- 所有 AI（`/api/ai/*`）与 MCP（`/api/mcp`）工具按 `McpTier` 显式分级为 `read-only` / `analysis` / `configuration` / `control` 四类（`McpToolTiers`），分级与 `[McpServerTool(ReadOnly)]`、四项独立写授权项由 `McpTierGovernanceTests` 对反射结果逐条断言。只读/分析工具在调用过滤器与变更管道双重拦截下无法调用写接口；分析工具无法修改配置；配置工具不得越级到现场控制；控制工具必须持有 `FieldControl`、经 `Mcp:ControlUser` 的区域权限校验并完成两步预览确认（`confirmToken`）。
- 站点边界：`Mcp:SiteId`（默认回退 `Scada:SiteName`）绑定本端点所属站点；`X-Scada-Site` 头或工具参数 `siteId`/`site` 指向其他站点时在工具执行前拒绝，AI 端点同样校验。
- 统一审计信封（`InvocationAudit`）：每次调用（含被拒绝调用、预览、确认、MCP 资源/提示与 AI 查询）在 `OperationLog.Details` 记录调用者、API Key 或会话、站点范围、区域范围、工具名称、输入摘要、输出摘要、TraceId、是否改变现场（另含分级与授权项）。摘要为脱敏规范化 JSON 的 SHA-256，不保存业务原文；`TraceId` 存于 `CorrelationId`，可由请求头 `X-Trace-Id` 继承。
- 回放：仅确认执行且工具报告成功的配置/控制调用 `fieldChanged=true`。`/api/audit/invocations` 与 `/api/audit/replay/{traceId}` 按 TraceId 聚合 AI/MCP 调用链，前端「系统 → 操作日志」页支持 TraceId 检索与调用链回放；AI 工具清单声明 `aiGeneratedContentCanBypassControlApproval=false`，模型输出不构成控制审批豁免。

## 5.2 网关双向 TLS 认证

- 认证模式（`Gateway:MtlsMode`）：`Transition`（默认）同时接受客户端证书与既有 `Authorization: Gateway <id>:<token>`；`Strict` 仅接受客户端证书。中心 Kestrel HTTPS 端点启用 `ClientCertificateMode.AllowCertificate`，网关 `/api/gateway-agent/*` 由 `GatewayAuthenticationHandler` 强制校验证书；呈现了证书但校验失败时**绝不回落到令牌**，避免降级攻击。仅在显式开启 `Gateway:AllowLoopbackHttp` 且来源为回环时允许 HTTP。
- 证书与网关 ID 绑定：`GatewayMtlsTrustStore`（默认 `{ConfigDbPath} 同目录/gateway-mtls.json`，原子替换 + 每 10 秒热加载）记录每个网关的 `thumbprint`、`serialNumber`、`subject`、`notAfter`、`issuedVersion` 与待生效轮换槽；可选 `Gateway:ClientCertificateCaPath`（PEM 根 CA）在 `GatewayClientCertificateValidator` 中做 `X509Chain` 链校验。证书 SAN URI `scada://gateway/{id}` 或 CN `gateway:{id}` 若存在，必须与绑定网关 ID 一致；无编号声明时以指纹 PIN 与网关 ID 的显式绑定为准。业务入口 `GatewayCenterService.AuthorizedAsync` 对 `cert:<thumbprint>` 二次复核信任库，认证后若证书被吊销立即拒绝。
- 吊销：`Gateway:RevocationVersion`（可由环境变量 `Gateway__RevocationVersion` 在两台 HA 节点同步提升）与信任库 `revocationVersion` 取较大值，证书 `issuedVersion` 低于该值即失效；另支持独立 CRL 文件（`Gateway:RevocationListPath`，JSON 含 `revocationVersion`/`revokedThumbprints`/`revokedSerials`）与管理员吊销接口，均热加载无需重启。
- 提前轮换：管理员通过 `POST /api/gateways/{id}/certificate/rotate` 登记待生效证书（宽限 `Gateway:CertRotationGraceSeconds`，默认 7 天），旧证书保持有效；网关代理 `GatewayClientCertificateSource` 按文件签名热加载新证书（PEM/PFX 或本机证书存储），新文件损坏时保留上一份有效证书并告警；新证书首次认证成功后自动转正并吊销旧证书。证书编号声明与 `options.GatewayId` 不符或缺少 ClientAuth EKU 时被拒绝。
- 到期告警：中心 `CertificateExpiryHealth` 把已绑定及待生效的网关客户端证书公开信息与当前会话自报的证书状态（`GatewayCertificateReportRegistry`）合并纳入 `/health` 系统告警（默认提前 `Gateway:CertExpiryWarnDays=30` 天），网关宿主 `GatewayCertificateMonitorService`、`status.json`、心跳与 `--ValidateConfig` 同步输出到期预警；不返回私钥。九态生命周期、版本/数据版本协商、配置三段审计与远程升级/回退见 `docs/gateway-governance.md`。
- 反向代理终结 TLS：显式开启 `Gateway:TrustProxyClientCert` 且来源在 `Scada:ReverseProxy:KnownProxies` 内时，接受 `X-Scada-Client-Cert`（Base64 DER）头；不可信来源的该头直接拒绝认证。

## 5.3 浏览器会话与 CSRF

- 普通网页工作站不再把 JWT 存入 `localStorage`/`sessionStorage`：`http.ts` 只在内存中持有短期 Access Token（默认 `Jwt:AccessExpireMinutes=15`，公共工位 `Jwt:SharedWorkstationAccessExpireMinutes=5`），Web Storage 只缓存非机密的用户资料与到期时间；页面刷新后经 HttpOnly Refresh Cookie 静默恢复会话。XSS 即使拿到脚本执行权也只能使用当前标签页的短时令牌，无法离线窃取长期凭据。
- Refresh Cookie（`scada_refresh`，`Path=/api/auth`、`HttpOnly`、`SameSite=Strict`、`Secure=请求为 HTTPS 或 Jwt:RequireSecureCookies=true`）由 `RefreshTokenStore` 以 SHA-256 摘要保存，单轮换续期：每次 `/api/auth/refresh` 作废旧令牌并签发新的 Access/Refresh/CSRF 令牌；旧 Refresh Cookie 被重放即判定盗用，整族会话与对应 Access Token 一并吊销。局域网明文 HTTP 部署默认按协议决定 `Secure`；强制 HTTPS 场景设置 `Jwt:RequireSecureCookies=true`。
- 写操作 CSRF 防护（`CsrfProtectionMiddleware`）：浏览器会话 Cookie 在场时，对所有非 GET/HEAD/OPTIONS 的 `/api` 请求要求 `X-Scada-CSRF` 自定义头与 `scada_csrf` Cookie 恒定时比对，并校验 `Origin`/`Referer` 同源；会话绑定 CSRF 令牌随刷新轮换。外部 REST（`/api/v1`）、MCP（`/api/mcp`）、网关代理认证（`Gateway` 方案或 mTLS 客户端证书）以及仅携带显式 `Authorization: Bearer` 的原生客户端走各自独立凭据，不受浏览器 Cookie CSRF 约束。
- 桌面原生客户端（`Scada.Desktop`）登录时声明 `X-Scada-Client: desktop`，由服务端签发长会话 Bearer Token（`Jwt:DesktopExpireHours=8`），不签发浏览器 Cookie；改密、登出与用户停用/删号会连带吊销该用户的刷新会话。外部 REST API 继续使用独立的 `X-Api-Key` / `Bearer scada_*` API Key 机制。

## 6. 部署形态

| 形态 | 说明 |
|---|---|
| 服务端绿色包 | `dotnet publish` 自包含包 + `wwwroot` + `BackupTool`，CI 的 `package` 作业负责发布、运行、备份恢复与重启验证 |
| 网关 | `tools/deployment` 下脚本：`Build-GatewayPackage.ps1`、`Install-GatewayService.ps1`、`Upgrade-GatewayService.ps1`、`Rollback-GatewayService.ps1`、`Uninstall-GatewayService.ps1`；支持 Windows Service 与 `server/scada.service`（systemd） |
| 桌面客户端 | `tools/deployment/desktop` 安装/升级/回滚/卸载脚本，CI 的 `desktop-package` 作业验证 |
| Linux 服务端 | `tools/deployment/server/*.sh`（install/upgrade/rollback/restore）与 systemd 单元样例 |

## 7. 质量门禁（CI 摘要）

`.github/workflows/ci.yml` 包含：`backend-fast`（Core/Collector/Gateway/Data/Desktop/Protocols 测试 + 覆盖率棘轮 + 架构检查 + 配置文档 + 迁移体检 + 依赖漏洞 + 网关部署预演）、`backend-server`（Server/Engine 测试）、`coverage`（汇总比对）、`frontend`（类型检查/构建/ESLint/i18n 与权限一致性）、`industry-packs`（静态校验 7 个内置行业模板、构建产物与验证器单测）、`smoke`、`package`、`desktop-package`、`e2e`（Playwright 阻断）。

本地等价检查：

```powershell
node tools/ci/check-test-projects.mjs
node tools/ci/check-architecture.mjs
python tools/config-doc/generate.py --check
python tools/migration-baseline/analyze.py --warn 80
```

## 8. 文档索引

- `docs/roadmap.md`：演进路线图（M0–M3 任务包与工作量）
- `docs/configuration.md`：配置项参考（自动生成，勿手改）
- `docs/configuration-planes.md`：配置平面与备份清单
- `docs/high-availability.md`：主备高可用
- `docs/history-capacity.md`：历史容量规划
- `docs/quality/migration-baseline.md`：迁移基线
- `docs/quality/data-upgrade-drill.md`：三库升级/恢复演练与跨库约定（评审项 41）
- `docs/quality/operator-diagnostics.md`：运维诊断
- `docs/quality/baseline-2026-12.md`：构建/测试基线快照
