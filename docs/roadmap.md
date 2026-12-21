# Scada 演进路线图（裁剪版）

> 状态：已开始按路线图落地（M0 完成，R1-1 完成，R1-2 基础已完成；进度见 §0）。
> 基线：`main` @ `a1d8c3c`（2026-12-19）。
> 输入：13 个模块的 P0/P1/P2 改进建议（共 161 条）与优先实施顺序 10 条。
> 产出：4 个里程碑、29 个任务包、估算 122 人天。

## 0. 实施进度

> 最近更新：2026-12-20。每次推进后更新本表；详细基线数据见 `docs/quality/baseline-2026-12.md`。

| 任务包 | 状态 | 已落地内容 | 剩余事项 |
|---|---|---|---|
| R0-1 根 README 与架构说明 | 完成 | 新增 `README.md`、`docs/architecture.md` | — |
| R0-2 性能/容量基线快照 | 部分完成 | 新增 `docs/quality/baseline-2026-12.md`（代码规模、测试声明数、构建耗时、定向测试结果、复现步骤） | 运行时指标（采集吞吐、历史写入、查询 P95、内存、启动耗时）待在有站点数据或压测环境时回填 |
| R0-3 Core 依赖守护与 UTC 检查 | 完成 | 新增 `tools/ci/check-architecture.mjs`（10 个项目引用白名单 + Core/Data/Engine 禁本地时间）并接入 `ci.yml` 的 `backend-fast`；清理备份时间戳、进程运行时长等非展示用途的本地时间 | 其余展示/日志/协议用途的 `DateTime.Now` 保留 |
| R1-1 测点值 / 时间 / 错误模型收口 | 完成 | `TagValue` 新增可选 `DataType/Unit/Source/Sequence/SourceGeneration`（兼容旧报文），统一由 `TagValueFactory` 产出物理点/回读点/计算点/任务输出；`TagValueOrdering` 按“来源＋代次＋测点＋序号”判新旧（允许跳号、拒绝旧代次迟到值与重复样本），接入 `RealtimeCache` / `DeviceWorker` / `DeviceWriteVerifier` / `CalculatedTagEngine` / `CalcJobEngine` / `DeviceAcquisitionPathService` / `GatewayCenterService.Ingest`；时间用途（采样/设备/到达）写入注释与架构文档；新增 `ScadaError` + `ScadaErrorCategory` 及 `CollectorErrorClassifier` 映射；前端 `TagValue` 类型同步；新增/补充模型、缓存、重启代次、路径切换与计算输出测试 | 单位换算属性测试可在后续补强；前端类型校验需 `npm ci` 后执行 |
| R1-2 内部 API 版本化 + 统一错误体 | 完成（实现方式微调） | 新增 `ApiProblem`（`application/problem+json`，含 `code/category/message/issues/traceId`，保留 `title/detail`，支持 `extra` 扩展字段）与 `ApiVersionMiddleware`（响应头 `X-Scada-Api-Version: 1`，不接受未知版本）；`EndpointHelpers.BadRequest/ValidationProblem` 已切换；前端请求头带版本；**185 处 `Results.*` / `TypedResults.*` 错误响应全部迁移到 `ApiProblem`**（Conflict 94、BadRequest 17、Json 45、Problem 21、NotFound 8）；新增 `ApiContractTests`；补齐后端提示英文对照表 54 条（含新增的版本不支持提示），i18n 门禁通过 | 采用请求头版本而非路径前缀（避免破坏现有 `/api/*` 前端与 179 个 e2e）；`ProjectEndpoints` 2 处导入预览返回的是富视图对象（非错误文案）保留原载荷；空体 `Results.NotFound()/Forbid()/Unauthorized()`（278 处）保持原状；OpenAPI 契约与 `contract.ts` 需在 `npm ci` 后重生成并校验漂移（本机缺 `web/node_modules`） |
| R1-3 ~ R1-9 | 未开始 | — | 按 §6 顺序推进 |
| 评审项 A-02 项目导入、发布、版本与回滚 | 完成（P1） | `ProjectPublishInfo`/`ProjectPublishStatus` 拆分展示配置已保存、运行时已加载、网关已应用（含各网关修订与待应用列表）；`ProjectImpactAnalyzer` 在导入/回滚预览中列出受影响的可写点、在用配方、运行画面、报警规则与活动批次；提交继续校验 `baseSha` + 预览凭据（异地/异人修改同一测点返回 409 并需重新预览，前端自动重算差异）；回滚返回 `ProjectRollbackVerification`（运行快照、设备连接、网关版本、站点监听地址与本机凭据保持核对）；前端工程页展示三阶段状态、影响面与回滚核对，中英文文案同步；`ProjectApiTests` 新增旧预览拒绝、影响面、三阶段状态与回滚核对用例 | — |
| 评审项 A-03 设备对象模板与行业包 | 完成（P2） | 新增测试台非标设备模板 `ObjectTemplateExamples.TestBench()`（7 个只读保持寄存器测点：状态、节拍、真空度、流量、判定、故障码、SN；3 条报警；15 个面板节点）与 `GET /api/object-templates/examples/test-bench`，前端对象模板页新增“新建测试台模板”入口；`ProductVersion` 与行业包 `Source`（`<来源>/<名称>@版本`）、`minProductVersion`、附件清单/SHA-256 校验、`Verify` 返回逐项校验结果，预览/安装响应返回 `pack`；`packs/test-bench/` 提供模拟点表 `simulation-points.csv`、演示画面 `demo-screen.json`、报警触发脚本说明 `alarm-trigger.md`、自检清单 `self-check.md`，`tools/industry-pack/build.py` 支持附件内联与 `--verify`；重装旧包不重复建点也不降级已升级模板草稿；`IndustryPackTests` 覆盖来源/版本/附件校验与 10 台设备实例化、单台阈值本地覆盖、升级冲突显式选择、其余设备按预览更新及重复安装 | 前端类型检查/单测需在 `npm ci` 后执行（本机缺 `web/node_modules`） |
| 评审项 09 实时缓存、消息总线与 SignalR | 完成（P1） | `RealtimeBus` 拆出报警/界面/历史三条通道，分别统计队列深度、最老待处理时间与累计拒收数（`LaneMetrics`，接入 `/metrics`、诊断包 health.json 与 `SystemWatch` 告警）；界面通道队列满时按 DropOldest 合并中间值并计入界面丢弃，报警通道严格 FIFO、拒收时按测点合并记录漏样本时间区间（`DrainMissedEdges`），`AlarmEngine` 按区间定位漏边沿并用当前缓存值重评；`SignalRRealtimeBroadcaster` 增加常值点周期校准心跳（`RealtimeHeartbeatMs`，默认 5s），采样冻结后停止校准并按 `TagFreshness` 过期；`RealtimeHub.Snapshot` 返回带时间戳的授权最新快照，`hub.ts` 重连时先恢复订阅→对齐快照→按时间戳回放缓冲增量，跨重连水位拒绝旧连接迟到消息；`RealtimeBusTests`/`CalculatedValueBroadcastTests`/`RealtimeCacheTests`/`AuthorizationTests`/`hub-recovery.spec.ts` 覆盖分通道指标、漏边沿区间、常值心跳与冻结过期、重连快照对齐与订阅数恢复 | 前端类型检查/E2E 需在 `npm ci` 后执行（本机缺 `web/node_modules`） |
| 评审项 10 报警规则、状态和洪水抑制 | 完成（P0） | `RealtimeBus` 新增仅记录状态变化的环形边沿日志（`RealtimeEdge`，按序号回放，默认容量 65,536 条，暴露 `EvictedThrough` 淘汰水位）与订阅自身统计 `IRealtimeSubscription`（`alarm-engine` 独立容量/积压/拒收，区别于通道总量）；`AlarmEngine` 订阅边沿日志按原始采样时间顺序评估，限制每轮条数/耗时（边沿 256 条/25ms、定时 256 条/20ms，250ms tick 优先调度）给延时报警、暂挂/搁置到期与洪水退出留出时间；订阅拒收可回放时补放并计入 `EdgesReplayedAfterDrop`，边沿被覆盖或总线不支持回放时写入 `AlarmMonitoringGaps` 保留明确监控缺口并在追平后闭合；缺口与引擎诊断接入 `/api/alarms/summary`（`engine`/`monitoringGaps`/`stateMachine`）、`/metrics`（`scada_alarm_engine_*`）、诊断包 `alarms.json` 与健康告警（`alarm_subscription_dropped`/`alarm_edge_gap_open`/`alarm_edge_gap`）；新增 `AlarmStateMachine` 显式状态转换表（`Normal/Unack/Acked/RtnUnack` × `Raise/Recover/Ack/Shelve/Unshelve/ShelveExpire/OutOfService/ReturnToService/EnterStandby/BecomeActive/Restart`），`AlarmEngine`、`AlarmService.AckAsync`、`AlarmShelfService` 统一经 `Decide`/`DecideMode` 判定并返回拒绝原因；`AlarmResilienceTests`/`RealtimeBusTests` 覆盖持续高负载与短越限（原始事件、报警、恢复、首发、抑制计数）、延时报警/暂挂到期按时执行、订阅独立拒收、边沿回放与淘汰缺口可见 | 并发在途 Config/Runtime 模型改动由其他任务承担，需在干净工作树复跑全量后端测试；本轮验收测试通过 Engine 过滤集验证 |
| 评审项 04 设备、通道、串口档案与采集切换 | 完成（P1） | 通道诊断新增“超时贡献最大的设备”（按超时事务占用的总线时间排序，含超时次数、超时占用时长与占比，并给出单次占用均值/最大值区分“自身读得慢”与“在排队”）与“按扫描周期分组的实际延迟”（各设备采集任务最近窗口读取耗时按扫描周期档位聚合 Avg/P95/Max，并列出最慢设备）；错误归因新增 `DeviceErrorCause`（通讯错误 / 网关队列满 / 配置不一致 / 存储 / 其他），设备状态、采集诊断与网关设备状态均带归因，采集诊断样本按错误类型显示；采集切换证据（旧路径最后有效值、新路径首帧与耗时、回切条件）随 `/api/devices/acquisition` 返回并在设备列表展示；切换原因附带切换时刻健康明细（良好点数、最后有效值年龄）；切换时为不确定态分配代次屏障（大于旧 worker、小于重建后的新 worker），旧路径迟到回包被 `TagValueOrdering` 拒绝，不能覆盖新路径；新增测试模拟同一串口上一台慢从站与其他正常从站（慢站为超时贡献者、正常站自身延迟保持毫秒级仅排队变长并核切换原因）、主路径恢复不抖动（保持期内掉线清零计时、切回后再次故障需重新计满保持时间）、旧回包不覆盖新路径与切换证据；中英文前端文案与后端英文对照表同步 | 前端类型检查/E2E 需在 `npm ci` 后执行（本机缺 `web/node_modules`）；切换证据保留最近一次切换（进程内），不回溯更早历史 |
| 评审项 07 驱动插件、采集调度与写后回读 | 完成（P1） | 新增 `DriverCapabilities`/`DriverCapabilityCatalog`：全部内置协议与外部插件均声明读取上限（寄存器/位/字节/测点数）、文本能力、即时读取、回读延迟窗口与支持平台，插件目录快照 `DriverRegistration.Capabilities` 暴露并在加载时拒绝不支持当前平台的插件；`ReadPlanBuilder` 分块上限、文本测点校验与溯源即时读取判定统一读取该声明；`DeviceDiagnostics` 按设备分别统计排队/传输/解码/回读四阶段最近窗口 P95 与样本数（`metrics.stages`，并写入 `scada.collector.stage.duration` 指标）；`DeviceWriteVerifier` 在驱动声明的回读延迟窗口内对未到位反馈只读复核（每 20ms 一次，绝不重写），复核事件 `CommandReadbackRecheck` 与命令结果沿用同一命令编号（`CollectorEngine.WriteIdentifiedAsync`/`WriteTextIdentifiedAsync`、`LocalCommandLedger`、`GatewayAcquisitionRuntime` 透传）；`CollectorEngine` 配置变化先停旧 worker 再判静默，旧任务卡 I/O 时进入放弃名单、设备保持 Stopping 并拒绝该设备读写，其他设备独立采集，旧任务退出后自动重建恢复；新增 `WriteReadbackTests`（延迟两个扫描周期仍写一次且编号不变、反馈永不达标不重写、轮询与写入四阶段样本）与 `CollectorIsolationTests`（一台卡 I/O 他机持续采集/可写、旧实例未退出时写入保护、重建后写入成功） | 前端类型检查需在 `npm ci` 后执行（本机缺 `web/node_modules`）；只读复核窗口为进程内实时等待，长时间未到位按超时返回并在事件中保留各次复核 |
| 评审项 06 协议编解码与设备适配 | 完成（P1，缺口见验收矩阵） | 新增脱敏报文样本库 `tests/fixtures/protocol-samples/`（12 个文件、119 条样本，覆盖 Modbus/S7/MC/FINS/基恩士/汇川/信捷/台达/MQTT/Sparkplug/BACnet/OPC/IEC 104/DNP3/IEC 61850，含预期解析值与工程量），共享读取器 `tests/shared/ProtocolSamples.cs` 接入 `Scada.Protocols.Tests`（11 个样本用例）与 `Scada.Collector.Tests`（8 个样本用例）；修正 MQTT/Sparkplug 新鲜度语义（保留消息重放沿用源时间、重复与乱序旧消息不刷新新鲜度、Sparkplug 忽略旧/重复 DATA、重连需新 BIRTH）；补测基恩士、汇川、信捷、台达、Modbus RTU over TCP 的断线/重连与异常质量，四路径状态见 `docs/quality/protocol-acceptance-matrix.md`；新增 `GET /api/protocols/capabilities` 返回「支持组态 / 已装驱动 / 已联机验证」三级状态（含驱动名/来源/版本、设备数与最后联机时间），设备表单与设备列表新增三级标签与协议能力对话框，中英文文案同步；新增 `ProtocolCapabilityTests` 与 `protocols.test.ts` 能力用例（前端 vitest 7/7 通过，i18n 无本项报错） | 全量前端 `vue-tsc`/`i18n-check` 被并发改动的 `contractDrift.ts`/`HmiLibraryView.vue` 报错阻断；`ProtocolCapabilityEndpointTests` 因 `ConfigDbContext` 待迁移（并发改动）未能跑通，纯单测 2/2 通过；EtherNet/IP 缺 CIP 模拟器、OPC UA/DA 真环境与 Modbus RTU/ASCII 虚拟串口未覆盖，Modbus TCP/FINS/BACnet/DNP3 驱动级重连待补；样本为合成脱敏数据，待现场抓包替换补强 |
| 评审项 05 测点组态、地址、单位与批量导入 | 完成（P1） | `TagExcelService` 导出新增第 22 列“字节序”（设备级），导入按行识别字节序变更并列出 `DeviceChanges`；解析改为结构化 `ImportIssue`（行号＋表头字段＋错误码），整数/数值/可写布尔/存储方式/字节序非法均精确报错，重复或重叠地址同时标出冲突双方行，跨字寄存器越界、S7 DB/位偏移、字符串字节长度（UTF-8）、描述/单位超长均落到具体行字段；地址重叠或档位超限整批失败并回滚，计算工作簿错误同样整体回滚；预览新增 `Changes`（新建列全字段、更新只列变化字段，单列地址/偏移/字节序/位偏移/系数/单位/文本字节长度/可写并标记 `MeaningChange` 与只读转可写）、`DeviceChanges`、`Impacts` 与 `Samples`：量程变化时静态分析报警阈值、配方模板上下限/默认值、配方版本目标值与趋势上下限（含画面趋势目标线、仪表/控件上下限）的越界影响（只提示不改配置），样例展示原始值、换算值与按设备字节序编码的写回结果（只读不写回、中文 UTF-8 超长截断）；前端预览弹窗展示差异/影响/样例，中英文文案同步；`TagExcelTests` 新增 6 个验收用例（含重复地址、跨字寄存器、中文文本超长、倍率/单位/可写/字节序/量程联动、旧 15 列合法表导入再导出往返一致），隔离副本 24/24 通过 | 前端类型检查/单测需在 `npm ci` 后执行（本机缺 `web/node_modules`）；并发在途模型改动待合入后需在干净工作树复跑全量后端测试 |
| 评审项 42 备份、恢复、归档与容量管理 | 完成（P1） | 新增 `docs/recovery-checklist.md` 与 `docs/examples/recovery-checklist.example.json`：每站点维护 `recovery-checklist.json`（数据目录或备份包旁，部署平面不随备份打包），`RecoveryChecklistBuilder` 将清单与部署设置合并为 7 项（站点配置位置、凭据保管责任人、驱动包、网关身份、数据库、归档目录、许可处理方式），清单缺失/未填及备份不包含的部署项（站点文件、JWT、备份口令、网关本地身份、许可绑定机器码、驱动插件、归档/备份目录）汇总为 `DeploymentRemaining`；`BackupSpotCheckRunner` 在恢复演练还原后自动抽查一张历史趋势（最新 raw 采样点回看 1 小时有点且数值有限）、一份签批报告（优先已批准；xlsx/pdf 哈希、CMS 分离签名、审批清单重算与签名，`ReportSignatureVerifier`/`ReportApprovalManifest` 与在线 `ReportSigner`/`ReportSigningEndpoints` 共用）、一条完整 SN 链路（已确认记录与值快照 → 同 CycleId 尝试已确认已关闭无失败 → 配置库 `TraceabilityJob` 存在 → 扫码来源须有 Triggered 扫码流水）、画面/权限（有画面须有已发布版本、用户数 > 0、无孤儿角色分配），无样本跳过不算失败、有样本核验失败写入 `Problems`；`FindLatestDataTs` 给出恢复到的数据时间点 `DataThroughTs`，`RestoreReport`/`BackupDrill` 追加 `DurationMs`/`DataThroughTs`/`DeploymentRemaining`，`Scada.BackupTool` 新增 `drill` 命令并为 `drill`/`restore` 提供 `--report <json>` 验收记录；容量预测新增 `DataFootprintBytes`/`BackupStagingBytes`/`RestoreTempBytes`/`TempSpaceBytes`/`TempSpaceOnHistoryDiskBytes`，`MeasureHistory` 按数据体积（历史目录＋配置/运行库含 WAL/SHM）估算备份暂存与恢复临时空间，仅同卷落在历史盘的部分从可用量、`DaysUntilDiskWarn` 与 `HistorySizingPlan` 磁盘预算中扣除，新增 `history_temp_space_low` 告警与 `scada_history_data_footprint_bytes`/`scada_history_temp_space_bytes`/`scada_history_temp_space_on_history_disk_bytes` 指标；`docs/configuration-planes.md`、`docs/history-capacity.md` 同步；新增/更新 `BackupSpotCheckTests`、`RecoveryChecklistTests`、`SystemWatchTests`、`HistorySizingPlanTests`（验证结果见 `docs/quality/baseline-2026-12.md` §6） | 空白测试机实操验收需在真实站点备份上按 `docs/recovery-checklist.md` 步骤执行并留档（耗时、数据时间点、部署缺口、归档签名/画面/历史/权限与切换结论）；临时空间按数据体积近似，加密包解密后的临时 ZIP 与很大的报表归档未单独计；并发会话在途改动阻断 Server 全量构建时需在干净工作树复跑全量后端测试 |
| 评审项 33 内部 API 与外部系统集成 | 完成（P1） | 新增 `docs/quality/interface-semantics.md` 列出界面/SignalR、内部 REST、外部 REST v1、外部 TCP、OPC UA、Modbus TCP 从站、IEC 104 从站与 MCP 的读、写、审批/确认、质量码、空值、过期值、仿真点、错误体与禁止写入点结果矩阵；外部 REST `/api/v1/realtime`、`/realtime/batch` 接入 `TagFreshness`（过期降为 `Bad` 并返回 `stale=true`），与 TCP/OPC UA/从站及导出映射口径一致；新增 `QueryConcurrencyBudget`（`QueryBudget` 配置段：MES 2 槽/30s、导出 1 槽/120s，槽位满立即 `503 query_budget_exhausted` + `Retry-After`/`X-Scada-Query-Budget`），追溯/质量/OEE/报警分析/报表查询占 MES 槽，报表/质量/OEE/报警分析导出占导出槽，MCP 生产工具同步纳入 MES 预算，实时画面、报警分页与控制链路不占预算；追溯记录/采集异常/人工补录与质量检验分页新增不透明 keyset `cursor`/`limit`、`nextCursor`/`hasMore` 与 `X-Scada-More`/`X-Scada-Next`，非法游标 `400 invalid_cursor`，保留原 `page/pageSize` 兼容；常用端点补齐显式成功响应与 `ProblemDetails` 失败响应声明；新增 `InterfaceSemanticsTests` 覆盖预算拒绝与实时可用、导出一致性、游标稳定性、外部 REST 新鲜度与从站映射一致、只读点写入拒绝，`ExternalModbusSlaveTests` 增加只读槽位写返回 `0x03` 且缓存不变 | 前端类型检查/E2E 需在 `npm ci` 后执行（本机缺 `web/node_modules`）；全量后端测试受并行会话改动影响待干净工作树复跑 |
| 评审项 12 报警分析、事件复盘与交接班 | 完成（P1） | `AlarmAnalyticsService.CountCarriedAsync` 将权限/区域/等级/规则/类别条件通过 `AlarmSampleFilter` 下推数据库直接 `COUNT`（精确、不截断），仅旧内存谓词调用按 `(StartTs, Id)` 稳定键分批读取并返回 `AlarmCarriedOverInfo`（截断时标明扫描条数与覆盖时间范围），`LoadSamplesAsync`/`EventsAsync`/`VerifyRuleAsync` 查询补稳定次序；新增 `ReviewAsync` 与 `GET /api/alarm-analytics/review`：保留原始事件/活动时间线（按 `StartTs, Id` 排序），同设备按间隔切分报警群并给出群内首发事件（FirstOut/FirstUp/最早应报警）与按分钟/小时分桶的同设备趋势，仍受区域可见性与筛选约束；新增 `HandoverChecklistService` 与 `GET /api/handover/checklist` 自动聚合未恢复高优先级报警、重复报警、临时搁置、失联设备（采集状态 + 网关健康）、未知命令（本机/网关）与未完成工单，每条带 `originalEvent`/`owner`/`dueTs`/`linkPath` 及来源总数/截断/错误；`POST /{id}/submit` 冻结 `ChecklistJson` 并把清单事项按 `(sourceType, sourceId)` 去重后自动建立未结跟进，`POST /{id}/accept` 冻结 `AcceptedSnapshotJson`（交班快照 + 清单 + 签收时未结事项），新增 `GET /api/handover/records`、`GET /api/handover/records/{id}` 回看旧单；前端报警分析新增“事件复盘”页签与遗留截断提示，交接页新增自动交班清单、签收快照与历史交班单回看；迁移 `AddHandoverChecklistSnapshot` | 前端类型检查/i18n 通过；新增验收用例覆盖三条清单→签收→关闭一条→下一班两条未结且旧单仍保留三条签收快照 |
| 评审项 13 历史写入、磁盘暂存与缺口 | 完成（P0） | `HistoryWriterService` 内存缓冲同时受 `HistoryMemoryMaxRecords`/`HistoryMemoryMaxBytes` 约束，按点位重要性溢出（关键设备或启用中的 Critical 报警规则优先保留，先淘汰最旧普通点，必要时覆盖最旧关键点，缓冲全为关键点时新普通点丢弃），每次淘汰/丢弃按原始采样时间窗、条数与原因写入 `HistoryLossLog`（`HistoryLossWindow.Count` 持久化），目录不可写时保留内存并累计 `PersistFailures`，恢复后补写；失败后按 `ArchiveRetryBaseMs`/`ArchiveRetryMaxMs` 指数退避，退避期内新样本只入内存不逐条重试整批；`HistorySpool.DrainAsync` 支持 `ArchiveDrainBudgetMs` 时间预算且每轮至少推进一批，预算到点保留剩余批次不记失败；写入循环复用未完成的通道 `WaitToReadAsync` 任务；新增 `HistoryWriterDiagnostics`（已接受/已入库/内存积压/暂存积压/明确损失、内存峰值、重试次数与单分钟峰值、恢复耗时、对账差值 `Unaccounted`/`Balanced`），接入 Prometheus `scada_history_writer_*`、诊断包 `historyWriter` 与 `SystemWatch` 的 `history_writer_degraded` 告警；暂存写入服务路径使用 `recordDrop:false` 避免与内存重试重复记账；新增 `HistoryOutageResilienceTests`（可控时钟模拟 30 分钟数据库与暂存同时不可写再恢复：峰值 500 条/24KB、单分钟重试峰值 5 次、发布最大延迟 ~4.9ms、对账 1800=已入库 500+明确损失 1300；另覆盖关键点优先溢出、排空预算、通道等待任务复用、缺口日志不可写保留与恢复） | `contract.ts` 未重新生成（未改 OpenAPI 契约字段，仅新增非契约的 Prometheus 指标与诊断包字段）；验收为可控时钟压缩 30 分钟模拟，未做真实 30 分钟墙钟压测 |
| 评审项 14 历史趋势、降采样、聚合与漂移 | 完成（P1） | 新增 `HistoryGapKind.Disconnected` 与 `HistoryHoldEvidence`，`HistoryQueryService` 读取测点归档语义、设备离线报警（诊断类设备级报警）与区间前最后一次采样，仅变化归档不再按采样间距误报 `Missing` 而是输出恒定保持证据（并扣除失联/拒收/暂存丢弃/坏质量/仿真窗口），设备失联期间输出 `Disconnected` 缺口使趋势断线不被连线掩盖；周期归档按 `ArchivePeriodSec` 两倍推算缺口阈值；`HistoryGapFinder.Analyze` 统一返回 gaps/holds 并接入 `/api/history`、`/api/history/analysis`；`HistoryAnalysis` 在有效覆盖时长、时间加权积分中扣除失联/拒收/丢弃/缺失区间；`HistoryDownsampler` 在流式与批处理路径保留每桶峰谷、坏质量/仿真首尾与短尖峰，前端 `pixelSampling` 把 `Disconnected` 视为确认缺口、像素抽稀后禁用 LTTB 二次抽稀，分析面板展示恒定保持证据与设备失联缺口；聚合读写统一小时桶半开边界 `[from,to)` 并修复 `QueryAggregatePointsAsync` 遗漏 `BadCount` 投影；新增 `HistoryQueryService.ReconcileHourlyAsync` 与 `GET /api/history/reconcile` 按同一时区小时边界逐桶对账原始与小时汇总；聚合写入记录 `AggregateState.UpdatedTs`，`ReportTable` 增加 `aggregateUpdatedTs`，`ReportCoverage` 增加 `effectiveRatio`/`effectiveHours`，报表预览显示有效覆盖率与聚合更新时间；新增 `HistoryTrendReplayTests`（一小时恒定开关量+20~35 分钟设备失联+模拟量单点尖峰 999 与坏质量点：失联断开、保持证据、覆盖扣除至 75%、峰值保留、缩放下峰值与坏质量保留、原始与小时汇总对账 0 差异、聚合更新时间）与前端 `trendReplay.test.ts` | 开发中工作树含并行会话改动，`contract.ts` 仅手工同步本次新增字段/枚举，未执行全量契约重生成；真实 30 分钟/小时墙钟回放未做，验收用共 1 小时时间窗样本回放与可重复测试固定 |
| 评审项 15 表达式、计算任务与工厂日历 | 完成（P1） | 新增 `CalculationExplanationModels` 与 `CalculationExplanationStore`（每个输出保留最新解释、按公式版本保留最近 8 份、最近 20 份异常求值；容量有界），`CalculatedTagEngine`/`CalcJobEngine` 求值时记录公式版本（表达式 `CalculationRevision` / 任务发布或定义版本）、每个输入的时间、单位、质量、仿真、新鲜度、异常原因与上游链，`CalculationExplanationService` 提供 `/api/calculations/explanations`、`/explanations/{tagId}`（含版本列表与当前配置版本）、`/explanations/{tagId}/versions` 并按区域 View 过滤；新增 `CalculationReplayService` 基于历史原始样本重放新旧公式/任务配置（累加/运行时长/能耗/受限脚本；C# 离线重放明确拒绝），输出逐样本差异与单独列出的异常输入区间（缺失/坏质量/过期/仿真）及对每个下游节点/输出的影响统计，提供 `POST /api/calculated-tags/compare` 与 `POST /api/calc-jobs/compare` 及前端计算测点/计算任务编辑器的发布前历史对比对话框（含异常输入下游影响表）；`FactoryCalendarService` 暴露持久化 `CalendarVersion`（取 `SiteOperationsSettings.Revision`），`CalcJobMath.ShiftWindow` 处理跨午夜班次与边界归属；新增运行库 `ShiftSettlements` 表与迁移 `AddShiftSettlements`、`ShiftSettlementService` 冻结结算时区/日历版本/公式版本/任务配置快照/输入摘要，支持 `GET/POST /api/calc-jobs/{id}/settlements`、`GET /api/calc-jobs/settlements/{id}`、固定版本重算 `POST .../recompute`（重算两次产量与时间窗一致，修改日历后仍按冻结版本）与改公式对比 `POST .../compare`（同一时间窗重放并逐字段解释差异来源、异常输入影响），`CalcJobsView` 新增班次结算对话框；新增 `CalculationExplainView.vue`（路由 `/calculations/explain`、导航入口）展示公式版本、输入时间/单位/质量/仿真/新鲜度、上游链与保留版本；`CalculationInsightTests` 5 例覆盖三级计算链过期输入最终值不得正常且可溯源、历史对比异常输入下游影响与正常差异分离、跨午夜班次固定版本重算两次一致及修改系数/脚本公式的差异来源、班次窗口边界、任务派生点解释字段；`FactoryCalendarServiceTests` 增加日历版本持久化用例 | C# 脚本不支持历史样本离线重放/对比（显式返回 400）；解释快照保存在进程内有界缓存，重启后首次查询按当前配置与实时缓存现场构造；并发会话在途改动期间 `LocalizationTests`/`EndpointWriteClassificationTests` 仍有既有失败（本次新增后端提示已全部补英文翻译，分类/注册与 `CalcJobApiTests` 通过）；`contract.ts` 已重生成并登记同名手写 DTO 漂移检查，`contract-coverage.json` 因并行会话新增匿名响应端点按当前 585/217 更新；前端 `vue-tsc`/`eslint`/`i18n:check` 通过，前端单测未全量重跑 |
| 评审项 16 C# 脚本、脚本库与执行进程 | 完成（P0，开放脚本时） | `CSharpScriptHost`/`CSharpScriptOptions` 增加受限运行身份（`RunAsUser/RunAsPassword/RunAsDomain`、`RequireRestrictedIdentity` 启动期校验）、显式授权串口/写点（`AuthorizedSerialProfiles`/`AuthorizedWriteTags`）与 `WorkingDirectoryRoot` 工作目录根，Worker 请求携带策略与授权信息并在串口/写点入口二次校验，`GET /api/calc-jobs/csharp/capabilities` 返回策略/执行器版本、身份与授权清单；`ScriptPolicyIdentity.Compose` 组合策略版本（配置版本 + 基础策略版本 + 额外禁用类型/命名空间 + 授权清单），`ScriptWorker` 以程序集 MVID 作为执行器版本经握手上报，`CompileCache.Key` 与 Host 槽位缓存键显式加入策略版本与执行器版本，策略变更后重建 Worker 且源码不变首次调用强制重新校验；`CSharpScriptException` 区分超时 `Timeout` 与进程退出 `WorkerExited` 等终止原因，`CalcJobEngine` 记录运行库新表 `CalcJobExecutions`（迁移 `AddCalcJobExecutions`，每任务保留 50 条，关联 `PublicationId/ScriptRevision/LibraryVersions/PolicyVersion/ExecutorVersion/TerminationReason/ElapsedMs/Error`），错误信息带脚本版本，`CalcJobStatus` 增加脚本版本/发布版本/终止原因/策略/执行器字段并新增 `GET /api/calc-jobs/{id}/executions`；配置库 `CalcJobPublications` 新增审批人/审批时间、`LibraryVersions`（名称/修订/SHA-256）、`CompileMs`、`PreviousPublicationId`、`PreviousGoodPublicationId`（迁移 `AddScriptPublicationAudit`），发布接口支持 `approver` 参数，回退生成新发布记录并保留旧库版本元数据；前端 `CalcJobsView` 发布历史展示审批人/编译耗时/上一可用版本并新增执行记录对话框，API 类型与契约同步；`ScriptExecutionPolicyTests` 4 例覆盖仅改变策略版本/规则时源码不变首次调用重新校验、写点/串口/工作目录显式授权与受限身份启动校验，`ScriptExecutionIsolationTests` 3 例覆盖超时与进程退出时主采集与其他计算任务持续运行、错误定位到脚本版本、重发布后恢复、发布记录审批人/库版本/耗时/上一可用版本及回退后结果可复核 | 受限运行身份仅 Windows 支持（Linux 建议以专用低权限服务账户运行整个服务），本机测试未创建真实低权限系统账户，仅覆盖启动校验与参数传递；并行会话在途改动期间 `LocalizationTests` 仍有其未翻译条目失败（本次新增中文提示已全部补英文翻译），`Scada.Data.Tests` 仍有并行会话新增运行表未入清理目录/配置计数相关的既有失败；`contract.ts` 已重生成并登记 `CalcJobExecution`/`SpcSamplingMode` 漂移检查，`contract-coverage.json` 按并行会话当前基线更新为 588/219；`ScriptExecutionPolicyTests`+`ScriptExecutionIsolationTests`+既有脚本/计算任务测试 61/61 与 Core `CalcScriptReleaseTests` 4/4 通过；前端 `vue-tsc`/`eslint`/`i18n:check` 与契约检查通过 |
| 评审项 17 单点控制、复核、回读与命令追踪 | 完成（P0） | 本机数值与文本统一纳入 `LocalCommandLedger` 持久账本：`LocalControlCommand` 新增 `PayloadType`/`Text`/`ContentHash`（迁移 `AddLocalCommandPayload`，旧记录默认按 `Number` 解释），`GatewayCollectorCoordinator.WriteTextIdentifiedAsync` 改走同一账本；同编号按操作者（系统账号按来源名）、设备、测点、载荷类型与内容标识比对，不一致返回 `NotSent`，结果未知不会重发；`LocalCommandLedgerReconciler` 启动时在受理请求前同步收口滞留 `Running` 为 `Unknown`；持久结果补齐文本回读 `ReadBackText`；网关命令补齐服务账号操作者比对与审计 `CommandId`；新增 `CommandTrackingService` 与 `GET /api/commands/{id}`（响应 `CommandTrackingStatus`），按编号汇总本机账本、网关命令表、双人复核 `ControlRequest` 与运行库操作反馈（含接管核对记录），保留管理员/操作者或复核人加测点区域权限；结果未知返回 `ManualCheckRequired/ManualCheckMessage` 转人工核对；前端 `CommandReceipt`/`commandTypes`/`commandFeedback` 展示来源、载荷文本、回读文本、复核状态、最新反馈与人工核对提示，契约重生成（590/221）并登记 `CommandTrackingStatus`/`CommandApprovalInfo`/`CommandFeedbackEntry` 漂移检查；测试：`CommandTrackingTests` 4 例与 `GatewayNumericCommandUsesPersistentIdentityAndUnifiedQuery`/`GatewayTextCommandWritesOnceRejectsConflictsAndReportsExplicitUnknown` 覆盖数值/文本×本机/网关四种组合、并发同文本只写一次、重启后取回结果或明确未知、同编号不同文本/操作者/测点拒绝、双人复核与反馈汇总及权限；`LocalCommandLedgerTests` 增加文本/并发/崩溃与旧记录兼容用例；Server 定向 12+9+22 例、`DatabaseUpgradeTests`/`DatabaseUpgradeDrillTests`、前端契约/`vue-tsc`/`eslint`/`i18n` 与相关 vitest 通过 | 并发在途 `LocalizationTests` 仍有并行会话新增未翻译条目与既有 `/api/auth/logout` 分类失败；`Scada.Data.Tests.RuntimeCleanupCatalogTests` 因并行会话 OEE 运行表未入清理目录失败；网关“底层有效写入一次”在服务层以唯一命令记录与单次授权/回执口径验证，未启动真实网关进程与驱动 |
| 评审项 18 顺序控制、点动、挂牌与操作许可 | 完成（P0，启用操作时） | `ControlWorkflowService` 在每一步记录前置条件、已发命令、回读值、反馈条件、超时与退出事件到持久时间线（`ControlStepResult.Events`/`ControlStepEvent`），断线回执丢失、切备、执行中挂牌与反馈迟到均置 `NeedsFieldCheck` 并立即取消等待、停止本步、不自动续跑/重发；`ControlFieldCheckService` 与 `POST /api/control/runs/{id}/field-check` 只允许登记现场核对结论（含依据与操作者），重复登记拒绝，需区域控制权限；运行详情新增 `handoff`（停在哪步、已确认动作、有权继续者、责任边界）与逐步时间线，`ResponsibilityBoundary` 明示上位机只提出控制请求、联锁由设备侧保持、失联后须现场核对；点动租约与挂牌沿用既有实体并进入时间线；前端 `ControlView` 展示时间线、现场核对交接面板与核对弹窗，双语 i18n 同步；`ControlExecutionTimelineTests` 5 例覆盖按下断网、步骤切备、执行中挂牌、反馈迟到与越权核对，验证底层只写一次、页面定位停步与有权继续者 | 现场核对只登记结论，不恢复运行、不重发命令；责任边界以服务常量和文档声明，实际联锁仍需设备侧逻辑保证；并行会话在途 `LocalizationTests` 仍有其未翻译条目失败（项 18 新增提示已补英文），`UnreleasedMomentaryLeaseIsReleasedOnRestart` 在全量并行下偶发、单独运行通过 |
| R2 / R3 全部 | 未开始 | — | 依赖 M1 契约冻结后推进 |
| 评审项 29 大屏轮播、值守与确认 | 完成（P1） | 播放列表新增 `PauseOnAlarm`/`PauseAlarmLevels`（仅 Critical/Warning，启用但为空默认两者，工程包导出/导入同步，配置迁移 `AddKioskPauseConfig`）；Runtime 新增值守会话、轮播停留、人工确认三张表（`KioskDutySessions`/`KioskDwellRecords`/`KioskConfirmationRecords`）：同一终端重新登记（切换账号/重启客户端）即吊销旧值守资格，资格 12h 滚动过期；停留记录按 `entryId` 幂等、与人工确认分开留痕；人工确认须持有当前账号在本终端的有效值守资格，`requestId` 重放与同修订重复确认均不重复签收（唯一索引 `PlaylistId+PlaylistRevision`），失效资格统一 409 `kiosk_duty_invalid`；`KioskPlaylistEndpoints` 新增 `POST /{id}/duty`、`PUT /{id}/duty/{dutyId}`、`POST /{id}/duty/{dutyId}/end`、`POST /{id}/confirm`（`/ack` 为同逻辑别名）、`POST/GET /{id}/dwells`、`GET /{id}/confirmations`、`GET /{id}/displays`（站点、当前画面版本、最后有效数据时间、在线状态）；`KioskScreenView.vue` 新增屏幕 HUD、显式“人工确认”按钮、15s 值守心跳、断网保留停留队列并在重连重登记后补报、账号切换清队列并重登记、按配置级别暂停轮播并定位到绑定测点画面、横幅内“恢复轮播”明确恢复；`KioskPlaylistsView.vue` 新增报警暂停配置表单与“值守与记录”对话框（屏幕状态/停留/确认分开列表）；中英文文案同步；`KioskPlaylistTests.CarouselDutyDwellAndConfirmAreSeparateAndSurviveReconnectAccountSwitchAndRestart` 覆盖轮播途中断网、恢复、切换账号并重启客户端后旧值守资格失效、画面回到正确站点与修订、不重复签收 | 前端 E2E 未在并发环境运行；`contract.ts` 已重生成，`contract-coverage.json` 因并行会话新增未声明响应类型的端点仍差 4 项待其补齐；`LocalizationTests` 与 `RuntimeCleanupCatalogTests`/`ModelConfigurationTests` 现存失败来自并行会话（i18n 基线条目、`AlarmMonitoringGap` 实体） |
| 评审项 19 配方管理与版本下发 | 完成（P1） | 新增部分下发核对页 `/recipes/downloads/:id`（列表/详情抽屉可进入），逐项显示旧值、目标值、实读值、容差、命令号、确认人与复核人，可按已成功/已暂存/结果未知/失败/未执行分组筛选；`RecipeDownloadView` 返回 `groups` 与 `effective`（仅 Completed 或人工核实关闭后才算整套生效，部分下发/结果未知核实前保持未生效）；新增只读 `POST /api/recipes/downloads/{id}/recheck`，仅读取实时值记录 `latestReadBack/latestCheckedTs/latestCheckedBy/latestMatches`，不改变原状态也不重发任何参数；模板与版本新增可选暂存区配置（参数 `stagingTagId` + 模板 `stagingApplyTagId`，工程包引用与影响面同步），支持时先逐项写暂存区并回读核对，全部一致再写整组生效信号，任一失败/未知不写生效信号且现场仍为原配方；老设备保持逐项直接下发；`RecipeTests` 新增 10 参数第 6 项回读异常（分组/只读重核对不重发前五项/核实前不生效/核实后生效）、暂存区整组生效、暂存区部分失败与配置校验用例，24/24 通过；前端 `vue-tsc`、`i18n:check`、`eslint`、`check:access` 通过 | 并发会话在途迁移/未翻译文案与 `contract-coverage.json` 缺口需在干净工作树复跑全量；暂存区整组生效信号写入值固定为 1（未提供按测点配置生效值）；真实设备暂存区流程需现场联调 |
| 评审项 20 工艺单元与生产批次 | 完成（P1） | 创建批次时冻结过程单元（版本/模块）、产品名、配方（模板版本/版本快照/参数与目标值）、顺控（版本/步骤）及关键测点映射（测点/设备/地址/缩放/暂存区）快照并生成映射内容版本号；新增 `GET /api/production-batches/reviews` 复核队列，将“配方生效但未开工”与“已开工但追溯中断”分成两个独立入口并附各自证据，`POST /api/production-batches/{id}/review` 只记录复核结论且不改变批次状态、不自动重试顺控或补采追溯；批次结束后可通过 `POST /api/production-batches/{id}/quantities`（别名 `/reconcile-quantities`）按合格/报废/返工/待检四项核对数量并校验合计，未核对或未结束不视为正常结批；`POST /api/production-batches/{id}/restore-recipe` 用批次冻结的旧配方版本生成新草稿，运行期间发布新版本不影响已开批次；配方成功而顺控失败时保留下载证据并标记 `recipeEffective`，批次保持失败且不能计为完成；生产批次页展示冻结版本/测点映射/配方生效证据/复核入口/追溯尝试/数量核对与旧版本还原按钮，中英文文案同步；`ProductionBatchTests` 新增冻结快照与发布新版本后还原旧版本、配方成功顺控失败保留证据、两类复核入口互斥与复核关闭、四项数量核对与未结束拒绝用例 | 并发会话在途迁移/未提交改动需在干净工作树复跑全量后端测试；追溯中断按批次区域与批次时间窗内的追溯采集失败/中断尝试识别，真实现场追溯任务与批次绑定方式需联调确认 |
| 评审项 27 HMI 画面设计、发布与运行 | 完成（P1） | `ScreenIssue` 新增 `Category` 与稳定分类 `ScreenIssueCategories`（missing-binding / non-writable / unit-mismatch / hidden-action / restricted-navigation），`ScreenValidator` 为控制动作未绑定/指向已删除测点/只读目标、面板命令、图表多测点、动画、模板占位符与主绑定缺失补分类；`ScreenPublication.PrepareAsync` 增加 `AccessContext`，发布检查与 `/api/screens/validate` 在阻断项之外同样返回 `AdvisoryWarnings`（单位不一致、隐藏控件仍关联动作，展开模板后折叠为宿主图元并保留分类）与 `AddRestrictedNavigationWarningsAsync`（跳转目标为当前账号无查看权限区域的已发布画面）；前端 `publishCheck.ts` 统一分类顺序与分组，`ScreenDesignerView.vue` 阻断项/警告按分类分组并逐条定位图元（单位与跳转字段定位扩展、属性面板单位项标记），`controlActions.ts` 配合 `useDesignerConflict.ts`/`ScreenVersionsDialog.vue` 在版本比较中单列并置顶控制动作新增/删除/变更；运行端 `ScreenCanvas.vue` 新增图元数据状态角标（图标＋过期/坏质量/仿真文本＋采样时间），`dataTrust.ts`/`DataTrustBadge.vue`/`workspaceTrust.ts` 增加 `simulated` 状态及图标与时间，`canControlBoundTag` 校验测点可写且为物理点、`ScreenRuntime.vue` 对测点已删除/不可写给出明确拒绝提示；中英文文案同步；后端 `ScreenPublicationTests` 新增分类校验与验收全流程用例（复制画面后清除绑定＋写点改只读→发布检查定位两个控件、保存/发布拒绝、运行端拒发只读命令且无采集写入、回退旧发布版后草稿保留），前端新增 `publishCheck.test.ts`/`controlActions.test.ts` 并扩充 `dataTrust.test.ts`，`vitest` 76 文件 355 用例通过、改动文件 `eslint` 通过 | 全量 `vue-tsc`/`i18n-check` 仍受并发会话在途改动（`contractDrift.ts`、`KioskScreenView.vue`）阻断；后端筛选集 111/112 通过，1 例 SignalR 快照用例在并发会话重建 `Scada.Data.dll` 期间失败，需在干净工作树复跑全量；运行端角标与权限提示的 E2E 未运行 |
| 评审项 40 高可用、见证租约与接管核对 | 完成（P0，部署主备时） | `GET /api/ha/status` 追加五个独立分面：主机资格 `qualification`、控制许可 `control`、复制延迟 `replication`、未决命令 `pending`、未回放历史 `historyBacklog`（运行库落后、历史暂存与历史缺口分别展示）；新增 `HaPreflightService` 与 `GET /api/ha/preflight`，逐项检查对等连接保护（非回环 HTTP 判阻断）、`Ha:SharedKey` 长度、`keys/ha-dataprotection.pfx` 能否用共享密钥打开、密钥环哨兵能否解密、见证目录（开启自动切换但未配置或不可写判阻断）与状态目录可写，生产环境启动时评估并写告警日志；新增 `HaTakeoverJournal`（`StateDir/takeover-log.json`，保留 50 条，原子写入）记录每次升主的接管原因分类、操作者、最后同步位置（配置/历史/运行库时间戳与落后行数、配置 SHA、各游标、运行库变更水位）、恢复耗时（从最近一次看到对端为主机或本机降级算起）与可能缺失时间窗口 `gapFromTs→gapToTs`，升主后首次写入业务表（跳过 `OperationLog`）时补记 `firstWriteTs/firstWriteTable/firstWriteWatermark` 并闭合窗口；`TakeoverReviewService` 新增 `POST /api/ha/takeover-review/commands/{id}/verify` 由授权人员逐条核对未知控制命令（需全局系统权限加命令所属测点区域控制权限），结果 `not_executed/executed/unresolved` 与依据只追加 `OperationLog`，不修改命令状态、不重发、不续跑，已确认命令再次提交返回 409，`unresolved` 保留在未决列表；运维页展示五个分面卡片、接管记录表与部署预检，系统页接管核对区新增逐条核对按钮与已核对计数，中英文文案同步；新增 `HaPreflightTests`/`HaTakeoverJournalTests`/`HaTakeoverSimulationTests`（真实双进程 + TCP 代理）并扩展 `HaClusterTests`/`TakeoverReviewHistoryTests`，覆盖主机进程退出、网络分区、见证不可用、原主机重新上线、首次写入闭合窗口、部署预检与未知命令核对不续跑 | 双机模拟为单机多进程共享仲裁目录，非真实双机网络与磁盘故障；生产部署前仍需按 `docs/high-availability.md` 在真实双机执行预检与切换演练并核对 `takeover-log.json`；并发会话在途改动阻断 Server 全量构建时需在干净工作树复跑全量后端测试 |
| 评审项 41 配置库、运行库、历史库、迁移与审计投递 | 完成（P1） | 三库迁移前备份统一走 SQLite 在线备份：配置库 `pre-migrate-config-*`、运行库 `pre-migrate-runtime-*`（`DatabaseInitializer.MigrateRuntimeAsync`）、历史库 `pre-migrate-history-<文件>-*`（`HistoryDbFactory`），按前缀各保留 5 份，备份失败中止迁移；CI 的 EF 模型漂移检查补上 `HistoryDbContext`，并在 workflow/文档中明确“迁移数量体检（analyze.py 条数预算）”与“模型差异检测（has-pending-model-changes）”是两个不同检查；`AuditOutboxHealthSnapshot` 新增 `PendingCount`/`OldestPendingTs`，健康告警 `audit_outbox_failed` 带积压条数与最老写入分钟数，`/metrics` 新增 `scada_audit_outbox_pending`、`scada_audit_outbox_oldest_pending_timestamp_seconds`、`scada_audit_outbox_oldest_pending_age_seconds`；新增 `DatabaseUpgradeDrillTests`（基线迁移=最早仍受支持版本、评审日前最后检查点=上一正式版本两套脱敏库）：升级三个库→核对设备/测点/用户区域/报警规则/画面版本（流程画面与运行布局）/未完命令（Pending+Executing+本机命令）/指定历史片段→校验 `pre-migrate-*` 回滚点→`BackupService` 创建/校验/演练/还原后再核对同一清单；新增 `AuditOutboxTests.BusinessCommitSurvivesUnwritableAuditThenRecoveryWritesExactlyOneAudit`（运行库不可写时业务提交成功且发件箱留行、积压最老时间可见、恢复后内联+后台投递只落一份审计且积压归零）与 `PreMigrationBackupTests`；跨库读写约定与演练步骤见 `docs/quality/data-upgrade-drill.md` | 尚无对外正式交付版本，正式发布后需把两套演练输入固定为对应交付版本的脱敏库并记录校验和；前端无需改动 |
| 评审项 36 产品许可与现场续期 | 完成（P1） | `Scada.Core.Licensing.LicensePolicy` 定义五类能力（监视/报警/导出/维护/写控制）在试用/活跃/临期/受限下的处置矩阵与后台继续项，`LicenseLifecycle` 提供到期前提醒节奏（`ReminderDays` 默认 30/15/7/3/1，`reminders`/`nextReminderAt` 随 `GET /api/license` 快照下发）、变更类型（新激活/续期/换机/缩短/重签）与离线续期申请（`LicenseRenewalRequest` 含校验码与可复制文本）；`LicenseService` 增加 `ILicenseEnforcement.Allows(capability)`、`AllowedWhenBlocked` 合同放行配置、`RenewalContact`、事件历史（`license.json` 最近 50 条）、进入受限状态主动断开实时会话（`SessionRegistry.AbortWhere`）与 `GenerateRenewalRequest`；`LicenseCapabilityMap` 把请求归到五类能力，`LicenseGateMiddleware` 按能力处置并返回 `capability`/`disposition`，`SignalRRealtimeBroadcaster`/`SignalRAlarmNotifier` 受限停推，`CSharpScriptLicenseGate` 改走 `Allows(WriteControl)`；新增 `LicenseRecoveryVerifier` 与 `GET /api/license/history`/`recovery`、`POST /api/license/renewal-request`/`recovery/verify`，激活（恢复/续期）后自动重新校验会话与未决操作（过期控制申请作废、统计待复核请求/配方下载/点动租约并写审计）；`LicenseView.vue` 增加提醒节奏、续期联系人、许可影响范围表、离线续期/换机/恢复演练申请（复制文本/下载 JSON）、恢复校验与事件记录，`LicenseGuard.vue` 按提醒分档弹窗并展示影响范围，中英文文案同步；`Scada.LicenseTool renew` 读取申请 JSON 校验校验码后离线签发；新增 `docs/license-renewal.md`（角色职责、提示节奏、处置规则、离线续期/换机/恢复演练步骤、隔离站点验收记录表与测试站确认清单）；新增 `LicenseLifecycleTests`（Core/Server 隔离站点生命周期：临期→到期→换机→续期→恢复后校验会话与未决操作）与闸门能力分类用例 | 隔离站点实机验收需按 `docs/license-renewal.md` 第 7~9 节执行并填写记录表；合同放行能力（`AllowedWhenBlocked`）的路由分组按 `LicenseCapabilityMap` 规则，非默认合同需现场确认；并发会话在途改动阻断 Server 全量构建时需在干净工作树复跑全量后端测试 |
| 评审项 35 MCP 工具与自动化授权 | 完成（P1） | `McpAuthorization` 把 35 个变更工具拆成四项独立授权项：production-record-write（`confirm_downtime`/`save_report_template`/`generate_report`）、master-data-write（区域/设备/测点/报警规则）、engineering-publish（画面/HMI 布局/对象模板的保存与发布）、field-control（写值/顺控/配方/挂牌/重连/报警处置/控制模式）；`ExternalApiScope` 新增 `McpProductionRecordWrite=16`/`McpMasterDataWrite=32`/`McpEngineeringPublish=64`/`McpFieldControl=128`（`All` 仍 15，不复用 REST 的 `Write`）；`UseScadaMcp` 对 `X-Api-Key`/`Bearer scada_...` 用 `ExternalApiKeyService.FindFreshBySecretAsync` 每次实时读库判定，撤销/停用/缩减授权立即生效并作废该调用方旧预览，无名调用方改由 `McpOptions.AllowProductionRecordWrites`/`AllowMasterDataWrites`/`AllowEngineeringPublishes`/`AllowControlWrites` 四个开关控制（保留旧 `AllowConfigurationWrites` 仅覆盖三类非控制写）；写工具始终注册，tools/list 过滤器只列出调用方持有授权项的工具，CallTool 过滤器在规划前按授权项拦截并返回 `forbidden`；所有变更工具改为两步：首次调用不执行，返回 `requiresConfirmation`、`previewId`/`confirmToken`、`authorization`、`caller`、`object{type,id,version}`、`issuedTs`/`expiresTs`（`Mcp:PreviewTtlSeconds` 默认 300）、`summary`/`impact`/`diff`/`message`；确认时校验调用方/工具/参数指纹/有效期/当前授权并重跑变更规划器比对对象版本，参数不同返回 `preview_invalid`、过期 `preview_expired`、对象或依赖变化 `preview_stale`；同一令牌重复确认返回首次结果、并发确认返回 `idempotency_in_progress`，配合 `requestId` 幂等保证相同请求只产生一次业务变更；`McpAuditWriter.RecordAsync` 新增 `source`/`commandId`/`details`，MCP 审计行保留 `UserName=mcp:lan` 站内执行身份与来源 IP，同时写入外部调用方 `apikey:<name>#<id>`/`anonymous:<ip>`、业务编号（requestId/结果主键/previewId）及含 `externalCaller`/`callerKind`/`callerName`/`callerKeyId`/`callerAddress`/`executionIdentity`/`authorization`/`businessId`/`previewId`/`result`/`tool` 的 JSON 明细；契约升级至 1.5（新增 `forbidden`/`preview_invalid`/`preview_expired`/`preview_stale` 错误码、授权与预览确认语义、`previewTtlSecondsDefault`），`scada://guide`、`appsettings.json` 与 `/api/external/status`（四个独立开关、`previewTtlSeconds`、`authorizationItems`）同步；新增 `McpAuthorizationTests`/`McpPreviewExpiryTests` 覆盖仅生产记录写密钥看不到也调不动发布/顺控/主数据工具、只预览不落变更、令牌绑定调用方与参数、重复确认与相同 requestId 只改一次、吊销/停用后旧预览 403/preview_invalid、对象版本变化返回 preview_stale、过期返回 preview_expired、审计外部调用方/执行身份/业务编号/结果字段 | 预览令牌为进程内存储，重启或主备切换后需重新预览；并发会话在途改动期间全量后端回归需在干净工作树复跑 |
| 评审项 34 AI 只读查询与现场诊断 | 完成（P2） | 在 `/api/ai` 只读组新增三类现场诊断查询：`GET /api/ai/field/shift-downtime`（按区域班次窗口 [班次开始, at) 裁剪已确认停机事件排名，未确认候选与缺/已删原因只列缺口不推断）、`GET /api/ai/field/alarm-context`（报警前后 N 分钟窗口：报警生命周期/相关报警/主测点质量变化作为已验证事件，规则 Cause/Action 仅作待检查项并注明“配置文本，不是已验证结论”，历史缺失/非 Good/仿真/报警监控缺口逐项列出）、`GET /api/ai/field/sn-ng`（Failed 采集记录字段级 PassValue/FailValue 判定 + 质检不合格项实测值与上下限，Failed 无字段项/NotEvaluated/Unknown/仅失败尝试均列缺口不编造根因）；统一信封返回时间范围、设备、可验证事件顺序（含记录类型/记录 ID/原始记录链接）、待检查原因（带依据）与数据缺口、`links.handoverDraft` 草稿入参；新增 `POST /api/handover/drafts/from-diagnosis` 按三类诊断一键生成不完整交班草稿（`complete=false`+`missing`，原样提交被拒，须人工核实补齐）并写审计；`AiToolManifest` 追加 3 个只读工具；全部按调用者区域过滤（显式越权 403 且不回传对象数据），仅读配置/运行/历史库不触控制；新增 `AiFieldDiagnosisTests` 覆盖「有明确答案并与 `/api/oee/analytics`、`/api/oee/downtimes`、追溯/质检记录核对」「数据残缺」「跨区域无权」三组问题及不触发控制、草稿生成验收 | 交接页正文展示 AI 诊断分区待前端接入（当前草稿 JSON 与跳转链接由 `handoverDraft` / `items` 提供）；前端类型检查/E2E 未运行 |
| 评审项 37 网关离线缓存、上传与命令日志 | 完成（P1） | `GatewayAgentStore` 升级 schema v2（原地保留 v1 Outbox 与命令日志），新增分钟桶 `SpoolFlow`（`AddedBytes/AckedBytes/AddedBatches/AckedBatches`）与独立 `PauseIntervals`（开始时间、恢复首条成功落盘样本时间、原因、暂停时已保存待传字节/批次数）；`GatewaySpoolHealthEvaluator` 按最近 15 分钟净写入速率估算剩余可离线时长（可离线容量取队列剩余与磁盘可用减预留的较小值，限制来源标 `queue`/`disk`，净速率≤0 时不给估算），并跟踪队列占用、磁盘空间、最老未确认时间与命令日志未回报数，原因码含 `queue_threshold`/`offline_duration_low`/`disk_low`/`spool_full`/`storage_pause_active`，级别 `Normal/Warning/Full`；`GatewayHeartbeat.Storage` 随心跳上报，`GatewayAgentOptions` 新增 `CapacityWarnRatio`/`DiskReserveBytes`/`OfflineWarnSeconds`，`status.json` 增加 `storagePaused/capacityLevel/storage`；运行库新增 `GatewayBatchTraces`（网关提交 `SubmittedTs` → 中心收件 `ReceivedTs` → 历史完成 `HistoryCompletedTs`，含死信/失败信息，随 `GET /api/gateways/{id}/batches` 下发）与 `GatewayStorageReports`（心跳报告快照），`GatewayDeviceAlarms` 对归因 `Storage`/`GatewayQueueFull` 的已知存储故障不生成设备离线报警；`GatewaysView.vue` 主表积压列展示容量标签/存储暂停/离线估算，详情新增“离线缓存与容量”区（已保存待传与存储暂停未采集分列卡片、暂停区间表并提示不代表 PLC 离线）与“批次三阶段”表，中英文文案同步；新增 `GatewaySpoolHealthTests`（队列/磁盘限制估算、预警/满载/暂停汇总、v1 原地升级、窗口外流量忽略）与 `GatewayCenterTests.OfflineCache` 验收用例（7 测点正常吞吐断网→预警→满载暂停→恢复首包确认丢失→重发补齐且收件箱/历史不重复→三阶段轨迹→暂停区间闭合→存储暂停不触发设备离线报警） | 断网与确认丢失为协议层模拟（单机最小宿主 + 缩小队列容量），真实测试站长时间断网演练与磁盘写满场景需现场复核；并发会话在途迁移/未提交改动阻断全量 Server 测试时需在干净工作树复跑 |
| 评审项 38 网关宿主、会话、配置缓存与升级 | 完成（P1） | 新增 `GatewayHostHealth`/`GatewayFacet` 五态模型（进程活着、配置可用、采集有效、上传畅通、允许下发各自判定并带原因）：网关宿主随心跳上报并在 `status.json` 输出 `health`、`instanceId`、`processId`、`startedTs`、`lastConfirmedRevision`，中心按当前会话记入 `GatewayAdminInfo.Health`，断连或会话释放后按已知信息保守推算；`GatewaysView.vue` 列表压缩显示五个状态标签、详情逐项显示正常/异常与原因；网关每次确认配置时写脱敏的 `last-confirmed.json`（不含设备口令），`--ValidateUpgrade=true` 目标机预检（`GatewayUpgradeCheck`/`GatewayConfigurationValidation` 与运行时共用驱动与配置校验）由部署脚本 `Upgrade-GatewayService.ps1` 在停服前执行，失败不停服、不改 SCM、不留快照；`GatewayService.Common.ps1` 新增 `Wait-GatewayLeaseReleased`（旧进程仍持有 `gateway.db.lock` 时拒绝切换）与 `Wait-GatewayStatus` 的新鲜度及 `processAlive` 校验，升级/回退失败可原路恢复且数据目录不动；配置应用失败保留最后一次确认的配置：新配置校验失败标记阻止，升级后驱动加载失败只暂停采集并心跳上报原因，保留确认配置、未上传队列与命令记录，回退旧程序后离线恢复采集；令牌轮换改为双阶段：`rotate-key` 第一阶段只登记待生效密钥（宽限期 `GatewaySettings.KeyRotationGraceSeconds` 默认 86400 秒，不清会话，宽限期内新旧密钥都可认证），新密钥首次认证时第二阶段转正、作废旧密钥、清旧会话并写审计，新增 `POST /api/gateways/{id}/rotate-key/cancel` 取消未完成轮换，`GatewayAdminInfo.KeyRotation` 展示 `none/pending/expired/completed` 阶段与请求/截止/完成记录，配置迁移 `AddGatewayKeyRotation`（6 列）；前端详情展示五态与轮换阶段并支持取消，中英文文案与帮助同步；新增 `GatewayHostResilienceTests` 5 例（断网冷启动五态分开、旧配置被禁用后离线不再复用、升级后驱动加载失败保留确认配置/队列/命令记录且回退恢复、旧服务未退出时第二宿主拿不到租约且不改状态、升级预检拒绝驱动或身份不兼容快照），`GatewayCenterTests` 更新双阶段轮换用例并新增心跳五态透传/回退与取消/过期用例，`Test-GatewayUpgrade.ps1` 覆盖预检通过/拒绝、租约等待与状态新鲜度 | `Scada.Gateway.Tests` 100/100 通过（含新增 5 例）；`Test-GatewayUpgrade.ps1` 部署预演通过；`GatewayCenterTests`+`GatewayManagementTests` 82/83 通过（1 例并行会话的离线缓存用例在并发负载下超时，单独重跑 1/1 通过）；后端提示英文对照同步（`messages.en-US.json` 增补本轮文案，`i18n-baseline.json` 清理已翻译条目）；前端 `i18n-check`（5893 键）与 `vue-tsc` 通过；E2E `gateways.spec.ts` 已改为双阶段断言但未在并发环境运行；`contract.ts` 已含新端点与 `GatewayHostHealth` |

