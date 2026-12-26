# PostgreSQL 历史后端运维与生产可选准入手册（默认 SQLite，2026-12-26）

> 适用版本：完成 P1-5 生产化实现与生产可选准入门禁后的 `PostgresHistoryBackend`。默认历史后端仍是 SQLite；
> 本文所有步骤只适用于显式设置 `History:Backend=postgresql` 的环境。
>
> **定位不再写死为“实验能力”，而由证据门禁决定**：PostgreSQL 保留显式开关，运行时状态
> `GET /api/maintenance/history/backend` 的 `experimental / supportLevel / displayName / notice / warnings`
> 由 6 项现场/固定机准入证据计算（见 §0）。证据未齐全、已过期或与当前服务器主版本不一致时，保持
> `Experimental=true / supportLevel=experimental`（UI 标签「实验能力」）；6 项全部通过且绑定当前主版本时自动切换为
> `Experimental=false / supportLevel=production-optional`（`PostgreSQL（生产可选后端）`）。即使进入生产可选，**SQLite 仍是默认后端**，
> PostgreSQL 仍需显式开启；任何一项证据缺失或过期都会自动回退为实验后端（fail closed）。
>
> **本仓库基线（2026-12-26）**：门禁、工具与文档已落地并通过离线/逻辑测试；仓库不携带、也不会伪造现场证据，
> 因此当前检出的默认状态仍是实验后端。按 §5～§9 在目标环境真实执行并写入证据目录后，无需改代码即可升级为生产可选。

## 0. 生产可选准入：PostgreSQL 何时从“实验能力”进入“生产可选”

### 0.1 支持级别

| supportLevel | 显示名 | 触发条件 | 含义 |
|---|---|---|---|
| `default` | SQLite（默认历史后端） | 未配置 `History:Backend=postgresql` | 默认路径，始终可用 |
| `experimental` | PostgreSQL（可选实验后端） | 6 项证据未全部 `pass`（缺失/失败/过期/主版本不符/无法解析） | 可显式试验；状态接口与 UI 展示 `pg_production_admission_pending` 警告与 `生产可选准入 N/6` |
| `production-optional` | PostgreSQL（生产可选后端） | 6 项证据在有效期内且与**当前连接的 PostgreSQL 主版本**一致，全部阈值通过 | 可作为生产可选后端交付（仍需显式 `History:Backend=postgresql`）；证据过期/缺失/主版本升级自动回退 `experimental` |

规则实现在 `src/Scada.Engine/History/PostgresProductionReadiness.cs`（纯函数，可由 CLI `Scada.HistoryBenchmark readiness` 离线复核），
后端能力声明 `PostgresHistoryBackend.Capabilities.Experimental` 与状态接口由同一评估结果驱动。升级 PostgreSQL 主版本（如 16→17）等于全部证据失配，
必须在新主版本重新完成全部 6 项演练；不同主版本不共用证据。

### 0.2 六项门禁与证据文件

证据目录默认 `{BackupRoot}/postgresql-readiness/`（`BackupRoot` 默认 `data/backups`，即 `data/backups/postgresql-readiness/`）。
每个文件都是 `PostgresAdmissionEvidence` JSON（`schemaVersion=1`，含 `gate/providerId/serverMajor/serverVersion/ok/startedAt/finishedAt/metrics/facts/problems`），
由工具原子写入；`Scada.HistoryBenchmark readiness --evidence-dir <目录>` 与 `GET /api/maintenance/history/backend` 使用同一套阈值复核。

| 门禁 Key | 证据文件 | 必须满足（`ok=true` 且阈值全部达到） | 有效期 | 生成方式 |
|---|---|---|---|---|
| `field-soak-72h` | `soak-72h.json` | 真实墙钟 ≥72h；`plannedHours≥72`、`completedHours≥72`、`cycles>0`、`samplesWritten>0`、`samplesVerified≥samplesWritten`、`errorCount=0`、`missingOrDuplicate=0`、`queryFailures=0`、`p95WriteMs>0`、`facts.backend=postgresql`、`facts.completed=true` | 180 天 | §5 `Scada.HistoryBenchmark soak --duration-hours 72 --evidence-dir ...` |
| `replication-failover` | `replication-failover.json` | `dataLossRows=0`、`duplicateRows=0`、`0≤rpoSeconds≤60`、`0≤failoverSeconds≤300`、`0≤replicationLagBytesAtEnd≤104857600`；`promotedNodeWritable=true`、`oldPrimaryRejoined=true`、`splitBrainObserved=false` | 180 天 | §8 主从/故障切换演练后 `Scada.HistoryBenchmark record-drill --gate replication-failover ...` |
| `pitr-restore` | `pitr-restore.json` | `restoredRows>0`、`hashMismatch=0`、`0≤rpoSeconds≤60`、`0≤rtoSeconds≤3600`；`recoveryTargetReached=true`、`walArchiveUsed=true`、`restoreVerified=true` | 180 天 | §9 PITR 演练后 `Scada.HistoryBenchmark record-drill --gate pitr-restore ...` |
| `sqlite-migration` | `sqlite-migration.json` | `sourceRows>0`、`targetRows=sourceRows`、`mismatchCount=0`、`durationSeconds>0`；`facts.status=Completed`、`facts.verified=true`、`facts.backend=postgresql` | 180 天 | §6 `Scada.HistoryMigrate migrate/verify ... --evidence-dir ...` |
| `dual-write-parity` | `dual-write-parity.json` | `datasetsCompared≥1`、`checks>0`、`mismatchCount=0`、`rowsCompared>0`；`facts.sqliteVersion/postgresVersion` 非空 | 180 天 | §7 `Scada.HistoryBenchmark dual-write --evidence-dir ...` |
| `capacity-calibration` | `capacity-calibration.json` | `bytesPerRawRow∈(0,100000]`、`bytesPerAgg5MinRow∈(0,100000]`、`rowsPerSecond>0`、`p95QueryMs>0`；`facts.backend=postgresql`、`facts.machine/serverVersion` 非空 | 365 天 | §10 `Scada.HistoryBenchmark benchmark --backend postgresql --evidence-dir ...`（固定机多次采样） |

证据校验的失败状态：`missing`（文件不存在）、`invalid`（JSON/字段/门禁名/版本/时钟非法）、`failed`（`ok=false` 或未达阈值）、
`expired`（超过有效期）、`server-mismatch`（绑定主版本与当前服务器不符）、`unknown-server`（未探测到服务器主版本）。只有 `pass` 计入通过数。
证据被删除、替换为失败/过期或目标库切到另一主版本后，下一次状态查询即回到 `experimental` 并重新出现 `pg_production_admission_pending` 警告。

