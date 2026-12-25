# PostgreSQL 历史后端运维手册（实验能力，2026-12-25）

> 适用版本：完成 P1-5 生产化实现后的 `PostgresHistoryBackend`。默认历史后端仍是 SQLite；本文所有步骤仅适用于显式设置
> `History:Backend=postgresql` 的环境。PostgreSQL 后端在 UI 与能力声明中标注「实验能力」，未完成固定机长稳与现场切换演练前不得作为默认生产后端。

## 1. 启用与连接

```bash
History__Backend=postgresql
SCADA_SECRET_HISTORY_POSTGRES_CONNECTION_STRING="Host=...;Database=...;Username=...;Password=..."
```

或配置 `History:PostgresConnectionString`（建议经 Secret Provider 注入，密钥文件名 `secrets/history-postgres-connection-string`）。
数据库账号需拥有 `public` schema 建表/建分区/建索引权限；恢复演练还需 `CREATEDB` 权限（默认用同连接串连接到 `postgres` 维护库创建临时库）。

相关配置沿用 `Scada` 节：`HistoryRetentionMonths`、`Agg5MinRetentionDays`、`AggHourRetentionDays`、`HistoryArchiveEnabled`、`HistoryArchiveAfterDays`、
`HistoryArchiveRetentionMonths`、`HistoryArchiveRoot`、`FullBackupIntervalHours`、`BackupRetentionDays`、`BackupRoot`、`HistoryCleanupBackupKeep`。

## 2. 表分区与索引

| 对象 | 结构 | 用途 |
|---|---|---|
| `HistoryValue` | `RANGE ("Ts")` 月分区父表，子分区 `HistoryValue_pYYYYMM` | 原始采样 |
| `Agg5Min` / `AggHour` | 同上，子分区 `Agg5Min_pYYYYMM` / `AggHour_pYYYYMM` | 聚合 |
| `PK_HistoryValue`（`TagId,Ts`） | 父表主键，分区继承 | 单测点范围扫描/升序读取 |
| `IX_HistoryValue_Ts_TagId`（`Ts,TagId`） | 父表索引 | 跨测点时间窗扫描、区间聚合 |
| `IX_HistoryValue_TagId_TsDesc`（`TagId,Ts DESC` INCLUDE 值/质量/文本/仿真） | 父表覆盖索引 | 单测点/多测点时间窗位图扫描、`LastBefore` 候选索引 |
| `IX_Agg5Min_Ts_TagId` / `IX_AggHour_Ts_TagId` | 聚合表时间索引 | 跨测点聚合时间窗 |
| `HistoryAppliedBatch` / `PendingAggregation` / `AggregateState` | 普通元数据表 | 幂等批次账本、聚合待办、聚合更新时间 |

生命周期：

- 启动 `EnsureSchema`：同一事务内（`pg_advisory_xact_lock` 串行化）创建/升级父表、索引、函数与触发器，并预建**当月 + 下月**分区（按注入时钟，默认 UTC）。
- 写入自动建分区：`WriteRaw*` / `WriteAggregate*` 按本批 `Ts` 涉及的自然月执行 `CREATE TABLE IF NOT EXISTS ... PARTITION OF ... FOR VALUES FROM (<月首毫秒>) TO (<下月首毫秒>)`。
- 旧原型普通表升级：`relkind='r'` 时在同一事务自动改名为 `<表>__legacy` → 新建分区父表/索引 → 按旧表 `min(Ts)..max(Ts)` 建月分区 → 导入 → 删除旧表。升级保留既有数据并重建触发器。
- 清理按分区 `DROP TABLE`，不做大表 `DELETE` 回收。

运维查询：

```sql
-- 查看分区与边界
SELECT c.relname, pg_get_expr(c.relpartbound, c.oid), pg_total_relation_size(c.oid)
FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid
WHERE i.inhparent = to_regclass('"HistoryValue"') ORDER BY 1;
-- 查看索引（父表与子分区同名派生）
SELECT tablename, indexname, indexdef FROM pg_indexes WHERE tablename LIKE 'HistoryValue%' ORDER BY 1,2;
```