| 评审项 30 Web 前端、工作台与弱网体验 | 完成（P1） | 测点表新增 `useVirtualRows` 可视区渲染（行高 48、overscan 6，每页 100/200/500 按用户记忆，行数 >120 时仅渲染可见行并暴露 `aria-rowcount`/`.tags-virtual-row`，默认 100 行/页保持原表格以兼容既有 E2E）；报警列表服务端分页按 `offset/limit` 取数并以服务端 `total` 计数，历史页 `hpage/hsize` 写回地址栏并在刷新/分享链接后恢复；趋势新增 `pixelSampling` 按容器像素宽度降采样（保留峰谷，`trendChart` 返回 `pixelSampled/pixelOriginal/pixelKept`，`TrendsView` 随 `ResizeObserver` 重算并显示降采样标记）；画面新增 `frameBatcher` 把订阅回调改为按帧合并更新（按时间戳去重，载入清空、卸载 `dispose`，轮询/回放仍同步应用）；新增 `pagePresence` 统一页面状态优先级（`forbidden > loading > error > disconnected > stale > refreshing > empty > ready`，`PageState` 增加 `disconnected/refreshing`），`hub.ts` 增加连接状态订阅与 `window.__scadaHubDiagnostics` 诊断，四个页面根节点带 `data-presence`；弱网保留：测点未提交输入按路由写入 `sessionStorage` 草稿（`scada_catalog_draft:<route.path>`）、已应用筛选写进地址栏、断网保留已加载数据并进入失联态、恢复联网自动补拉回到就绪；`SystemView` 拆为轻量壳（`el-tabs` 权限控制 + `defineAsyncComponent`），懒加载 `SystemUsersPanel`/`SystemLogsPanel`/`SystemHealthPanel`/`AccessManagement`，健康轮询仅在面板挂载期间生效；新增验收说明 `docs/quality/web-weak-network-acceptance.md` 与自包含验收用例 `web/tests/web-weak-network.spec.ts`（静态服务器 + 内存 API 替身 + 模拟 SignalR：5,000 测点 / 8,000 报警 / 2×4,000 历史点 / 20 轮切页与断网重连），实测首屏均值 报警 4,861 ms（含冷启动 15,772 ms）、趋势 2,431 ms、画面 1,156 ms、测点表 930 ms，断网恢复均值 1,983 ms，测点搜索 1,215 ms，报警未确认筛选 4,424 ms，JS 堆 50–267.3 MB，可视区最多渲染 21 行，20/20 轮离开画面后订阅全部回收；弱网草稿/筛选/整页刷新恢复用例通过；`vitest` 82 文件 394 用例、`vue-tsc -b`、`i18n-check`、`npm run build` 通过 | 本机并发负载下依赖隔离 `dotnet` 服务的既有 E2E（含系统页 `polling-ux.spec.ts`）因启动超时未运行，需在空闲机器复跑；验收耗时来自内存 API 替身与模拟 hub，不含真实后端查询与网络时延，真实站点规模需现场/压测环境复测 |