### 0.3 查看与复核准入状态

```powershell
# 离线/在线复核证据目录（设置 SCADA_HISTORY_BENCH_POSTGRES 时自动探测服务器主版本并绑定）
$env:SCADA_HISTORY_BENCH_POSTGRES = 'Host=...;Database=...;Username=...;Password=...'
dotnet run --project tools/Scada.HistoryBenchmark -c Release -- readiness `
  --evidence-dir data/backups/postgresql-readiness --report docs/quality/evidence/postgresql-readiness.json
echo $LASTEXITCODE   # 0 = 已满足生产可选准入；3 = 仍为实验后端（输出 blockingReasons）
```

- 运维页面「历史后端与备份状态」与 `GET /api/maintenance/history/backend`：`experimental=true` 时显示实验标签、提示与
  `pg_production_admission_pending: 生产可选准入 N/6（...）` 警告；6 项通过后显示「PostgreSQL（生产可选后端）」、能力矩阵去掉实验标记、警告消失。
- 代码接入方按 `SupportLevel` / `Capabilities.Experimental` 判断，不得按文档或环境变量猜测；状态查询会按最新证据刷新能力声明。
- 准入是**交付/上线评审门禁**，不是自动性能调优：证据齐全只代表 6 项准入演练在有效期内完成并达标，不代表任意硬件/负载都满足 SLA（见 §10）。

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
| `GET /api/maintenance/history/backend` | 能力矩阵/分区/归档/备份/生产可选准入状态总览（UI 使用） |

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

## 5. 准入演练一：72 小时现场/固定机长稳（`field-soak-72h`）

工具：`tools/Scada.HistoryBenchmark` 的 `soak` 模式（实现 `HistorySoakRunner`）。它按固定节奏持续执行：
写入原始采样（分批）→ 每 10 轮同值重放最后一批验证幂等/不产生重复 → 写 5 分钟聚合 → `QueryRawAsync` 全量回读比对（逐字段规范串 + 排序）→
`LastBeforeAsync` 每测点最后值核对 → 聚合桶回读核对；每轮把计数/错误/延迟分布（有界蓄水池采样）/内存峰值/下一序列原子写入检查点。
`samplesVerified ≥ samplesWritten`、`missingOrDuplicate=0`、`queryFailures=0`、`errorCount=0` 是准入硬条件。

### 5.1 正式 72h 运行

要求：在**固定测试机或现场同规格环境**、目标 PostgreSQL 主版本（当前验证 16.x）、与现场同等网络/磁盘/备份策略下，真实墙钟 ≥72 小时；
不得修改时钟、压缩时长或用短时运行替代。选择专用基准数据库（`--reset` 会清空历史表），或在不影响生产数据的独立库执行。
负载参数按现场有效采样量折算：`rows-per-second ≈ rows-per-cycle / interval-seconds`、`tags` 取现场归档测点数（默认 100 测点 × 500 行/5s = 100 行/s；
中型 5,000 点 @2s 可用 `--tags 5000 --rows-per-cycle 5000 --interval-seconds 2`）。`rows-per-cycle` 会向下取整为 `tags` 的整数倍。

```powershell
$env:SCADA_HISTORY_BENCH_POSTGRES = 'Host=10.0.0.20;Port=5432;Database=scada_history_soak;Username=scada;Password=***'
dotnet run --project tools/Scada.HistoryBenchmark -c Release -- soak `
  --backend postgresql --duration-hours 72 --tags 1000 --rows-per-cycle 1000 --batch 500 --interval-seconds 5 `
  --reset --report docs/quality/evidence/postgresql-soak-72h-report.json `
  --evidence-dir data/backups/postgresql-readiness --commit "$(git rev-parse HEAD)"
```

- 检查点：`--report` 文件每轮原子更新；进程被杀/机器重启后带同一 `--report` 和相同参数加 `--resume` 继续，保留原始 `StartedAt`/累计时长/序列/计数（墙钟从最初 `StartedAt` 算起，仍须 ≥72h；`--resume` 参数不一致会被拒绝）。
- `--max-cycles <n>` 用于分段维护窗口；未达到 `duration-hours` 时返回退出码 3 且不会通过门禁。
- 正常完成：退出码 0，stdout 输出 JSON 摘要；`--evidence-dir` 写 `soak-72h.json`（`ok=state.Ok`）。
- 快速 dry-run（只验证流程，**不要**写入正式证据目录，输出证据不会通过 72h 门禁）：

```powershell
dotnet run --project tools/Scada.HistoryBenchmark -c Release -- soak --backend sqlite `
  --duration-hours 0.001 --tags 5 --rows-per-cycle 20 --batch 10 --interval-seconds 0.05 `
  --report .artifacts/soak-dryrun/report.json --evidence-dir .artifacts/soak-dryrun/evidence
```

### 5.2 验收证据

`soak-72h.json` 关键字段（由 `HistorySoakRunner.ToEvidence` 生成，门禁再次校验）：

```json
{
  "schemaVersion": 1, "gate": "field-soak-72h", "providerId": "postgresql",
  "serverMajor": 16, "serverVersion": "16.9 ...", "ok": true,
  "startedAt": "2026-...Z", "finishedAt": "2026-...Z",
  "metrics": {
    "plannedHours": 72, "completedHours": 72.01, "cycles": 51840,
    "samplesWritten": 51840000, "samplesVerified": 51840000, "aggregatesWritten": 51840000,
    "missingOrDuplicate": 0, "errorCount": 0, "queryChecks": 155520, "queryFailures": 0,
    "p50WriteMs": 12.3, "p95WriteMs": 45.6, "p99WriteMs": 80.1, "maxWriteMs": 512,
    "p95VerifyMs": 9.8, "peakWorkingSetMb": 220, "peakGcHeapMb": 35
  },
  "facts": { "backend": "postgresql", "providerId": "postgresql", "completed": "true",
             "machine": "...", "commit": "...", "serverVersion": "16.9 ..." },
  "problems": null
}
```

门禁复核：墙钟 `finishedAt-startedAt ≥ 72h`、`plannedHours/completedHours ≥ 72`、`errorCount/missingOrDuplicate/queryFailures=0`、`samplesVerified≥samplesWritten`、`cycles>0`。
**边界**：runner 负载是合成、确定性且偏向历史写入/查询链路；现场 72h 期间仍建议并行运行真实采集/报警/报表负载、至少一次在线备份/恢复演练并观察磁盘/WAL/复制，
这些运营观察写入演练报告；runner 自身的 q95/P95 延迟与内存峰值同时作为 §10 容量标定输入。真实运行出现任何错误都应保留日志、不得手工改证据。