索引评估结论（1000 万行/2 个月分区/PostgreSQL 16.9，详见验收记录的 EXPLAIN 输出）：

- `PK(TagId,Ts)` 与覆盖 DESC 索引均可服务按测点+时间窗查询；PostgreSQL 16 规划器在窄窗口上选择覆盖 DESC 索引位图扫描：单测点 60s 窗口命中 119 行/0.429ms、50 测点 5s 窗口命中 550 行/0.925ms，计划中仅出现目标月分区 `HistoryValue_p202612`，不扫描 `HistoryValue_p202611`；
- `(Ts,TagId)` 用于不带测点过滤的全测点时间窗聚合：6 万毫秒窗口 12 万行经 `Bitmap Index Scan on HistoryValue_p202612_Ts_TagId_idx` + 并行 `HashAggregate`，约 31ms；
- `(TagId,Ts DESC)` 覆盖索引与主键反向扫描的评估：`LastBeforeAsync` 原 `DISTINCT ON` 写法会扫描 4 万行并排序（约 95–112ms）；改为 `unnest(tags) CROSS JOIN LATERAL (SELECT ... WHERE TagId = t.TagId AND Ts <= @ts ORDER BY TagId,Ts DESC LIMIT 1)` 后，规划器选择 `Limit → Append → Index Scan Backward using HistoryValue_p202612_pkey`，旧月分区 `never executed`，4 个测点共 0.155ms。因此在保留 `(TagId,Ts DESC) INCLUDE(...)` 覆盖索引服务范围位图扫描的同时，单点回看不再依赖全分区排序。

## 3. 归档、校验、恢复与统一查询

归档对象：**已结束的 UTC 月**（当月/未来月拒绝）。一个归档包包含该月 `HistoryValue`、`Agg5Min`、`AggHour` 三张表（包含空表结构，便于独立重建）。

- 包路径：`{HistoryArchiveRoot 或 HistoryRoot/_archive}/postgresql-packages/pg-history-YYYYMM.pgar.zip`
- 侧车校验和：同名 `.sha256`（整包 SHA-256）
- 包内：`manifest.json`（格式版本、归档 ID、年/月、`[FromTs,ToTs)`、逐表 `{table,entry,rowCount,payloadBytes,sha256}`、总行数、原始去重测点数、创建时间）+ `tables/HistoryValue.copy|Agg5Min.copy|AggHour.copy`（ZIP 压缩的 PostgreSQL `COPY BINARY` 字节流）
- 状态文件：`postgresql-packages/status.json`，状态 `Archived`（仅存在文件）/`Verified`（校验通过）/`Restored`（已恢复）/`Corrupt`（校验失败）；`ListStatusesAsync` 同步侧车哈希并识别被替换文件。

创建流程（`PostgresHistoryArchive.ArchiveMonthAsync(year, month, actor)`）：
1. `REPEATABLE READ READ ONLY` 事务内统计行数并流式导出三表（`COPY (SELECT ... ORDER BY TagId,Ts) TO STDOUT (FORMAT BINARY)`，边压缩进 ZIP 边计算未压缩载荷 SHA-256）；
2. 写 manifest，落盘整包与 `.sha256`，立即离线自检（整包哈希、逐表载荷哈希/行数/COPY BINARY 结构/尾部 -1），失败删除包并登记 `Corrupt`；
3. 自检通过后登记 `Verified`，并在事务内 `DROP` 对应三个在线月分区（归档后在线表不再保留该月行）；
4. 幂等：同月归档已存在且校验通过、在线无同月数据时返回 `Ok=true, Created=false`；若在线分区仍有该月数据（迟到写入/已恢复），保持原归档不覆盖并返回失败提示。

HTTP（维护接口，需 `GlobalSystem` 权限，均写操作审计）：

