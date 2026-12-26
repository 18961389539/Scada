# 历史数据与容量管理

## 查询保护

趋势接口 `/api/history` 与 `/api/v1/history` 默认按查询区间选择分辨率：不超过 6 小时读取原始数据，
不超过 7 天读取 5 分钟聚合，更长区间读取小时聚合。调用方可用 `resolution=Raw|FiveMinute|Hour` 显式指定聚合级别（P1-6，别名 `5m/1h` 也可用；非法值返回 400）；显式 `Raw` 仍受 6 小时跨度限制，后台作业同样保留显式分辨率。每次最多 50 个测点、366 天、总计 20,000 个返回点。
外部接口新增 `downsampled` 和 `pointLimit` 字段，原有 `resolution`、`series` 保持不变。

SQLite 与 PostgreSQL（显式可选后端，支持级别由生产可选准入证据决定，见 [postgresql-history-operations.md](postgresql-history-operations.md)；PostgreSQL 容量推荐表与标定方法见该手册 §10）的趋势读取均采用流式处理，不先把完整结果装入内存：PostgreSQL 用 Npgsql DataReader 逐行读取，归档月与在线分区多路归并只保留各源一行头，1000 万行实库验证见 P1-5 验收记录。按时间桶保留首尾、极小值和极大值；
每桶另外保留坏质量/仿真采样的首尾点，避免坏质量断段或单点短尖峰在抽稀中丢失。
这是趋势预览，不能代替完整质量区间分析。前端图表按绘图区像素宽度再做一次保峰抽稀，
已做像素抽稀后不再交给 LTTB 二次抽稀，缩放前后峰值都可查。报告接口保持精确统计。
保留点数按所请求测点平均分配，稀疏测点未用完的预算不再转移到其他测点。
历史连接使用 WAL 和独立连接缓存，避免共享缓存的表级读锁阻塞归档写入；
持续读取仍可能延迟 WAL 检查点和空间回收，因此容量监测必须包含 WAL。

### 流式优先契约（P1-6）

- **默认流式接口**：`HistoryQueryService.StreamSeriesAsync(tagIds, from, to, resolution?, maxPoints, pixelWidth, maxReadPoints, timeoutSeconds, cancellationToken)` 返回 `IAsyncEnumerable<HistorySeries>`；按 `(TagId,Ts)` 顺序边读边按标签分组/抽稀，遇到下一个标签立即产出当前序列，内存只保留当前标签的桶数组（与测点数无关）。`QueryAsync` 是收集到有界预算结果的便捷封装。
- **上层调用统一走流式**：`IHistoryStore` 上层通过 `HistoryQueryStreams.StreamRawAsync`（优先 `IHistoryStreamReader.ReadAsync`，旧测试替身才退化到 `QueryRawAsync`）读取；报表月度原始差值/累计（`ReportService.RawStreamAsync`/`ReportBuilder`）、计算公式历史上下文（`CalcJobEngine` 只保留最近 60 点环形队列）、计算重放（`CalculationReplayService.ReadReplayRawAsync` 流式分组 + 点数/超时保护）均不再直接调用物化 `QueryRawAsync`。报告的最近小时补算改为流式逐行累计，不构造整段原始序列。
- **兼容 `QueryRawAsync` 有界保护**：SQLite 与 PostgreSQL 的 `IHistoryStore.QueryRawAsync` 保留旧签名以兼容测试/工具，但内部走流式收集器并受 `HistoryQueryMaxReadPoints` 与 `HistoryQueryTimeoutSeconds` 保护：超过点数上限抛 `history_query_read_limit`，超时抛 `history_query_timeout`，不会无界组装字典。PostgreSQL 在线原始/聚合流使用 `CommandBehavior.SingleResult | SequentialAccess` 逐行读取，取消/提前释放枚举器会通过 Npgsql 取消请求释放数据库查询与会话。
- **并发与连接**：`StreamSeriesAsync`/`QueryAsync`/精确查询共用 `HistoryQueryMaxConcurrent` 并发槽（默认 4，不排队，占满立即 `history_query_busy`）；单个流式查询只占 1 条数据库连接，多个用户并发时最多占用 `min(HistoryQueryMaxConcurrent, CostControl HistoryMaxConcurrent/UserMaxConcurrent)` 条连接，其余请求返回 503/429 并向客户端提供 `Retry-After`。后台历史作业另有 `HistoryJobWorkers`/CostControl 并发与配额保护。
- **导出后台任务**：外部 REST `/api/v1/exports` 复用 `HistoryJobService`（返回 202+jobId，支持 JSON/CSV、取消、结果行数/字节上限），`/api/history` 超过后台阈值（默认 7 天或估算 50 万源行）自动转后台作业；显式分辨率在作业规格中保留。

`/api/history/analysis` 保持原始采样精确分析，最多 20 测点、24 小时；超过读取预算时整次失败，
不将截断数据当作完整统计。报表与聚合后台任务仍使用原有精确存储接口，不套用趋势抽样。

趋势与精确分析共用并发槽位，默认不排队，客户端取消时释放数据库读取资源。配置位于 `Scada`：

| 配置 | 默认值 | 含义 |
| --- | --- | --- |
| `HistoryQueryMaxConcurrent` | 4 | 单进程查询并发上限，有效范围 1–64 |
| `HistoryQueryTimeoutSeconds` | 30 | 单次查询时限，有效范围 1–300 秒 |
| `HistoryQueryMaxReadPoints` | 2000000 | 单次趋势最多扫描的源采样点数，与返回点数不同 |
| `HistoryAnalysisMaxPoints` | 200000 | 单次精确分析最多读取的原始采样点数 |

超限返回 `application/problem+json`，含稳定 `code` 和可显示的 `message`：

| HTTP | code | 处理建议 |
| --- | --- | --- |
| 503 | `history_query_busy` | 遵循 `Retry-After: 5`，避免立即并发重试 |
| 504 | `history_query_timeout` | 减少测点或调整区间，不要循环重试大查询 |
| 422 | `history_query_read_limit` | 超过源点数上限（趋势/流式/精确分析或兼容 QueryRawAsync），减少测点、缩小范围或使用更粗聚合级别 |
| 400 | `history_query_invalid_resolution` | 仅支持 Raw / FiveMinute / Hour |

这些保护作用于当前进程的历史 HTTP 查询，不是全系统所有数据库访问的全局限流。
SQLite 单次底层操作取消仍受其驱动行为约束；读取循环会逐条检查取消。禁用聚合时长区间仍查询聚合库，
不会回退到高成本的无限原始查询。

## 持久化与丢失窗口

- 配置库与运行库（组态、报警、命令回执、审计）固定 `synchronous=FULL`：掉电不会回滚已提交事务。
- 历史库默认 `synchronous=NORMAL`（`Scada:HistorySynchronous` 可选 Normal/Full/Off）：
  进程崩溃不丢已提交批次，**主机掉电**仍可能回滚最后一个未提交事务。