## 6. 准入演练二：SQLite → PostgreSQL 迁移工具与现场切换（`sqlite-migration`）

`tools/Scada.HistoryMigrate` 已由原型升级为带预检/检查点/校验/回滚/证据的迁移工具（`HistoryMigrationService`）。
目标连接串只从环境变量 `SCADA_HISTORY_MIGRATE_TARGET` 读取；源 SQLite 历史目录只读且始终保留，不做“复制数据库文件”式迁移。

### 6.1 命令与语义

```powershell
$env:SCADA_HISTORY_MIGRATE_TARGET = 'Host=10.0.0.20;Port=5432;Database=scada_history;Username=scada_migrator;Password=***'
dotnet run --project tools/Scada.HistoryMigrate -c Release -- preflight --source data/history --report .artifacts/migrate/preflight.json
dotnet run --project tools/Scada.HistoryMigrate -c Release -- preview   --source data/history --report .artifacts/migrate/preview.json
dotnet run --project tools/Scada.HistoryMigrate -c Release -- migrate   --source data/history --run-id 20261226-01 `
  --report .artifacts/migrate/migrate.json --evidence-dir data/backups/postgresql-readiness
dotnet run --project tools/Scada.HistoryMigrate -c Release -- migrate   --source data/history --run-id 20261226-01 --resume
dotnet run --project tools/Scada.HistoryMigrate -c Release -- verify    --source data/history --run-id 20261226-01 `
  --report .artifacts/migrate/verify.json --evidence-dir data/backups/postgresql-readiness
dotnet run --project tools/Scada.HistoryMigrate -c Release -- rollback  --source data/history --run-id 20261226-01
```

| 命令 | 行为 | 退出码 |
|---|---|---|
| `preflight` | 只读预检，返回 `checks[]`（每项 `pass/warn/fail`）与 `canStart`：源目录/分片、`source-quiesced`（发现非空 `-wal` 时 warn）、`source-readable`+源行数/指纹、`target-connect`、`target-server-version`（≥14 才可迁移；16 为已验证主版本，其它主版本 warn 需另行演练）、`target-privileges`（schema CREATE）、`target-empty`、`target-space-plan`（源字节 ×2 规划估算） | 0 可开始 / 3 有阻断项 |
| `preview` | 源分片/行数/指纹与目标行数；`canStart` | 0 |
| `migrate` | `EnsureRunTables`+`HistoryMigrationRun`/`HistoryMigrationProgress` 游标表；按 `(TagId,Ts)` 每批 5000 行写入空目标；进度实时写 stderr；结束时重扫源库比对三表行数与规范化行 SHA-256 摘要；`--resume` 从游标继续且拒绝源指纹已变化的旧断点；**异常/中断保留进度与目标数据**（状态 `Failed`，可 `--resume` 或 `rollback`）；校验不一致时自动清空目标并置 `RolledBack`；`--evidence-dir` 写 `sqlite-migration.json` | 0 `Completed&Verified` / 1 失败 |
| `verify` | 重新扫描源并与目标逐表行数+内容摘要比对；通过可写证据（`Verified` 映射为证据 `status=Completed`） | 0 通过 / 1 `Mismatch` |
| `rollback` | 清空目标历史表并标记 `RolledBack`；**`Completed` 运行拒绝自动清除**（需 DBA 确认目标无业务写入后人工处理） | 0 |

- 预检阈值：目标 PostgreSQL 版本 `<14` 直接 fail；当前已验证主版本为 `16`（`ValidatedMajor=16`），其它 ≥14 主版本只 warn，须补双写/容量/PITR 演练才建议准入。
- 证据（`sqlite-migration.json`）：`metrics.sourceRows/targetRows/mismatchCount/durationSeconds`，`facts.backend=postgresql/status=Completed/verified=true/runId/fingerprint/resumed/serverVersion`；只有 `Completed && Verified && sourceRows==targetRows && mismatchCount==0` 才 `ok=true`。
- 源库写入防护：迁移开始与校验都会重扫源指纹；若迁移期间源历史仍在写入，末尾摘要不一致会触发回滚，**不会把变化后的源当作成功**。因此切换前必须停写/停服或切到只读副本历史目录。

### 6.2 现场切换与回切步骤

1. 通知停机窗口；停止 SCADA 服务（或至少停止历史写入），对 SQLite `HistoryRoot` 做完整备份（连同 `-wal/-shm`），并等待/确认 checkpoint。
2. 目标 PostgreSQL 使用专用空库；`preflight` 必须 `canStart=true`（记录报告）；按 §4 确认目标库备份/恢复演练可用。
3. `preview` 记录源行数/指纹；`migrate --run-id <窗口ID>`；如中断/机器重启用同一 `run-id` + `--resume` 继续；不得复用旧 run-id 直接覆盖。
4. `verify --run-id` 通过并生成 `sqlite-migration.json` 证据（或 `migrate` 完成时已生成）。
5. 切换配置：`History:Backend=postgresql` 并注入 `SCADA_SECRET_HISTORY_POSTGRES_CONNECTION_STRING`；启动服务。
6. 健康检查：`/health/live`、`/health`、`GET /api/maintenance/history/backend`（能力/分区/备份告警/准入状态）、抽查 `/api/history` 与最近值、检查写新数据/聚合/报警/报表正常、备份任务首次执行成功、`Scada.HistoryBenchmark readiness`（若证据齐则 production-optional，否则明确列出缺项）。
7. 观察窗口（建议 ≥24h）内保留 SQLite 源目录只读，不改名、不删除；记录切换时间、行数、验证报告、健康检查结果与操作者。
8. 回切方案：若 PostgreSQL 侧异常，停服并把 `History:Backend` 切回 sqlite（原 `HistoryRoot` 未被修改）、恢复服务；PostgreSQL 目标数据保留取证。不要对 `Completed` 运行直接 `rollback`；只有未验收的失败运行才清理。

## 7. 准入演练三：SQLite 与 PostgreSQL 双写结果对比（`dual-write-parity`）

`Scada.HistoryBenchmark dual-write` 将同一份确定性数据集按相同顺序分别写入 SQLite 与 PostgreSQL，再通过统一 API 逐项比较并输出差异报告：

```powershell
$env:SCADA_HISTORY_BENCH_POSTGRES = 'Host=10.0.0.20;Port=5432;Database=scada_history_parity;Username=scada;Password=***'
dotnet run --project tools/Scada.HistoryBenchmark -c Release -- dual-write `
  --tags 5 --samples-per-tag 40 --batch 500 `
  --report docs/quality/evidence/postgresql-dual-write-report.json `
  --evidence-dir data/backups/postgresql-readiness --commit "$(git rev-parse HEAD)"