| 方法/路径 | 说明 |
|---|---|
| `GET /api/maintenance/history/archives` | 归档目录（`IHistoryArchive.ListAsync`，PostgreSQL 下为 PG 归档条目） |
| `POST /api/maintenance/history/archives` `{year,month}` | 按月归档；不传年月则自动归档到期月 |
| `POST /api/maintenance/history/archives/{archiveId}/verify` | 校验整包/载荷/行数并更新状态 |
| `POST /api/maintenance/history/archives/{archiveId}/restore` | `targetDirectory` 为空：恢复到在线库（默认拒绝覆盖同月在线数据，`overwrite=true` 才覆盖）；指定目录：解出 `manifest.json` 与压缩载荷文件 |
| `POST /api/maintenance/history/archives/prune` | 按 `HistoryArchiveRetentionMonths` 清理过期归档（0=永久） |
| `GET /api/maintenance/history/backend` | 能力矩阵/分区/归档/备份状态总览（UI 使用） |

归档后统一查询：`PostgresHistoryBackend.ReadAsync/QueryRawAsync/QueryAggregate*/ReadAggregatePointsAsync/LastBeforeAsync/QueryRawAggregatesAsync/Query5MinAggregatesAsync` 以及 `HistoryQueryService`（`/api/history`、后台任务、报表）自动在在线分区与归档只读流之间做 `(TagId,Ts)` 多路归并，重复键在线优先；归档流按需解压扫描并做标签/时间过滤，内存只保留各源一行头。原始流式读取（`IHistoryStreamReader.ReadAsync`）始终成立。

恢复复核：`RestoreToDatabaseAsync(archiveId, targetConnectionString, overwrite)` 恢复后用同一范围/排序导出载荷并对比 manifest 的逐表 SHA-256 与行数，任一不一致返回 `Ok=false` 与问题列表；恢复成功更新状态为 `Restored`。

## 4. 备份、校验、恢复全新库、恢复演练与过期告警

备份文件：`{BackupRoot}/postgresql-history/pg-history-YYYYMMDD-HHmmss-fff-xxxxxx.pgbak` + 同名 `.sha256`，状态 `state.json` 同目录。

- 内容：ZIP（`manifest.json` + `tables/<Table>.copy` 六张表压缩 `COPY BINARY` 载荷）。六表：`HistoryValue`、`Agg5Min`、`AggHour`、`HistoryAppliedBatch`、`PendingAggregation`、`AggregateState`；每表清单记录行数、未压缩载荷字节、载荷 SHA-256、分区表涉及的月份列表。
- 一致性：源库单一 `REPEATABLE READ READ ONLY` 事务快照导出全部表；导出按主键排序保证校验和可复现。
- 自检：创建完成写 `.sha256` 后立即执行与独立校验相同的离线复核；失败不更新“最近成功备份”并记录 `LastBackupVerifyOk=false`。

接口：

| 方法/路径 | 说明 |
|---|---|
| `GET /api/maintenance/history/backups` | 备份状态：最近成功备份时间、文件名/大小/SHA-256、最近校验/演练时间与结果、备份年龄、超期/过期标记、文件列表与告警（非 PostgreSQL 返回 400） |
| `POST /api/maintenance/history/backups` | 立即创建一次自检通过的逻辑备份（写审计） |
| `POST /api/maintenance/history/backups/{fileName}/verify` | 离线复核整包 SHA-256、manifest、六表载荷哈希/行数/COPY BINARY 结构；可发现整包篡改（文件哈希不符）与载荷篡改（文件哈希被同步更新时载荷/行数不符） |
| `POST /api/maintenance/history/backups/{fileName}/restore-drill` | 恢复演练：自动 `CREATE DATABASE scada_pg_drill_*` → `RestoreAsync` 恢复并逐表核对行数/载荷 SHA-256 → 删除临时库（`WITH (FORCE)`）；结果写审计并更新状态 |

恢复到全新数据库（灾备切库/独立验证）：

