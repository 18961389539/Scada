# P1-6 历史查询流式化改造（QueryRawAsync）实施与验收记录（2026-12-25）

> 对应评审项 P1-6：`PostgresHistoryBackend.QueryRawAsync` 会把全部结果组装到内存字典；必须保证上层调用优先走
> `IAsyncEnumerable` 流式路径，并补齐点数上限、超时、取消、显式聚合级别、导出后台任务与像素宽度降采样。
> 结论只写实际执行并保留证据的结果；原有 P1-5 PostgreSQL 生产化与 1000 万行验收见
> [p1-5-postgresql-history-acceptance-2026-12-25.md](p1-5-postgresql-history-acceptance-2026-12-25.md)。

## 1. 任务与结果总览

| 评审建议 / 验收项 | 状态 | 实现结果 |
|---|---|---|
| 1. 查询接口默认使用 `IAsyncEnumerable` | 完成 | 新增 `HistoryQueryService.StreamSeriesAsync(...)`：默认返回 `IAsyncEnumerable<HistorySeries>`，复用并发槽、点数上限、超时与取消令牌；`QueryAsync` 作为有界收集封装并支持显式分辨率 |
| 2. 按标签分组边读边处理 | 完成 | `HistoryDownsampler.GroupAndDownsampleAsync` 对 `(TagId,Ts)` 有序流只保留当前标签桶数组，遇到下一标签立即 `yield` 当前序列；`HistoryQueryStreams.GroupSeriesAsync/StreamRawAsync` 供报表/重放流式使用 |
| 3. 查询点数上限 | 完成 | `ReadLimitedAsync/ReadLimitedAggregatesAsync`（趋势/流式）与 `HistorySeriesCollector.CollectRawBoundedAsync`（兼容 `QueryRawAsync`）、`ReadRawSeriesBoundedAsync` 统一受 `HistoryQueryMaxReadPoints`/显式 `maxReadPoints` 限制；超限返回稳定错误码 `history_query_read_limit`（HTTP 422） |
| 4. 请求超时 | 完成 | `StreamSeriesAsync` 独立 `timeoutSeconds` 或 `HistoryQueryTimeoutSeconds`；`QueryAsync`/`QueryRawExact*` 与后端 `QueryRawAsync` 均有超时，触发返回 `history_query_timeout`（HTTP 504）并释放槽/连接 |
| 5. 取消令牌 | 完成 | 各层传递 `CancellationToken`；PostgreSQL 在线原始/聚合流使用 Npgsql `CommandBehavior.SingleResult \| SequentialAccess` + 逐行 `ReadAsync(ct)`，取消请求触发 Npgsql CancelRequest 立即取消阻塞查询并关闭会话；提前释放枚举器释放槽与读取器 |
| 6. 允许调用方指定聚合级别 | 完成 | `HistoryQueryService.QueryAsync/StreamSeriesAsync(..., resolution?)`；`/api/history` 解析 `resolution=Raw\|FiveMinute\|Hour`（兼容 `5m/1h` 别名），非法值 400；`HistoryJobService` 执行与后台作业规格保留显式分辨率；`QueryRawExact*` 仍为精确 Raw |
| 7. 对导出使用后台任务 | 已具备并加强 | 外部 REST `/api/v1/exports` 复用 `HistoryJobService`（202+jobId、JSON/CSV、取消、结果行数/字节上限）；`/api/history` 超阈值自动转后台作业；后台作业现按显式聚合级别执行。内部趋势页原始导出仍为前端 ≤6h 分块精确请求 + `AbortSignal`（边界见 §6） |
| 8. 图表查询像素宽度驱动降采样 | 完成 | `HistoryDownsampler.ResolvePointBudget(tagCount,maxPoints,pixelWidth)` 已有；`StreamSeriesAsync` 接收 `pixelWidth/maxPoints` 并流式抽稀（80px 单曲线预算 160 点实测 ≤160 且保留首末与极值），前端趋势图仍传绘图区像素宽度 |
| 上层调用优先流式路径 | 完成 | 生产代码中不再有上层直接物化 `QueryRawAsync`：报表（`ReportService.RawStreamAsync`/`ReportBuilder`/最近小时补算）、计算任务脚本历史上下文（`CalcJobEngine` 仅保留每测点最近 60 点队列）、计算重放（`CalculationReplayService.ReadReplayRawAsync`）全部走流式辅助并受点数/超时保护；仅旧后端/测试替身 fallback 使用 `QueryRawAsync` |
| 兼容 `QueryRawAsync` 有界保护 | 完成 | SQLite/PostgreSQL `IHistoryStore.QueryRawAsync` 内部仍走流式收集器，但受 `HistoryQueryMaxReadPoints` 与 `HistoryQueryTimeoutSeconds` 保护；超过上限在读取第 `limit+1` 行即抛 `history_query_read_limit`，不会无界组装字典 |