```

- 数据集覆盖：跨 UTC 月边界（默认起点 2026-10-31T23:50Z，40 个 60s 采样跨入 11 月）、重复 `(TagId,Ts)`、质量覆盖（Good→Bad/CommFailure）、
  Uncertain/Bad/CommFailure、文本值、仿真点、幂等批次 `dual-parity-batch-1` 重放两次、5 分钟/小时聚合（含零计数占位桶）。
- 比较项（16 项）：`raw.query`、`raw.stream`、`raw.window.narrow`、`agg5.query`、`agg5.points`、`agg5.stream`、`aggHour.query`、`aggHour.points`、`aggHour.stream`、
  `stream.fiveMinute`、`stream.hour`、`lastBefore.mid`、`lastBefore.first`、`lastBefore.end`、`aggregateSource.raw`、`aggregateSource.fiveMinute`；每项比较规范化字段串（double 保留 9 位）与 SHA-256 摘要，输出期望/实际数量与首个不一致位置。
- 通过标准：`ok=true`、`mismatchCount=0`、`checks=16`、`rowsCompared>0`；`--evidence-dir` 写 `dual-write-parity.json`（`metrics.datasetsCompared=1/checks/mismatchCount/rowsCompared`，`facts.sqliteVersion/postgresVersion/serverVersion`）。
- 说明：这是“同一输入回放到双后端”的结果对比（不是生产同时双写的长期并行验证）；生产历史快照的全量一致性由 §6 迁移 `verify` 的逐表行数+内容摘要覆盖，语义差分另由 `PostgresVsSqliteSemanticsTests` 在 CI 的 `postgres:16` 上覆盖。
- 目标 PostgreSQL 表会被清空（专用基准库），`--sqlite-root` 若指定需自行清理；默认使用临时 SQLite 目录并在结束时删除。

## 8. 主从复制、故障切换与旧主重新加入（`replication-failover`）

应用内 `SupportsReplication=false`，PostgreSQL 后端拒绝 SQLite 文件复制协议（`ReadReplica/ApplyReplica` 返回 409 说明）。主从由 PostgreSQL 原生流复制承担，应用只读探测：

- 探测字段（`GET /api/maintenance/history/backend` → `replication`）：`isInRecovery`（`pg_is_in_recovery()`）、`role`（primary/standby/unknown）、`connectedStandbys`（`pg_stat_replication` 行数）、`syncState`（`sync_state` 聚合）、`replicationLagBytes`（主库 `pg_wal_lsn_diff(pg_current_wal_lsn(), replay_lsn)` 最大值；备库收发 LSN 差值）。
- 推荐拓扑：1 主 + ≥1 热备（`hot_standby=on`），需要 RPO=0 的关键现场使用 `synchronous_commit=remote_apply` 或 `on`；`max_wal_senders`、复制槽与 `wal_keep_size` 按写入量留足。

### 8.1 一次性配置（外部 DBA）

1. 主库 `postgresql.conf`：`wal_level=replica`、`max_wal_senders=10`、`max_replication_slots=10`、`wal_keep_size=1GB`（或物理复制槽）、`hot_standby=on`（备库）。
2. 复制角色：`CREATE ROLE replicator WITH REPLICATION LOGIN PASSWORD '...';`
3. `pg_hba.conf`：`host replication replicator <备库IP>/32 scram-sha-256`，reload。
4. 备库初始化：停掉空备库 → `pg_basebackup -h <主库> -p 5432 -U replicator -D <数据目录> -Fp -Xs -P -R`（`-R` 自动写 `standby.signal` 与 `primary_conninfo`）→ 启动备库。
5. 校验：主库 `SELECT client_addr, state, sync_state, sent_lsn, replay_lsn FROM pg_stat_replication;`；备库 `SELECT pg_is_in_recovery();` 为 true、`pg_last_wal_replay_lsn()` 追平。
6. 备份：主从不等价于备份；仍需 §4 的逻辑备份/恢复演练（建议备库或独立备份节点执行，避免影响主库）。

### 8.2 故障切换演练步骤（真实两节点）

演练目标：RPO ≤60s、切换 ≤300s、零数据丢失/零重复、**旧主重新加入为备**、无长期双主。准备两个 PostgreSQL 16 节点（主 P、备 S）、应用连接串/HA 切换方式、测试历史库与观测脚本。

1. **基线**：确认 P `pg_is_in_recovery()=false`、S `true`、`pg_stat_replication` 有 S 且 lag≈0；应用连 P，写入一批带唯一标记的历史行并确认 S 可读；记录主库 `pg_current_wal_lsn()`、时间戳与行数。
2. **注入故障**：模拟主节点突然断电/进程被杀/网络隔离（停止 P 服务或断开 P 网络；按现场故障模型任选其一并记录）；记录故障开始时间 `T_fail`。
3. **提升备库**：在 S 执行 `SELECT pg_promote(true, 60);`（或 `pg_ctl promote -D <备数据目录>`），等待 `pg_is_in_recovery()` 变 false；记录可写时间 `T_writable` → `failoverSeconds = T_writable - T_fail`。
4. **新主验证**：应用切换到 S；核对基线标记行数/内容（`dataLossRows` = 主库已提交但新主缺失行数，必须 0；`rpoSeconds` = 故障时刻与新主最后已提交 WAL 时间差，≤60）；通过应用在新主写入新标记并回读，验证 `duplicateRows=0`、`promotedNodeWritable=true`；运行 `/api/maintenance/history/backend` 确认 `role=primary`、只读探测正常。
5. **隔离旧主（防止双主）**：在 P 恢复网络/启动前先停止 P（或 `pg_ctl stop -m immediate`）并加防火墙隔离；确认 P 不再接受业务写入（`splitBrainObserved=false`）。
6. **旧主重新加入**：对 P 做 `pg_rewind --dry-run` 评估（时间线分叉时 `pg_rewind` 或重新 `pg_basebackup -R` 重建），以 S 为新主配置 `primary_conninfo`/复制槽（必要时重建槽，注意 S 的 `wal_keep_size`/槽保留），启动 P 为备；验证 P `pg_is_in_recovery()=true`、`pg_stat_replication` 在 S 上看到 P、`replicationLagBytesAtEnd ≤104857600`、重放追平；`oldPrimaryRejoined=true`。
7. **应用/HA 验证**：确认应用连接新主、旧主不再被连接为写库；历史写入/查询/聚合正常；告警不重复、报表可读（结合 P1-18 演练项）。
8. **回切演练（可选）**：计划窗口内按 pg_ctl switchover / 提升 P、重建 S 为备，重复基线验证；记录是否成功。
9. **记录证据**（连接串指向演练后的新主/恢复库以绑定服务器主版本；演练本身由 DBA 执行）：

```powershell
$env:SCADA_HISTORY_BENCH_POSTGRES = 'Host=<新主>;Port=5432;Database=scada_history;Username=scada;Password=***'
dotnet run --project tools/Scada.HistoryBenchmark -c Release -- record-drill `
  --gate replication-failover --evidence-dir data/backups/postgresql-readiness --ok true `
  --started-at 2026-12-26T02:00:00Z --finished-at 2026-12-26T02:20:00Z `
  --metric dataLossRows=0 --metric duplicateRows=0 --metric rpoSeconds=2 --metric failoverSeconds=18 `
  --metric replicationLagBytesAtEnd=0 `
  --fact promotedNodeWritable=true --fact oldPrimaryRejoined=true --fact splitBrainObserved=false `
  --note "主节点 kill -9 + pg_promote；pg_rewind 重新加入" --recorded-by "<操作者>"