```csharp
// 目标库必须存在且为空（无历史表数据）；非空默认拒绝 "目标数据库不是全新数据库"。
// overwrite=true 会 DROP 目标库 6 张历史表后重建，仅限维护窗口显式使用。
var service = new PostgresHistoryBackupService(sourceConnectionString, settings);
var result = await service.RestoreAsync(backupFilePath, freshTargetConnectionString, overwrite: false);
// result.Ok 且 result.Tables 每张表 RowCountOk && ChecksumOk，ExpectedSha256 == ActualSha256
```

恢复实现：事务内校验目标为空/为空表 → `EnsureSchema` 分区父表/索引（不建触发器）→ 按 manifest `Months` 预建分区 → `COPY ... FROM STDIN (FORMAT BINARY)` 导入六表 → 重建触发器 → 提交 → 逐表 `count(*)` 与整表规范化载荷 `COPY BINARY` SHA-256 复核；失败整体回滚并返回问题列表。恢复后可直接用原连接方式启动后端并按统一 API 查询。

纳入整库备份：`PostgresHistoryBackend.PackBackupAsync(staging)` 调用 `Backups.CreateBackupAsync(staging, "history-pg", updateState=true)` 并返回 `.pgbak` 与 `.sha256` 两个文件；`BackupService.CreateAsync` 记录进完整备份清单；`BackupService.DrillAsync` 解包后对每个 `.pgbak` 调 `PostgresHistoryBackupService.VerifyFileAsync` 离线复核（含侧车整包哈希、载荷哈希/行数），通过才增加 `HistoryFiles`/演练成功。

新鲜度与过期告警（`PostgresHistoryBackupService.Warnings` 进入 `IHealthContributor` → `/health`、`/metrics`；状态页同步展示）：

| 告警 Code | 触发条件 | 严重度 |
|---|---|---|
| `pg_history_backup_missing` | `state.json` 尚无成功备份记录 | warning |
| `pg_history_backup_overdue` | 最近成功备份距今 > `FullBackupIntervalHours` | warning |
| `pg_history_backup_expired` | 最近成功备份距今 > `BackupRetentionDays` | critical |
| `pg_history_backup_verify_failed` | 最近一次备份校验失败 | critical |
| `pg_history_restore_drill_failed` | 最近一次恢复演练失败 | critical |

## 5. PostgreSQL 主从方案（外部运维，应用内复制=false）

应用内 `SupportsReplication=false`，PostgreSQL 后端拒绝 SQLite 文件复制协议（`ReadReplica/ApplyReplica` 返回 409 说明）。主从由 PostgreSQL 原生流复制承担，应用只读探测：

- 探测字段（`GET /api/maintenance/history/backend` → `replication`）：`isInRecovery`（`pg_is_in_recovery()`）、`role`（primary/standby/unknown）、`connectedStandbys`（`pg_stat_replication` 行数）、`syncState`（`sync_state` 聚合）、`replicationLagBytes`（主库 `pg_wal_lsn_diff(pg_current_wal_lsn(), replay_lsn)` 最大值；备库收发 LSN 差值）。
- 推荐拓扑：1 主 + ≥1 热备（`hot_standby=on`），需要 RPO=0 的关键现场使用 `synchronous_commit=remote_apply` 或 `on`；`max_wal_senders`、复制槽与 `wal_keep_size` 按写入量留足。

主库一次性配置（示例）：

1. `postgresql.conf`：`wal_level=replica`、`max_wal_senders=10`、`max_replication_slots=10`、`wal_keep_size=1GB`（或启用物理复制槽）、`hot_standby=on`（备库）。
2. 复制角色：`CREATE ROLE replicator WITH REPLICATION LOGIN PASSWORD '...';`
3. `pg_hba.conf`：`host replication replicator <备库IP>/32 scram-sha-256`，reload。
4. 备库初始化：停掉空备库 → `pg_basebackup -h <主库> -p 5432 -U replicator -D <数据目录> -Fp -Xs -P -R`（`-R` 自动写 `standby.signal` 与 `primary_conninfo`）→ 启动备库。
5. 校验：主库 `SELECT client_addr, state, sync_state, sent_lsn, replay_lsn FROM pg_stat_replication;`；备库 `SELECT pg_is_in_recovery();` 为 true、`pg_last_wal_replay_lsn()` 追平。
6. 切换：计划内 `pg_ctl switchover`/停主提升备库（`SELECT pg_promote();` 或 `pg_ctl promote`），随后按 `pg_basebackup -R` 重建旧主为新备；应用连接串/HA 层切到新主。应用内 HA 文件复制不适用于 PostgreSQL 历史库。
7. 备份：主从不等价于备份；仍需本节第 4 项的逻辑备份/恢复演练（建议备库或独立备份节点执行备份，避免影响主库）。