## 2. 代码审查证据（file:line）

| 位置 | 审查结论 |
|---|---|
| `src/Scada.Engine/History/HistoryQueryService.cs:77-190` | `QueryAsync(..., resolution?)` 新增显式聚合级别尾部参数；`StreamSeriesAsync`/`StreamSeriesCoreAsync` 默认 `IAsyncEnumerable<HistorySeries>`：非阻塞并发槽、独立超时 CTS、源点数上限、显式/自动分辨率、按标签流式分组；`ValidateResolution` 返回 `history_query_invalid_resolution`；`MoveNext`/上下文加载超时映射 `history_query_timeout`；finally 统计并释放槽 |
| `src/Scada.Engine/History/HistoryQueryService.cs:235-255` | `QueryCoreAsync` 采用调用方显式 `resolution`，否则按 6h/7d 自动选择 |
| `src/Scada.Engine/History/HistoryDownsampler.cs:73-113` | `GroupAndDownsampleAsync`：当前标签 `StreamingSeries` 桶数组（O(预算)），标签切换即产出序列；不跨标签累积 |
| `src/Scada.Engine/History/HistoryQueryStreams.cs:16-132` | `StreamRawAsync` 优先 `IHistoryStreamReader.ReadAsync`（旧替身才退化 QueryRawAsync）；`GroupSeriesAsync` 精确按标签边读边产出；`ReadRawSeriesBoundedAsync` 流式 + 点数上限/超时；`HistorySeriesCollector.CollectRawBoundedAsync` 兼容 `QueryRawAsync` 的有界流式收集器 |
| `src/Scada.Engine/History/PostgresHistoryBackend.cs:222-230`、`SqliteHistoryBackend.cs:389-402` | 两端 `QueryRawAsync` 改为 `HistorySeriesCollector.CollectRawBoundedAsync`（流式源 + 源点数/超时保护）；超限/超时返回稳定错误码 |
| `src/Scada.Engine/History/PostgresHistoryBackend.ArchiveRead.cs:13-53` | PostgreSQL 在线原始/聚合流使用 `CommandBehavior.SingleResult \| SequentialAccess` 逐行 `ReadAsync(ct)`，不缓存整段结果；取消/提前释放经 `await using` 关闭 reader 与连接 |
| `src/Scada.Engine/Reports/ReportService.cs:60-75,148-187`、`ReportBuilder.cs:257-262` | 报表新增 `RawStreamAsync`（流式按标签分组）；最近小时原始补算改为边读边按 `(TagId,hour)` 累计；`RawAsync` 兼容方法走有界流式读取；`ReportBuilder` 使用 `RawStreamAsync` |
| `src/Scada.Engine/Calculations/CalcJobEngine.cs:392-411` | 脚本历史上下文仅需最近 60 点：改为 `StreamRawAsync` + 每测点 `Queue<HistoryPoint>(60)`，内存与历史窗口长度无关 |
| `src/Scada.Engine/Calculations/CalculationReplayService.cs:28-38,333,454,564` | 三处重放读取统一经 `ReadReplayRawAsync` → `ReadRawSeriesBoundedAsync`（流式分组 + 源点数上限 + 超时），不再直接调用物化 `QueryRawAsync` |
| `src/Scada.Server/Endpoints/HistoryEndpoints.cs:65-119` | `/api/history` 解析显式 `resolution`（Raw/FiveMinute/Hour，别名 5m/1h），非法值 400；显式 Raw 保持 6h 跨度限制；后台阈值按有效分辨率估算；作业规格仅写入调用方显式分辨率（自动 Raw 不会被误当精确无抽稀导出）；前台查询把显式分辨率传给 `QueryAsync` |
| `src/Scada.Server/Services/HistoryJobService.cs:401-421` | 后台作业/导出执行按 `spec.Resolution` 显式选择：Raw → `QueryRawExactResultAsync`（精确）；FiveMinute/Hour → `QueryAsync(..., resolution)`；null → 自动；非法值返回 `history_query_invalid_resolution` |
| `src/Scada.Server/External/Rest/ExternalRestEndpoints.cs:274-371`（既有，配合本次作业显式分辨率） | `/api/v1/exports` 异步导出继续复用 `HistoryJobService`（持久化、配额、并发、取消、结果行数/字节上限） |

