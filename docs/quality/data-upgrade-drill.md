# 配置库 / 运行库 / 历史库：升级、恢复演练与跨库约定

> 对应评审项 41（P1）。覆盖三个 SQLite 库：配置库（`config.db`）、运行库（`runtime.db`）、历史库（`history/raw_YYYYMM.db`、`history/agg_YYYY.db`）。
> 设计期上下文见 `src/Scada.Data/Infrastructure/DesignTimeFactories.cs`（Config / Runtime / History 各一套）。

## 1. 迁移前回滚点

每次启动升级按固定顺序执行：生成迁移计划 → 对有待迁移旧库在线备份 → 对备份做 `PRAGMA integrity_check` → 执行迁移 → 写升级日志。备份走 SQLite 在线备份接口，WAL 中已提交未 checkpoint 的页也会包含在内；备份失败、完整性检查失败或目录不可写都会中止迁移，不带着“没有回滚点”的状态升级。配置库/运行库任一迁移失败或进程在迁移中被中断，重启时会从升级前副本自动恢复整库后再重试；历史月库在单文件迁移失败时立即从 `pre-migrate-history-*` 恢复，进程中断由 SQLite 单条迁移事务回滚、下次打开继续升级。恢复后均再次执行完整性检查。

- 升级计划与全过程操作日志落在 `BackupRoot/upgrade-journal.json`（过程文件），完成的归档副本在 `BackupRoot/upgrade-logs/upgrade-*.json`，包含每次备份的路径、字节数、SHA-256、完整性检查结果、待应用迁移列表、各阶段时间与错误；升级完成/失败另写运行库 `OperationLog`（`TargetType=DatabaseUpgrade`）。
- 锁冲突、`BackupRoot` 写失败（磁盘满/I/O 错误）或锁库失败时不会修改原始库，升级中止并保留原始数据和升级前副本。
- 升级窗口内服务尚未接收请求，在线备份包含升级开始前所有已提交数据，因此**升级 RPO = 0**（升级窗口内已提交数据零丢失）；**升级 RTO 目标 = 15 分钟**，其中自动回滚目标 ≤ 5 分钟。灾难恢复从最近一次完整备份恢复时，RPO 为备份周期（默认 `FullBackupIntervalHours=168` 小时，可按现场调整），RTO 以 `BackupTool drill/restore` 实测耗时为准并记录在操作报告。

| 库 | 备份文件前缀 | 触发点 | 保留 |
|---|---|---|---|
| 配置库 | `pre-migrate-config-*.db` | `DatabaseInitializer.InitializeAsync`（`BackupBeforeMigration`） | 每前缀 5 份 |
| 运行库 | `pre-migrate-runtime-*.db` | `DatabaseInitializer.MigrateRuntimeAsync`（`BackupRuntimeBeforeMigration`） | 每前缀 5 份 |
| 历史库（按月文件） | `pre-migrate-history-<文件名>-*.db` | `HistoryDbFactory.EnsureCreated/EnsureCreatedAsync`（`BackupHistoryBeforeMigration`） | 每文件前缀 5 份 |

备份目录取 `Scada:BackupRoot`；未配置时回退到数据目录的 `backups/`（与 `history/` 同级，避免把备份文件写进历史目录被备份包当成历史库）。新装空库没有待迁移内容时不产生空备份。

## 2. 两个不同的迁移检查

两者不能互相替代，CI 都要跑：

1. **迁移数量体检**：`python tools/migration-baseline/analyze.py --warn 80` —— 统计每个上下文迁移条数，超过预算阈值失败，回答“迁移链是不是太长”。
2. **模型差异检测**：`.github/workflows/ci.yml` 的 `EF 模型漂移检查` 对 `ConfigDbContext`、`RuntimeDbContext`、`HistoryDbContext` 逐一执行 `dotnet ef migrations has-pending-model-changes` —— 实体模型与 ModelSnapshot 不一致即失败，回答“改了模型有没有补迁移”。

## 3. 升级与恢复演练

### 版本选择

