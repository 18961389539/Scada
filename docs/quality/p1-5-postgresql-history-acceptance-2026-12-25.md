# P1-5 PostgreSQL 历史后端生产级定位实施与验收记录（2026-12-25）

> 对应 `docs/quality/landing-plan-2026-12-25.md` B7-T5（方案 P1-5：PostgreSQL 后端需要明确生产级定位）。
> 结论只写实际执行并保留证据的结果。**定位：SQLite 仍是默认历史后端；PostgreSQL 为显式开启的可选实验后端**（`Experimental=true`），
> 已实现并实测的能力才在 `Capabilities` 中置 `true`；应用内复制保持 `false`（由 PostgreSQL 原生流复制承担，仅有只读探测）。

## 1. 任务与结果总览

| 工作项 | 状态 | 实现结果 |
|---|---|---|
| 表分区（HistoryValue/Agg5Min/AggHour 按月） | 完成 | UTC 月 `RANGE(Ts)` 父表；启动预建当月+下月，写入任意月份自动建分区；旧原型普通表同事务自动升级并保留数据/重建触发器 |
| 索引优化评估 | 完成 | 保留 `PK(TagId,Ts)`；新增 `IX_*_Ts_TagId (Ts,TagId)` 与 `HistoryValue (TagId,Ts DESC) INCLUDE(Value,Quality,Text,Simulated)`；10M 实库 EXPLAIN 见 §4.2 |
| 历史数据归档 / 归档状态 / 校验 / 恢复 | 完成 | UTC 月 ZIP（manifest + 三表压缩 `COPY BINARY`），逐表/整包 SHA-256，自检后移出在线月分区；状态 `Verified/Restored/Corrupt`；校验、在线/全新库恢复、解包、过期清理 |
| 冷数据压缩 / 校验和 | 完成 | 归档与备份载荷 ZIP 压缩并记录压缩率；每表载荷 SHA-256 + 整包 `.sha256` 侧车；篡改可检出 |
| 归档后统一 API 查询 | 完成 | 在线分区 + 归档只读流按 `(TagId,Ts)` 归并（在线优先），`ReadAsync/QueryRaw*/QueryAggregate*/LastBefore*` 与 `HistoryQueryService` 调用方无感 |
| PostgreSQL 主从方案 | 文档 + 只读探测完成；应用内复制保持 false | 新增原生流复制部署/切换方案与 `pg_is_in_recovery()/pg_stat_replication` 只读探测；不虚报 `SupportsReplication=true`；两节点流复制切换演练列为现场准入边界 |
| 备份任务 / 备份校验 / 恢复演练 / 最近成功时间 / 过期告警 | 完成 | `.pgbak` 逻辑备份（6 表压缩 `COPY BINARY` + manifest + `.sha256`）；创建即自检；校验可检出整包与载荷篡改；恢复到全新库逐表核对行数+SHA-256 一致；自动临时库恢复演练；`state.json` 记录最近成功/校验/演练；健康告警 missing/overdue/expired/verify_failed/drill_failed |
| 保留策略不删除未归档数据 | 完成 | 预演与清理共用计划：未归档/待聚合/归档后迟到数据进入 deferred 保留；仅对已校验归档覆盖的月分区 DROP；未归档聚合分区不删任何行 |
| 能力声明 / UI / 文档实验标记 | 完成 | `HistoryBackendCapabilities.Experimental`；`GET /api/maintenance/history/backend`；运维页「历史后端与备份状态」展示实验标签、能力矩阵、备份时间与告警；文档明确默认/实验定位与边界 |
| 1000 万条查询不加载全部数据 / 原始流式读取 | 完成 | Npgsql DataReader 流式 + 归档多路归并；10M 实库内存/延迟证据见 §4.1 |
| PostgreSQL 与 SQLite 查询语义一致 | 完成 | 同数据差分测试覆盖原始/聚合/流式/最后值/聚合源窗口，归档前后逐方法一致；修正 PG 聚合 Combine/Ts 对齐与 SQLite 跨月流式顺序/归档源合并 |