- 采集值先在内存按 `ArchiveFlushIntervalMs`（默认 1000 ms）/ `ArchiveBatchSize`（默认 2000 条）聚批。
  正常停机（含 Ctrl+C）会把内存批次刷入数据库；掉电或强杀进程时最多丢这一个批次。
  写库失败时批次转入 `_spool` 分段并 `fsync` 落盘，恢复后按原序补传，已持久化批次不丢失、不重复。
- 主备复制的历史改写流同样在每次写入后随事务提交；备机落盘策略与主机一致。

## 趋势缺口、归档语义与对账

趋势与分析的缺口判断读取测点归档语义（`ArchiveMode`/`DataType`/`ArchivePeriodSec`/所属设备）：

- 仅变化归档（`OnChange`，以及开关量即使配置周期也只在变化落库）不再按采样间距推断 `Missing`：
  没有新采样视为保持，输出 `holds` 证据（值、起始采样时刻、区间、归档策略），同时扣除设备失联、
  拒收/暂存丢弃、坏质量/仿真窗口；区间开始前最后一次采样也作为保持证据起点。
- 设备离线报警（诊断类、设备级、`设备离线：` 开头）映射到该设备测点的 `Disconnected` 缺口，
  趋势断线并标色，断线不会被恒定连线掩盖；`/api/history/analysis` 的有效覆盖时长与时间加权积分会扣除
  失联、拒收、暂存丢弃与缺失区间。
- 周期归档按 `ArchivePeriodSec` 的两倍推算允许间隔，超过才记 `Missing`。
- 小时/5 分钟聚合桶读取统一使用半开区间 `[from, to)`；`GET /api/history/reconcile` 按同一工厂时区小时边界
  逐桶比较原始聚合与已落库小时汇总（计数、坏质量/仿真计数、均/最小/最大），返回不一致桶与原因。
- 聚合写入在同一事务内向聚合库 `AggregateState` 记录 `UpdatedTs`；跨班/日报/月报的 `coverage` 增加
  `effectiveRatio`/`effectiveHours`（按有效样本占比折算），`aggregateUpdatedTs` 显示聚合更新时间。

## 历史写入降级、内存上限与对账

历史写入服务与采集链路隔离：采集经 `TryWrite` 投递，历史队列满时不会阻塞轮询；写入失败只影响历史链路并转为降级状态。

| 配置 | 默认值 | 含义 |
| --- | --- | --- |
| `HistoryMemoryMaxRecords` | 100000 | 数据库与暂存同时不可写时内存缓冲的最大记录数 |
| `HistoryMemoryMaxBytes` | 33554432 | 内存缓冲的估算字节上限（单样本按 48 字节 + 字符串 UTF-16 字节计） |
| `ArchiveRetryBaseMs` | 1000 | 失败后首次重试延迟，之后按 2 的幂递增 |
| `ArchiveRetryMaxMs` | 30000 | 重试延迟上限；成功后立即复位 |
| `ArchiveDrainBudgetMs` | 1000 | 单次暂存补传/排空的时间预算，到点停在已完成批次之间 |

- 退避期内新样本只进入内存缓冲（受记录数与字节上限约束），不会因每条新样本反复重试整批；退避到期或定时刷盘时才尝试写库/写暂存。
- 溢出策略按点位重要性执行：关键点（所属设备 `Critical=true`，或存在启用中的 `Critical` 级报警规则）优先保留——缓冲满时先淘汰最旧普通点，仍不足才覆盖最旧关键点；普通点满时淘汰最旧普通点；缓冲全部为关键点时新普通点直接丢弃。每条被淘汰/丢弃的样本都以原始采样时间窗、条数和原因写入缺口日志（`history-loss.jsonl` 的 `Count` 与 `Detail`），不会无记录消失。
- 暂存补传复用未完成的通道等待任务，并按 `ArchiveDrainBudgetMs` 分片排空；预算到点把剩余批次留在磁盘等下一周期，不记失败，也不阻止当前批次继续写入暂存。
- 历史目录不可写时缺口日志仍保留在内存并累计 `PersistFailures`，目录恢复后自动补写，不因记录缺口失败而中断写入恢复。
- 健康状态在持续降级时给出 `history_writer_degraded` 告警；诊断包 `health.json` 的 `historyWriter` 与 Prometheus 的 `scada_history_writer_*` 指标提供内存峰值、重试次数（含最近一分钟与单分钟峰值）、数据库/暂存失败数、排空预算暂停次数、恢复耗时与对账结果。
- P1-7 故障注入可观测：`HistoryWriterDiagnostics` 追加 `DiskFullFailures`（`SQLITE_FULL(13)`/可用空间低于拒收门槛）、`CorruptDatabaseFailures`（`SQLITE_CORRUPT(11)`/`SQLITE_NOTADB(26)`/not a database/malformed）与 `ClockRollbacks/MaxClockRollbackMs`；`SystemWatch` 分别产出 `history_disk_full`（critical）、`history_db_corrupt`（critical）、`history_clock_rollback`。写入器使用单调安全逻辑时钟（原始时钟高水位 + `Stopwatch` 单调经过时间），机器时间回拨时退避/重试/恢复期限不会卡到“未来”；损坏月库打开失败时会释放失败的 `DbContext` 句柄，移除损坏库（保留取证）后下一次重试自动新建月库并补传 spool。
- 对账口径：`Accepted = Stored（已入库） + PendingMemory（内存积压） + (PendingSpool - 启动基线)（磁盘暂存积压） + Lost（明确损失）`，差值为 `Unaccounted`，正常应为 0。`SpoolDroppedBatches` 只统计直接调用暂存拒收的次数；写入服务持有内存重试的样本由写入服务在真正丢弃时统一记账，避免重复计数。
- 故障演练：`HistoryOutageResilienceTests` 用可控时钟模拟 30 分钟数据库与暂存目录同时不可写再恢复，校验内存峰值受上限约束、每分钟重试次数受退避约束、发布延迟不随历史故障放大、恢复时间与最终对账；另覆盖关键点优先溢出、单次排空时长预算、空闲通道等待任务复用、缺口日志不可写保留。P1-7 十类 SQLite 故障注入（磁盘满、BUSY、真实损坏月库、提交后突然终止、spool 截断/校验失败、时间回拨、月库切换失败、聚合中途退出、备份中写入）见 `HistoryFaultInjectionTests` 与 [P1-7 验收记录](quality/p1-7-sqlite-history-fault-injection-acceptance-2026-12-25.md)。

### 暂存流式补传与断点续传