```

证据 `replication-failover.json` 阈值：`dataLossRows=0`、`duplicateRows=0`、`rpoSeconds≤60`、`failoverSeconds≤300`、`replicationLagBytesAtEnd≤104857600`；
`promotedNodeWritable=true`、`oldPrimaryRejoined=true`、`splitBrainObserved=false`。`record-drill` 不会执行切换；只记录并绑定服务器主版本，阈值由 `readiness`/后端状态复核。
**边界**：单实例只读探测（`role=primary, connectedStandbys=0`）不算演练；未重新加入旧主（仍可能独立写）不算通过；演练失败必须 `--ok false` 记录问题并修复后重做。

## 9. PITR（时间点恢复）演练（`pitr-restore`）

### 9.1 前置配置（主库）

1. `wal_level=replica`、`archive_mode=on`、`archive_timeout=60`。
2. `archive_command` 必须把 WAL 送到与数据盘分离的归档目录/对象存储，并保证幂等与失败重试，例如 Linux：`test ! -f /pgwal-archive/%f && cp %p /pgwal-archive/%f`（Windows 用等效脚本；目录权限限 PostgreSQL 用户）；
   监控 `pg_stat_archiver`：`failed_count` 增长、`last_failed_wal` 非空即告警；WAL 归档保留 ≥ 基础备份周期 + 最长 PITR 回溯窗口（建议 ≥14 天，纳入容量表 §10）。
3. 周期性基础备份：`pg_basebackup -h <主库> -p 5432 -U replicator -D <basebackup-dir> -Fp -Xs -P -c fast`（保留最近 N 份并校验 `backup_manifest`/`pg_verifybackup`）；基础备份与 WAL 归档分卷/分目录保存。
4. 恢复目标参数（在恢复实例的 `postgresql.auto.conf` 或 `postgresql.conf` 中设置，不写主库生产配置）：
   `restore_command = 'cp /pgwal-archive/%f %p'`、`recovery_target_time = 'YYYY-MM-DD HH:MM:SS+00'`、`recovery_target_action = 'promote'`、
   `recovery_target_inclusive = on`（按需）；PostgreSQL 12+ 在数据目录放 `recovery.signal`（不是 `standby.signal`）。

### 9.2 演练步骤

1. 记录演练开始时间 `T0`；主库 `SELECT pg_current_wal_lsn(), now();`。准备基础备份 B（在 `T0` 之前或期间完成，记录其对应 LSN）。
2. 通过应用/`Scada.HistoryBenchmark` 写入可校验历史数据：记录时间点 `T_target` 之前的最后一行（行数、最大 `Ts`、内容摘要/计数），再在 `T_target` 之后继续写入若干“不应恢复”的行；人为等待 `archive_timeout` 或 `SELECT pg_switch_wal()` 确保目标前 WAL 已归档（`pg_stat_archiver.last_archived_wal` 确认）。
3. 在隔离的全新空实例/目录：
   - 解压/复制基础备份 B 到新数据目录（空目录）；
   - 写入上述 `restore_command`/`recovery_target_time=T_target`/`recovery_target_action=promote`，创建 `recovery.signal`；
   - 启动恢复实例（不同端口/目录，禁止与生产共用数据目录）；观察日志出现 `recovery stopping before commit of transaction ..., time ...` 与 `selected new timeline ID`，`SELECT pg_is_in_recovery()` 最终为 false；
   - 记录恢复完成时间 `T_done` → `rtoSeconds = T_done - T0`（≤3600）；`rpoSeconds = T_target - 最后恢复的已提交写入时间`（以恢复实例查询到的最大业务数据时间戳/归档 WAL 切换为准，≤60）。
4. 校验：在恢复实例上核对 `HistoryValue`/`Agg5Min`/`AggHour` 行数与内容摘要相对预期快照（`hashMismatch=0`，`restoredRows>0`）；`T_target` 之后写入的行必须不存在或由目标时间语义解释；
   以恢复实例连接串创建 `PostgresHistoryBackend` 或运行 `Scada.HistoryBenchmark readiness`/只读查询验证表结构/分区/查询可用（`restoreVerified=true`、`recoveryTargetReached=true`、`walArchiveUsed=true`——必须确证使用了归档 WAL，而不是仅从热备读取）。
5. 演练结束销毁恢复实例（保留日志/报告）；恢复实例只用于验证/取证，不直接切换生产（如灾备切库需按 §6 切换清单另行执行）。
6. 记录证据（`SCADA_HISTORY_BENCH_POSTGRES` 指向恢复实例以绑定服务器主版本）：

```powershell
$env:SCADA_HISTORY_BENCH_POSTGRES = 'Host=<恢复实例>;Port=55433;Database=scada_history;Username=postgres;Password=***'
dotnet run --project tools/Scada.HistoryBenchmark -c Release -- record-drill `
  --gate pitr-restore --evidence-dir data/backups/postgresql-readiness --ok true `
  --started-at 2026-12-26T03:00:00Z --finished-at 2026-12-26T03:26:00Z `
  --metric rpoSeconds=5 --metric rtoSeconds=1500 --metric restoredRows=1250000 --metric hashMismatch=0 `
  --fact recoveryTargetReached=true --fact walArchiveUsed=true --fact restoreVerified=true `
  --note "basebackup + 归档 WAL recovery_target_time=...Z；T_target 后数据未恢复" --recorded-by "<操作者>"
```