## 2. 代码审查证据（file:line）

| 位置 | 审查结论 |
|---|---|
| `src/Scada.Core/Interfaces/HistoryInterfaces.cs:25-42` | `HistoryBackendCapabilities` 新增 `Experimental` 尾部可选字段；能力声明与默认值保持向后兼容 |
| `src/Scada.Core/Models/HistoryBackendStatusModels.cs:1-85` | 能力矩阵/分区/复制探测/备份状态/后端总览 DTO（OpenAPI/UI 共用） |
| `src/Scada.Engine/History/PostgresHistoryBackend.cs:29-58` | 能力声明：Archive/BackupPacking/Compression/Partitioning=true，Replication=false，`Experimental=true`；构造时建归档/备份服务；写入自动建分区（`:87-170`、`:197-230`） |
| `src/Scada.Engine/History/PostgresHistorySchema.cs:60-166` | 月分区表/显式约束名/旧普通表升级 SQL/索引 DDL；`:168-303` 事务内 `pg_advisory_xact_lock` 建表升级、预建当月+下月、触发器；`:339-470` 分区创建/列举/删除/容量 |
| `src/Scada.Engine/History/PostgresHistoryBackend.ArchiveRead.cs:13-129` | DataReader 在线流；在线+归档 `HistoryStreamMerger` 归并；`LastBeforeAsync` LATERAL 每测点 LIMIT 1（`:106-116`）+ 归档回补；`:162-330` 聚合源窗口按自然月 Combine 并覆盖归档 |
| `src/Scada.Engine/History/HistoryStreamMerger.cs:1-55` | 多路有序流归并仅在内存保留各源一行头；重复键保留编号最小源（在线优先）；提前退出释放所有读取器 |
| `src/Scada.Engine/History/PostgresHistoryBackend.Operations.cs:34-203` | `BuildRetentionPlanAsync` 未归档/待聚合/归档后迟到数据 deferred；清理/预演共用计划；`:206-342` 归档成功才计删除、聚合分区只删归档覆盖数据；`:344-381` 分区树容量；`:383-388` `PackBackupAsync` |
| `src/Scada.Engine/History/PostgresHistoryArchive.cs:250-348` | 归档校验：整包 `.sha256` + manifest 边界 + 逐表载荷哈希/行数/字节/COPY 结构；`:350-541` 归档创建自检后 DROP 在线月分区、幂等/拒绝覆盖迟到数据；`:543-585` 过期清理；`:588-617` 归档只读流；`:619-783` 恢复到在线/指定库并逐表行数+SHA-256 回验；`:800-940` `IHistoryArchive` 适配与清理前快照 |
| `src/Scada.Engine/History/PostgresHistoryBackupService.cs:102-189` | `.pgbak` 创建：`REPEATABLE READ READ ONLY` 快照、6 表 `COPY BINARY` 压缩、manifest、`.sha256`、创建即自检、状态记录；`:191-302` 离线校验（整包/载荷哈希/行数/COPY 结构）；`:304-423` 恢复到全新库（拒绝非空、overwrite 显式）、事务导入、重建触发器、逐表行数+SHA-256 复核；`:425-492` 临时库恢复演练；`:494-569` 文件列表/状态/过期告警；`:543-569` 健康告警纯内存 |
| `src/Scada.Engine/History/PostgresHistoryBackend.Status.cs:1-213` | 复制只读探测；后端状态装配（实验定位、能力矩阵、分区/归档/备份/告警）；SQLite/PostgreSQL 共用 `HistoryBackendStatusFactory` |
| `src/Scada.Engine/History/PostgresHistoryHealth.cs:1-18` | `IHealthContributor` 接入备份过期/失败告警（非 PG 返回空） |
| `src/Scada.Engine/EngineServiceCollectionExtensions.History.cs:18-26,91` | `IHistoryArchive` 随 `History:Backend` 切换（PG 使用归档适配器）；注册 PG 健康贡献者 |
| `src/Scada.Engine/History/HistoryTierService.cs:47-79` | 分层视图对 PG 显示月分区表名称/口径，SQLite 文案保持 |
| `src/Scada.Engine/History/SqliteHistoryBackend.cs:70-128,463-520`、`SqliteHistoryBackend.ArchiveRead.cs:29-82` | 原始/聚合读取多路归并流式（在线优先），跨月/跨年/归档全局有序；`QueryRawAggregatesAsync` 改为在线+归档合并流按自然月 Combine，与 PG 语义一致 |
| `src/Scada.Engine/History/PostgresCopyBinary.cs:1-292` | COPY BINARY 流式解码/校验（表签名/字段长度/尾标记），归档/备份离线复核与查询共用 |
| `src/Scada.Engine/History/PostgresHistoryPackage.cs:1-240` | 压缩 ZIP 表载荷导出/导入、哈希流、原子写、按范围导出 SHA-256 |
| `src/Scada.Engine/Maintenance/BackupService.cs:398-412,449-470` | 整库备份纳入 `.pgbak+.sha256`（HistoryRoot 缺失时仍执行 PG `PackBackupAsync`）；`DrillAsync` 离线复核 `.pgbak` |
| `src/Scada.Server/Endpoints/MaintenanceEndpoints.cs:126-185` | 新端点：后端状态、PG 备份状态/创建/校验/恢复演练（权限沿用维护组 `GlobalSystem`，写操作审计与超时策略） |
| `web/src/api/ops.ts:171-197,254-257`、`web/src/views/OpsView.vue:133-168,520-557`、`web/src/i18n/locales/{zh-CN,en-US}.json` | UI 历史后端面板：实验标签/声明、能力矩阵标签、分区/归档摘要、最近成功备份/年龄/复制探测/最近演练/告警；PG 下可「立即备份历史库」「恢复演练」；中英文 i18n |
| `docs/history-backends.md`、`docs/postgresql-history-operations.md`、`docs/history-capacity.md`、`README.md`、`docs/quality/landing-plan-2026-12-25.md` | 文档明确默认 SQLite / PostgreSQL 实验定位、能力矩阵、运维手册、边界与不虚报纪律；更新 B7-T5 状态与 D5 |