- 暂存补传逐行流式读取分段（`HistorySpoolReader` 基于 `FileStream` 批量缓冲），不再整文件读入、整文件拆分或把剩余批次整文件重写；内存只与单批大小和固定读缓冲有关，不随历史积压总容量线性增长。
- 单行（单批）最大字节数由 `HistorySpoolMaxBatchBytes` 控制（默认 8 MiB）。超过上限的行不整行载入内存，跳过剩余字节并转入隔离目录（`line_too_large`，原始内容仅保留前 4 KiB 预览，详情记录实际字节数），不阻塞后续有效批次。
- 每个分段旁维护 `*.ndjson.checkpoint.json` 断点（原子替换并保留 `.bak`），记录下一行字节偏移、行号、重放统计与文件开头 64 KiB 指纹。批次写入成功或损坏行隔离落盘后才推进断点；取消、时间预算暂停或进程重启后从断点继续，已确认批次不重复、不丢失；源文件被替换/截短时指纹校验失败并自动从头重放。
- 补传期间活跃分段保持不可变，实时写入滚动到新分段，`AppendAsync` 不被长时间补传阻塞；本轮排空完后再检查新分段继续追传。
- 验收覆盖：10 GiB 级积压补传内存增量峰值不超过 256 MiB、样本计数与原始数据一致、取消后重启断点续传、损坏段/截断尾部/超长行不阻塞其他可恢复数据、补传期间实时写入持续落盘。对应测试见 `HistorySpoolStreamingDrainTests` 与 `HistoryReliabilityTests`。

### 补传中断后的进度一致性

- 分段文件名带单调序号和一次性随机后缀（`history-spool-{序号}-{8位随机}.ndjson`），删除后重启不会复用旧段路径，避免旧断点/备份误配到新段。每个暂存批次以信封 `{"v":2,"id":"<批次编号>","samples":[...],"sha256":"<64位十六进制>"}` 落盘，批次编号在首次写入时确定并随备份/主备同步保留；`sha256` 对批次 ID、样本数及每个样本的测点/时间/数值位模式/质量/文本/仿真标记计算（与 JSON 空白/属性顺序无关），补传解析时重算不一致或缺少有效校验和即整行按 `checksum_mismatch` 隔离、绝不入库，并把声明样本数写入隔离记录 `MissingSamples` 与缺口日志 `Count`（可修复为合法样本数组后经隔离 API 重新导入）。旧 `v=1` 信封与原样原始数组行继续兼容（数组按行内容 SHA-256 派生稳定 `legacy-*` 编号）。
- 数据库月库新增 `HistoryAppliedBatch(BatchId, AppliedAt)` 批次账本表，与样本写入在同一 SQLite 事务内提交；补传命中已应用批次时整批跳过并计入 `SkippedAppliedBatches`。账本只按 `BatchId` 判断批次级幂等，不改动样本表 `(TagId, Ts)` 主键与既有质量覆盖/批内 `KeepLastPerTimestamp` 规则，同一测点同一时间的合法新批次仍按原规则参与落库。
- 每批数据库提交成功后立即原子持久化断点（临时文件刷盘 + 替换正式文件并保留上一版 `.bak`），只有断点落盘成功才推进内存断点并扣减待补传计数；断点写入失败停止本轮并从最近可靠断点恢复，不会出现“计数已减、进度未存”。
- 断点原子替换在 Windows 上遇到杀毒/备份扫描引起的瞬态共享冲突（`0x80070020/0x80070021`）时做有界退避重试（最多 8 次、总等待约 180ms）；持续失败仍返回 `false` 并保留原断点，不把瞬时占用误报成数据丢失。
- 中断矩阵由 `HistorySpoolProgressConsistencyTests` 覆盖：写库前中断重新补传；提交后或进度写入时中断自动恢复最近断点并由批次账本去重；文件删除前中断保留原始分段且不重复落库；删除失败记录可见告警（`DeleteFailures`/`LastDeleteError`）并继续处理其他分段、后续周期只重试删除；主断点损坏自动回退 `.bak`。另有 100 轮随机中断/删除失败/断点损坏测试，要求有效数据丢失为 0、非预期重复为 0。
- 写入服务约每 60 秒调用 `ReconcilePendingCounts()`，按磁盘分段与断点重新扫描并校正内存待补传计数，偏差记录告警并计入 `SpoolPendingCorrections`；诊断同时暴露 `SpoolDeleteFailures` 与 `SpoolPendingCorrections`。

## 容量与告警

系统健康页展示历史库、聚合库、WAL/SHM、暂存和其他文件的分项实际占用、独立历史磁盘可用量、
保留策略及查询并发/拒绝/超时/扫描超限计数。`/api/health` 的 `historyCapacity`、`historyQueries`
提供同样状态；原有 `storage.historyBytes` 仍只表示原始库与聚合库文件之和。

容量快照启动时生成，此后约每 30 秒更新，接口使用缓存，扫描失败会标注不完整并产生告警。
历史盘与配置盘分别检查，零可用空间也会告警。目录大小包括 WAL/SHM 和暂存，不能仅按 `.db` 计算。

| 配置 | 默认值 | 含义 |
| --- | --- | --- |
| `DiskFreeWarnGb` | 5 | 配置盘或历史盘低于此可用 GB 时告警；0 关闭 |
| `HistorySizeWarnGb` | 0 | 历史目录总占用达到此 GB 时告警；0 关闭 |
| `HistoryCapacityWarnDays` | 30 | 预计剩余可运行天数低于此值时产生预警；0 关闭 |
| `HistoryCapacityCriticalDays` | 7 | 预计剩余可运行天数低于此值时产生严重报警；0 关闭 |
| `CapacitySampleIntervalSeconds` | 300 | 维护中心容量历史采样周期（秒），采样写入配置库同目录的 `capacity-history.jsonl` |
| `CapacityHistoryRetentionDays` | 45 | 容量历史样本保留天数，超期样本按小时抽稀压缩 |

增长估算至少积累 10 分钟；最近 7 天跨度不少于 6.5 天时使用最小二乘回归（标记为可靠，近 7 天负载稳定时预测误差目标 ≤20%），
不足 7 天时使用 24 小时差值或短窗回归。没有正增长或有效磁盘信息时，预计天数为空；不再使用服务重启后丢失的内存采样。
运维页“维护中心”展示历史数据库、WAL、暂存、报表空间、每日/每周增长、剩余磁盘、预计剩余天数、最近备份与最近完整性检查，
并提供保留策略预演、带统计清理、完整性检查、维护前置检查与异常恢复路径。所有 GB 按 1024³ 字节换算。

容量预测同时计入备份暂存与恢复/演练所需的临时空间：