限制：当前自动化只在单实例 PostgreSQL 16.9 上验证只读探测（返回 `role=primary, connectedStandbys=0`）；真实两节点流复制与切换演练属于现场准入项，未完成前不得宣称应用已具备 PostgreSQL 高可用。

## 6. 保留策略与数据保留门禁

`PreviewRetentionAsync` 与 `CleanupRetentionWithReportAsync` 使用同一 `BuildRetentionPlanAsync`：

- 原始表：`part.ToTs <= 月初截止点` 的月分区为过期候选。若 `AggregationEnabled` 且该月仍有 `PendingAggregation(WindowMs=300000)` 窗口 → `deferred` 并计数 `RawDeferredPendingWindows`；若 `HistoryArchiveEnabled=false` → `deferred`；若归档已存在但同月在线分区行数与归档清单不一致（归档后迟到数据）或状态非 `Restored` → `deferred`。
- 开启归档时，清理对候选月调用 `ArchiveMonthAsync(...,"retention")`：归档+自检+移出三张月分区成功才计 `RawFilesDeleted/RawSamplesDeleted` 并清理对应聚合计数；失败进 `FailedFiles`、保留在线数据、`ScanComplete=false`。
- 聚合表：仅当该月归档状态 `Verified/Restored` 且在线分区行数与归档清单该表行数一致时，整分区过期才 `DROP`；部分过期（如 30 天截止落在归档月内）才在分区内 `DELETE WHERE Ts < cutoff`。未归档（或归档后行数变化）的聚合分区 `RowsToDelete` 计 0 并进入 `RawFilesDeferred` 列表（命名与原始 deferred 合并展示）。
- `HistoryArchiveEnabled=true` 时，原始月归档同时把该月 `Agg5Min`/`AggHour` 移入归档包（即使小时聚合 `AggHourRetentionDays=0` 永久保留，也仅迁移到归档、不清理归档包，统一 API 仍可查）；`HistoryArchiveRetentionMonths` 控制归档包本身保留期。
- 预演返回 `rawFiles`（将归档并移出/删除的分区名）、`rawFilesToArchive`、`rawDeferredFiles`（含 pending、未归档原始分区、未归档聚合分区）、`agg5MinRowsToDelete`、`aggHourRowsToDelete`、`aggregateFilesScanned`、`scanComplete`；维护中心手动清理仍要求先预演且令牌有效/计划未变。

## 7. 容量、性能与查询保护

