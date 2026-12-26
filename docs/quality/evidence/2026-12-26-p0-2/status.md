# P0-2 真实版本 N-1 / N-2 数据库升级验证：落地与阻断记录（2026-12-26）

> 结论先行：**三库迁移编号与模型哈希保存、兼容矩阵修复、脱敏样本生成、schema/回滚耗时门禁与真实样本升级用例已全部落地并通过正/负向探针；真实 N-1/N-2 正式版本脱敏样本尚未产生，真实版本兼容验证保持阻断。**
> 仓库至今没有对外正式交付版本（`compatibility.json.formalReleases=[]`），因此不能伪造 N-1/N-2 检查点；按 `docs/quality/data-upgrade-drill.md` 的规则，合成检查点（earliest/older/previous）不得替代真实版本验收。

## 1. 改动位置逐项核对

| 用户指定位置 | 既有基础 | 本次落地 | 证据（file:line） |
|---|---|---|---|
| `src/Scada.Data/Migrations/` | Config 35 / Runtime 35 / History 1 条迁移 | 未删改任何旧迁移；ModelSnapshot 哈希作为版本模型指纹纳入矩阵 | `manifest.py:69-82`、`compatibility.json:11-20` |
| `tools/migration-baseline/` | `analyze.py`、`manifest.py`、`check_compatibility.py`、`register-release.py` | 新增 `create-sanitized-fixture.py`（真实版脱敏样本）、`verify-schema-drill.py`（索引/默认值/触发器/记录数/关系/RPO/回滚耗时/恢复后启动门禁）；`manifest.json` 刷新到当前 35/35/1 条 | `create-sanitized-fixture.py:1-40`、`verify-schema-drill.py:1-40`、`manifest.json` |
| `tools/migration-baseline/compatibility.json` | `current` 落后 2 条并行迁移导致门禁红；`formalReleases=[]` | 修复 `current` 到实际链末，新增 `currentModelHashes`（三库 ModelSnapshot SHA-256）；`register-release.py` 按版本 commit 还原三库迁移编号与模型哈希并登记 | `compatibility.json:11-20`、`register-release.py:54-66,98-135` |
| `tests/Scada.Engine.Tests/DatabaseUpgradeDrillTests.cs` | 3 组合成检查点升级+备份恢复 | 增加恢复后再次启动、索引/默认值/触发器/记录数/关键业务关系核对、自动回滚目标 ≤300s；新增 `UpgradeFromRegisteredRealVersionFixturesDrill` 读取 `formalReleases` 末两条真实样本（样本未归档时 `[Fact(Skip=...)]` 明确跳过，不伪造通过） | `DatabaseUpgradeDrillTests.cs:70-145,336-370,371-478` |
| `docs/quality/data-upgrade-drill.md` | 合成检查点演练说明 | 补充真实版本脱敏样本生成/登记/schema 核对/RPO 与回滚耗时门禁流程及当前状态 | `data-upgrade-drill.md:35-66,102-112` |

## 2. 验收标准覆盖对照

| 验收标准 | 自动化门禁/用例 | 真机/真实版本证据要求 |
|---|---|---|
| 新库初始化通过 | `MigrationMatrixTests`（空库→最新）、`DatabaseInitializer.InitializeAsync` | `upgrade-journal.json` + `PRAGMA integrity_check` |
| N-1 升级通过 | `UpgradeFromRegisteredRealVersionFixturesDrill`（取 `formalReleases` 倒数第 1 个脱敏样本） | `docs/quality/fixtures/<N-1>-sanitized.zip` + 对应 `fixtureSha256`、模型哈希 |
| N-2 升级通过 | 同上（倒数第 2 个样本）；`check_compatibility.py --require-formal 2` 阻断发布 | `docs/quality/fixtures/<N-2>-sanitized.zip` + 对应 `fixtureSha256`、模型哈希 |
| 失败后自动恢复 | `UpgradeSafetyTests.MigrationFailureRestoresAllDatabasesAndWritesUpgradeJournal`；`verify-schema-drill.py --rollback-report` | 失败回滚演练报告 `restored=true` |
| RPO 为 0 | `upgrade-journal.json` 的 `RpoSeconds == 0`；`verify-schema-drill.py` 校验备份 Verified 且 SHA-256 与磁盘一致 | 升级前备份与 journal 归档 |
| 自动回滚时间不超过 5 分钟 | `DatabaseUpgradeContract.AutoRollbackTargetSeconds=300`；`verify-schema-drill.py --max-rollback-seconds 300` | `rollback-report.json` 的 `rollbackDurationSeconds` |
| 索引、默认值、触发器、记录数量与关键业务关系 | `VerifySchemaAndRelationsAsync` + `verify-schema-drill.py` | `schema-report.json` |
| 禁止通过删除旧迁移链解决兼容问题 | `check_compatibility.py` 校验所有已登记版本迁移仍属当前链且顺序单调；`manifest.py --check` 锁定迁移文件哈希 | 兼容矩阵与清单归档 |

