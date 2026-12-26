# 历史数据后端扩展（SQLite 默认 / PostgreSQL 可选）

对应 P0-04（后端扩展）、P1-5（PostgreSQL 生产级定位）与 2026-12-26 生产可选准入闭环。SQLite 仍是唯一默认后端，未配置 `History:Backend` 时行为与原版本一致。
PostgreSQL 是显式开启的可选后端：其能力声明只对已实现并通过自动化/实库测试的项目置 `true`；**支持级别由 6 项生产可选准入证据门禁决定**——
证据未齐全/过期/主版本不一致时为 `experimental`（UI「实验能力」），6 项全部通过且绑定当前 PostgreSQL 主版本时为 `production-optional`（`Experimental=false`），
仍不是默认后端。判定规则与证据文件见 [postgresql-history-operations.md §0](postgresql-history-operations.md)。

## 1. 后端契约与能力声明

`IHistoryBackend` 保留原有写入、查询、保留、备份、复制与待聚合接口，并新增 `Capabilities`：

- 原始值、5 分钟聚合、小时聚合
- 保留策略预演、归档、打包备份、复制、幂等批次写入
- 压缩、分区、并发查询

调用方必须按能力降级，不应按 `HistoryRoot` 下的 SQLite 文件名推断行为。`HistoryBackendCapabilities` 额外包含 `Experimental`：
SQLite 为 `false`（默认正式路径）；PostgreSQL 由生产可选准入证据推导（无有效证据时 `true`，6 项通过且主版本匹配时 `false`），默认仍不启用。
能力矩阵可通过 `GET /api/maintenance/history/backend` 查询，运维页面「历史后端与备份状态」直接展示，未准入时带 `pg_production_admission_pending` 警告。

### 1.1 能力矩阵（2026-12-25 P1-5 实测后）

| 能力 | SQLite（默认） | PostgreSQL（显式可选，支持级别由准入证据决定） | 说明 |
|---|---|---|---|
| 原始/5 分钟/小时写入与查询 | 支持 | 支持 | 共用 `HistoryBackendContractTests` 与语义差分测试 |
| 保留策略预演 | 支持 | 支持 | PostgreSQL 预演与清理同一规则；未归档数据进入 deferred |
| 历史归档/校验/恢复 | 支持 | 支持 | PostgreSQL：UTC 月压缩包 `manifest + COPY BINARY`，逐表 SHA-256/行数 + 整包 `.sha256` |
| 打包备份 | 支持 | 支持 | PostgreSQL：`.pgbak` 逻辑备份纳入整库备份暂存目录 |
| 冷数据压缩 | 否（归档包自身 ZIP） | 支持 | 归档/备份载荷 ZIP 压缩并记录压缩率 |
| 表分区 | 文件级（月/年分片） | 支持 | PostgreSQL：`HistoryValue`/`Agg5Min`/`AggHour` 按 UTC 月 `RANGE(Ts)` 分区，自动建/清 |
| 幂等批次写入 | 支持 | 支持 | 批次账本与样本同事务 |
| 并发查询 | 否（单文件锁语义） | 支持 | 每查询独立连接、DataReader 流式游标 |
| 应用内历史复制协议 | 支持 | **不支持（false）** | PostgreSQL 主从须由 PostgreSQL 原生流复制承担（外部运维，见第 5 节） |

## 2. 统一语义

两种后端共用 `HistoryBackendContractTests` 验证：