## 3. 独立 probe 回放（实库测试）

测试基础设施：每个用例通过 `tests/Scada.Engine.Tests/PostgresHistoryTestSupport.cs` 创建独立数据库（`CREATE DATABASE`），结束 `DROP DATABASE ... WITH (FORCE)`，互不污染；本地 PostgreSQL 16.9 运行于 `127.0.0.1:55432`。CI `history-postgres-contract` 作业使用 `postgres:16` 服务容器并已把下列新用例加入筛选（`.github/workflows/ci.yml`）。

| 用例 | 断言与观测 |
|---|---|
| `PostgresHistoryProductionTests.SchemaCreatesMonthlyPartitionsIndexesAndUpgradesLegacyTables` | 三张父表 `relkind=p`；PK/`IX_*_Ts_TagId`/`IX_HistoryValue_TagId_TsDesc` 存在；当月+下月 6 分区预建；写 2025-03/04 自动建 `HistoryValue_p202503/p202504`、`Agg5Min_p202503`、`AggHour_p202503`；旧普通表（2026-02/04 数据）升级为分区并保留值/文本，新写入触发 `PendingAggregation`；`GetStatusAsync` 实验标签/能力矩阵/6 分区/复制只读探测=primary/备份缺失告警 |
| `PostgresHistoryProductionTests.ArchiveCompressesVerifiesRestoresAndStaysQueryableThroughUnifiedApi` | 归档 2026-11：`Ok/Created`、压缩率<1、包 SHA-256 与 `.sha256` 一致；状态 `Verified`；校验四标志全 true；三张月分区已移除，2026-12 在线保留；归档后 `QueryRawAsync/QueryAggregate5Min/QueryAggregateHour/QueryAggregatePoints/LastBeforeAsync/ReadAsync/HistoryQueryService.QueryRawExactAsync` 与归档前完全一致；幂等再次归档 `Created=false`；未结束月拒绝；字节篡改 → `Ok=false/ArchiveHashOk=false` 且状态 `Corrupt`，恢复原文件后 `Verified`；恢复在线库 3 表行数/校验和通过、默认拒绝覆盖重复恢复、`overwrite=true` 通过；恢复到全新数据库 3 表行数/校验和通过，统一 API 结果一致 |
| `PostgresHistoryProductionTests.RetentionNeverDeletesUnarchivedDataAndCleansArchivedPartitions` | 归档关闭：预演 `rawFilesToDelete=0`、过期原/聚合分区均在 deferred；清理删除 0 行 0 分区（在线原 7 行/Agg5 5 行/AggHour 2 行保持）。开启归档：预演 2 个过期原始月 6 行、Agg5 3 行、AggHour 1 行随归档移出，未归档 2026-11 Agg5 1 行在 deferred；清理 `RawFilesDeleted=2/RawSamplesDeleted=6/Agg5MinRowsDeleted=3/AggHourRowsDeleted=1/Failed=0/Freed>0/Archived 2 个 Ok`，两月三表分区均不存在，11 月聚合与 12 月数据保持；归档数据经统一 API 仍可查；归档后迟到写 2026-07 新行（分区行数与归档不等）→ 预演/清理均 deferred、0 删除、迟到行保留且与归档合并可查，再次归档该月被拒绝 |
| `PostgresHistoryProductionTests.RetentionDefersExpiredPartitionWithPendingAggregationWindows` | `AggregationEnabled=true` 过期 2026-10 有待聚合窗口：预演 `rawFilesToDelete=0`、分区在 deferred、pending≥1；清理 0 删除、未产生归档、2 行保留 |
| `PostgresHistoryProductionTests.BackupVerifiesRestoresToFreshDatabaseRunsDrillAndAlertsOnExpiry` | 备份含 6 表（HistoryValue 6 行/2 个月份、HistoryAppliedBatch 1 行）；`.sha256` 与整包一致；`Verify` 6 表 HashOk/CountOk；篡改整包（保留 sidecar）→ `FileHashOk=false`；替换 ZIP 内载荷并同步重算 sidecar → 文件哈希通过但 `ManifestOk=false`、HistoryValue `HashOk=false`；恢复到全新库 6 表 `RowCountOk && ChecksumOk`、查询结果与源一致、max Ts 一致；非全新库默认拒绝（含“全新数据库”）且 `overwrite=true` 可重建并通过；恢复演练 `Ok`、临时库 `scada_pg_drill_*` 已删除、状态更新；状态 `LastSuccessfulBackupAt=FixedNow/Verified`，+200h `overdue`，+40d `expired` 且健康告警 `pg_history_backup_expired` severity=critical；无状态服务报 `pg_history_backup_missing`；`PackBackupAsync` 返回 `.pgbak + .sha256` 且离线校验通过 |
| `PostgresVsSqliteSemanticsTests.PostgresAndSqliteReturnSameQuerySemanticsBeforeAndAfterArchive` | 同一批数据（质量覆盖、仿真隔离、文本、占位聚合行、幂等批次重放）写 SQLite 与 PG：原始序列、三种分辨率 `ReadAsync` 流、Agg5/Hours/AggregatePoints、流式聚合、`LastBeforeAsync`、`QueryRawAggregatesAsync`、`Query5MinAggregatesAsync`、`AggregateUpdatedTs` 全部相等；双方归档 2026-10 后再次全部相等；确认 PG 归档月原始/小时在线表为 0 行（由归档流补全） |
| `PostgresHistoryTenMillionTests.TenMillionRowsQueriesStayMemoryBoundedAndUseIndexesWithPartitionPruning` | 独立临时库播种 1000 万行（2 个月分区 × 500 万、1000 测点），结果见 §4 |
| CI 既有共享库用例串行化 | `[Collection("postgres-shared", DisableParallelization=true)]` 约束 `HistoryBackendContractTests` 与 `PostgresHistoryMigrationTests` 串行，避免共享 `scada_history` 的 TRUNCATE/DROP 并发死锁；迁移断点续传种子改用后端写入以自动建 2026-03 分区 |