## 1. 裁剪结论

## 1. 裁剪结论

| 项目 | 结果 |
|---|---:|
| 原始建议条目 | 161 条（13 章） |
| 经代码核对已具备基础或部分具备 | 约三分之一，不重复立项（见 §2） |
| 合并同类项后形成任务包 | 29 个（R0/R1/R2/R3 共 4 个里程碑） |
| 移入观察池（设触发条件，暂不排期） | 23 条（见 §8） |
| 里程碑内估算合计 | 122 人天 |
| 单人周期 / 双人并行周期 | 约 27 周（6.5 个月）/ 约 15 周 |

## 2. 现状核对（决定“不做什么”）

以下事实来自对当前源码与 CI 的静态走查，作为“已有基础、不重复立项”的依据。

| 区域 | 已具备的代码事实 | 对建议的影响 |
|---|---|---|
| Core | `RealtimeModels.cs` 的 `TagValue` 已有值、质量码、时间戳、源时间戳；`ScadaTime.NowMs()` 统一 UTC 毫秒；`ConfigRevision`/`DefinitionRevision` 已存在 | 测点值缺数据类型、来源、序号、单位；错误模型未统一（Server 仅 3 处 `ProblemDetails`） |
| Protocols | `Scada.Protocols` 有 Modbus/S7/DNP3/IEC104 编解码；`tests/Scada.Protocols.Tests` 4 个文件、38 个用例；`tests/fixtures` 仅 1 个 JSON | 样本库、边界/异常/粘包用例、fuzz 都偏薄 |
| Collector | 每设备独立 `DeviceWorker`；命令/读取/探针用 `Channel.CreateBounded`；`DeviceWriteVerifier`、`CollectorMetrics`、`DeviceDiagnostics`、`CollectorDiagnosticEndpoints` 已存在 | 隔离与有界队列已有；发布链路背压策略与满载行为需明确 |
| Data | 迁移基线已 squash 并写入 `docs/quality/migration-baseline.md`，CI 有 EF 模型漂移检查与迁移条数体检；`BackupService.VerifyAsync`、`BackupTool verify/restore`、`ArchivePolicy`、`HistorySizingPlan`、`IHistoryBackend` 已存在 | 迁移/备份主流程已有；剩余是恢复演练自动化和异常恢复测试 |
| Engine | `CalculationGraph` 已检测循环依赖、缺失依赖、64 层深度；`ControlRequestStatus`（Pending/Executed/Failed/Rejected/Expired/Cancelled/Executing）、`DualApproval`、`ApprovalTimeoutSec` 已存在；`AlarmFloodGuard`、`AlarmShelfService` 已有 | 计算图不立项；报警/控制状态机需显式建模与去重验证 |
| Server | OpenAPI → `web/src/api/contract.ts` 自动生成，`check-api-contract.mjs` 漂移门禁；`ScadaResilience.cs` 有全局限流与请求超时；`McpIdempotency`、`LoginThrottle`、`SessionReaper`、`AccessAuthorization`（区域级细判）已存在 | 类型生成与合同测试不立项；内部 API 无版本前缀、错误体不统一、授权细判分散在端点内 |
| Gateway | `GatewayAgentStore` 有本地 Outbox（序号、上限、SHA-256）、`CommandJournal`、命令中断恢复；CI 有网关发布包与部署/升级预演（`tools/deployment`） | 离线暂存已有；当前认证是 `Gateway id:token` 令牌头，无 mTLS |
| Gateway.Host | `--ValidateConfig` 启动前校验、`Microsoft.Extensions.Hosting.WindowsServices`、部署/升级脚本已存在 | 健康检查、状态上报、签名升级、systemd 待补 |
| ScriptWorker | 已是独立进程 + 匿名管道 + 握手；`ScriptPolicy` 禁用文件/网络/反射/DllImport 等；有超时/内存/子进程限制（Windows Job Object）、`CompileCache`、`WorkerLog` | “独立进程”已成立；策略注释明确“与服务器同账户，仍不是完整沙箱”，OS 级隔离与审计待补 |
| Desktop | `WebViewRuntimeCheck` 与下载地址、`SingleInstance`、`SleepPreventer`、桌面启动器定位、CI 安装/升级/回滚/卸载验证已存在 | 更新包无签名校验；WebView2 损坏修复、诊断导出待补 |
| Web | 单例 `realtime/hub.ts` 已做断线重连与引用计数订阅恢复；`SecurityHeaders.cs` 已下发 CSP/HSTS/Permissions-Policy 并有加固测试；`generate-api-types`、`check-api-contract`、`access-check`、`i18n-check`、`bundle-check`、`draft-backup.test` 已存在；179 个 Playwright spec、74 个 Vitest 文件 | 令牌仍存 `localStorage`（`TOKEN_KEY`）；虚拟滚动 0 处 |
| 工具/包 | `IndustryPack` 有 Manifest 校验雏形；Modbus/Opc 模拟器、BackupTool、CI 工具包构建发布已存在；`packs/pump-station` 仅 2 个文件 | 行业包无数字签名；标准场景模板很少 |
| 测试与 CI | CI 含覆盖率棘轮、NuGet 漏洞门禁、配置文档一致性、EF 漂移、e2e（阻断）、绿色包与桌面包验证；后端测试约 1900 个测试声明 | 后端构建/测试全部在 `windows-latest`，无 Linux 矩阵；无 fuzz/故障注入套件 |

