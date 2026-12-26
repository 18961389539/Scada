# PostgreSQL 历史后端“生产可选”准入闭环实施与验收记录（2026-12-26）

> 对应任务：第 11 项「明确 PostgreSQL 何时进入生产可选」。改动范围：`src/Scada.Engine/History/Postgres*`、`tools/Scada.HistoryBenchmark`、`tools/Scada.HistoryMigrate`、`docs/postgresql-history-operations.md`。
> 本文只写实际执行并保留证据的结果。**本机没有 PostgreSQL 服务/客户端/Docker，也没有 72h 现场窗口**：代码、工具、门禁、容量模型、
> 文档与离线/单元验证已完成；6 项需要真实 PostgreSQL/现场环境采集的准入证据在本仓库基线中全部为 `missing`，因此 PostgreSQL 仍按设计保持
> `experimental`（SQLite 仍为默认后端），不虚报“已生产准入”。

## 1. 结论与生产可选条件

“PostgreSQL 何时进入生产可选”从文档静态声明改为**可执行、可复核、可回退的证据门禁**（`PostgresProductionReadiness`）：

- 运行时 `GET /api/maintenance/history/backend` 的 `experimental / supportLevel / displayName / notice / warnings` 与 `PostgresHistoryBackend.Capabilities.Experimental`
  统一由 `{BackupRoot}/postgresql-readiness/` 下的 6 个证据文件 + 当前连接 PostgreSQL 主版本 + 时钟计算；
- 6 项证据全部 `pass`、未过期且 `serverMajor` 等于当前服务器主版本 → `Experimental=false`、`SupportLevel=production-optional`、`PostgreSQL（生产可选后端）`；
  否则保持 `Experimental=true`、`SupportLevel=experimental`，并产生 `pg_production_admission_pending: 生产可选准入 N/6（...）` 警告；
- 证据删除/失败/过期（前 5 项 180 天，容量标定 365 天）/PostgreSQL 主版本升级 → 自动回退 `experimental`（fail closed）；SQLite 始终是默认后端，PostgreSQL 仍需显式 `History:Backend=postgresql`；
- 证据条目与阈值见 `docs/postgresql-history-operations.md §0`；只有真实环境执行演练并落盘证据才可准入，**不得伪造或手工编辑证据 JSON**。

## 2. 实现清单