- 查询路径（`HistoryQueryService`）：未指定分辨率时 `RawLimit=6h`、`FiveMinuteLimit=7d` 自动选择；P1-6 起 `/api/history?resolution=Raw|FiveMinute|Hour` 可显式指定聚合级别（`5m/1h` 别名亦可，后台作业规格保留显式值）。单次最多 50 测点/366 天/20000 返回点；`HistoryQueryMaxReadPoints`（默认 2,000,000）限制趋势/流式源行数，`HistoryAnalysisMaxPoints`（默认 200,000）限制精确分析源行数；超过返回 422 `history_query_read_limit`，超时 504 `history_query_timeout`，繁忙 503 `history_query_busy`。
- 底层 `ReadAsync`/`ReadAggregatePointsAsync` 为流式枚举（`IAsyncEnumerable`，Npgsql `ExecuteReaderAsync(SingleResult | SequentialAccess)` + 逐行 `ReadAsync`，不缓存整段结果）；`HistoryQueryService.StreamSeriesAsync` 是默认流式查询接口：按 `(TagId,Ts)` 边读边按标签分组并做像素宽度/点数预算抽稀，首个测点序列在读到下一个测点首行时即产出，内存只保留当前测点桶数组。取消令牌触发 Npgsql CancelRequest，阻塞中的 PostgreSQL 查询会立即取消并释放会话（实库锁等待探针 <2s 内清除）。
- 兼容物化接口 `QueryRawAsync`（SQLite/PostgreSQL 共用）内部仍走流式收集器，并受 `HistoryQueryMaxReadPoints` 与 `HistoryQueryTimeoutSeconds` 保护：超过上限在读取第 `limit+1` 行即抛 `history_query_read_limit`，超时抛 `history_query_timeout`；上层报表/计算/重放已优先使用 `HistoryQueryStreams.StreamRawAsync` 流式路径。报表最近小时补算、脚本历史上下文（仅保留最近 60 点/测点）不再构造整段原始序列。
- 并发与连接：`HistoryQueryMaxConcurrent`（默认 4）个槽位不排队，占满立即 `history_query_busy`（503 + `Retry-After: 5`）；每个流式查询只占 1 条数据库连接（实库验证 2 个活跃流式查询=2 条会话，第 3 个请求被拒绝且不新建连接），释放枚举器/取消后连接立即关闭。外部 REST `/api/v1/exports` 与 `/api/history` 大范围查询使用 `HistoryJobService` 后台任务（202 轮询、取消、结果行数/字节上限）。
- 1000 万行（2 个月分区、1000 测点）实库结果：单测点 60s 窗口 79ms/存活堆增量 238KB；50 测点 60s 窗口 36ms/329KB；流式读前 2000 行即停 6.2s/0KB（服务端按 TagId,Ts 排序后逐行回传，客户端不缓存后续行）；`HistoryQueryService.QueryAsync` 读取 180 万源行流式抽稀为 3979 点约 1.4s/存活堆增量 944KB（分配量 189MB 为短期对象，不是常驻）；超过 10 万行精确分析上限在读取第 100001 行时拒绝（约 1.15s/约 5MB）。
- 磁盘占用：`MeasureUsage` 用 `pg_partition_tree` 汇总父表下全部叶子分区 `pg_total_relation_size` 与分区数，归档占用来自 `MeasureArchive`。

## 8. 故障与排障

| 现象 | 处理 |
|---|---|
| 启动报 `History:Backend=postgresql 时必须配置 ...` | 通过环境变量/Secret Provider 注入 `SCADA_SECRET_HISTORY_POSTGRES_CONNECTION_STRING` 或 `History:PostgresConnectionString` |
| 写入报 `no partition of relation ... found for row` | 正常写入会自动建分区；批量直插 SQL 绕过后端时需先按月份 `CREATE TABLE ... PARTITION OF` |
| 归档返回 `已存在...在线分区仍有 N 行` | 该月归档后出现迟到写入/手动恢复：先核验归档与新数据，人工评估后保留或另案处理；系统不会覆盖已校验归档 |
| 清理 `rawFilesToDelete=0` 且 deferred 含分区 | 未开启归档、有待聚合窗口、或归档后迟到数据；处理 pending/开启归档后重算预演 |
| 备份告警 `pg_history_backup_overdue/expired` | 在运维页面「立即备份历史库」或等待整库备份流水线；确认 `state.json` 与备份目录可写 |
| 恢复演练失败 | 查看 `LastRestoreDrillError`/审计：常见为账号无 `CREATEDB`、目标与源连接同名库、临时库被占用（使用 `WITH (FORCE)` 清理） |
| 归档/备份校验失败 | 不要手工改 `status.json`/`.sha256` 掩盖；保留损坏文件取证，使用另一份已验证备份或归档恢复 |
| `GET /api/history/plan` 仍显示文件式计划 | 该只读计划接口当前按 SQLite 分片文件生成；PostgreSQL 统一查询走 `/api/history` 与 `HistoryQueryService`，`/api/maintenance/history/backend` 显示 PG 分区/归档状态 |