- 跨版本升级矩阵覆盖**最早仍受支持版本（earliest）**、**中间旧版本（older）**与**上一正式版本（previous）**三套旧结构脱敏库，各自执行迁移演练、预迁移备份校验与完整备份恢复演练。
- P1-17 完整迁移矩阵（`MigrationMatrixTests`）动态读取三库迁移链，覆盖空库、初始版本、上一版本、跨多版本、中断续升、失败回滚后重试、重复执行、4 实例并发启动与 2 万行大数据量下的读可用性；启动窗口由配置库旁 `.migration.lock` 跨进程锁串行化，等待超时 120 秒。每次应用的单条迁移耗时写入 `upgrade-journal.json` 的 `migrationTimings`、`DatabaseMetrics("migration.apply")` 与 `MigrationTelemetry`，`/metrics` 暴露 `scada_migration_run_*` 与 `scada_migration_step_duration_ms`。详见 [P1-17 验收记录](p1-17-migration-matrix-acceptance-2026-12-26.md)。
- `tools/migration-baseline/compatibility.json` 记录当前三库最后一条迁移 `current`、三库 `ModelSnapshot.cs` 模型哈希 `currentModelHashes` 与正式发布检查点 `formalReleases`；`check_compatibility.py` 校验迁移未删除/改名、模型哈希与 `manifest.json` 一致，并在 `--require-formal 2` 时阻断 N-2/N-1 发布验收。CI 与 Release `prepare` 均执行该校验。
- 截至 2026-12-26 尚无对外正式交付版本（`formalReleases=[]`）：自动化演练仍以**基线迁移**（`20261213121031_InitialCreate` / `20261213121035_InitialRuntime`，最早仍受支持）、**基线后第 6 个迁移检查点**（older）与**评审日前最后一个迁移检查点**（2026-12-20 之前最后一条迁移，视为上一正式版本）三套旧结构脱敏库作为输入。**真实版本 N-1/N-2 尚未达成，不得宣称通过。**

### 真实版本 N-1 / N-2 样本与登记

首次正式交付后，对每个正式版本执行三步：

1. 从真实旧版本数据目录生成脱敏样本（保留结构、索引、默认值、触发器、记录数量、ID 与关键业务关系，仅替换敏感文本列）：
   ```bash
   python tools/migration-baseline/create-sanitized-fixture.py \
     --source <真实版本数据目录> --version 1.0.0 --commit <版本提交号> \
     --out docs/quality/fixtures/1.0.0-sanitized.zip
   ```
2. 登记该版本的三库迁移编号、ModelSnapshot 模型哈希（从该 commit 的 git 树还原）与脱敏库 SHA-256：
   ```bash
   python tools/migration-baseline/register-release.py --version 1.0.0 --commit <版本提交号> \
     --fixture docs/quality/fixtures/1.0.0-sanitized.zip
   python tools/migration-baseline/check_compatibility.py --require-formal 2
   ```
   `check_compatibility.py` 禁止删除或改名旧迁移：已登记版本的迁移 ID 必须仍属于当前迁移链且按版本顺序单调前进。
3. 每升级一代后执行 schema 与关系核对，并留存失败回滚与恢复后再次启动报告：
   ```bash
   python tools/migration-baseline/verify-schema-drill.py \
     --before docs/quality/fixtures/1.0.0-sanitized.zip --after <升级后数据目录> \
     --journal <数据目录>/backups/upgrade-journal.json \
     --rollback-report <失败回滚演练报告.json> --restart-report <恢复后再次启动报告.json> \
     --out docs/quality/evidence/YYYY-MM-DD-P0-2/schema-report.json
   ```
   核对范围：升级前索引/默认值/触发器全部保留、业务表记录数不减、关键业务关系孤儿数为 0、升级 `RPO=0` 且迁移前备份 SHA-256 与磁盘一致、自动回滚耗时 ≤300 秒（5 分钟）、恢复后再次启动幂等。缺失任一报告时门禁明确失败，不伪造通过。

### 自动化用例

`tests/Scada.Engine.Tests/DatabaseUpgradeDrillTests.cs`（`earliest` / `previous` 两组参数）串联：