| 位置 | 改动 |
|---|---|
| `src/Scada.Engine/History/PostgresProductionReadiness.cs`（新增） | 准入证据信封 `PostgresAdmissionEvidence`、6 项门禁定义/阈值/有效期（`field-soak-72h`、`replication-failover`、`pitr-restore`、`sqlite-migration`、`dual-write-parity`、`capacity-calibration`）、`Evaluate` 纯函数（`pass/missing/invalid/failed/expired/server-mismatch/unknown-server`）、原子写 `WriteEvidenceAsync` |
| `src/Scada.Engine/History/PostgresHistoryBackend.cs` | 构造时探测 PostgreSQL 主版本/版本；`Capabilities.Experimental` 由准入门禁推导并可经 `GetStatusAsync` 刷新（`Volatile` 字段）；公开 `ServerMajor/ServerVersion` |
| `src/Scada.Engine/History/PostgresHistoryBackend.Status.cs` | 状态接口按最新证据刷新能力声明：动态 `displayName/supportLevel/notice`、能力矩阵实验标记、`pg_production_admission_pending` 警告；无证据时行为与原“实验后端”一致 |
| `src/Scada.Engine/History/HistorySoakRunner.cs`（新增） | 72h 长稳 runner：确定性原始+5 分钟聚合写入、每 10 轮同值重放、`QueryRawAsync`/`LastBeforeAsync`/聚合回读逐字段校验、有界蓄水池延迟分布、内存峰值、每轮检查点、`--resume` 兼容校验、`ToEvidence` 生成 `soak-72h` 证据（门禁再次复核真实 72h 墙钟与零错误） |
| `src/Scada.Engine/History/HistoryDualWriteComparer.cs`（新增） | SQLite/PostgreSQL 双写对比：确定性数据集（跨 UTC 月边界、重复键/质量覆盖 Uncertain/Bad/CommFailure、文本、仿真、幂等批次重放、零计数聚合占位桶）；16 项 API 比较（原始/聚合/流式/LastBefore/聚合源窗口），规范化字段串+SHA-256 摘要+首个差异定位 |
| `src/Scada.Engine/History/PostgresCapacityPlanner.cs`（新增） | 生产容量推荐表模型：原始/聚合在线容量、WAL/天、WAL 归档、压缩备份、备库与总磁盘、起步 CPU/RAM/连接数/查询并发建议；内置小/中/大三个场景，支持自定义输入；输出明确假设与标定要求 |
| `src/Scada.Engine/History/HistoryMigrationService.cs` | 去“原型”定位；新增只读 `PreflightAsync`（源可读/活跃 WAL 提示/指纹/容量估算/目标版本≥14(已验证16)/schema CREATE 权限/目标为空）；`MigrateAsync` 进度回调、异常保留进度为 `Failed`（可 `--resume`）、校验不一致仍自动回滚、`Completed` 运行恢复时仅复核；`CreateEvidence` 输出 `sqlite-migration` 证据；`GetRunAsync` 读取起止时间供迁移报告/证据使用 |
| `tools/Scada.HistoryBenchmark/`（重写为多模式） | `CliArgs`/`BackendFactory` 公共设施；模式 `benchmark`（动态读取服务器版本、`--evidence-dir` 写 `capacity-calibration.json`）、`soak`（72h、`--resume` 检查点、`--max-cycles`、`--reset`、证据）、`dual-write`（对比报告+证据）、`capacity`（容量表 JSON）、`readiness`（门禁复核，退出码 0/3）、`record-drill`（把现场主从切换/PITR 实测指标记录为结构化证据并绑定服务器主版本） |
| `tools/Scada.HistoryMigrate/Program.cs` | `preflight/preview/migrate/verify/rollback`；`--report` 原子输出；`migrate/verify --evidence-dir` 写迁移证据；`migrate` 实时进度到 stderr；退出码 0/1/2/3 明确；`Completed` 运行拒绝 rollback；帮助文档含切换顺序 |
| `docs/postgresql-history-operations.md` | 重写为运维与生产可选准入手册：§0 支持级别/6 项门禁/证据/复核命令；§5 72h 长稳；§6 SQLite→PG 迁移与现场切换/回切；§7 双写对比；§8 主从复制/故障切换/旧主重新加入；§9 PITR 配置与演练；§10 生产容量推荐表（公式、默认假设、内置场景数值、硬件起步建议、标定方法）；§11 证据归档/评审清单；其余保留原分区/归档/备份/保留/查询/排障内容 |
| `docs/history-backends.md`、`docs/history-capacity.md`、`README.md`、`docs/quality/landing-plan-2026-12-25.md` | 更新定位表述：支持级别由证据门禁决定；迁移工具转正与准入工具链；B7-T5 状态与 D5 决策更新；链接本记录 |
| `.github/workflows/ci.yml` | `history-postgres-contract` 过滤器加入新测试类（`PostgresProductionAdmissionTests` 及 4 个纯逻辑测试类）；本机未运行 CI，实库结果以 CI 日志为准 |
| `tests/Scada.Engine.Tests/`（新增/扩展） | `PostgresProductionReadinessTests`（阈值/过期/主版本绑定/损坏证据/30+ 用例数据）、`PostgresCapacityPlannerTests`、`HistoryDualWriteComparerTests`、`HistorySoakRunnerTests`、`PostgresProductionAdmissionTests`（实库，CI 执行）、`PostgresHistoryMigrationTests` 扩展 preflight/证据断言 |

## 3. 实际执行的验证

执行环境：Windows、.NET SDK 10.0.302、`SCADA_TEST_POSTGRES` 未设置、本机无 `psql/pg_ctl/initdb/docker`。