## 3. 独立 probe 回放（测试）

原始输出：
- [`p1-6-streaming-tests.log`](evidence/2026-12-25-p1-6/03-regression/p1-6-streaming-tests.log)
- [`engine-history-regression.log`](evidence/2026-12-25-p1-6/03-regression/engine-history-regression.log)
- [`server-cost-history-regression.log`](evidence/2026-12-25-p1-6/03-regression/server-cost-history-regression.log)
- [`postgres-history-ten-million-after-p1-6.log`](evidence/2026-12-25-p1-6/03-regression/postgres-history-ten-million-after-p1-6.log)

### 3.1 新增 P1-6 用例（7/7 通过）

| 用例 | 断言与观测 |
|---|---|
| `HistoryStreamingQueryTests.StreamSeriesAsyncYieldsPerTagBeforeReadingWholeRangeAndKeepsLiveMemoryBounded` | 合成有序流 10 标签 × 100,000 行 = 1,000,000 行，阈值 `maxPoints=1000`（单曲线≤100点）：首个 `MoveNext` 产出 Tag1 序列时仅读取 **100,001 / 1,000,000 行**（当前标签 10 万行 + 下一标签首行）；共产出 10 条序列 790 点、每序列≤100 点且首末时间戳保持；GC 后存活堆增量 **46,256 字节**（断言 <32MB）；`ActiveQueries` 完成归零 |
| `HistoryStreamingQueryTests.StreamSeriesAsyncUsesPixelWidthBudgetAndExplicitResolution` | SQLite 实库：2 分钟跨度自动=Raw；显式 `FiveMinute` 返回 FiveMinute 点（Avg=12.5）；显式 `Hour` 返回 Hour 点（坏质量示例 Uncertain）；`StreamSeriesAsync` 同样按显式级别返回；`pixelWidth=80` 原始流降采样到 **2–160 点**且保留首末；非法枚举值抛 `history_query_invalid_resolution` |
| `HistoryStreamingQueryTests.StreamSeriesAsyncEnforcesReadLimitTimeoutCancellationAndReleasesSlot` | `HistoryQueryMaxReadPoints=50` 读取 100 行 → `history_query_read_limit`，`ReadLimitedQueries=1`、槽归零；显式 `maxReadPoints=200` 成功；阻塞源占满 `MaxConcurrent=1` 时第二请求立即 `history_query_busy`（`RejectedQueries=1`）；调用方取消后首个 `MoveNext` <2s 抛 `OperationCanceledException` 并释放槽；1 秒超时抛 `history_query_timeout`、`TimedOutQueries=1`、槽归零 |
| `HistoryStreamingQueryTests.CompatibleQueryRawAsyncIsBoundedAndEarlyStreamDisposeReleasesReader` | SQLite `QueryRawAsync` 配置上限 20 读取 30 行 → 抛出 `history_query_read_limit`（第 21 行中止）；11 行窗口成功；提前 `DisposeAsync` 流式枚举器后底层源迭代器 `finally` 执行（ActiveEnumerators=0）且 `ActiveQueries=0` |
| `PostgresHistoryStreamingTests.StreamSeriesReadsFirstTagBeforeWholeRangeAndQueryRawIsBounded` | PostgreSQL 实库 5 标签 × 4,000 行 = 20,000 行，`maxPoints=500`：首个 `MoveNext` 产出 Tag1 序列时只读取 **4,001 / 20,000 行**，序列 79 点（≤100）；`QueryRawAsync` 配置上限 100 读取同区间 → `history_query_read_limit`（不把 20,000 行装入内存） |
| `PostgresHistoryStreamingTests.ClientCancellationCancelsBlockedPostgresQueryImmediately` | 用独立事务对 `HistoryValue` 加 `ACCESS EXCLUSIVE` 锁使 PostgreSQL 真实查询进入 `wait_event_type='Lock'`；取消客户端令牌后 `MoveNext` 以 `OperationCanceledException` 结束，**取消耗时 19 ms**（断言 <2s），`pg_stat_activity` 等待会话清零，`ActiveQueries=0` |
| `PostgresHistoryStreamingTests.ConcurrentStreamingQueriesUseOneConnectionEachAndExcessUsersGetBusy` | `HistoryQueryMaxConcurrent=2`；两条流式查询阻塞持锁时 `pg_stat_activity` 中测试库会话（排除持锁阻塞会话）= **2**；第 3 个请求 `history_query_busy` 且会话数仍 **2**（不新建连接）；释放锁后首条序列产出时仍占用 2 槽，dispose 后槽与数据库会话均归 **0** |