- 查询时间范围为闭区间 `[from, to]`；聚合计算源窗口沿用左闭右开 `[from, to)`。
- 同一批同一 `(TagId,Ts)` 保留最后一条；跨批质量优先级为 `CommFailure > Bad > Uncertain > Good`，更差质量覆盖，更好质量不能洗白坏点。
- 正式样本覆盖同时间戳仿真样本并清除仿真标记；仿真样本不能覆盖已落盘正式点。
- 字符串值保存在 `Text`，不参与数值聚合；原始值、聚合值、坏质量计数、仿真计数与缺口语义保持一致。
- `WriteRawBatchAsync(batchId,...)` 的数据与批次账本同事务提交，重复批次跳过。
- `Accepted = Stored + Pending + Lost` 由 `HistoryWriterService` 与 `HistorySpool` 账目维持；后端故障时仍写本地 spool，恢复后按序补传，批次账本防止重复入库。
- **暂存完整性与故障告警（P1-7）**：spool 批次信封为 `v=2` 并携带 `sha256`（批次 ID+样本固定字段），损坏/篡改行按 `checksum_mismatch` 隔离并量化 `MissingSamples`，合法批次不受阻；`HistoryWriterService` 对磁盘满/库损坏/时钟回拨分别计数并驱动 `history_disk_full`/`history_db_corrupt`/`history_clock_rollback` 告警，写入退避与恢复时长使用单调安全时钟。SQLite 月库打开失败会释放 `DbContext` 句柄，便于保留取证后移除损坏库自动重建补传；十类 SQLite 故障注入见 [P1-7 验收记录](quality/p1-7-sqlite-history-fault-injection-acceptance-2026-12-25.md)。
- **流式优先（P1-6）**：两个后端都实现 `IHistoryStreamReader`/`IHistoryAggregateStreamReader`；上层默认使用 `HistoryQueryService.StreamSeriesAsync`（`IAsyncEnumerable<HistorySeries>`，按标签边读边分组/像素宽度降采样）与 `HistoryQueryStreams.StreamRawAsync`，报表/脚本上下文/计算重放不再直接调用物化 `QueryRawAsync`。兼容 `QueryRawAsync` 也带源点数上限（`history_query_read_limit`）与超时（`history_query_timeout`）；`/api/history` 支持显式 `resolution=Raw|FiveMinute|Hour`；并发槽与单查询单连接由 `HistoryQueryMaxConcurrent`/CostControl 共同保护。

## 3. PostgreSQL 显式可选后端（P1-5 生产化 + 生产可选准入门禁）

启用方式（显式开启；支持级别见 §0 的准入证据门禁，默认仍为 SQLite）：

```bash
History__Backend=postgresql
SCADA_SECRET_HISTORY_POSTGRES_CONNECTION_STRING="Host=...;Database=...;Username=...;Password=..."
```

连接串同样纳入 Secret Provider，文件名为 `secrets/history-postgres-connection-string`。默认仍为 SQLite，只有显式设置 `History:Backend=postgresql` 才启用该后端。

后端启动时自动建/升级结构：

- `"HistoryValue"`、`"Agg5Min"`、`"AggHour"` 为 **UTC 月 RANGE(Ts) 分区父表**，启动时预建当月与下月分区，任意月份写入时自动 `CREATE TABLE IF NOT EXISTS ... PARTITION OF`；
- 旧原型版本的普通表在同一事务内自动升级为分区父表（改名为 `__legacy` → 建分区父表/索引/按数据月份建分区 → 导入 → 删除旧表）；
- 索引组合：`PK(TagId,Ts)` 主键（反向扫描等价 `(TagId,Ts DESC)`，`LastBeforeAsync` 用 `LATERAL ... LIMIT 1` 由优化器选择主键反向 Index Scan Backward，旧月分区 `never executed`）；`IX_*_Ts_TagId (Ts,TagId)` 服务全测点时间窗聚合；`HistoryValue` 的 `(TagId,Ts DESC) INCLUDE(Value,Quality,Text,Simulated)` 覆盖索引被优化器用于单测点/多测点时间窗位图扫描（评估结论与 EXPLAIN 见验收记录）；
- 元数据表 `"HistoryAppliedBatch"`、`"PendingAggregation"`、`"AggregateState"` 与触发器把原始/5 分钟写入排入聚合待办。

能力声明（与 `PostgresHistoryBackend.Capabilities` 一致）：

- 支持原始/5 分钟/小时写入与流式查询、最后值回看、保留清理与预演、幂等批次、并发查询；
- 支持表分区（`SupportsPartitioning=true`）、冷数据压缩归档（`SupportsArchive=true`、`SupportsCompression=true`）、逻辑备份打包（`SupportsBackupPacking=true`）；
- **不支持应用内复制协议**（`SupportsReplication=false`）：`ReadReplica/ApplyReplica` 返回明确错误，主从由 PostgreSQL 原生流复制承担（外部运维方案与只读探测见第 5 节）；
- 上述 true 项均已在自动化实库测试中覆盖（见 `docs/quality/p1-5-postgresql-history-acceptance-2026-12-25.md`）。

生产化能力摘要（详细运维手册见 [postgresql-history-operations.md](postgresql-history-operations.md)）：