- `historyCapacity.dataFootprintBytes`：历史目录合计 + 配置库/运行库（含 WAL/SHM）的体积，作为临时空间估算基数；
- `backupStagingBytes`：备份暂存目录里的整份数据副本（约 1× 数据体积；加密/明文归档包另需压缩后的临时文件，通常更小）；
- `restoreTempBytes`：恢复/演练解压目录（约 1× 数据体积；加密包另需解密后的临时 ZIP，通常更小）；
- `tempSpaceBytes` = `backupStagingBytes` + `restoreTempBytes`；`tempSpaceOnHistoryDiskBytes` 是其中落在历史盘上的部分。

`daysUntilDiskWarn` 与 `history_config_capacity_risk` 的磁盘预算都会先扣除 `tempSpaceOnHistoryDiskBytes`；历史盘可用量低于该预留时另产生 `history_temp_space_low`。
是否计入历史盘取决于 `BackupRoot` 与系统临时目录所在卷：与历史目录同盘（或卷信息未知）才扣减，分盘部署时由各自磁盘核算，此时 `tempSpaceOnHistoryDiskBytes` 可小于 `tempSpaceBytes`。
报表归档与密钥目录通常远小于历史，未计入该估算；报表归档很大的站点需按同等大小另行预留。对应指标新增
`scada_history_data_footprint_bytes`、`scada_history_temp_space_bytes`、`scada_history_temp_space_on_history_disk_bytes`。

Prometheus `/metrics` 新增 `scada_history_storage_bytes`、`scada_history_raw_bytes`、
`scada_history_aggregate_bytes`、`scada_history_journal_bytes`、`scada_history_disk_free_bytes`、
`scada_history_disk_total_bytes`、`scada_history_growth_bytes_per_day`、`scada_history_days_until_disk_warn`、
`scada_history_capacity_scan_complete`、`scada_history_capacity_checked_timestamp_seconds`、
`scada_history_queries_active`、`scada_history_queries_limit` 及查询拒绝/超时/读取超限累计计数。
无有效估算时对应指标为 `NaN`，不是 0。指标鉴权继续沿用系统现有配置。

## 存储后端契约

查询、写入、保留清理、容量统计、备份打包和主备增量复制都只依赖 IHistoryBackend。
默认实现是 SqliteHistoryBackend（HistoryStore 是它的兼容入口）。现有现场的月库 / 年库文件布局不变：

- 原始数据：HistoryRoot/raw_YYYYMM.db
- 聚合数据：HistoryRoot/agg_YYYY.db

上层（查询服务、写入服务、维护任务、健康检查、完整备份、HA 复制）不再直接打开这些文件或使用 SQLite 
owid。
默认仍为 SQLite；`History:Backend=postgresql` 可启用可选 PostgreSQL 原型（见 [history-backends.md](history-backends.md)），未配置时行为与原先 SQLite 一致，HTTP 查询接口不变。

## 保留与空间回收

| 配置 | 默认值 | 行为 |
| --- | --- | --- |
| `HistoryRetentionMonths` | 6 | 按 UTC 月删除截止月之前的完整原始月库，最小 1；截止月整月保留 |
| `Agg5MinRetentionDays` | 365 | 删除过期的 5 分钟聚合行，最小 1 天 |
| `AggHourRetentionDays` | 0 | 小时聚合默认永久保留；只有显式配置正天数才清理 |

启用聚合的主机不会删除仍有五分钟待办的原始月库，也不会删除仍有小时待办的五分钟数据；
这些清理会延后到聚合完成后的维护周期。五分钟保留截止时间向下对齐到 UTC 整点，避免只删除
一个小时中的部分数据。备机依赖主机复制的聚合结果，不因本机待办延后保留清理。
关闭聚合时保留策略仍正常生效，重新启用后只能补算尚未清理的源数据。

维护在启动约 10 秒后执行一次，此后每 24 小时执行。缩短保留期会删除数据，修改前先备份并验证恢复。
删除原始库前释放该库的空闲连接池；文件忙时保留并记录错误，不在主文件删除失败时继续删除 WAL/SHM。
空间压力告警不会自行缩短保留期、删除有效历史或关闭归档。

SQLite 删除聚合行一般只产生可复用页，不保证 `.db` 立刻缩小。本轮不在线自动运行阻塞性的 `VACUUM`。
需要物理回收时应在维护窗口停止服务、完成备份及恢复验证后，对指定聚合库执行 `VACUUM`，
确保有足够临时磁盘空间，并在重新启动前执行完整性检查。不要在服务写库时手工删除数据库或其 WAL/SHM。

## 现场规模（SQLite，Windows 单机）

精确分析窗口与代码一致：`/api/history/analysis` 最多 20 个测点、24 小时。
趋势仍按区间选择分辨率（不超过 6 小时读原始，不超过 7 天读 5 分钟聚合，更长读小时聚合）。

生产默认仍使用 SQLite 月库；PostgreSQL 仅作为显式开关的可选原型，尚不包含 SQLite 文件式主备复制与打包备份，不能直接替换本页的现场容量结论。

**小现场**继续走开箱 SQLite。产品默认原始保留 6 个月，适合几百个测点、归档周期在数秒、
原始历史落在数十到约两百 GB 的单机。推荐合并片段见
[`docs/examples/appsettings.History.Small.json`](examples/appsettings.History.Small.json)。
该文件不会被启动过程加载，合并进站点 `appsettings.Site.json` 之后才生效。
开箱默认除原始保留改为 6 个月外保持不变：告警阈值、暂存和查询并发仍以
`ScadaSettings` 与 `src/Scada.Server/appsettings.json` 为准，除非站点配置显式覆盖。
站点文件里已经写了 `HistoryRetentionMonths` 时，升级不会改这个值。
已经按旧的 2 个月默认删掉的原始月库不会因默认改为 6 而恢复。

**中等现场**按约 5000 个测点、可查询历史 1–3 年规划。后端仍是 SQLite。
1 秒全量归档、原始保留半年会到数 TB，不适合单机 Windows 上的月库。
在 SQLite 上应放慢归档周期或使用死区，把多年查询放在默认永久保留的小时聚合
（以及默认 365 天的 5 分钟聚合）上，原始库保持约 6–12 个月。
更长的高频原始保留留作后续可选的 Timescale 后端，本版本不实现。

### 粗算

假设每个测点每个归档周期都写一条（无死区；慢变和死区会更小）。
归档周期是测点的采集/归档间隔，不是 `ArchiveFlushIntervalMs`（刷盘批次间隔，默认 1 秒）。
原始按每条约 100 字节估算（行、主键、时间索引和页浪费）。
5 分钟与小时聚合按每行约 160 字节；5 分钟按默认 365 天，小时按 1 年与 3 年列出（默认永久累加）。
月按 30.44 天，GB 按 1024³。另按目录合计留约 30% 给 WAL/SHM 和删除后的空闲页。
VACUUM 或当月检查点还要能再放下最大的一个月库。历史目录与备份目录分盘。
下表是规划数，不是容量承诺；以健康页 `historyCapacity` 和目标硬件压测为准。

