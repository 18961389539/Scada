# B0 阶段实施与验收记录（2026-12-25）

> 对应 `docs/quality/landing-plan-2026-12-25.md` 第 1 阶段（P0-1 迁移基线、文档一致性与版本兼容）。
> 历史验收时点基线：`main@631332e`。本记录只写已实际执行并取得三层证据（代码审查 + 独立 probe 回放 + 回归）的结果；未达成项明确保留。
> 后续变更：B1 新增运行库迁移 `20261225005529_AddPersistentAuthSessions`，清单/文档/兼容矩阵已同步为 31/30/1（共 62 条），本记录的 31/29/1 为 B0 验收时点结果。

## 1. 任务状态总览

| 任务 | 状态 | 证据摘要 | 尚未达成 |
|---|---|---|---|
| B0-T1 迁移清单生成器 | 完成 | `tools/migration-baseline/manifest.py` + `manifest.json` 基线；接入 `ci.yml` 与 `release.yml` 阻断门禁 | — |
| B0-T2 文档基线校准 | 完成 | `migration-baseline.md` 条数 31/29/1；`baseline-2026-12.md`、`roadmap.md`、`architecture.md` 过时 SDK/提交号标注校准 | — |
| B0-T3 正式检查点登记机制 | 机制完成、数据未达成 | `register-release.py` + `check_compatibility.py` 前缀单调性与 `--require-formal` 门禁；`release.yml` 可配 `SCADA_REQUIRE_FORMAL_RELEASES` | `formalReleases` 仍为空（尚无 2 个正式发布版本与脱敏库） |
| B0-T4 升级与回退演练 | 合成检查点通过 | `DatabaseUpgradeDrillTests` 3/3 + `UpgradeSafetyTests` / `PreMigrationBackupTests` 6/6 | 真实 N-2 / N-1 正式发布脱敏库尚未登记 |
| B0-T5 squash 决策 | 保持兼容链（默认安全路径） | 文档固化“已有现场库禁止 squash”；本轮未删除任何迁移 | 如确认无现场库且决定 squash，需单独评审并重跑 66 列默认值 + 2 触发器等价性检查 |

## 2. 代码审查证据（file:line）

| 位置 | 审查结论 |
|---|---|
| `tools/migration-baseline/manifest.py:1-160` | 按 Config/Runtime/History 输出有序迁移 ID、主文件与 Designer SHA-256、ModelSnapshot SHA-256；`--check` 交叉校验 `manifest.json`、`migration-baseline.md` 条数表、`compatibility.json.current` |
| `tools/migration-baseline/manifest.json` | 本阶段建立时 61 条迁移（31/29/1）的确定性基线；B1 新增 `20261225005529_AddPersistentAuthSessions` 后同步更新为 62 条（31/30/1），无时间戳字段，比对可复现 |
| `tools/migration-baseline/register-release.py:1-125` | 登记正式版本时校验 git 提交存在、迁移属于当前链、版本不重复、脱敏归档存在并计算 SHA-256；支持 `--dry-run` |
| `tools/migration-baseline/check_compatibility.py:37-60` | 新增迁移链前缀位置与登记顺序单调性校验，防止乱序/越界登记；`--require-formal N` 强制正式检查点数量 |
| `.github/workflows/ci.yml:15-44` | `quality-docs` 新增 `manifest.py --check` 阻断步骤（非 `continue-on-error`） |
| `.github/workflows/release.yml:53-70` | 发布门禁新增 `manifest.py --check`、可配置 `--require-formal`；**修复既有缺陷**：`UpgradeSafetyTests` / `PreMigrationBackupTests` 属于 `Scada.Data.Tests`，原先挂在 `Scada.Engine.Tests` 过滤命令下从未执行，现拆为独立 `dotnet test` 命令 |
| `docs/quality/migration-baseline.md:5-16,53-65` | 当前条数表、单一事实源、正式检查点登记与发布候选门禁规则 |
| `docs/quality/baseline-2026-12.md:4-5,51`、`docs/roadmap.md:4`、`docs/architecture.md:3` | 历史 SDK `10.0.401` / 提交 `a1d8c3c` 标注为历史基线；B0 验收时点基线指向 `631332e`，当前统一基线以 `build-info.json`（`d8379bd`）为准 |

## 3. 独立 probe 回放证据