### 3.2 回归与 1000 万行复测

| 命令/范围 | 结果 |
|---|---|
| `dotnet build Scada.sln -c Release` | 0 错误 |
| `HistoryStreamingQueryTests` + `PostgresHistoryStreamingTests` | **7/7 通过**（4.79s），日志 `p1-6-streaming-tests.log` |
| Engine 历史/报表/计算回归（HistoryReliability、HistoryMultiResolution、HistoryAggregateStream、HistoryGovernance、HistoryBackendContract、PostgresHistoryProduction、PostgresVsSqliteSemantics、PostgresHistoryMigration、ReportTests、CalculationTests、CalculationInsightTests、CalcJobTests、HistoryDownsamplerTests、HistoryTrendReplayTests、P1-6 新增组） | **149/149 通过**（20s），日志 `engine-history-regression.log` |
| Server `HistoryDownsamplerTests` + `CostControlTests` | **8/8 通过**，日志 `server-cost-history-regression.log` |
| `PostgresHistoryTenMillionTests`（P1-5 的 1000 万行实库用例在 P1-6 后复测） | **1/1 通过**（总时长 58.8s）：窄查询 73ms/238KB；50 测点 34ms/326KB；原始流读前 2000 行 3,132ms/0KB；`QueryAsync` 180 万源行→3979 点 1,277ms/存活堆 951KB；精确分析超 10 万行 1,349ms/5,100KB 即拒绝；日志 `postgres-history-ten-million-after-p1-6.log` |

## 4. 验收标准逐条对照