已确认的主要缺口（路线图的落点）：

- 测点值模型缺数据类型、来源、序号、单位；错误分类未统一。
- 内部 `/api/*` 无版本策略；错误体是 `{ message, issues }` 的临时形态。
- 网关认证是共享令牌，不是双向证书；无轮换/吊销。
- 前端令牌在 `localStorage`；列表/趋势无虚拟滚动。
- 发布物（桌面更新、行业包、脚本版本）无数字签名校验。
- 协议样本库与解析器 fuzz 缺失；后端 CI 只跑 Windows。

## 3. 裁剪规则

1. **已具备基础的不重复立项**：转为回归守护，或只立“差距补齐”任务。
2. **同一能力跨模块只立一个任务包**：如幂等/审计、签名/回滚、诊断包，不再按章节重复计。
3. **前置条件不成熟的 P2 进观察池**：写明触发条件，不占里程碑预算。
4. **单包不超过 6 人天**：超过则拆分。
5. **估算口径**：1 人天 = 6 小时有效工作，含自测与文档，不含等待、评审与现场联调；表内为理想值，排期另留 15%–20% 缓冲。

## 4. 里程碑总览

| 里程碑 | 目标 / 出口标准 | 任务包 | 人天 | 单人 | 双人并行 |
|---|---|---:|---:|---:|---:|
| M0 基线与守护 | 架构文档就位；性能/容量基线落盘；Core 依赖守护进 CI | 3 | 6 | 1.5 周 | 0.5 周 |
| M1 安全与契约 | 内部 API 版本 + ProblemDetails 落地；写操作统一幂等与审计；网关 mTLS 联调通过；脚本受限账户跑通；令牌不再落 localStorage | 9 | 42 | 9 周 | 5 周 |
| M2 可靠性与可验证 | 状态机与去重固化；故障恢复/安全回归进 CI；协议样本与 fuzz；长任务可取消；前端大数据量与弱网达标；Linux 后端矩阵 | 10 | 44 | 9.5 周 | 5.5 周 |
| M3 产品化与扩展 | 发布物统一签名与回滚；行业包与模板；驱动插件接口；AI/MCP 四级权限；容量门槛进夜间流水线 | 7 | 30 | 6.5 周 | 4 周 |
| **合计** | | **29** | **122** | **约 27 周** | **约 15 周** |