| 场景 | 测点 | 周期 | 原始保留 | 原始约 | 5 分钟约 | 小时约（1 年 / 3 年） | 稳态含 30% | 单机磁盘建议 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 小 | 200 | 5 秒 | 6 个月 | 59 GB | 3 GB | 0.3 / 0.8 GB | 约 81 GB | 历史独立卷 ≥256 GB；`HistorySizeWarnGb` 约 80。小现场示例按这一行 |
| 小 | 500 | 10 秒 | 6 个月 | 74 GB | 8 GB | 0.7 / 2 GB | 约 107 GB | 独立卷 ≥256 GB；有增长预期用 512 GB，告警约 100 GB |
| 小，偏快 | 100 | 1 秒 | 6 个月 | 147 GB | 2 GB | 0.1 / 0.4 GB | 约 193 GB | 独立卷 ≥512 GB，告警约 180 GB。1 秒全归档会很快离开小现场 |
| 中 | 5000 | 60 秒 | 6 个月 | 122 GB | 78 GB | 6.5 / 20 GB | 约 270 GB | 当前 SQLite 上较稳妥的中等现场：独立卷 ≥512 GB，告警约 250 GB。1–3 年曲线靠小时聚合 |
| 中 | 5000 | 60 秒 | 36 个月 | 735 GB | 78 GB | 6.5 / 20 GB | 约 1080 GB | 原始必须留满 3 年且周期约 60 秒时：标称 ≥2 TB 的独立卷，并接受月库备份与 `VACUUM` 变慢 |
| 中 | 5000 | 10 秒 | 6 个月 | 735 GB | 78 GB | 6.5 / 20 GB | 约 1070 GB | 标称 ≥2 TB 的独立卷才放下半年原始。1–3 年的 10 秒原始不适合当前月库 |
| 中 | 5000 | 1 秒 | 6 个月 | 7350 GB | 78 GB | 6.5 / 20 GB | 约 9660 GB | 不要用单机 SQLite 月库。放慢周期，或等后续可选 Timescale 后端 |

单月原始大约是上表 6 个月原始的六分之一。5000 点、1 秒时单月约 1220 GB，60 秒时单月约 20 GB。表内 GB 都按 1024³；磁盘“TB”按厂家标称的十进制容量理解。

### 小现场推荐配置

[`appsettings.History.Small.json`](examples/appsettings.History.Small.json) 相对开箱默认只建议这些覆盖：

| 配置 | 示例 | 开箱默认 | 说明 |
| --- | --- | --- | --- |
| `HistoryRetentionMonths` | 6 | 6 | 与产品默认相同，写出来便于核对 |
| `HistorySizeWarnGb` | 80 | 0（关闭） | 对应上表 200 点、5 秒、6 个月；测点或周期不同要改 |
| `HistorySpoolMaxBytes` | 64 MiB | 256 MiB | 短时写库失败时的暂存上限 |
| `HistorySpoolSegmentBytes` | 8 MiB | 16 MiB | 单段大小 |
| `HistorySpoolWarnBytes` | 32 MiB | 64 MiB | 暂存积压告警 |
| `HistorySpoolDropOldestOnFull` | false | false | 满了仍拒收，不丢最旧历史 |
| `HistorySpoolMinFreeMb` | 512 | 512 | 可用空间低于此值才拒绝落盘 |
| `HistoryQueryMaxConcurrent` | 2 | 4 | 小现场单机降低并发，避免几路趋势堵住归档写入 |
| `HistoryQueryTimeoutSeconds` | 30 | 30 | 与产品默认相同 |

把该文件里的 `Scada` 对象合并进现场 `appsettings.Site.json`。不要把环境名设成 `History.Small` 来加载它，也不要把它放进发布目录代替 `appsettings.json`。

## 聚合补算与故障恢复

历史库通过迁移新增 `PendingAggregation` 待办表。原始数据插入时，数据库触发器在同一事务内
登记对应 UTC 五分钟窗口；五分钟聚合写入时，同样登记所属小时窗口。因此本地归档、磁盘暂存回放、
网关迟到补传和主备历史复制都使用相同的登记机制，不存在“数据已落库，但还没登记补算就崩溃”的缺口。
重复原始采样仍按 `(TagId, Ts)` 去重，不增加统计样本数。

聚合任务只在主机运行，启动约 5 秒后开始处理所有已结束窗口，而不是只补最近一个窗口。
每轮每个库最多取 128 个待办；有进展时短暂让出执行后继续，空闲或整轮失败时约 5 秒后再检查。
跨月、跨年及任意时刻重启都从数据库待办继续。尚未结束的窗口继续等待；
小时计算须等待该小时的五分钟原始待办完成，仍按样本数加权计算平均值，并保留最小值、最大值和计数。

只有结果成功写入后才确认待办。计算期间如有新数据写入，待办版本会变化，旧任务不能把它删除。
写入失败会记录错误并保留待办；结果已提交、但待办尚未确认时崩溃，则重启后幂等重算。
迟到数据会重新打开已经完成的窗口，随后更新所属小时，不要求等到下一个整点。

升级时按现存原始采样和五分钟聚合初始化待办，补齐历史缺口；首次升级可能需要扫描较大的存量库，
应预留迁移和追赶时间。旧版保留清理可能只留下最早小时的一部分五分钟数据，此时升级不会用这部分
数据覆盖已有的该小时结果；若完整原始月库仍在，原始补算可重新生成它。
补算不是备份恢复：已经按保留策略删除的采样或五分钟窗口不能凭空还原，超出源数据保留范围的
迟到数据也不能保证恢复完整统计。需要修复这些区间时，应先恢复完整源数据，再执行补算。

## 验证范围

测试覆盖高密度多测点抽稀、跨月/跨年三种分辨率、峰值与原始异常质量样本、取消和超时释放并发槽、
读取超限不返回残缺分析、满盘与独立历史盘、容量分项、预测预热、保留清理及月库重建。
`AggregationRecoveryTests` 覆盖停机跨月/跨年补算、升级已有库、迟到补传、写入故障与提交后崩溃、
并发写入版本保护、未结束窗口、取消、主备角色和保留清理协调。
浏览器测试覆盖健康接口、Prometheus、桌面与手机容量展示，以及外部 REST 趋势预算。
实际可支撑的测点数和长期容量仍须在目标硬件、实际归档周期下压测确认。

## 可重复容量基线

`CapacityBaselineTests` 在独立临时 SQLite 数据库中并发归档、趋势查询，输出 JSON 指标：
归档吞吐、批次最大耗时、查询 P95、工作集增长和回放完整性。默认 100 测点 × 100 个采样、
2 个读者，每个读者至少完成 20 次查询；超过 P95 10 秒或工作集增量 512 MiB 则失败。
这是可移植的回归门槛，不是现场 SLA。
采样时间戳间隔 1 秒，但写入以最大速度执行，不能据此宣称真实设备轮询延迟。