证据 `pitr-restore.json` 阈值：`restoredRows>0`、`hashMismatch=0`、`rpoSeconds≤60`、`rtoSeconds≤3600`、`recoveryTargetReached=true`、`walArchiveUsed=true`、`restoreVerified=true`。
**边界**：热备提升（§8）不是 PITR；没有 WAL 归档或跳过恢复校验的记录不会通过门禁。WAL 归档空间按 §10 单列卷，禁止与数据盘混放导致归档写满数据盘。

## 10. 生产容量推荐表

### 10.1 模型、公式与标定方法

`PostgresCapacityPlanner` / `Scada.HistoryBenchmark capacity` 给出与下表同源的规划值；**它是容量规划模型，不是硬件/SLA 承诺**。
默认每行有效字节（含堆表、主键、`(Ts,TagId)`、覆盖索引 `(TagId,Ts DESC) INCLUDE(...)`、TOAST、分区元数据与页填充）：
原始 130 B/行、聚合 140 B/行（P1-5 50,000 行实测原始约 108 B/行、聚合约 167 B/行含小分区固定开销；需在目标机实测校准）。
其它假设：原始保留 `N+1` 个整月（含截止整月）、5 分钟/小时聚合各 `Tags × 桶数/天 × 保留天数`（保留 0 视为跟随原始保留期）；
WAL 0.35×在线行字节（含全页写/归档）、压缩备份 0.25×在线数据共 2 份、1 个热备、WAL 归档保留 14 天、安全系数 1.25。

公式（GiB）：

```
RawRows/s      = Tags / SampleIntervalSeconds
RawOnline      = RawRows/s × 86400 × 30.44 × (RawRetentionMonths+1) × BytesPerRawRow
Agg5Online     = Tags × (86400/300) × Agg5Days × BytesPerAgg5MinRow
AggHourOnline  = Tags × (86400/3600) × AggHourDays × BytesPerAggHourRow
PerNodeOnline  = (RawOnline+Agg5Online+AggHourOnline) × Safety / 2^30
WalBytes/Day   = 当日原始+聚合写入字节 × WalFactor
BackupTotal    = Online × BackupCompressionRatio × Safety × BackupCopies / 2^30
TotalDisk      = PerNodeOnline × (1 + StandbyNodes) + WalArchive(WalBytes/Day×WalDays×Safety) + BackupTotal
```

**必须在目标机型/目标 PostgreSQL 主版本上标定**：在固定测试机运行 `benchmark --backend postgresql --rows ... --tags ... --batch ... --queries ... --evidence-dir <证据目录> --report <文件>`，
该次运行会写 `capacity-calibration.json`（`bytesPerRawRow = MeasureUsage.RawBytes / 写入行数`、`bytesPerAgg5MinRow`、`rowsPerSecond`、`p95QueryMs`、`p95LastBeforeMs` 等，并绑定当前服务器主版本、机名、OS 与提交号，365 天有效）。
用实测值替换默认假设后重算：`capacity --tags <现场点数> --sample-seconds <有效采样间隔> --raw-retention-months <原始保留月> --agg5-days <5m 保留天> --agg-hour-days <1h 保留天> --bytes-per-raw-row <实测> --bytes-per-agg-row <实测> --wal-factor ...`。
若现场长期平均有效采样率/文本点比例/历史查询并发与假设不同，按实测修正参数；`capacity-calibration` 证据是准入项，但具体项目仍须用自己的场景参数复核。

### 10.2 内置场景推荐表（默认假设，需按 10.1 实测校准）

数据来自 `dotnet run --project tools/Scada.HistoryBenchmark -c Release -- capacity`（默认参数：130/140 B、WAL 0.35×、备份 0.25××2、1 备库、WAL 归档 14 天、安全系数 1.25）：

| 场景（测点数 @ 有效采样） | 原始行/秒 | 原始行/天 | 原始在线 GiB（单节点） | 5m 聚合 GiB | 1h 聚合 GiB | 单节点在线卷 GiB | WAL GiB/天 | WAL 归档 GiB（14 天） | 压缩备份 GiB/份 | 备份卷 GiB（2 份） | 集群总磁盘 GiB（1 主 1 备） |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 小型：1,000 点 @5s；原始 12 月，5m 180 天，1h 12 月 | 200 | 17,280,000 | 827.9 | 6.8 | 1.1 | 1,044.75 | 0.7 | 13.06 | 261.19 | 522.37 | 2,624.93 |
| 中型：5,000 点 @2s；原始 12 月，5m 365 天，1h 24 月 | 2,500 | 216,000,000 | 10,348.7 | 68.5 | 11.4 | 13,035.8 | 9.2 | 161.42 | 3,258.95 | 6,517.9 | 32,750.92 |
| 大型：20,000 点 @1s；原始 24 月，5m 365 天，1h 36 月 | 20,000 | 1,728,000,000 | 159,210.6 | 274.1 | 68.5 | 199,441.52 | 73.5 | 1,286.41 | 49,860.38 | 99,720.76 | 499,890.21 |

**解读**：1,000 点 @5s 一年原始约 0.8 TiB，加索引/余量/备库/备份后总规划约 2.6 TiB；5,000 点 @2s 约 32.8 TiB；20,000 点 @1s 保留 24 个月会到 ~488 TiB——
该规模不应照搬默认保留期，应缩短原始在线保留（改用归档/分层）、降低有效采样率或采用分区归档移出（`ArchiveMonthAsync` 后在线分区不再占空间，归档压缩包另行计入冷存储）。

### 10.3 起步硬件与配置建议（需由实测标定确认）

| 档位 | 参考场景 | CPU | RAM | `shared_buffers` 起点 | `max_connections` | `HistoryQueryMaxConcurrent` | 说明 |
|---|---|---:|---:|---|---:|---:|---|
| 小 | ≤1,000 点 @5s（≤200 行/s） | 4 核 | 8 GB | 2 GB | 100 | 4 | 单机或 1 主 1 备；原始月分区约 70 GiB/月 |
| 中 | 5,000 点 @2s（≤2,500 行/s） | 8 核 | 16 GB | 4 GB | 150 | 8 | 建议独立数据卷 + WAL/归档卷 + 备份卷；考虑按月归档移出 |
| 大 | 20,000 点 @1s（≤20,000 行/s） | 16 核+ | 32–64 GB | 8–16 GB | 250 | 16 | 上线前必须按真实负载压测；优先缩短原始在线保留并启用归档分层、批量 `COPY`/分批写入与只读备库分担查询 |

配置与运营建议：