1. 用旧检查点迁移建库，按旧结构写入脱敏样本；
2. 走真实启动路径 `DatabaseInitializer.InitializeAsync` 升级三个库，校验迁移计划、`pre-migrate-*` 回滚点（含 integrity_check 与 SHA-256）停在升级前检查点、升级日志完整且旧数据可读；
3. 逐一核对下方清单；
4. `BackupService.CreateAsync` → `VerifyAsync` → `DrillAsync` → `RestoreAsync` 到空目录，再核对同一份清单。

### 升级后核对清单

| 项目 | 核对点 |
|---|---|
| 设备 | 名称、协议地址（Host/Port）、所属区域、启用状态 |
| 测点 | 设备归属、区域、寄存器区域/地址/数据类型、缩放/单位、归档方式 |
| 用户区域 | 用户、角色、`UserRoleAssignment` 的角色与区域绑定 |
| 报警规则 | 绑定测点、阈值、等级、延时/回差、启用状态与文案 |
| 画面版本 | 流程画面与运行布局的当前发布修订/文档，`ProcessScreenVersion` / `HmiLayoutVersion` 全部历史修订及文档字节 |
| 未完命令 | `ControlRequests` 的 `Pending` 与 `Executing` 行、`LocalControlCommand` 的 `Pending` 行（编号、值、状态、尝试次数、未完成时间） |
| 指定历史片段 | 指定测点与 `[from, ts]` 时间窗内的原始采样值精确一致，窗外样本与其它测点不混入 |

### 现场演练做法

用脱敏后的库副本（不要直接拿生产库）在独立目录按上述步骤执行：先 `tools/Scada.BackupTool` 或复制库文件留存原始副本 → 启动新版本完成迁移 → 按清单人工抽查 → 再做一次完整备份、校验与恢复演练。若升级失败，用同目录的 `pre-migrate-*` 备份整库替换后回退到旧程序版本。

## 4. 跨库查询与写入约定

- **查询先分库取数，再按稳定 ID 组合**：配置库、运行库、历史库是三个独立 SQLite 文件，不做跨库 `JOIN`/`ATTACH`。需要关联时分别从各库取数，再用稳定 ID（`DeviceId`、`TagId`、`ScreenId`、请求/记录 `Id`）在内存组合；例如 `GatewayCenterService.Ingest` 分别读取配置库网关定义与运行库收件箱/流进度，再按 `GatewayId`/`StreamId` 组合。
- **跨库写操作保存阶段进度与可重试标识**：
  - 审计投递：配置库业务写入与 `AuditOutbox` 行同事务提交；运行库按 `OperationLog.SourceId = AuditOutbox.Id` 唯一索引查重；有效行投递成功后，损坏行与删除原发件箱行在同一个配置库事务提交——损坏行移入 `AuditDeadLetter` 隔离区，隔离写入失败则整批保留原行重试；修复重放继续用原发件箱行号作幂等键，重放前先确认运行库已有同日志才标记 `Resolved`。失败时保留 `Attempts`、`NextAttemptTs`、`LastError` 作为重试状态。
  - 审计隔离区：`AuditDeadLetter` 只保存损坏记录原始载荷与失败原因，不写入 `OperationLog`；查看/重放接口仅系统管理权限可访问；存在未处理记录时健康告警 `audit_outbox_dead_letters` 持续提示，处理完（`Resolved=1`）后自动消除。
  - 网关入库：运行库 `GatewayInbox` 保存认领标识与退避时间，`GatewayStream.ProcessedThrough` 保存已处理到的批次序号；历史库按 `(TagId, Ts)` 主键幂等写入。
  - 历史数据搬移/清理：按波次写入 `OperationalImport` 标记并在校验行数后才推进。
- **审计积压最老时间**：
  - `AuditOutboxHealthSnapshot` 暴露 `PendingCount` 与 `OldestPendingTs`（最老一条仍未投递的 `AuditOutbox.CreatedTs`，含退避 waiting 行；清空归 0）。
  - 健康告警 `audit_outbox_failed` 在连续失败时附带“积压 N 条，最老一条写入于 M 分钟前”。
  - `/metrics` 暴露 `scada_audit_outbox_pending`、`scada_audit_outbox_oldest_pending_timestamp_seconds`、`scada_audit_outbox_oldest_pending_age_seconds`。