1. **归档**：把已结束 UTC 月的三张表导出为自描述 ZIP（`manifest.json` + 每表压缩 `COPY BINARY` 载荷），写逐表 SHA-256/行数与整包 SHA-256 校验和；自检通过才移出在线月分区。状态（Verified/Restored/Corrupt）落盘 `postgresql-packages/status.json`。归档后统一 API（`IHistoryBackend.ReadAsync/QueryRaw*/QueryAggregate*/LastBefore`、`HistoryQueryService`）按 `(TagId,Ts)` 归并在线与归档流，在线优先去重，调用方无感。
2. **归档校验/恢复**：`Verify` 复核整包哈希、载荷哈希、行数、COPY 结构；可恢复到在线库（默认拒绝覆盖已有同月数据）或指定全新数据库，并逐表回验行数与载荷 SHA-256；也可解包到目录离线排查。
3. **备份**：`.pgbak` 逻辑备份 = ZIP（`manifest.json` + 6 张表压缩 `COPY BINARY` 载荷）+ `.sha256` 侧车；同一 `REPEATABLE READ` 快照导出，创建后即自检。支持校验（离线复核文件/载荷哈希与行数，可发现整包替换与载荷篡改）、恢复到全新数据库并逐表核对行数与载荷 SHA-256、恢复演练（自动建临时库→恢复→复核→删临时库）、记录最近一次成功备份/校验/演练时间；健康聚合按 `FullBackupIntervalHours` 与 `BackupRetentionDays` 发出 `pg_history_backup_missing/overdue/expired/verify_failed` 告警。整库备份通过 `PackBackupAsync` 把 `.pgbak + .sha256` 纳入备份包，`BackupService.DrillAsync` 离线复核 `.pgbak`。
4. **保留门禁**：PostgreSQL 清理只删除已归档且校验通过的数据——原始过期月仅在 `HistoryArchiveEnabled` 且归档/校验/移出在线分区成功后计为删除；未开启归档、有待聚合窗口、归档后迟到在线数据均进入 `deferred` 保留。聚合分区仅在归档校验覆盖（行数与归档一致）时按截止点整分区 `DROP` 或分区内 `DELETE`，未归档聚合行绝不删除。
5. **查询与容量**：原始/聚合流式读取使用 Npgsql DataReader 逐行产出；归档只读流与在线流多路归并仅保留各源一行头。1000 万行实库测试中窄查询存活堆增量约 0.2 MB、180 万源行流式抽稀约 0.95 MB、超限精确查询读取 10 万行即拒绝（约 5 MB），不把全量数据装入内存。

边界与定位：PostgreSQL 已补齐归档/备份/保留/分区/流式查询，且**默认生产路径仍是 SQLite**；主从复制未在应用内实现（依赖外部 PostgreSQL 原生流复制，应用仅只读探测）。
“生产可选”不再靠文档静态宣告，而由 `PostgresProductionReadiness` 的 6 项证据门禁（72h 长稳、主从切换、PITR、SQLite→PG 迁移、双写对比、容量标定）驱动：
当前仓库不含现场证据，运行时仍为 `experimental`；在目标环境真实完成演练并写入 `data/backups/postgresql-readiness/` 后自动切换为 `production-optional`，证据过期/缺失/主版本变化自动回退。
即使准入通过也**不会**把默认后端从 SQLite 改为 PostgreSQL，更不得替换现场升级前的默认路径决策。

测试与证据：CI 的 `postgres:16` 服务容器运行契约、迁移与 P1-5 实库用例（`PostgresHistoryProductionTests`、`PostgresVsSqliteSemanticsTests`、`PostgresHistoryTenMillionTests`、`PostgresProductionAdmissionTests`）；本地另在 PostgreSQL 16.9 临时实例上完成全套定向验证与 1000 万行测试，记录见 [p1-5-postgresql-history-acceptance-2026-12-25.md](quality/p1-5-postgresql-history-acceptance-2026-12-25.md)。
生产可选门禁/工具/测试证据见 [postgresql-production-admission-acceptance-2026-12-26.md](quality/postgresql-production-admission-acceptance-2026-12-26.md)。本地未配置 `SCADA_TEST_POSTGRES` 时相关实库用例自动返回，不应当作已实测证据。50,000 行微基准仍见 [history-backend-benchmark-2026-12-25.md](quality/history-backend-benchmark-2026-12-25.md)。

