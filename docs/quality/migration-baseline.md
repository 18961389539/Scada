# 迁移链基线（squash）决策与操作说明

> 状态：**2026-12-13 已完成基线重置**。Config / Runtime / History 三个上下文各保留 1 条基线迁移；Config 另有 2 条功能迁移（图库版本、行业包安装记录）。
> 适用：`src/Scada.Data/Migrations/Config`、`Migrations/Runtime`、`Migrations/History`。

## 1. 当前基线

| 库 | 条数 | 基线迁移 | 空库业务表数 |
|---|---:|---|---:|
| Config | 3 | `20261213121031_InitialCreate` → `20261213132231_AddHmiLibraryVersions` → `20261213135205_AddInstalledIndustryPacks` | 60 |
| Runtime | 1 | `20261213121035_InitialRuntime` | 40 |
| History | 1 | `20261213121037_InitialHistory` | 4（另有 2 个触发器） |

> 2026-12-13 在基线之上新增两个功能迁移：图库发布版本表、行业资源包安装记录。二者都不改变旧表语义。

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
3. Config / Runtime 的旧链没有自定义触发器或视图，无需补齐。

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

- 每个库单独统计迁移条数；`python tools/migration-baseline/analyze.py --warn 80` 超过 80 时 CI 失败（“迁移数量体检”）。
- 实体模型与 ModelSnapshot 的差异由 CI 的 `dotnet ef migrations has-pending-model-changes` 对 `ConfigDbContext`、`RuntimeDbContext`、`HistoryDbContext` 三个上下文分别检查（“模型差异检测”）；它与迁移数量体检是两个不同检查，不能互相替代。
- 三库迁移前回滚点（`pre-migrate-config-*`、`pre-migrate-runtime-*`、`pre-migrate-history-*`）、旧版本脱敏库升级/恢复演练与跨库读写约定见 `docs/quality/data-upgrade-drill.md`。
- 新增迁移统一使用：
  `dotnet ef migrations add <Name> --project src/Scada.Data --startup-project src/Scada.Data --context <Context> --configuration Release -o Migrations/<Area>`
- 禁止直接删除迁移或手工修改 `__EFMigrationsHistory`；如再次 squash，必须重跑本文件的等价性检查（默认值、触发器、空库新装与旧库副本验证）。
- 迁移体检命令：`python tools/migration-baseline/analyze.py`（只读）。
