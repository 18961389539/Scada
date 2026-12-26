# 迁移链基线（squash）决策与操作说明

> 状态：**2026-12-13 完成过基线重置**，此后在基线之上持续新增功能迁移；当前迁移链以 `tools/migration-baseline/manifest.json` 为单一事实源（有序迁移 ID、文件 SHA-256、ModelSnapshot SHA-256）。
> 适用：`src/Scada.Data/Migrations/Config`、`Migrations/Runtime`、`Migrations/History`。

## 1. 当前迁移链（2026-12-26，main@faf45d8 + 并行迁移）

| 库 | 条数 | 首 / 末迁移 | 空库业务表数 |
|---|---:|---|---:|
| Config | 35 | `20261213121031_InitialCreate` → `20261226001013_AddScriptPublicationSignature` | 62（基线空库 + 新增版本表与通知表） |
| Runtime | 35 | `20261213121035_InitialRuntime` → `20261226000937_AddScriptExecutionIsolationAudit` | 41（基线空库 + 控制命令统一模型表） |
| History | 1 | `20261213121037_InitialHistory` | 4（另有 3 个触发器） |

> 2026-12-13 重置后新增的迁移以 `manifest.json` 为准；本文条数表由 `python tools/migration-baseline/manifest.py --check` 自动核对，新增迁移时必须同步更新该表并执行 `manifest.py --update`。
> 基线重置当时 Config 为 3 条（另含图库版本、行业包安装记录两条功能迁移）、Runtime 与 History 各 1 条，旧表基线空库业务表数为 60 / 40 / 4。

> 空库业务表数不含 EF 自带的 `__EFMigrationsHistory` 与 `__EFMigrationsLock`。

迁移文件从 104 条（Config 78 + Runtime 20 + History 6）压缩为 3 条基线（Designer + 快照约 1.6 万行），随后新增 2 条功能迁移。

## 2. 重置依据

- 截至 2026-12-13 没有任何设备或现场部署；`.local` 下的演示库、预览库已全部删除，后续按需重建。
- 重置前已生成全链 SQL 存档到 `.local/migration-archive/`（gitignored，不提交）：
  - `config-full.sql`（3,178 行）
  - `runtime-full.sql`（898 行）
  - `history-full.sql`（119 行）
- 空库验证：三个上下文各应用 1 条迁移，表、索引和触发器齐全。

## 3. schema 等价性处理

重置过程中发现并修复了两类差异，后续再执行 squash 时必须同样检查：

1. **列默认值**：旧链通过 `AddColumn(..., defaultValue: ...)` 给 66 个列留下数据库默认值，重新 scaffold 的基线会丢失这些默认值。已按旧全链 SQL 在三个基线迁移中补齐：Config 55 列、Runtime 6 列、History 5 列；并用 SQLite `PRAGMA table_info` 对比确认缺失数为 0。
2. **History 触发器**：旧链包含 `HistoryValue_QueueAggregation`（原始值写入后排队 5 分钟聚合）与 `Agg5Min_QueueAggregation`（5 分钟聚合写入后排队小时聚合）。两个触发器已写入 History 基线；`HistoryDbFactory.AlignHourWindows` 仍会在运行时按 `ShiftTimeZone` 重建小时触发器。
3. Config / Runtime 的旧链没有自定义触发器或视图，无需补齐；`20261225154806_AddAuthorizationModelVersion` 起在 Config 库新增 21 个 `AuthVersion_*` 触发器，用于在权限/用户/角色/区域/设备/测点/测点依赖写入的同一事务内递增单行 `AuthorizationModelVersion.Version`（见 P0-4 授权模型改造）。

## 4. 测试同步

因旧版本升级路径不再存在，删除以下迁移专用用例（属于升级路径测试，不是放宽断言）：