| Probe | 命令 / 输入 | 观测结果 |
|---|---|---|
| P1 篡改迁移文件哈希 | 内存深拷贝 `manifest.json` 基线并替换 `Config` 首条迁移 `sha256`，调用 `check()` | 拦截：`[Config] 20261213121031_InitialCreate 的 sha256 与清单基线不一致（迁移文件被修改）` |
| P2 篡改文档声明条数 | 模拟 `doc_declared_counts()` 返回 `Runtime: 1`，调用 `check()` | 拦截：`[Runtime] 文档声明 1 条迁移，源码实际 29 条` |
| P3 正式检查点数量不足 | `python tools/migration-baseline/check_compatibility.py --require-formal 2` | 退出码 1：`要求至少 2 个正式发布检查点，实际 0 个` |
| P4 登记器正向 dry-run | `register-release.py --version 9.9.9-probe --commit 631332e --fixture tools/migration-baseline/manifest.json --dry-run` | 生成正确条目（三库末迁移 + 64 位 SHA-256），**未写入** `compatibility.json` |
| P5 登记器非法提交 | 同上但 `--commit deadbeef...` | 退出码 1：`git 提交不存在` |
| P6 登记器非法迁移 | 同上但 `--migration Config=20991231235999_NoSuchMigration` | 退出码 1：`不在当前迁移链中（禁止登记已删除/改名的迁移）` |

## 4. 回归证据

| 门禁命令 | 结果 |
|---|---|
| `python tools/migration-baseline/manifest.py --check` | 通过：31/29/1、文件与快照哈希、文档条数、兼容矩阵一致 |
| `python tools/migration-baseline/analyze.py --warn 80` | 通过：合计 61 条，各库未超阈值 |
| `python tools/migration-baseline/check_compatibility.py` | 通过并明确提示：正式检查点不足 2 个，N-2/N-1 发布验收未达成 |
| `python tools/config-doc/generate.py --check` | 通过 |
| `python tools/ci/check-workflows.py` | 通过：4 个工作流 YAML 解析正常 |
| `dotnet test tests/Scada.Engine.Tests/Scada.Engine.Tests.csproj -c Release --filter "FullyQualifiedName~DatabaseUpgradeDrillTests"` | **3/3 通过**（22 s）：`earliest` / `older` / `previous` 三套合成检查点升级与恢复，核对设备、测点、用户区域、报警规则、画面版本、未完命令与指定历史片段 |
| `dotnet test tests/Scada.Data.Tests/Scada.Data.Tests.csproj -c Release --filter "FullyQualifiedName~UpgradeSafetyTests\|FullyQualifiedName~PreMigrationBackupTests"` | **6/6 通过**（16 s）：备份写失败/锁库不改原库、迁移失败全库恢复并写升级日志、中断迁移从升级前备份恢复、备份完整性拒绝损坏文件、Runtime/History 备份前缀与清理 |

> TRX 原始结果：`%TEMP%/scada-b0/engine/drill.trx`、`%TEMP%/scada-b0/data/safety.trx`。
> 构建说明：两次 `dotnet test` 并行触发共享 `obj/Release` 的 VBCSCompiler 文件锁（CS2012），改串行后全部通过；后续 CI 门禁本就串行执行，不受影响。

## 5. B0 验收标准对照

| 方案 P0-1 验收项 | 当前状态 |
|---|---|
| 新库初始化成功 | 已有基线空库验证（`migration-baseline.md:3`）与合成 `earliest` 检查点升级回归通过 |
| N-1 / N-2 升级成功率 100%、数据校验无差异 | **合成检查点** `previous` / `older` / `earliest` 3/3 通过；**正式发布版本检查点未达成**（`formalReleases=[]`） |
| 迁移失败自动停止且不破坏原数据库 | 通过（6/6 安全用例） |
| 升级失败可以回退 | 通过（`pre-migrate-*` 备份 + 完整性校验 + 自动恢复用例） |
| 文档、迁移文件与 CI 输出完全一致 | 通过（`manifest.py --check` 阻断门禁） |
| 每个版本有明确数据库兼容声明 | 机制就绪；待首个正式发布时通过 `register-release.py` 登记 |

## 6. 阻塞与待拍板

1. **D1（是否 squash）**：本轮维持 61 条兼容链，不删除旧迁移；如确认无任何现场库，才可另起评审执行 squash 与等价性检查。
2. **D4（正式版本与脱敏库）**：首个正式发布时提供 `version`、`commit` 与包含三库的脱敏归档，执行 `register-release.py` 登记；累计 2 个正式检查点后将仓库变量 `SCADA_REQUIRE_FORMAL_RELEASES` 设为 `2`，正式启用 N-2/N-1 发布阻断。