## 5. 任务清单

### M0 — 基线与守护（6 人天）

| ID | 任务包 | 覆盖原建议 | 交付 / 验收 | 人天 | 依赖 |
|---|---|---|---|---:|---|
| R0-1 | 根 README 与架构说明 | 根目录缺架构文档 | 新增 `README.md`、`docs/architecture.md`：模块职责、依赖方向、数据流、部署形态、质量门禁清单 | 3 | — |
| R0-2 | 性能/容量基线快照 | §13 P0/P2 | 用现有 Metrics/压测脚本记录采集吞吐、历史写入、查询 P95、内存与启动时间，作为 M3 门槛基线 | 2 | — |
| R0-3 | Core 依赖守护与 UTC 检查 | §1 P0/P1、§4 P0-5 | 项目引用白名单检查进 CI；清理非展示用途的 `DateTime.Now/Today`（当前 17 处） | 1 | — |

### M1 — 安全与契约（42 人天）

| ID | 任务包 | 覆盖原建议 | 交付 / 验收 | 人天 | 依赖 |
|---|---|---|---|---:|---|
| R1-1 | 测点值 / 时间 / 错误模型收口 | §1 P0-1~3、§1 P2-2、§5 P0-5 | `TagValue` 增补数据类型、来源、序号、单位（先加字段与兼容重载）；统一错误分类（通信/配置/数据质量/业务）；单位与时间换算属性测试 | 5 | R0-1 |
| R1-2 | 内部 API 版本化 + 统一错误体 | §6 P0-1、§6 P0-6 | 内部 API 增加版本前缀（与外部 `/api/v1` 规划一致）；错误统一 ProblemDetails + 错误码 + 关联 ID；同步契约生成与漂移门禁 | 5 | R1-1 |
| R1-3 | 资源级授权收口 | §6 P0-3、§6 P1-5、§11 P0-4 | 端点内散落的区域细判收敛到统一授权处理（项目/区域/设备/测点/操作类型）；越权用例矩阵；外部 REST/OPC UA/TCP Slave 独立策略清单 | 5 | R1-2 |
| R1-4 | 幂等键与审计统一 | §6 P0-4、§3 P0-4、§2 P1-3、§11 P0-4 | 控制/脚本/AI/MCP 写操作统一 `Idempotency-Key`（复用 `McpIdempotency`）；统一审计字段；敏感报文日志脱敏；危险操作原因必填 | 4 | R1-2 |
| R1-5 | 查询 / 导出 / AI 的配额与并发隔离 | §6 P0-5、§5 P1-4、§1 P0-4 | 按功能域分区的限流与并发信号量（历史/报表/导出/AI）；超时与取消贯穿到查询 | 4 | R1-2 |
| R1-6 | 网关 mTLS、证书与密钥生命周期 | §7 P0-4/5、§6 P1-4、§4 P1-3 | 网关与服务端双向证书认证，保留令牌过渡；证书轮换/吊销/到期告警；Data Protection 与 JWT 密钥轮换检查表 | 6 | R1-2 |
| R1-7 | 脚本最小权限运行与审计闭环 | §9 P0-1~5、§9 P1-1 | Worker 低权限账户/容器运行（补 OS 级隔离）；编译缓存键加入策略版本；CPU/内存/时长/并发/输出上限；强制终止与全量审计 | 5 | R1-4 |
| R1-8 | 前端令牌与浏览器安全收尾 | §11 P0-5、§11 P0-6 | 令牌移出 `localStorage`（内存 + 续期或 HttpOnly Cookie）；核对并收紧既有 CSP（`SecurityHeaders.cs`）；富文本/iframe 清理策略核对 | 4 | R1-2 |
| R1-9 | 采集发布链路背压与诊断补齐 | §3 P0-2/3/5、§3 P1-2 | 明确实时总线/历史队列满载策略（丢弃/降采样/暂停）并暴露指标；设备级隔离回归；诊断补最后成功时间、当前周期、积压 | 4 | R0-2 |