```powershell
dotnet test tests\Scada.Engine.Tests -c Release --filter Category=Capacity --logger "console;verbosity=detailed"

# 目标硬件上的放大实验；预算必须由现场需求确定，不应为了通过测试而放宽。
$env:SCADA_CAPACITY_TAGS = '1000'
$env:SCADA_CAPACITY_SAMPLES = '1000'
$env:SCADA_CAPACITY_READERS = '4'
$env:SCADA_CAPACITY_P95_MS = '3000'
$env:SCADA_CAPACITY_MEMORY_MB = '512'
dotnet test tests\Scada.Engine.Tests -c Release --filter Category=Capacity --logger "trx;LogFileName=capacity.trx"
```

允许 1–10000 测点、10–10000 个采样、1–4 个读者；单轮最长 10 分钟。
趋势每次取前 50 个测点并限制 20000 个返回点。指标写入测试输出/TRX，比较结果时同时保存
提交号、CPU、内存、磁盘类型和参数。恢复阶段主动注入存储故障，重建暂存/存储对象后回放，
确认已持久化批次无丢失、无重复；这不保证采集进程崩溃前未落盘的内存数据不丢失。

故障回归复用已有测试：`HistoryReliabilityTests`（存储失败、暂存上限、重启回放）、
`SystemWatchTests`（满盘和容量告警）、`GatewayAgentLifecycleTests`（断线与生命周期）、
`BackupPipelineTests`（备份和恢复）。不要在开发机上填满真实磁盘或中断现场网关。
正式验收还须在隔离环境运行 24 小时以上，叠加目标采集周期、并发报表、备份及断网恢复，
记录采集到入库的 P95/P99、缺样/重样、最大积压和恢复时间，并按约定的 RPO/RTO 判定。

2026-10-29 本机回归记录：共享缓存版本在 1000 测点 × 1000 采样、4 读者的实验中触发
10 分钟超时；保持同样负载和 3000 ms P95 门槛，改为独立缓存后约 24.1 秒完成，
950 次查询 P95 约 320 ms、归档约 41690 点/秒、工作集增量约 75 MiB。
另有确定性测试持有未读完的历史游标，断言归档能在游标释放前完成：旧实现失败，新实现通过。
这些数字仅用于说明本次修复效果，不作为其他硬件或真实 PLC 采集能力承诺。

## 组态容量护栏（2026-11-16）

除基于实际目录净增长的预测外，`SystemWatch` 每约 30 秒还按当前配置生成**压力情景**，
通过原有 `/api/health.warnings` 和系统页告警区展示；不是容量承诺、自动删数、硬配额或阻止保存。

- 只计启用设备的已归档物理点及启用的普通计算点；物理点采用 `ScanRateMs` 覆盖设备周期，
  计算点采用计算周期。禁用设备、停用计算、`ArchiveMode=None` 不计。网关设备也计入中心历史。
- 假设每次采样都变化，**不推算死区的节省量**。数值行按约 100 字节规划；字符串另加
  `max(TextLength, 256) × 4` 字节假设。订阅式协议实际频率可更高，长文本/索引/页开销也可能偏离，
  所以这不是严格上界，更不是精确预测。
- `Periodic` 是“变化或定时”，并非只按归档周期写。情景额外计入定时写的可能量（布尔值除外），
  宁可重复计价，也不能把设置 600 秒误解成每点十分钟只写一条。
- 按保留月数加一个截止整月计算原始量，再留 30% 日志余量。聚合、备份和计算任务派生点的
  触发频率不在模型内，风险文案明确列出这些排除项；须另留容量并用现场数据压测。
- 原始情景量触及 `HistorySizeWarnGb`，或超过“可用盘空间 + 已有原始库 - 磁盘预警保留量”，
  产生 `history_config_capacity_risk`。该情景与实际净增长预测并存，不能相互替代。
- 至少 1000 个归档点而 `HistorySizeWarnGb=0` 时，产生 `history_size_guard_disabled`，提醒先配置大小告警。

中站可参考 [`appsettings.History.Medium.json`](examples/appsettings.History.Medium.json)：
5000 点、约 60 秒有效归档采样、数值为主、原始 6 个月、历史独立卷至少 512 GB 的起点，
告警大小示例 250 GiB，磁盘余量 30 GiB。合并后仍要核对聚合、WAL 和整月余量。
**该文件不修改任何设备/测点采样频率或死区，也不由启动自动加载**；60 秒须由工程师按现场需要配置。
对于有抖动的快速模拟量，先验证有效变化率和业务允许的死区，不应为了通过告警一刀切降采样。
保留默认仍是 6 个月。需要多年原始数据时参考本页容量表，本轮不提供 Timescale。

## Space reclaim

After retention deletes rows, SQLite may keep the free pages on the freelist. `SpaceReclaimService` runs in the daily maintenance window:

- Databases already in `incremental` auto_vacuum mode use `PRAGMA incremental_vacuum` (interruptible).
- Legacy files still on `auto_vacuum=NONE` are first `quick_check`ed, then given a time-limited exclusive `VACUUM` that also switches them to incremental. Exclusive VACUUM is skipped when history queries are active, when the timeout elapses, or when `quick_check` fails; the maintenance task continues.
- `/api/health` reports each target's auto_vacuum mode, freelist pages, and the last reclaim result.

This does not change the default history storage backend.

## 拒收与暂存丢弃窗口

写入拒收和暂存丢弃窗口会记入历史目录下的 `history-loss.jsonl`，保留期与原始历史库相同。
趋势图和分析面板用这些窗口标出缺口；缺失与坏质量仍由历史库本身计算，不会在日志里再记一遍。
完整备份会打包该日志。系统健康页展示是否已持久化及当前窗口数，不暴露文件系统路径。

## 历史数据损坏隔离与追踪

历史暂存的尾部截断和文件中间损坏行不再只计数后丢弃，而是先写入隔离目录再继续补传：

```
{HistoryRoot}/_spool/quarantine/<yyyy-MM-dd>/
  <来源分段名>-L<行号>-<记录ID前8位>.corrupt         原始损坏内容（可人工编辑）
  <来源分段名>-L<行号>-<记录ID前8位>.metadata.json   隔离元数据
```