## 5. PostgreSQL 主从与备份运维定位

- **主从复制不属应用能力**：`SupportsReplication=false` 保持诚实；`GetReplicaCursors/ReadReplica/ApplyReplica` 明确拒绝 SQLite 文件复制协议。生产主从采用 PostgreSQL 原生流复制（WAL 发送 + hot standby），由 DBA 配置主库 `wal_level=replica`、复制角色、`pg_hba` 复制白名单、备库 `pg_basebackup -R`、监控与 `pg_ctl promote` 切换；完整步骤与只读探测字段（`pg_is_in_recovery()`、`pg_stat_replication` 角色/备库数/同步状态/字节滞后）见 [postgresql-history-operations.md](postgresql-history-operations.md)。
- **备份与告警**：PostgreSQL 历史逻辑备份由维护中心/接口与整库备份流水线共同承担；`GET /api/maintenance/history/backend` 与运维页面显示最近成功备份时间、备份文件年龄、过期/超期/校验失败/演练失败告警。状态文件位于 `{BackupRoot}/postgresql-history/state.json`，备份文件同目录 `.pgbak` + `.sha256`。
- **能力声明纪律**：只有实现且测试覆盖的能力才置 `true`；任何未实现项（当前为应用内复制）必须保持 `false` 并在 UI 与文档标注「不支持/实验能力」，避免交付人员误以为已完整覆盖。生产可选支持级别同样只由证据门禁决定，不得手工改文档或常量绕过。

## 4. 迁移工具与准入演练工具链

`tools/Scada.HistoryMigrate` 提供：

```bash
export SCADA_HISTORY_MIGRATE_TARGET='Host=...;Database=...;Username=...;Password=...'
dotnet run --project tools/Scada.HistoryMigrate -- preflight --source data/history --report preflight.json
dotnet run --project tools/Scada.HistoryMigrate -- preview  --source data/history
dotnet run --project tools/Scada.HistoryMigrate -- migrate  --source data/history --run-id 20261224-01 --evidence-dir data/backups/postgresql-readiness
dotnet run --project tools/Scada.HistoryMigrate -- migrate  --source data/history --run-id 20261224-01 --resume
dotnet run --project tools/Scada.HistoryMigrate -- verify   --source data/history --run-id 20261224-01
dotnet run --project tools/Scada.HistoryMigrate -- rollback --source data/history --run-id 20261224-01
```

- 预检：只读检查源分片/指纹/活跃 WAL、目标 PostgreSQL 版本（≥14，已验证主版本 16）、schema CREATE 权限、目标是否为空与容量估算；输出 `checks[]` 与 `canStart`，存在 `fail` 时退出码 3 并拒绝迁移。
- 预览：统计原始/聚合分片与行数，生成源指纹，目标非空时拒绝开始。
- 迁移：只读扫描 SQLite，按 `(TagId,Ts)` 游标分批（5000 行）写入 PostgreSQL；进度表记录分片、表和最后键并实时输出进度；可 `--resume` 断点恢复，源指纹变化时拒绝恢复旧断点；异常/中断保留进度与目标数据（`Failed`），末尾校验不一致才自动清空目标并置 `RolledBack`。
- 校验：对比三张表行数及规范化行内容摘要；`migrate`/`verify` 可加 `--evidence-dir` 写 `sqlite-migration.json` 生产准入证据。
- 回滚：仅未完成/失败运行可人工回滚；`Completed` 运行不会被工具自动清除，避免误删已验收或已产生新写入的数据。

迁移工具只接受空目标库，不做 SQLite 文件复制；上线切换前仍需停机窗口、源库留存、目标库备份与回切演练，完整切换/回切步骤见 [postgresql-history-operations.md §6](postgresql-history-operations.md)。

`tools/Scada.HistoryBenchmark` 同时承担生产可选准入演练：`soak`（72h 长稳、检查点续跑）、`dual-write`（SQLite/PostgreSQL 同输入逐接口对比）、
`capacity`（容量推荐表模型）、`benchmark --evidence-dir`（固定机容量标定证据）、`readiness`（证据门禁复核）、`record-drill`（记录现场主从切换/PITR 演练）。
具体命令、阈值、证据格式见 [postgresql-history-operations.md](postgresql-history-operations.md)。