### M2 — 可靠性与可验证（44 人天）

| ID | 任务包 | 覆盖原建议 | 交付 / 验收 | 人天 | 依赖 |
|---|---|---|---|---:|---|
| R2-1 | 报警 / 控制 / 设备状态机与去重 | §5 P0-1/2、§5 P1-1/2、§3 P0-1、§2 P0-3 | 显式状态机（状态/事件/转移/拒绝原因）覆盖报警、控制命令、设备连接；重复采集/重复命令/网关重放不产生重复业务结果；补齐恢复/确认/搁置/升级规则 | 6 | R1-1、R1-4 |
| R2-2 | 故障恢复 E2E 与安全回归套件 | §13 P0-2~4、§12 P0-4、§12 P1-2、§10 P1-4 | 采集→历史入库 e2e；断网、重启、磁盘满、DB 锁、网关重放、主备切换用例进 CI；仿真器固定种子与异常注入；控制/报警/脚本安全回归 | 6 | R1-9 |
| R2-3 | 协议样本库与解析器模糊测试 | §2 P0-1/2/4、§2 P1-4、§13 P1-1 | 各协议官方/脱敏现场样本；CRC、字节序、寄存器边界、异常响应、粘包；长度/地址/字符串上限；解析器 fuzz 目标与语料 | 5 | — |
| R2-4 | 长任务后台作业化 | §6 P1-3、§5 P1-5、§11 P1-2 | 报表/历史分析/导出/AI 查询改为后台作业，提供进度、取消、结果查询；替换同步长请求 | 5 | R1-5 |
| R2-5 | 前端大数据量、弱网与状态补齐 | §11 P1-1/4/5/6、§11 P2-3、§10 P1-2 | 测点表/报警表/趋势虚拟滚动或分页；逐页数据过期标识；统一加载/空/错误/无权限态；键盘/对比度/无障碍/i18n 核对 | 5 | R1-8 |
| R2-6 | 实时通道与主备切换体验 | §6 P1-2、§10 P0-3 | SignalR 多实例、断线重连、订阅恢复验证；主备切换、会话失效、服务不可用提示；客户端回退逻辑测试 | 4 | R1-8 |
| R2-7 | 配置热更新与脚本发布的预览/回滚 | §3 P1-1、§7 P1-1、§8 P2-3、§4 P1-4 | 采集与网关配置变更：校验 → 差异预览 → 分阶段应用 → 失败回滚；恢复点与版本记录 | 4 | R1-4 |
| R2-8 | 备份恢复演练与数据库恢复测试 | §4 P0-1/2/4、§12 P0-5、§13 P1-4 | 升级前自动备份 + 完整性检查 + 恢复验证流程化/定时化；磁盘满、锁、异常中断恢复测试 | 4 | — |
| R2-9 | 网关与桌面诊断闭环 | §7 P0-2/3、§7 P1-3、§7 P2-3、§8 P0-1/2/4、§8 P1-3/4、§10 P0-1/4、§4 P1-2 | 网关积压/最后上传/磁盘/版本/配置版本上报；本地健康检查与诊断包导出；WebView2 损坏修复路径与日志导出；DB/网关指标 | 3 | R1-6 |
| R2-10 | Linux 后端 CI 矩阵与测试卫生 | §13 P0-1、§13 P1-5、§8 P1-2 | `ubuntu-latest` 跑后端构建与测试；systemd 部署样例；清理不稳定测试（禁止靠加超时） | 2 | R2-2 |