- 元数据包含：原始文件名、原始文件偏移量、损坏行号（起始行与行数）、发现时间（UTC）、错误类型（`truncated_tail`/`invalid_json`/`empty_batch`）、错误详情、原始损坏内容、从损坏内容中可识别的时间范围与测点、是否可修复与修复提示、丢失样本数（无法确定时为 `null`，接口显示“未知”）、恢复状态（`Pending`/`Reimported`）、重新导入时间/操作者/样本数与备注。连续损坏行合并为一条记录（`lineCount` 为行数），不会把行数当成丢失样本数。
- 持久化顺序：先原子写 `.corrupt` 并刷盘，再原子写 `.metadata.json`；记录 ID 由来源文件名、行号与原始损坏内容哈希确定，重复启动/重试命中相同 ID 时直接复用已有记录，不重复生成文件。
- 文件尾部截断：隔离成功后才截断源文件；隔离目录不可写时源文件（含损坏尾部）保持原样，不截断、不改写、不删除，并计入 `IsolateFailures`、触发写入退避与 `history_spool_isolate_failed` 告警。
- 文件中间损坏行：隔离成功后才从分段中移除；隔离失败时原始损坏行原样保留在暂存文件中，其余未处理行也保持原序，等待下一轮重试。有效批次照常补传。
- 趋势缺口：能从损坏内容识别时间戳时写入 `history-loss.jsonl`（`HistoryGapKind.Quarantined`，明细带 `[q:<记录ID>]`、来源文件、行号、错误类型与“丢失样本数未知”），同一隔离记录重复登记会去重，重启后仍显示；缺口也可在“历史分析”和趋势图例中查看，标为“损坏隔离”。无法识别时间的记录仍完整保留在隔离目录与查询接口中。
- 追踪与修复接口（需对应权限）：
  - `GET /api/history/quarantine?status=Pending|Reimported`：列出隔离记录（含总数/待修复/已重新导入计数）。
  - `GET /api/history/quarantine/{id}`：查看元数据与当前隔离文件内容。
  - `POST /api/history/quarantine/{id}/validate`：校验修复内容（请求体 `content` 为空时读取 `.corrupt` 文件，支持直接人工编辑隔离文件）；逐行校验 JSON、非空样本、测点编号与时间戳，返回样本数、测点与时间范围。
  - `POST /api/history/quarantine/{id}/reimport`：校验通过后把修复样本重新写入历史暂存（由 `HistoryWriterService` 补传入库），更新记录为 `Reimported` 并移除对应的趋势隔离缺口；校验失败返回 `ok=false` 与错误列表，重复导入返回 409。
- 诊断：`health.json` 的 `historySpool` 增加 `isolateFailures/quarantineRecords/quarantinePending/quarantineDirectory`，Prometheus 增加 `scada_history_spool_isolate_failures_total`、`scada_history_quarantine_records`、`scada_history_quarantine_pending`。
- 验收覆盖（`HistoryReliabilityTests`）：尾部截断、文件中间 1 行损坏、连续 100 行损坏、隔离目录不可写（中间行与尾部两种场景原始数据保留）、重复启动补传不重复生成记录、趋势缺口原因与未知丢失样本数、人工修复校验与重新导入（含直接编辑 `.corrupt` 文件）；接口权限与流程见 `HistoryQuarantineEndpointTests`，缺口日志持久化/去重/解除见 `HistoryLossLogTests`。

## 历史数据分层与容量治理（2026-12-24）

历史持久化从“在线月库 + 删旧”扩展为三层：**实时库**（内存 `IRealtimeCache`）→ **历史库**（在线 `raw_YYYYMM.db` / `agg_YYYY.db`）→ **归档库**（`{HistoryRoot}/_archive`）。抽象接口位于 `Scada.Core.Interfaces`：

- `IHistoryBackend`：查询/写入/保留清理/容量统计的既有入口，新增归档读穿透（在线月库移出后自动从归档包只读解压补全）。
- `IHistoryArchive`：`ArchiveRawMonthAsync` / `ArchiveEligibleAsync` / `ListAsync` / `VerifyAsync` / `RestoreAsync` / 独立 `RestoreFile` / `PruneAsync` / `ResolveReadablePathAsync` / `CreateCleanupBackupAsync` / `ListCleanupBackups` / `PruneCleanupBackupsAsync`。
- `IHistoryRetentionPolicy`：`RawCutoff(now)`、`RawCutoffMonth`、`IsRawExpired`、`AggregateCutoffs`、`ArchiveCutoff`、`IsArchiveExpired`、`Describe(now)`（返回各层规则与当前截止点）。
- `IHistoryQueryPlanner.Plan(tagIds, from, to, resolution, now)`：返回查询源（`ActiveShard` / `ArchivePackage` / `Unavailable`）、是否使用归档、是否需要只读解压、并发上限与超时、`BlocksRealtimeAcquisition=false`。

### 配置

| 配置 | 默认值 | 含义 |
| --- | --- | --- |
| `HistoryArchiveEnabled` | false | 开启原始月库归档；关闭时行为与旧版本一致（仅清理，不归档） |
| `HistoryArchiveRoot` | `{HistoryRoot}/_archive` | 归档根目录（包、缓存、清理前备份均在其下） |
| `HistoryArchiveGranularity` | `Month` | `Month`：每月一个包；`Day`：月初按 UTC 日拆成独立日包，读取时自动合并 |
| `HistoryArchiveAfterDays` | 30 | 月库结束后至少经过多少天才允许归档（1–3650） |
| `HistoryArchiveRetentionMonths` | 0 | 归档包保留月数；0 表示永久保留（0–1200） |
| `HistoryArchiveSizeWarnGb` | 0 | 归档库占用达到此 GB 时提前告警；0 关闭 |
| `HistoryCleanupBackupEnabled` | true | 删除历史前先生成清理前快照；默认开启 |
| `HistoryCleanupBackupKeep` | 3 | 保留最近多少份清理前快照（1–100），更早的在成功清理后清理 |
| `HistoryCleanupPreviewValidMinutes` | 15 | 保留清理预演的有效期（1–1440），过期必须重新预演 |

### 归档包格式与完整性

```
{HistoryRoot}/_archive/
  packages/raw_YYYYMM.archive.zip        月粒度归档包
  packages/raw_YYYYMMDD.archive.zip      日粒度归档包
  packages/<archiveId>.archive.zip.sha256  归档文件 SHA-256 旁路校验
  packages/<archiveId>.archive.zip.verified 最近一次校验通过时间
  cache/<archiveId>.db                   只读解压缓存（不计入归档占用）
  cleanup-backups/history-precleanup-yyyyMMdd-HHmmss-<6hex>.zip  清理前快照
```

- 归档包是自描述 ZIP：`manifest.json`（载荷哈希、样本数、原始字节数、起止时间、测点数、创建时间、来源库名、粒度）+ `payload.db`（`SqliteConnection.BackupDatabase` 取得的一致快照，仅含 `HistoryValue` 表及索引）。
- 写包后立即校验：归档文件哈希、载荷哈希、`PRAGMA integrity_check`、实际行数与 manifest 一致；任一项失败删除刚写的包并保留在线月库，不丢数据。
- 空月库直接删除在线文件，不生成空包。在线月库已不存在但存在有效归档包时，重复归档幂等返回已有包信息。
- 归档成功后释放连接池并移出在线月库（`.db`/`-wal`/`-shm`）；聚合启用时，仍有 5 分钟待聚合窗口的月库延后归档。
- `VerifyAsync` 同时核对 `.sha256` 旁路与包内载荷哈希；篡改归档包任一字节都会失败。