## 4. 1000 万条实库证据（PostgreSQL 16.9，本地临时实例）

原始日志：[`docs/quality/evidence/2026-12-25-p1-5/03-regression/postgres-history-ten-million.log`](evidence/2026-12-25-p1-5/03-regression/postgres-history-ten-million.log)
（测试输出完整保留，含播种耗时、内存观测与全部 EXPLAIN ANALYZE 文本）。环境：Windows，`dotnet 10.0.10`，PostgreSQL 16.9（`127.0.0.1:55432`），2 个 UTC 月分区 `HistoryValue_p202611/p202612`，1000 测点 × 每测点 1 万行 = 10,000,000 行（全局按 500ms 间隔），`ANALYZE` 后执行。

### 4.1 查询内存与流式

| 操作 | 返回/结果 | 耗时 | 存活堆增量（GC 后） | 说明 |
|---|---|---:|---:|---|
| `QueryRawAsync([1], 60s 窗口)` | 119 点 | 79 ms | 238 KB | 窄窗口仅访问目标分区，不加载全量 |
| `QueryRawAsync(50 测点, 60s 窗口)` | 约 550 点 | 36 ms | 329 KB | 精确物化接口只返回有界窗口 |
| `ReadAsync(1000 测点, 整月, Raw)` 取前 2000 行即停 | 2000 行 | 6,227 ms | 0 KB | 客户端流式不下发全量；提前退出释放读取器（服务端排序 500 万行是耗时主因，内存证据在客户端） |
| `HistoryQueryService.QueryAsync(1000 测点, 15min)` | 1,800,000 源行 → 3,979 点，Downsampled=true | 1,381 ms | 944 KB | 流式抽稀；分配量 189 MB 为短期对象，非驻留 |
| `HistoryQueryService.QueryRawExactResultAsync(同上)` | 第 100001 行触发 `history_query_read_limit` | 1,153 ms | 5,099 KB | 超出精确分析上限立即拒绝，不读取剩余约 170 万行 |