### M3 — 产品化与扩展（30 人天）

| ID | 任务包 | 覆盖原建议 | 交付 / 验收 | 人天 | 依赖 |
|---|---|---|---|---:|---|
| R3-1 | 发布物签名与升级回滚 | §10 P0-2、§12 P0-3、§9 P1-3、§8 P1-1、§10 P2-2 | 服务端/桌面/网关/行业包统一签名验证；灰度、断点续传、失败回滚；网关安装/卸载清理工具 | 5 | R2-9 |
| R3-2 | 行业包与工具 Schema 化 | §12 P0-1/2、§12 P1-1/3 | Manifest 版本/依赖/兼容校验、导入预览/冲突检查/回滚；补输送线、空压站模板；工具统一 JSON Schema 与迁移 | 4 | R2-7 |
| R3-3 | 统一驱动接口与插件注册 | §2 P1-1/2、§2 P2-1/2、§3 P2-1、§1 P2-1/3、§9 P2-2 | 驱动接口：连接/读写/订阅/诊断/能力查询；插件注册与版本兼容；第三方驱动 SDK 文档与示例 | 5 | R1-1 |
| R3-4 | AI/MCP 四级权限与站点隔离 | §6 P2-1/2 | 只读/分析/配置/控制四级；站点范围隔离；审计可回溯到调用者与数据范围 | 5 | R1-3、R1-4 |
| R3-5 | 性能基准与容量门槛 | §2 P2-3、§13 P0-5/P2-3、§6 P2-4、§11 P2-4、§3 P1-3、§5 P2-4 | 单点/批量/订阅基准；采集吞吐、历史写入、查询 P95、内存增长门槛进夜间流水线；记录提交/硬件/参数/结果 | 5 | R0-2 |
| R3-6 | HMI 组件 SDK 与自定义仪表板 | §11 P2-1/2 | 控件/图表组件 SDK（内部版）；角色化首页与自定义仪表板 | 3 | — |
| R3-7 | OEE/SPC 规则组件化与重算 | §5 P1-3、§5 P2-1/2 | 统一批次/班次/时区/质量定义；算法可配置；规则版本与结果重算 | 3 | R2-4 |