## 5. 验收用例对照

| 验收要求 | 自动化用例 |
|---|---|
| 升级后逐一核对设备、测点、用户区域、报警规则、画面版本、未完命令以及指定历史片段 | `DatabaseUpgradeDrillTests.UpgradeAndRestoreDrillPreservesTheAcceptanceChecklist`（两套旧版本检查点，含备份恢复后的再核对） |
| 模拟业务提交后审计暂不可写，恢复后同一事件只落一份审计记录 | `AuditOutboxTests.BusinessCommitSurvivesUnwritableAuditThenRecoveryWritesExactlyOneAudit`（同时断言积压最老时间与清空归零） |
| 迁移前备份覆盖三库、可按前缀保留 | `PreMigrationBackupTests`（运行库/历史库备份可读、保留份数、空库不备份） |
| 备份后完整性检查、写失败/数据库锁定不破坏源库 | `UpgradeSafetyTests.BackupIntegrityCheckRejectsCorruptFileAndAcceptsValidBackup`、`UpgradeSafetyTests.BackupWriteFailureAndDatabaseLockDoNotModifyOriginalDatabase` |
| 迁移失败自动恢复、进程中断后重启恢复 | `UpgradeSafetyTests.MigrationFailureRestoresAllDatabasesAndWritesUpgradeJournal`、`UpgradeSafetyTests.InterruptedMigrationIsRecoveredFromBackupBeforeUpgradeContinues` |
| 跨版本升级矩阵（earliest / older / previous）与 RPO/RTO 记录 | `DatabaseUpgradeDrillTests.UpgradeAndRestoreDrillPreservesTheAcceptanceChecklist`（三组检查点）；`journal.AutoRollbackTargetSeconds <= 300` |
| 真实版本 N-1 / N-2 脱敏样本升级、恢复后再次启动 | `DatabaseUpgradeDrillTests.UpgradeFromRegisteredRealVersionFixturesDrill`（读取 `formalReleases` 末两条 + `fixtureSha256` + 模型哈希；样本未就绪时 `[Fact(Skip=...)]` 明确跳过，就绪后移除 Skip 严格校验） |
| 索引、默认值、触发器、记录数量、关键业务关系核对 | `DatabaseUpgradeDrillTests.VerifySchemaAndRelationsAsync` + `tools/migration-baseline/verify-schema-drill.py` |
| 失败自动恢复、RPO=0、自动回滚 ≤5 分钟与恢复后再次启动门禁 | `verify-schema-drill.py`（`--rollback-report` / `--restart-report` / `--max-rollback-seconds 300`）+ `UpgradeSafetyTests` |
| 三库迁移编号、模型哈希与禁止删除旧迁移链 | `tools/migration-baseline/manifest.py --check`、`register-release.py`、`check_compatibility.py --require-formal 2` |
| 审计积压最老时间进入健康告警 | `AuditOutboxHealthTests.WarningCarriesOldestPendingBacklogAgeAndCount` |
| 损坏审计记录不被直接删除：正常/混合/全损坏批次、隔离写入失败、写后退出重启、修复重放幂等 | `AuditOutboxTests.DrainDeliversHundredNormalRecordsWithoutQuarantine` / `MixedBatchDeliversValidRecordsAndQuarantinesTheCorruptOne` / `AllCorruptBatchQuarantinesEveryRecordAndBackgroundKeepsRunning` / `QuarantineWriteFailureKeepsOriginalOutboxRowsForRetry` / `CrashAfterRuntimeWriteThenRestartDoesNotDuplicateOperationLogs` / `RepairedDeadLetterReplayWritesExactlyOneLogPerRecord` / `ReplayRejectsUnparseablePayloadAndKeepsTheLetterUnresolved` / `InlineDeliverySkipsCorruptRowsAndLeavesQuarantineToBackground` |
| 存在未处理损坏记录时健康中心告警，处理后消除 | `AuditOutboxHealthTests.WarnsWhileUnresolvedCorruptRecordsRemainInQuarantine` |
| 隔离记录仅系统管理员可见/可重放 | `AuditDeadLetterApiTests.OnlySystemAdministratorsCanListOrReplayQuarantinedAudits` |