播种 1000 万行耗时 36,998 ms（测试造数临时移除二级索引与触发器，完成后由 `EnsureSchema` 重建并 `ANALYZE`）。

### 4.2 EXPLAIN (ANALYZE, BUFFERS) 计划评估

1. **单测点 60s 窗口**（`TagId=1 AND Ts BETWEEN ... ORDER BY TagId,Ts`）：
   `Bitmap Index Scan on HistoryValue_p202612_TagId_Ts_Value_Quality_Text_Simulated_idx` → `Bitmap Heap Scan on HistoryValue_p202612`（119 行，Execution Time 0.429 ms）；计划只出现 `HistoryValue_p202612`，**`HistoryValue_p202611` 被分区裁剪**。
2. **50 测点 5s 窗口**（`TagId = ANY(1..50) AND Ts BETWEEN ... ORDER BY TagId,Ts`）：
   同一覆盖 DESC 索引 `Bitmap Index Scan`（550 行，0.925 ms），仅目标月分区。
3. **`LastBeforeAsync` LATERAL 单点回看**（4 测点取 `Ts<=t` 最后一行）：
   `Nested Loop → Function Scan on unnest t → Limit → Append → Index Scan Backward using HistoryValue_p202612_pkey`（4 loops，0.155 ms），`HistoryValue_p202611_pkey` 分支 `(never executed)`；对比旧 `DISTINCT ON` 计划需 `Bitmap Heap Scan` 4 万行 + `Sort`（95–112 ms）。结论：保留 `(TagId,Ts DESC) INCLUDE(...)` 覆盖索引服务范围位图扫描，同时单点回看由 `(TagId,Ts)` 主键反向扫描 + LATERAL LIMIT 1 达到更低成本。