| # | 验收标准 | 结论 | 证据 |
|---:|---|---|---|
| 1 | 读取超大范围历史数据时内存稳定 | 通过 | `StreamSeriesAsync` 按标签边读边分组只保留当前标签桶数组：合成 100 万行流后存活堆增量 46KB、首序列仅读 10 万/100 万行；PG 首序列仅读 4,001/20,000 行；PG 1000 万行实库复测 `QueryAsync` 存活堆增量 951KB、`ReadAsync` 0KB |
| 2 | 客户端取消请求后数据库查询立即取消 | 通过 | PG 锁等待真实查询取消后 19ms 结束（<2s 断言），等待会话清零；synthetic 阻塞流取消 <2s 且槽释放；ASP.NET 请求取消令牌沿用同一 `CancellationToken` 传入服务与 Npgsql |
| 3 | 超过点数上限时返回明确错误码 | 通过 | 新流式接口/趋势/精确分析/兼容 `QueryRawAsync` 超限统一抛 `history_query_read_limit`；HTTP 处理器映射 422（既有 `HistoryDownsamplerTests.QueryRejectionUsesProblemDetailsAndRetryAfter` 8/8 通过组内）；超时 `history_query_timeout`→504；繁忙 `history_query_busy`→503+Retry-After |
| 4 | 同一查询不会占满所有数据库连接 | 通过 | 每流式查询独占 1 条 Npgsql 连接，2 活跃流式查询=2 条测试库会话；第 3 个被并发槽拒绝不新建连接，dispose 后会话清零；PostgreSQL 原始/聚合读取显式 `SequentialAccess` |
| 5 | 多个用户同时查询时有并发保护 | 通过 | `HistoryQueryMaxConcurrent`（默认 4，实测 1/2 槽）不排队、占满即 `history_query_busy`；后台作业另有 `HistoryJobWorkers`/CostControl History lane 单用户/单站点并发与每日配额（既有 `CostControlTests` 回归通过）；后台任务与前台查询共享 History 并发分区 |

## 5. 变更文件

- 新增：`src/Scada.Engine/History/HistoryQueryStreams.cs`、`tests/Scada.Engine.Tests/HistoryStreamingQueryTests.cs`、`tests/Scada.Engine.Tests/PostgresHistoryStreamingTests.cs`、本验收记录与 `docs/quality/evidence/2026-12-25-p1-6/`。
- 修改：`HistoryQueryService.cs`、`HistoryDownsampler.cs`、`PostgresHistoryBackend.cs`、`PostgresHistoryBackend.ArchiveRead.cs`、`SqliteHistoryBackend.cs`、`ReportService.cs`、`ReportBuilder.cs`、`CalcJobEngine.cs`、`CalculationReplayService.cs`、`HistoryEndpoints.cs`、`HistoryJobService.cs`、`docs/history-capacity.md`、`docs/history-backends.md`、`docs/postgresql-history-operations.md`、`docs/quality/landing-plan-2026-12-25.md`、`.github/workflows/ci.yml`。

## 6. 边界与后续

1. **兼容 `QueryRawAsync` 语义**：接口签名保持 `Task<IReadOnlyList<HistorySeries>>` 以兼容既有调用与测试；它现在有界（默认 200 万源点/30 秒）并走流式收集器，但返回类型本身仍会把**上限以内**的结果装入列表。需要读取超范围/超大结果时必须使用 `IAsyncEnumerable`（`IHistoryStreamReader.ReadAsync`、`HistoryQueryService.StreamSeriesAsync`、`HistoryQueryStreams.StreamRawAsync`）。
2. **内部趋势页原始导出**：外部 REST `/api/v1/exports` 与 `/api/history` 大范围阈值已走后台作业；平台内部趋势页的原始数据导出仍由浏览器按 ≤6h 分块调用 `exact=true` 精确 Raw（带 AbortSignal/取消），本轮未改为服务端后台导出。若需内部 UI 全后台导出，可在后续复用 `HistoryJobService` 增加内部导出规格与下载端点。
3. **SQLite 取消粒度**：SQLite 读取循环逐行检查取消并释放连接；PostgreSQL 使用 Npgsql CancelRequest 实测可立即取消阻塞查询。SQLite 单条底层语句驱动取消仍受其同步驱动约束（与既有 `docs/history-capacity.md` 说明一致）。
4. **HTTP 显式分辨率**：服务层 `QueryAsync/StreamSeriesAsync` 与 `HistoryJobService` 显式分辨率已由 Engine 测试与代码审查验证；本轮未新增浏览器/HTTP E2E 用例，端点解析由既有 `HistoryDownsamplerTests` 错误模型与编译覆盖。
5. **`/api/history/plan`** 仍为 SQLite 文件式只读计划接口（P1-5 已登记边界），不影响 `/api/history` 统一查询语义；未在 P1-6 改动。