## 3. 三层证据

### 3.1 代码审查（file:line）

- `tools/migration-baseline/register-release.py:54-66,98-135`：从指定 `--commit` 的 git 树还原三库末迁移 ID 与 ModelSnapshot SHA-256，登记 `migrations` / `modelHashes` / `fixtureSha256`，并校验提交存在、迁移在当前链中、顺序单调。
- `tools/migration-baseline/check_compatibility.py:31-82`：校验 `current` 与三库 `currentModelHashes` 一致、正式版本的迁移/模型哈希/脱敏库 SHA-256 齐全、`--require-formal N` 阻断。
- `tools/migration-baseline/create-sanitized-fixture.py:60-140`：在线备份复制三库，仅替换敏感文本列，保留结构/索引/默认值/触发器/行数/ID；拒绝空库或无 `__EFMigrationsHistory` 的库。
- `tools/migration-baseline/verify-schema-drill.py:110-240`：核对索引/默认值/触发器保留、行数不减、关键业务关系孤儿数为 0、RPO=0、备份 SHA-256、自动回滚 ≤300s 与恢复后再次启动幂等；缺报告即失败。
- `tests/Scada.Engine.Tests/DatabaseUpgradeDrillTests.cs:327-360,362-490`：合成与真实样本共用 schema/关系核对；真实样本用例校验 zip SHA-256、manifest 迁移编号与模型哈希，并执行升级→备份恢复→再次启动全链路。

### 3.2 独立 probe 回放

| Probe | 观测结果 |
|---|---|
| 兼容矩阵当前门禁 | 修复前 `manifest.py --check` / `check_compatibility.py` 因新增 2 条并行迁移失败；修复后 `manifest.py --check` 与 `check_compatibility.py` 退出码 0，`--require-formal 2` 明确因 `formalReleases=0` 退出码 1 |
| 登记器还原 | `register-release.py --version 1.0.0 --commit HEAD --fixture <dummy> --dry-run` 输出三库迁移编号、64 位模型哈希与 fixture SHA-256 |
| 脱敏样本正向 | `TestResults/p0-2-probe/probe.py` 生成脱敏 zip：`UserName/PasswordHash/DisplayName` 已替换，ID/行数/触发器保留 |
| schema 门禁正/负向 | 正向 2 个库通过（RPO=0、回滚 95s ≤300s、恢复后启动幂等）；删除索引 `IX_Device_AreaId` → 阻断并列出具体项；回滚 301s → 阻断 |
| 空转缺陷修复 | 初版 `collect_dir` 未识别 zip 内 `config/`、`runtime/` 子目录导致“0 个库”空转通过；修复后探针确认 2 个库实际参与核对 |

### 3.3 回归

| 命令 | 结果 |
|---|---|
| `dotnet test tests/Scada.Engine.Tests -c Release --filter FullyQualifiedName~DatabaseUpgradeDrillTests` | **3/3 通过、1 跳过**（`UpgradeFromRegisteredRealVersionFixturesDrill` 因无真实 N-1/N-2 样本明确 Skip） |
| `python tools/migration-baseline/manifest.py --check` | 通过（Config 35 / Runtime 35 / History 1，模型快照哈希一致） |
| `python tools/migration-baseline/check_compatibility.py` | 通过（当前迁移与模型哈希一致；提示正式检查点不足 2 个） |
| `python tools/migration-baseline/check_compatibility.py --require-formal 2` | 退出码 1（明确阻断：`formalReleases=0`） |
| `python -m py_compile`（4 个迁移工具） | 通过 |

## 4. 真实版本验收启动条件

1. 至少完成两次对外正式交付（N-2、N-1），每次从真实环境数据目录生成脱敏样本 `docs/quality/fixtures/<version>-sanitized.zip`。
2. 对每个正式版本运行 `register-release.py` 登记三库迁移编号、模型哈希与脱敏库 SHA-256，并确认 `check_compatibility.py --require-formal 2` 通过。
3. 在独立目录执行 `DatabaseUpgradeDrillTests.UpgradeFromRegisteredRealVersionFixturesDrill`（真实样本升级→备份恢复→恢复后再次启动）与 `verify-schema-drill.py`（含失败回滚演练报告与恢复后启动报告）。
4. 归档 `schema-report.json`、`upgrade-journal.json`、`rollback-report.json`、`restart-report.json` 到 `docs/quality/evidence/YYYY-MM-DD-P0-2/`。