4. **全测点 60s 时间窗聚合**（无 TagId 过滤）：
   `Parallel Bitmap Heap Scan on HistoryValue_p202612(Ts>=... AND Ts<...)` → `Bitmap Index Scan on HistoryValue_p202612_Ts_TagId_idx`（120,000 行）→ 3 进程 `Partial HashAggregate` → `Finalize GroupAggregate`（31.1 ms）；`HistoryValue_p202611` 不在计划中。

## 5. 验收标准逐条对照

| # | 验收标准 | 结论 | 证据 |
|---:|---|---|---|
| 1 | 1000 万条历史数据下查询不会加载全部数据到内存 | 通过 | §4.1：窄查询 238KB、180 万源行流式抽稀 944KB、超限 5MB 即拒绝 |
| 2 | 原始历史查询支持流式读取 | 通过 | `IHistoryStreamReader.ReadAsync` DataReader 逐行 + 归档多路归并；§4.1 取前 2000 行即停 0KB；SQLite 同步改为多路归并流 |
| 3 | 归档后仍可以按统一 API 查询 | 通过 | `ArchiveCompresses...`/`PostgresVsSqliteSemantics...` 归档前后逐 API 相等；归档只读流合并实现 |
| 4 | 备份文件可以恢复到全新数据库 | 通过 | `BackupVerifies...` 全新库恢复 `Ok=true`，6 表全部校验通过；恢复演练临时库成功并清理 |
| 5 | 恢复后数据条数和校验结果一致 | 通过 | 恢复后逐表 `RowCountOk && ChecksumOk`、`ExpectedSha256==ActualSha256`；归档恢复同样回验 |
| 6 | 分区表可以自动创建和清理 | 通过 | `SchemaCreates...` 写入自动建分区/旧表升级；`RetentionNever...` 清理后三表过期月分区消失、当前月保留 |
| 7 | 数据保留策略不会删除未归档数据 | 通过 | `RetentionNever...` 归档关闭/迟到数据/未归档聚合 deferred 0 删除；`RetentionDefers...` pending 窗口 deferred 0 删除 |
| 8 | PostgreSQL 和 SQLite 的查询语义一致 | 通过 | `PostgresVsSqliteSemanticsTests` 归档前后原始/聚合/流式/最后值/聚合源窗口全等；共用契约测试通过 |

能力声明核对：PostgreSQL `SupportsRaw/FiveMinuteAggregates/HourAggregates/RetentionPreview/Archive/BackupPacking/IdempotentBatchWrite/Compression/Partitioning/ConcurrentQueries=true`（均有实库测试覆盖）；`SupportsReplication=false`（应用内未实现，主从依赖外部 PostgreSQL 原生流复制，只读探测已验证）；`Experimental=true`。SQLite `Experimental=false`，`SupportsReplication=true`、`SupportsCompression=false`。

## 6. 回归与门禁证据

| 命令/检查 | 结果 |
|---|---|
| `dotnet build Scada.sln -c Release` | 0 错误（含本任务后续 `MaintenanceEndpoints.cs` 新端点） |
| `dotnet test tests/Scada.Engine.Tests ... --filter "PostgresHistoryProductionTests\|PostgresVsSqliteSemanticsTests\|HistoryBackendContractTests\|PostgresHistoryMigrationTests\|HistoryGovernanceTests\|HistoryReliabilityTests\|HistoryMultiResolutionTests\|HistoryAggregateStreamTests\|HistorySnapshotTests\|HistoryTrendReplayTests\|ArchivePolicyTests\|PeriodicArchivePolicyTests\|StringTagArchivePolicyTests"`（`SCADA_TEST_POSTGRES=...scada_p15_contract`） | **87/87 通过**，原始输出见 [`postgres-and-history-targeted.log`](evidence/2026-12-25-p1-5/03-regression/postgres-and-history-targeted.log) |
| `dotnet test ... --filter "FullyQualifiedName~PostgresHistoryTenMillionTests"` | **1/1 通过**（总时长 1.02 分钟），原始输出见 [`postgres-history-ten-million.log`](evidence/2026-12-25-p1-5/03-regression/postgres-history-ten-million.log) |
| `npm run i18n:check`（web） | 通过：`i18n ok: 8718 keys, 562 files` |
| `npx vue-tsc -b`（web，`NODE_OPTIONS=--max-old-space-size=4096`） | 退出码 0（含 OpsView 新面板、ops.ts 新类型与 contractDrift 登记） |
| `npm run api:types:update` + `npm run api:types:check` | 本任务完成时：58 个拆分契约文件按服务端 OpenAPI 重新生成（含本任务 5 个新端点及此前未入库的其余端点），检查通过 `58 个一致 / 495-905 / 334 个同名手写 DTO 已登记`；`contract-coverage.json` 基线刷新为 `operations=905, withResponse=495`；新增同名手写 DTO 8 个与既有 `GatewayKeyRotationInfo` 已登记 `contractDrift.ts`。之后同一工作树其他任务继续新增端点，需由其按流程再次更新契约（不属于 P1-5 修改） |
| 迁移清单/兼容矩阵/架构/工作流检查 | 本任务未改动迁移链、数据库模型快照与架构约束文件，不需要新增 EF 迁移 |