- `tests/Scada.Engine.Tests/DatabaseUpgradeTests.cs`：4 个旧版本升级用例
- `tests/Scada.Engine.Tests/ScreenVersionMigrationTests.cs`：`UpgradeBackfillsOnlyTheCurrentPublicationWithoutChangingAnyScreenBytes`
- `tests/Scada.Engine.Tests/CalculationTests.cs`：`MigrationPreservesPhysicalReferencesAndRefusesDestructiveDowngrade`
- `tests/Scada.Engine.Tests/TraceabilityTests.cs`：`UpgradePreservesLegacyValuesWithoutReclassifyingThem`
- `tests/Scada.Engine.Tests/AggregationRecoveryTests.cs`：`UpgradeQueuesExistingRawAndRetainedFiveMinuteHistory`
- `tests/Scada.Server.Tests/AlarmManagementApiTests.cs`：`UpgradingFromAreaSchemaKeepsAlarmsAndRules`
- `tests/Scada.Server.Tests/HmiLayoutLifecycleTests.cs`：`OldSchemaMigrationPublishesExistingLayoutsAndSeedsHistoryWithCascade`
- `tests/Scada.Server.Tests/AreaMigrationTests.cs`：整文件删除

`DatabaseUpgradeTests.cs` 中保留当前基线的 `ProtocolMigrationPreservesZeroCpuAndSlotAndSupportsS7Tags`、`NewDemoDatabase_HasValidEditablePublishedScreenAndNonOverlappingRegisters` 和 `DemoInitializationRespectsDisabledFlagAndExistingDevices`。

## 5. 后续规则

- **单一事实源**：`python tools/migration-baseline/manifest.py --check` 校验每库有序迁移 ID、迁移与 Designer 文件哈希、ModelSnapshot 哈希、本文条数表以及 `compatibility.json.current` 一致性，不一致即阻断 CI；有意变更迁移时评审后执行 `manifest.py --update` 并同步本文条数表。
- 每个库单独统计迁移条数；`python tools/migration-baseline/analyze.py --warn 80` 超过 80 时 CI 失败（“迁移数量体检”）。
- 实体模型与 ModelSnapshot 的差异由 CI 的 `dotnet ef migrations has-pending-model-changes` 对 `ConfigDbContext`、`RuntimeDbContext`、`HistoryDbContext` 三个上下文分别检查（“模型差异检测”）；它与迁移数量体检是两个不同检查，不能互相替代。
- 三库迁移前回滚点（`pre-migrate-config-*`、`pre-migrate-runtime-*`、`pre-migrate-history-*`）、旧版本脱敏库升级/恢复演练与跨库读写约定见 `docs/quality/data-upgrade-drill.md`。
- 新增迁移统一使用：
  `dotnet ef migrations add <Name> --project src/Scada.Data --startup-project src/Scada.Data --context <Context> --configuration Release -o Migrations/<Area>`
- 禁止直接删除迁移或手工修改 `__EFMigrationsHistory`；如再次 squash，必须重跑本文件的等价性检查（默认值、触发器、空库新装与旧库副本验证）。**已经有现场数据库时禁止 squash**，必须保留兼容路径。
- **正式发布检查点登记**：每个正式版本发布时用 `tools/migration-baseline/register-release.py` 登记 `version`、`commit`、三库末迁移 ID 与脱敏三库归档 SHA-256 到 `compatibility.json.formalReleases`；登记器校验提交存在、迁移属于当前链且版本不重复。`check_compatibility.py` 额外校验登记顺序与迁移链前缀单调性。禁止为未发布版本伪造检查点。
- **发布候选门禁**：`.github/workflows/release.yml` 执行 `manifest.py --check`、`check_compatibility.py --require-formal "${{ vars.SCADA_REQUIRE_FORMAL_RELEASES || '0' }}"`、三库模型漂移检查以及 `DatabaseUpgradeDrillTests` / `UpgradeSafetyTests` / `PreMigrationBackupTests`；登记至少 2 个正式检查点后，将仓库变量 `SCADA_REQUIRE_FORMAL_RELEASES` 设为 `2` 以正式阻断 N-2/N-1 缺失。
- 迁移体检命令：`python tools/migration-baseline/analyze.py`（只读）。