| 检查 | 命令/范围 | 实际结果 |
|---|---|---|
| 工具构建 | `dotnet build tools/Scada.HistoryBenchmark/Scada.HistoryBenchmark.csproj -c Release -m:1 -p:BaseOutputPath=...\.artifacts\p1-11\bench\`；`tools/Scada.HistoryMigrate` 同（migrate 目录） | 均 **0 错误**（仅既有 Engine `AlarmNotificationDispatcher` 2 条 CS0649 警告） |
| 测试工程构建 | `dotnet build tests/Scada.Engine.Tests/Scada.Engine.Tests.csproj -c Release -m:1 -p:BaseOutputPath=...\tests3\` | **0 错误**（最终定向测试同目录重建后运行通过） |
| Server 构建 | `dotnet build src/Scada.Server/Scada.Server.csproj -c Release -m:1 -p:BaseOutputPath=...\server\` | **0 错误**（9 条均为既有警告；未改动 API DTO/OpenAPI 契约） |
| 定向测试 | `dotnet test tests/Scada.Engine.Tests ... --filter "PostgresProductionReadinessTests\|PostgresCapacityPlannerTests\|HistoryDualWriteComparerTests\|HistorySoakRunnerTests\|HistoryBackendContractTests\|PostgresHistoryProductionTests\|PostgresHistoryMigrationTests\|PostgresProductionAdmissionTests"`（`--no-build`） | **40/40 通过，0 失败**（日志见下）。其中 4 个新增纯逻辑测试类 + SQLite 契约测试为真实执行；`PostgresHistoryProductionTests(5)`、`PostgresHistoryMigrationTests(1)`、`PostgresProductionAdmissionTests(1)` 与 `HistoryBackendContractTests` 的 PostgreSQL 分支因 `SCADA_TEST_POSTGRES` 未设置按既有前置判断提前返回，**不计作 PostgreSQL 实库证据**（由 CI `history-postgres-contract` 执行） |
| 容量推荐表模型 | `Scada.HistoryBenchmark capacity --report docs/quality/evidence/2026-12-26-postgres-admission/capacity-recommendation.json` | 退出码 0；3 个内置场景 JSON 落盘，与运维手册 §10.2 表同源 |
| 准入基线（无证据） | `Scada.HistoryBenchmark readiness --evidence-dir <空目录> --server-major 16 --server-version 16.9 --report .../readiness-empty-baseline.json` | 退出码 **3**；`productionOptional=false`、`supportLevel=experimental`、`生产可选准入 0/6`，6 项均 `missing` |
| 准入工具链冒烟（非真实演练） | `record-drill --gate replication-failover --ok true --server-major 16 --server-version 16.9 --metric ... --fact ...` 写到临时目录后 `readiness` 复核 | `record-drill` 退出码 0；`readiness` 退出码 3，仅 `replication-failover=pass`、其余 5 项 `missing`（验证门禁/证据写入与解析；**仅为工具冒烟、指标为测试值，不是真实切换演练，未写入正式证据目录**） |
| 72h 长稳 dry-run（SQLite） | `soak --backend sqlite --duration-hours 0.0002 --tags 5 --rows-per-cycle 20 --batch 10 --interval-seconds 0.05 --report .../report.json --evidence-dir .../evidence` | 退出码 0；`completed=true, ok=true, samplesWritten=20, samplesVerified=20, errorCount=0, missingOrDuplicate=0, queryFailures=0`；证据 `ok=true` 但门禁因 `providerId=sqlite`/`plannedHours<72` 判 `invalid`（正确 fail closed） |
| 长稳检查点/续跑 | `soak --backend sqlite --duration-hours 72 --max-cycles 2 --report <file>`，随后同参数 `--resume --max-cycles 1` | 两次均退出码 3（未完成）；`cycles 2→3`、`nextSequence 24→36`、`startedAt` 保持首次值；`HistorySoakRunnerTests.ResumeContinuesSequenceAndCyclesWithoutReset` 断言计数/序列/参数不一致拒绝恢复 |
| 双写比较逻辑（SQLite×2 自测） | `HistoryDualWriteComparerTests` 3 用例 | 通过：同数据两后端 16 项全部一致 `mismatchCount=0`；注入额外行后 `raw.query` 检出不一致并给出差异；数据集确定性/覆盖字段断言通过 |
| 迁移工具 CLI | `Scada.HistoryMigrate --help` / 缺环境变量返回码（无 PG 无法执行真实 `preflight/migrate/verify`） | 帮助正常；无目标连接串返回 2；真实迁移/预检/证据路径由 `PostgresHistoryMigrationTests` 在 CI PostgreSQL 16 服务执行 |

证据文件：
- [`docs/quality/evidence/2026-12-26-postgres-admission/targeted-tests.log`](evidence/2026-12-26-postgres-admission/targeted-tests.log)（上述定向测试原始输出，40/40 通过）
- [`docs/quality/evidence/2026-12-26-postgres-admission/capacity-recommendation.json`](evidence/2026-12-26-postgres-admission/capacity-recommendation.json)（容量推荐表模型输出）
- [`docs/quality/evidence/2026-12-26-postgres-admission/readiness-empty-baseline.json`](evidence/2026-12-26-postgres-admission/readiness-empty-baseline.json)（无现场证据时 `0/6` 基线）

CI 新增/更新的 PostgreSQL 实库用例（**本次本机未执行，不声称通过**）：`PostgresProductionAdmissionTests.StatusFollowsAdmissionEvidenceAndFailsClosedWhenEvidenceMissing`
（实库证据齐全 → `production-optional`/`Experimental=false`/能力矩阵去实验标记/无 pending 警告；删除证据 → 回退实验后端）；`PostgresHistoryMigrationTests` 新增 `PreflightAsync` 各项、
目标非空阻断、`CreateEvidence` 成功/`verify` 证据字段断言；`PostgresVsSqliteSemanticsTests` 保持不变覆盖真实 PG/SQLite 语义差分（双写对比的实库版本由 CI 的 `dual-write` 未在 CI 自动跑数据面，
属运维准入演练命令，逻辑等价的语义差分由该测试覆盖）。

## 4. 尚未完成、需要现场/固定测试机完成的准入项

以下 6 项均需真实 PostgreSQL 16 环境/真实 72h 墙钟，当前仓库基线全部缺失（`readiness` 0/6 → 仍 `experimental`）；本记录不宣称已完成、也不写入伪造证据：

| 门禁 | 需要的真实环境 | 执行位置（运维手册） | 当前状态 |
|---|---|---|---|
| `field-soak-72h` | 固定测试机/现场同规格环境 + PostgreSQL 16 + 连续 72h | §5 `Scada.HistoryBenchmark soak --duration-hours 72 --evidence-dir ...` | 未执行（本机无 PG、无 72h 窗口） |
| `replication-failover` | 2 个 PostgreSQL 节点、复制角色/槽、可注入主节点故障并 `pg_promote`/`pg_rewind` | §8 演练后 `record-drill --gate replication-failover ...` | 未执行（本机无双节点 PG） |
| `pitr-restore` | 主库 WAL 归档 + 基础备份 + 独立恢复实例 | §9 演练后 `record-drill --gate pitr-restore ...` | 未执行（本机无 PG 归档恢复环境） |
| `sqlite-migration` | 现场/演练 SQLite 历史目录 +  PostgreSQL 16 空目标库 | §6 `Scada.HistoryMigrate preflight/migrate/verify ... --evidence-dir ...` | 未执行真实库（仅代码/CI 用例） |
| `dual-write-parity` | PostgreSQL 16 实例 + 临时 SQLite | §7 `Scada.HistoryBenchmark dual-write --evidence-dir ...` | 未执行真实 PG（SQLite×2 逻辑自测通过） |
| `capacity-calibration` | 目标机型 + 目标 PostgreSQL 实例 | §10.1 `Scada.HistoryBenchmark benchmark --backend postgresql --evidence-dir ...` | 未执行（默认假设值来自 P1-5 实测量级，未做本轮固定机标定） |

现场闭环步骤：按运维手册 §5～§10 真实执行并生成 6 个证据文件到 `{BackupRoot}/postgresql-readiness/`（默认 `data/backups/postgresql-readiness/`）→ 运行
`Scada.HistoryBenchmark readiness --evidence-dir ...` 退出码 0 → 刷新服务后 `GET /api/maintenance/history/backend` 应为
`experimental=false, supportLevel=production-optional, displayName=PostgreSQL（生产可选后端）`、无 `pg_production_admission_pending` 警告 → 归档评审。
在此之前，PostgreSQL 仍是显式开启的实验后端；SQLite 默认路径不变。

## 5. 边界说明

1. **不伪造现场结果**：仓库与默认 `data/backups` 不放任何准入证据；`record-drill` 只是记录器，不执行 `pg_promote`/`pg_basebackup`/PITR，真实切换与恢复由 DBA 按手册使用 PostgreSQL 原生工具执行并如实填写 `--ok` 与指标。
2. **证据绑定主版本与有效期**：升级 PostgreSQL 主版本必须重做全部 6 项演练；证据过期自动回退实验状态，不保留历史“已准入”缓存。
3. **容量表是规划模型**：默认每行 130/140 B、WAL 0.35×、压缩备份 0.25××2、1 备库、WAL 归档 14 天、安全系数 1.25 均为显式假设；必须用 `benchmark --evidence-dir`（`capacity-calibration`）实测校准；大型场景（20,000 点 @1s ×24 月 ≈ 488 TiB 集群规划）明确建议缩短在线保留/启用归档移出而非照搬。
4. **双写对比定义**：`dual-write` 是同一确定性输入分别回放 SQLite/PostgreSQL 后逐接口对比，不是生产同时双写的长期并行；生产快照全量一致性由迁移 `verify` 行数+SHA-256 摘要覆盖。
5. **未运行 CI/实库**：本机没有 PostgreSQL 客户端/服务，所有 PostgreSQL 实库用例与 CI 过滤器变更需在 CI `history-postgres-contract` 验证；若 CI 失败应以其日志为准修复，不将本记录的跳过项当作通过。