### 原始与聚合分离

- 归档只处理原始月库；聚合库 `agg_YYYY.db` 始终留在历史库在线可查，按 `Agg5MinRetentionDays` / `AggHourRetentionDays` 独立清理。
- 原始查询（`Raw` 分辨率）在线月库缺失时自动从归档包只读解压到 `_archive/cache`，与在线月库合并去重并按 `(TagId, Ts)` 排序返回；`LastBeforeAsync` 同样回退读归档。
- 归档读取使用独立只读连接（`Mode=ReadOnly;Pooling=False`），不持有在线写连接；历史查询受 `HistoryQueryMaxConcurrent`/`HistoryQueryTimeoutSeconds` 约束，不阻塞实时采集写入。
- 清理前快照保存待变更的 `raw_*.db` 与 `agg_*.db` 快照及 manifest（文件名、字节数、SHA-256、行数）；备份失败或未生成时**中止删除**（不删任何文件，返回 `FailedFiles=["pre-cleanup-backup"]` 与 `BackupError`）。

### 保留清理流程与验收对照

1. 预演（`GET /api/maintenance/retention/preview` 或存储层 `PreviewRetentionAsync`）：只读扫描，返回截止月、待删/待归档原始月库数、样本数、待清理聚合行数、待改聚合文件、清理前快照文件数、清理后归档估算字节、`previewId` 与 `expiresAt`；不产生副作用。
2. 清理（`POST /api/maintenance/retention/cleanup`，请求体 `{ "previewId": "..." }` 可省略）：维护中心要求先有未过期的最近一次预演，并重新计算预演计划与记录逐项比对（截止月、原始文件数/样本数、聚合行数、延后文件），不一致拒绝执行。缺少预演/已过期返回 409 `retention_preview_required`；令牌不匹配或数据/策略已变化返回 409 `retention_preview_stale`；维护门忙返回 `maintenance_busy`。
3. 删除前按预演生成清理前快照；归档启用时先归档再移出在线月库，归档失败的文件不删除并记入 `FailedFiles`；再清理过期聚合行。
4. 清理成功后返回容量前后报告：`capacityBefore`/`capacityAfter`（原始、聚合、日志、暂存、归档、总占用、磁盘可用）、`freedBytes`、`cleanupBackup`、`archived` 等；聚合库删除行后 SQLite 可能保留空闲页，物理缩小仍按下文 `SpaceReclaimService`/人工窗口处理。

| 验收标准 | 落地方式 | 测试 |
| --- | --- | --- |
| 可以配置数据保留周期 | `HistoryRetentionMonths` / `Agg5MinRetentionDays` / `AggHourRetentionDays` / `HistoryArchiveRetentionMonths` 集中在 `ConfigurableHistoryRetentionPolicy`；`GET /api/maintenance/history/retention-policy` 返回规则与当前截止点 | `RetentionPolicyIsConfigurableAndDescribesAllTiers`、`ScadaSettingsValidationTests` |
| 删除历史数据前必须预览影响范围 | 维护中心预演令牌 + 过期时间 + 服务端重算比对；无预演、令牌错、计划已变、已过期分别拒绝 | `MaintenanceCenterRequiresValidPreviewBeforeCleanupAndRejectsStalePlan`、`MaintenanceCenterTests`、`MaintenanceCenterApiTests` |
| 历史查询不会阻塞实时采集 | 归档只读解压缓存 + 独立只读连接；查询计划声明 `BlocksRealtimeAcquisition=false`；归档月读取走合并查询 | `ArchivedMonthRemainsQueryableThroughReadThroughCacheAndDoesNotBlockWrites` |
| 归档文件可以独立恢复 | `RestoreFile(path, targetDir)` 只依赖归档文件本身；月包恢复为 `raw_YYYYMM.db`，日包可独立解出或合并回月库；清理前快照按 manifest 恢复各库 | `ArchiveMonthProducesCompressedChecksummedPackageVerifiesTamperAndRestoresIndependently`、`DayGranularityArchiveSplitsIndependentDayPackagesAndRestoresByMerge`、`CleanupPreviewEnablesBackupBeforeDeleteAndProducesBeforeAfterCapacityReport` |
| 达到容量阈值时提前告警 | `HistoryArchiveSizeWarnGb` 触发 `SystemWatch` 的 `history_archive_size_high`；`HistoryTierService` 报告同时给出 `history_size_high` 与 `history_archive_size_high`；容量统计/健康接口/Prometheus 纳入归档占用 | `ArchiveSizeThresholdTriggersProactiveSystemWatchWarning`、`HistoryGovernanceTests` |

### 接口与维护任务

- 维护组（`/api/maintenance`，全局系统权限）新增：`GET history/layers`（三层用量、告警、策略、压缩率）、`GET history/retention-policy`、`GET history/archives`、`GET history/cleanup-backups`、`POST history/archives`（可选 `{ year, month }` 归档指定月；省略则归档全部到期月）、`POST history/archives/prune`、`POST history/archives/{archiveId}/verify`、`POST history/archives/{archiveId}/restore`（可指定 `targetDirectory`/`overwrite`；目标为空或等于 `HistoryRoot` 时恢复回在线月库）。
- 查询计划：`GET /api/history/plan?tagIds=&from=&to=&resolution=`（只读）。
- 诊断指标新增 `scada_history_archive_bytes`、`scada_history_archive_files`；`/api/health.historyCapacity` 增加 `archiveBytes`/`archiveFiles`/`archiveScanComplete`。
- 每日维护任务新增 `history-archive` 步骤：归档全部到期月库并按 `HistoryArchiveRetentionMonths` 清理过期归档包；保留清理步骤在后台同样先预演再执行。

### 运维注意

- 归档包与清理前快照不可手工改名或重新压缩；恢复前用 `verify` 确认校验和。`RestoreFile` 独立恢复适合审计/排障，恢复到生产历史目录前应先停写或确认目标文件不存在。
- 清理前快照默认保留最近 3 份，位于 `_archive/cleanup-backups`，占用计入归档容量与 `history_archive_size_high`；归档目录与历史目录同盘，归档节省的空间只有在同盘可用量上体现，跨盘归档可把 `HistoryArchiveRoot` 指到独立卷。
- 归档缓存 `_archive/cache` 是可重建的只读解压副本，不计入归档占用；磁盘紧张时可停服后删除，下次查询会重新从归档包解压并校验。
- 默认 `HistoryArchiveEnabled=false`，升级不改变既有清理行为；需要分层归档的站点显式开启并建议同时设置 `HistoryArchiveSizeWarnGb`。