## 6. 排期建议

### 6.1 单人推进（1 名全栈，约 27 周）

| 周次 | 里程碑 | 推进顺序 |
|---|---|---|
| 第 1–2 周 | M0 | R0-1 → R0-3 → R0-2 |
| 第 3–11 周 | M1 | R1-1 → R1-2 → R1-3 → R1-4 → R1-5 → R1-6 → R1-7 → R1-8 → R1-9 |
| 第 12–21 周 | M2 | R2-3 → R2-1 → R2-2 → R2-8 → R2-7 → R2-4 → R2-5 → R2-6 → R2-9 → R2-10 |
| 第 22–27 周 | M3 | R3-1 → R3-2 → R3-3 → R3-4 → R3-5 → R3-6 → R3-7 |

### 6.2 双人并行（约 15 周）

| 主线 | 任务分配 | 合计 |
|---|---|---:|
| A：后端 / 平台 | R0-1、R0-3、R1-1~R1-7、R2-1、R2-7、R3-3、R3-4、R3-5 | 63 人天 |
| B：前端 / 测试 / 交付 | R0-2、R1-8、R1-9、R2-2~R2-6、R2-8~R2-10、R3-1、R3-2、R3-6、R3-7 | 59 人天 |

推进节奏：

1. 第 1 周：A 做 R0-1/R0-3，B 做 R0-2。
2. 第 2–4 周：A 先冻结 R1-1、R1-2（契约）；B 在此期间做无依赖的 R2-3、R2-10，再进 R1-8、R1-9。
3. 之后 A 线按 M1 → M2 → M3 顺序推进，B 线按测试→前端→交付推进；B 线的 R2-7、R3-2 依赖 A 线的 R1-4/R2-7，接口冻结后再开工。
4. 预留 2 周缓冲吸收 M1 的返工与跨线联调。

## 7. 估算口径、假设与风险

- **口径**：人天为理想值（含自测与文档），不含评审等待、现场部署与客户验收；里程碑周期已含 15%–20% 缓冲。
- **变更窗口**：`docs/quality/migration-baseline.md` 记载截至 2026-12-13 尚无现场部署。R1-1/R1-2 的破坏性变更应在此窗口完成；若已出现现场部署，需增加兼容层与迁移脚本，估算上浮 30% 以上。
- **波及面风险**：`TagValue` 与错误模型贯穿 Core/Collector/Engine/Server/前端契约，先加字段与重载、后删旧路径；R1-1 的 5 人天可能偏紧，优先用缓冲吸收。
- **证书前提**：R1-6 需要证书分发流程；无企业 CA 时先自签 CA + 手动导入，后续再替换。
- **并行前提**：R1-1/R1-2 冻结前，B 线不要开工依赖内部契约的前端改造。
- **不含**：UI 视觉走查、第三方硬件联调、现场网络改造。

## 8. 观察池（暂不排期，写明触发条件）

| 条目 | 来源 | 触发条件 |
|---|---|---|
| PostgreSQL / Timescale 后端、跨版本迁移工具 | §4 P2-1、P2-3 | `IHistoryBackend` 稳定且单站历史写入或容量触顶；当前保留 SQLite 与容量规划 |
| 每日长稳、混沌测试 | §13 P2-1、P2-2 | M2 故障套件连续 2 个迭代稳定后转入夜间流水线 |
| 确定性回放工具 | §5 P2-3 | 首个需要复现的现场问题出现时 |
| 网关带宽限制/压缩/优先级、多中心多站点、边缘规则 | §7 P1-2、P2-1、P2-2 | 出现广域网或多站点项目 |
| 多采集实例隔离 | §8 P2-1 | 单网关承载设备数超实测上限 |
| 脚本测试运行器、调试采样、其他脚本语言 | §9 P1-4、P2-1、P2-3 | 脚本用户 ≥ 3 或出现明确调试诉求 |
| 桌面多站点切换、Linux/macOS 桌面壳 | §10 P1-1、P2-1 | 跨平台用 PWA 覆盖；多站点客户出现再做 |
| 前端按业务域拆模块、HMI 设计器增强 | §11 P0-1、P1-3 | 随迭代顺手做，不单独排期 |
| 模板市场、现场配置批量部署 | §12 P2-1、P2-2 | 标准模板 ≥ 3 个且有外部使用者 |
| 服务端插件机制、租户级隔离、关键实体不可变 | §6 P2-2/3、§1 P1-3 | 有第三方开发或多租户需求时 |
| 现场问题到回归用例闭环 | §13 P2-4 | 首个现场部署后建立 |

## 9. 原始 10 条优先实施顺序的落点

| 原优先项 | 落点 | 说明 |
|---|---|---|
| 1. Core 测点值、质量码和时间模型 | R1-1 | 质量码与 UTC 已有基础，补数据类型/来源/序号/单位与错误分类 |
| 2. 协议报文样本和一致性测试 | R2-3 | 现有 4 个协议测试文件，缺样本库与 fuzz |
| 3. Collector 设备级隔离、有界队列、背压 | R1-9 | 隔离与有界通道已存在，补发布链路背压策略 |
| 4. Data 迁移、备份和恢复验证 | R2-8 | 迁移基线与备份校验已完成，补自动化恢复演练 |
| 5. Engine 报警、控制、计算状态机 | R2-1 | 计算图已完成；报警/控制/设备状态机待固化 |
| 6. Server 资源级授权、幂等、限流 | R1-3、R1-4、R1-5 | 全局限流与 MCP 幂等已有，补资源级与统一化 |
| 7. Gateway 离线转发、去重、证书轮换 | R1-6、R2-9 | 离线 Outbox 已有；证书与监控待补 |
| 8. ScriptWorker 受限独立进程 | R1-7 | 独立进程与策略已有，补 OS 级隔离与审计 |
| 9. Web API 类型、实时重连、数据过期提示 | R1-8、R2-5 | 类型生成与重连已有；令牌、CSP、过期标识待补 |
| 10. 跨平台、故障恢复和容量测试矩阵 | R2-10、R2-2、R3-5 | 现有 CI 全部跑 Windows，缺 Linux 矩阵与故障注入 |

## 附录：原建议裁剪去向索引

| 原章节（条数） | 已在代码中具备（不重复立项） | 并入任务包 | 观察池 |
|---|---|---|---|
| §1 Core（10） | 配置分层文档、UTC 时间戳、配置修订号 | R1-1、R1-5、R3-3、R2-3、R0-3、R3-2 | 关键实体不可变 |
| §2 Protocols（11） | 编解码单测 38 例 | R2-3、R2-1、R3-3、R1-4、R3-5 | — |
| §3 Collector（13） | 每设备 Worker、有界通道、写入校验、指标与诊断接口、模拟驱动 | R1-9、R2-1、R2-7、R2-2、R3-3、R3-5 | 设备等级优先级 |
| §4 Data（12） | 迁移基线与 CI 门禁、备份校验与 verify/restore、归档与容量规划、历史后端接口 | R2-8、R2-9、R1-6、R2-7、R0-1、R0-3 | PostgreSQL/Timescale、跨版本迁移工具 |
| §5 Engine（14） | 计算依赖图、质量码、洪泛抑制与搁置 | R2-1、R2-4、R1-5、R1-1、R3-7、R3-5 | 确定性回放 |
| §6 Server（15） | OpenAPI 类型生成与合同门禁、全局限流/超时、MCP 幂等、登录节流与会话回收 | R1-2、R1-3、R1-4、R1-5、R1-6、R2-6、R2-4、R3-4、R3-3、R3-5 | 租户级隔离、Endpoint 进一步拆分 |
| §7 Gateway（12） | 本地 Outbox（序号/上限/校验和）、命令日志与恢复、部署升级预演 | R1-6、R2-9、R2-7、R2-2 | 带宽压缩/优先级、多中心、边缘规则 |
| §8 Gateway.Host（11） | 启动前配置校验、Windows Service 托管、部署与升级脚本 | R2-9、R3-1、R2-7、R2-10 | 多采集实例隔离 |
| §9 ScriptWorker（12） | 独立进程与管道握手、危险 API 策略、超时/内存限制、编译缓存、Worker 日志 | R1-7、R3-1、R3-3 | 测试运行器、调试采样、其他语言 |
| §10 Desktop（10） | WebView2 版本检测、单实例、休眠抑制、启动器定位、CI 安装/升级/回滚验证 | R3-1、R2-6、R2-9、R2-5、R2-2 | 多站点切换、Linux/macOS 壳 |
| §11 Web（16） | API 类型生成与门禁、单例重连与订阅恢复、CSP 安全头、i18n/权限/包体检查、草稿备份 | R1-8、R1-3、R1-4、R2-5、R2-4、R3-6、R3-5 | 按业务域拆模块、HMI 设计器增强 |
| §12 工具/仿真器/行业包（11） | 行业包 Manifest 雏形、Modbus/Opc 模拟器、BackupTool、CI 工具包发布 | R3-2、R3-1、R2-8、R2-2 | 模板市场、现场配置差异与批量部署 |
| §13 测试（14） | 8 个后端测试项目约 1900 个测试声明、179 个 Playwright spec、e2e/绿色包门禁 | R2-10、R2-2、R2-8、R2-3、R2-5、R3-5 | 每日长稳、混沌、现场问题闭环 |