> 说明：工作期间检测到同一工作树存在其他任务进行中的并发源码改动（非本任务文件），它们一度造成 Server 临时编译失败，最终 `dotnet build Scada.sln -c Release` 已恢复 0 错误；本记录只对本任务文件与上述可重跑测试负责。

## 7. 边界与后续

1. **仍不宣告生产准入**：PostgreSQL 保持 `History:Backend=postgresql` 显式实验开关与 `Experimental=true`；SQLite 仍为默认。升级为默认生产可选前需：固定测试机 72h/168h 长稳与容量标定、真实 PostgreSQL 主从流复制与切换演练、现场 SQLite→PostgreSQL 迁移/回切演练、备份恢复到全新实例的操作演练记录。
2. **复制诚实边界**：应用内复制协议不支持（`SupportsReplication=false`）；只读探测仅验证了单实例主库返回 `role=primary, connectedStandbys=0`。两节点流复制部署与 `pg_ctl promote` 切换为外部 DBA 方案，未在自动化中执行。
3. **CLI 边界**：恢复到任意全新数据库通过 `PostgresHistoryBackupService.RestoreAsync(file, targetConnectionString, overwrite:false)` 与维护 API 的恢复演练（临时库）覆盖；尚未提供独立命令行灾备恢复工具，现场灾备恢复需由宿主程序调用该服务或按手册由 DBA 操作。
4. **`/api/history/plan` 边界**：该只读计划接口仍由 SQLite 文件式 `IHistoryQueryPlanner` 生成，PostgreSQL 下的分区/归档状态请查 `/api/maintenance/history/backend`；统一查询接口 `/api/history` 已按后端无关方式工作。
5. **归档后迟到数据**：当前策略是保留在线迟到分区并在清理中 deferred、再次归档同月拒绝覆盖；若现场频繁出现归档月迟到回补，需要后续评估“归档修订/合并”流程。
6. **UI 验证范围**：`vue-tsc`、`i18n:check`、API 契约生成已通过；未在本任务执行浏览器端 E2E 截图（其他任务负责前端 E2E 门禁）。

## 8. 后续状态（2026-12-26 生产可选准入闭环）

本记录的历史结论（仍为实验后端、不宣告生产准入）在 2026-12-25 成立。2026-12-26 增设 `PostgresProductionReadiness` 六项证据门禁与
`Scada.HistoryBenchmark soak/dual-write/capacity/readiness/record-drill`、`Scada.HistoryMigrate preflight`/证据输出，并在运维手册补齐
72h 长稳、主从切换、PITR、迁移/回切、双写对比与生产容量推荐表；运行时按证据自动在 `experimental` 与 `production-optional` 间切换。
仓库仍不携带现场证据，当前基线保持 `experimental`；后续现场执行与验收要求见
[postgresql-production-admission-acceptance-2026-12-26.md](postgresql-production-admission-acceptance-2026-12-26.md)。
