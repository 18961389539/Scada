# P1-17 数据库迁移矩阵与并发升级验收（2026-12-26）

## 实现摘要

| 能力 | 实现 |
| --- | --- |
| 完整迁移矩阵 | 新增 `tests/Scada.Data.Tests/MigrationMatrixTests.cs`，迁移链条数从 EF `GetMigrations()` 动态读取，避免写死 Config/Runtime/History 条数 |
| 空库 → 最新 | 三个上下文全新迁移并校验 applied/Known 一致、无待迁移、`PRAGMA quick_check=ok` |
| 初始版本 → 最新 | Config/Runtime 迁移到首个迁移后写入脱敏设备/测点/报警/命令，经真实 `DatabaseInitializer.InitializeAsync` 升级到最新 |
| 上一版本 → 最新 | Config/Runtime 迁移到 `migrations[^2]` 后升级到最新，并比较升级前后关键表行数与字段值 |
| 跨多版本升级 | Config/Runtime 从中间检查点（最多跨 5 个版本）升级到最新，核对关键数据量和关键值 |
| 中断后继续 | 逐条迁移过程中的测试中断（`DatabaseUpgradeProcessInterruptedException` 不被回滚捕获）保留 `upgrading/migrating` 日志与备份；下次启动从备份恢复并继续升级到最新 |
| 失败回滚 + 重试 | `BeforeMigrationForTest` 注入配置迁移失败→自动回滚到初始版本与原始数据；清除故障后再次启动升级成功 |
| 重复执行 | 连续多次 `InitializeAsync`：迁移数、用户、设备、站点配置不重复；Config/Runtime/History 记录 `Applied=0` 耗时快照 |
| 多实例并发启动 | 4 个独立 ServiceProvider 并发执行 `InitializeAsync`，由跨进程锁串行化；最终三库最新、只有一份迁移前备份、种子数据唯一、无重复迁移 |
| 大数据量迁移 | Config 预置 2 万行 Area 后从初始版本升级；并发只读连接持续 `SELECT COUNT(*)`，断言无读取异常、单次读延迟 <5 秒、迁移总耗时 <30 秒且行数不变 |
| 逐条迁移耗时 | EF 待迁移按 `IMigrator.MigrateAsync(migrationId)` 逐条执行，单条记录到 `DatabaseUpgradeJournal.MigrationTimings`、`DatabaseMetrics("migration.apply")`、`MigrationTelemetry.Runs[].Steps` 与 `/metrics` |

## 运行时保障

- **跨进程迁移锁**：`DatabaseMigrationLock` 在配置库旁创建 `<config.db>.migration.lock`，`FileShare.None` + advisory lock（非 macOS 额外 `FileStream.Lock`）。锁覆盖“中断恢复→生成计划/备份→运行库/配置库迁移→种子初始化”窗口；进程崩溃由 OS 释放锁，后到实例最多等待 `DatabaseUpgradeContract.MigrationLockTimeoutSeconds=120` 秒。
- **逐条事务边界**：`DatabaseInitializer.ApplyPendingMigrationsWithTimingAsync` 按迁移链顺序逐条调用 `IMigrator`，每条迁移独立计时、独立失败边界；每条迁移完成即写 `upgrade-journal.json` 的 `migration-applied` 事件与结构化耗时，避免长升级只在整库层面留下一个总耗时。
- **遥测**：`MigrationTelemetry.RecordRun` 保留本次启动按 `config` / `runtime` / `history:<文件名>` 的运行快照及每条迁移耗时；`/metrics` 新增：
  - `scada_migration_run_duration_seconds{database}`
  - `scada_migration_run_pending{database}`
  - `scada_migration_run_applied{database}`
  - `scada_migration_run_total{database}`
  - `scada_migration_step_duration_ms{database,migration}`
- **读可用性**：迁移走 SQLite WAL 与逐条事务边界，大数据量测试在迁移全程持续只读查询，验证不会长时间独占生产库。
- **历史库**：`HistoryDbFactory` 注入 `MigrationTelemetry` 并记录历史文件迁移耗时；重复打开已最新月库也记录 `applied=0` 的运行耗时。

## 测试与验证

- `MigrationMatrixTests`：**9/9 通过**（1 个空库/计时测试、3 个 checkpoint 理论用例、中断、失败重试、重复执行、并发启动、大数据量）。
- `MigrationTelemetryTests`：**3/3 通过**（含按库/逐条迁移耗时、重复覆盖语义）。
- `Scada.Data.Tests` 全量仅 2 个失败，均为并行会话未同步的既有目录/配置计数问题（`RuntimeCleanupCatalogTests`、`ModelConfigurationTests`），与迁移矩阵无关；其余（含本任务 12 项迁移矩阵/遥测测试）全部通过。
- 既有备份与升级回归：
  - `DatabaseUpgradeTests` / `ScreenVersionMigrationTests` / `DatabaseUpgradeDrillTests` / `BackupRecoveryTests`：**16/16 通过**
  - `UpgradeSafetyTests` / `PreMigrationBackupTests` / `MigrationTelemetryTests`：**8/8 通过**
- `MetricsReportTests`：**1/1 通过**（含迁移运行/逐条耗时指标）。
- `Scada.Engine`、`Scada.Server` Debug 构建：**0 错误**。

## 兼容性说明

- 旧 `upgrade-journal.json` 没有 `migrationTimings` 时反序列化为空列表，不影响读取。
- 重复执行启动时 `BeginUpgradeAsync` 无待迁移不覆盖上一份已完成日志；本轮遥测只更新内存快照。
- 未新增数据库迁移或修改模型，仅调整迁移执行、锁与观测路径。