- 卷分离：数据卷（在线表+索引+WAL 活跃段）、WAL 归档/备份卷、恢复临时卷分开；备份压缩包 2 份异地/异盘；恢复演练需要额外 ~1× 在线数据可用空间。
- 参数起点：`work_mem` 64–256MB（按并发查询调）、`maintenance_work_mem` 1–2GB、`checkpoint_completion_target=0.9`、`max_wal_size` 4–16GB、`effective_io_concurrency` 按存储类型；
  `autovacuum` 保持开启并按历史表写入量调 `autovacuum_vacuum_scale_factor`（大表避免整表 vacuum 拖尾），维护窗口执行分区归档/备份/恢复演练。
- 写入批大小与并发：应用 `ArchiveBatchSize`/`HistoryQueryMaxConcurrent` 设为现场可承受值；历史查询与备份/归档/恢复演练不要与高峰写入争用同一磁盘。
- 告警阈值：按表中单节点在线卷 × 70% 设容量预警、85% 严重告警；WAL 归档卷按 14 天×WAL/天×1.5 预警；备份失败/过期、`pg_history_backup_*` 告警接入健康检查。
- 保留期越界（如 20,000 点 @1s ×24 月）优先评估归档移出在线分区或缩短在线保留，而不是仅加磁盘；表内数字为默认假设的规划值，不构成采购承诺。

## 11. 准入证据归档与评审清单

| # | 证据文件（`data/backups/postgresql-readiness/`） | 产生命令 | 复核/签核人 | 有效期 |
|---:|---|---|---|---|
| 1 | `soak-72h.json` | `Scada.HistoryBenchmark soak ... --duration-hours 72 --evidence-dir ...` | 测试/运维负责人 | 180 天 |
| 2 | `replication-failover.json` | DBA 按 §8 演练后 `Scada.HistoryBenchmark record-drill --gate replication-failover ...` | DBA+运维 | 180 天 |
| 3 | `pitr-restore.json` | DBA 按 §9 演练后 `Scada.HistoryBenchmark record-drill --gate pitr-restore ...` | DBA+运维 | 180 天 |
| 4 | `sqlite-migration.json` | `Scada.HistoryMigrate migrate/verify ... --evidence-dir ...` | 迁移执行人+DBA | 180 天 |
| 5 | `dual-write-parity.json` | `Scada.HistoryBenchmark dual-write ... --evidence-dir ...` | 测试负责人 | 180 天 |
| 6 | `capacity-calibration.json` | `Scada.HistoryBenchmark benchmark --backend postgresql --evidence-dir ...`（固定机多次） | 性能/容量负责人 | 365 天 |

评审步骤：收集 6 个证据文件 + 对应原始报告/日志（`--report` 输出）→ `Scada.HistoryBenchmark readiness --evidence-dir ... --report <归档 JSON>` 退出码 0 → 启动/刷新服务后 `GET /api/maintenance/history/backend` 返回 `experimental=false, supportLevel=production-optional` → 交付记录归档。
任何证据缺失、`ok=false`、超期或 PostgreSQL 主版本变化，状态自动回退 `experimental` 并要求重新演练；不得手工伪造/编辑证据 JSON。

## 12. 保留策略与数据保留门禁

`PreviewRetentionAsync` 与 `CleanupRetentionWithReportAsync` 使用同一 `BuildRetentionPlanAsync`：

- 原始表：`part.ToTs <= 月初截止点` 的月分区为过期候选。若 `AggregationEnabled` 且该月仍有 `PendingAggregation(WindowMs=300000)` 窗口 → `deferred` 并计数 `RawDeferredPendingWindows`；若 `HistoryArchiveEnabled=false` → `deferred`；若归档已存在但同月在线分区行数与归档清单不一致（归档后迟到数据）或状态非 `Restored` → `deferred`。
- 开启归档时，清理对候选月调用 `ArchiveMonthAsync(...,"retention")`：归档+自检+移出三张月分区成功才计 `RawFilesDeleted/RawSamplesDeleted` 并清理对应聚合计数；失败进 `FailedFiles`、保留在线数据、`ScanComplete=false`。
- 聚合表：仅当该月归档状态 `Verified/Restored` 且在线分区行数与归档清单该表行数一致时，整分区过期才 `DROP`；部分过期（如 30 天截止落在归档月内）才在分区内 `DELETE WHERE Ts < cutoff`。未归档（或归档后行数变化）的聚合分区 `RowsToDelete` 计 0 并进入 `RawFilesDeferred` 列表（命名与原始 deferred 合并展示）。
- `HistoryArchiveEnabled=true` 时，原始月归档同时把该月 `Agg5Min`/`AggHour` 移入归档包（即使小时聚合 `AggHourRetentionDays=0` 永久保留，也仅迁移到归档、不清理归档包，统一 API 仍可查）；`HistoryArchiveRetentionMonths` 控制归档包本身保留期。
- 预演返回 `rawFiles`（将归档并移出/删除的分区名）、`rawFilesToArchive`、`rawDeferredFiles`（含 pending、未归档原始分区、未归档聚合分区）、`agg5MinRowsToDelete`、`aggHourRowsToDelete`、`aggregateFilesScanned`、`scanComplete`；维护中心手动清理仍要求先预演且令牌有效/计划未变。

## 13. 容量、性能与查询保护

- 查询路径（`HistoryQueryService`）：未指定分辨率时 `RawLimit=6h`、`FiveMinuteLimit=7d` 自动选择；P1-6 起 `/api/history?resolution=Raw|FiveMinute|Hour` 可显式指定聚合级别（`5m/1h` 别名亦可，后台作业规格保留显式值）。单次最多 50 测点/366 天/20000 返回点；`HistoryQueryMaxReadPoints`（默认 2,000,000）限制趋势/流式源行数，`HistoryAnalysisMaxPoints`（默认 200,000）限制精确分析源行数；超过返回 422 `history_query_read_limit`，超时 504 `history_query_timeout`，繁忙 503 `history_query_busy`。
- 底层 `ReadAsync`/`ReadAggregatePointsAsync` 为流式枚举（`IAsyncEnumerable`，Npgsql `ExecuteReaderAsync(SingleResult | SequentialAccess)` + 逐行 `ReadAsync`，不缓存整段结果）；`HistoryQueryService.StreamSeriesAsync` 是默认流式查询接口：按 `(TagId,Ts)` 边读边按标签分组并做像素宽度/点数预算抽稀，首个测点序列在读到下一个测点首行时即产出，内存只保留当前测点桶数组。取消令牌触发 Npgsql CancelRequest，阻塞中的 PostgreSQL 查询会立即取消并释放会话（实库锁等待探针 <2s 内清除）。
- 兼容物化接口 `QueryRawAsync`（SQLite/PostgreSQL 共用）内部仍走流式收集器，并受 `HistoryQueryMaxReadPoints` 与 `HistoryQueryTimeoutSeconds` 保护：超过上限在读取第 `limit+1` 行即抛 `history_query_read_limit`，超时抛 `history_query_timeout`；上层报表/计算/重放已优先使用 `HistoryQueryStreams.StreamRawAsync` 流式路径。报表最近小时补算、脚本历史上下文（仅保留最近 60 点/测点）不再构造整段原始序列。
- 并发与连接：`HistoryQueryMaxConcurrent`（默认 4）个槽位不排队，占满立即 `history_query_busy`（503 + `Retry-After: 5`）；每个流式查询只占 1 条数据库连接（实库验证 2 个活跃流式查询=2 条会话，第 3 个请求被拒绝且不新建连接），释放枚举器/取消后连接立即关闭。外部 REST `/api/v1/exports` 与 `/api/history` 大范围查询使用 `HistoryJobService` 后台任务（202 轮询、取消、结果行数/字节上限）。
- 1000 万行（2 个月分区、1000 测点）实库结果：单测点 60s 窗口 79ms/存活堆增量 238KB；50 测点 60s 窗口 36ms/329KB；流式读前 2000 行即停 6.2s/0KB（服务端按 TagId,Ts 排序后逐行回传，客户端不缓存后续行）；`HistoryQueryService.QueryAsync` 读取 180 万源行流式抽稀为 3979 点约 1.4s/存活堆增量 944KB（分配量 189MB 为短期对象，不是常驻）；超过 10 万行精确分析上限在读取第 100001 行时拒绝（约 1.15s/约 5MB）。
- 磁盘占用：`MeasureUsage` 用 `pg_partition_tree` 汇总父表下全部叶子分区 `pg_total_relation_size` 与分区数，归档占用来自 `MeasureArchive`；容量推荐与标定见 §10。

## 14. 故障与排障

| 现象 | 处理 |
|---|---|
| 启动报 `History:Backend=postgresql 时必须配置 ...` | 通过环境变量/Secret Provider 注入 `SCADA_SECRET_HISTORY_POSTGRES_CONNECTION_STRING` 或 `History:PostgresConnectionString` |
| 状态接口 `experimental=true`、警告 `pg_production_admission_pending: 生产可选准入 N/6` | 运行 `Scada.HistoryBenchmark readiness --evidence-dir ...` 查看每项 `missing/invalid/failed/expired/server-mismatch`；按 §5～§10 在真实环境完成缺失演练并写入证据；主版本升级需全部重做 |
| 证据齐全但状态仍 experimental | 检查证据 `serverMajor` 是否等于当前连接服务器主版本（`SELECT current_setting('server_version_num')::int/10000`）、`finishedAt` 是否在未来超过 5 分钟/已过期、证据目录是否与 `BackupRoot/postgresql-readiness` 一致 |
| 写入报 `no partition of relation ... found for row` | 正常写入会自动建分区；批量直插 SQL 绕过后端时需先按月份 `CREATE TABLE ... PARTITION OF` |
| 归档返回 `已存在...在线分区仍有 N 行` | 该月归档后出现迟到写入/手动恢复：先核验归档与新数据，人工评估后保留或另案处理；系统不会覆盖已校验归档 |
| 清理 `rawFilesToDelete=0` 且 deferred 含分区 | 未开启归档、有待聚合窗口、或归档后迟到数据；处理 pending/开启归档后重算预演 |
| 备份告警 `pg_history_backup_overdue/expired` | 在运维页面「立即备份历史库」或等待整库备份流水线；确认 `state.json` 与备份目录可写 |
| 恢复演练失败 | 查看 `LastRestoreDrillError`/审计：常见为账号无 `CREATEDB`、目标与源连接同名库、临时库被占用（使用 `WITH (FORCE)` 清理） |
| 归档/备份校验失败 | 不要手工改 `status.json`/`.sha256` 掩盖；保留损坏文件取证，使用另一份已验证备份或归档恢复 |
| `GET /api/history/plan` 仍显示文件式计划 | 该只读计划接口当前按 SQLite 分片文件生成；PostgreSQL 统一查询走 `/api/history` 与 `HistoryQueryService`，`/api/maintenance/history/backend` 显示 PG 分区/归档状态 |
| 迁移 `preflight` 退出码 3 | 查看 `checks[]` 中 `fail` 项：源不存在/不可读、目标非空（`target-empty`）、账号无 schema CREATE（`target-privileges`）、版本 <14（`target-server-version`）；`source-quiesced` 为 warn 时先停写/checkpoint |
| 迁移过程中断（`Failed`） | 保持源库不变，同一 `--run-id` 加 `--resume` 从游标继续；源指纹变化（写入导致）会拒绝恢复，需回滚后重来 |
| 主从/切换或 PITR 演练失败、证据 `ok=false` | 保留日志与证据（不要删问题记录），修复后重新演练并重新记录；只有全部阈值通过且有效期内才允许准入 |

## 15. 相关实现与测试位置

- 准入门禁与证据模型：`src/Scada.Engine/History/PostgresProductionReadiness.cs`；后端状态集成：`PostgresHistoryBackend.cs`、`PostgresHistoryBackend.Status.cs`。
- 长稳：`src/Scada.Engine/History/HistorySoakRunner.cs`、`tools/Scada.HistoryBenchmark/{Program,SoakCommand,CliArgs,BackendFactory}.cs`。
- 双写对比：`src/Scada.Engine/History/HistoryDualWriteComparer.cs`、`tools/Scada.HistoryBenchmark/DualWriteCommand.cs`。
- 容量模型：`src/Scada.Engine/History/PostgresCapacityPlanner.cs`、`tools/Scada.HistoryBenchmark/CapacityCommand.cs`；准入检查/演练记录：`ReadinessCommand.cs`、`RecordDrillCommand.cs`。
- 迁移：`src/Scada.Engine/History/HistoryMigrationService.cs`、`tools/Scada.HistoryMigrate/Program.cs`。
- 单元/实库测试：`tests/Scada.Engine.Tests/PostgresProductionReadinessTests.cs`、`PostgresProductionAdmissionTests.cs`、`HistorySoakRunnerTests.cs`、`HistoryDualWriteComparerTests.cs`、`PostgresCapacityPlannerTests.cs`、`PostgresHistoryMigrationTests.cs`、`PostgresVsSqliteSemanticsTests.cs`；CI 作业 `history-postgres-contract`（`.github/workflows/ci.yml`，postgres:16 服务容器）执行全部实库用例。
- 关联验收记录：[postgresql-production-admission-acceptance-2026-12-26.md](quality/postgresql-production-admission-acceptance-2026-12-26.md)（实现/测试证据与尚待现场完成的 6 项准入演练边界）。
