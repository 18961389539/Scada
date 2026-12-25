# B5 阶段实施与验收记录（2026-12-25）

> 对应 `docs/quality/landing-plan-2026-12-25.md` 第 6 阶段（P0-2 正式性能与长期稳定性验收）。
> 本阶段完成**固定机准入、固定负载/脚本冻结、指标采样器与正式门槛门禁、执行手册**；三档正式长稳（8h/72h/168h）因固定测试机尚未就位**未执行**，不宣称性能达标。

## 1. 任务与结果总览

| 任务 | 状态 | 结果 |
|---|---|---|
| 固定机规格、配置、数据集、脚本冻结 | 完成（冻结机制） | `docs/quality/endurance/baseline-freeze.json` + 10 个固定脚本 SHA-256 + 三档固定负载指纹 + 14 个必需场景；`check-endurance-freeze.mjs` 接入 CI，`EnduranceBaselineTests.FrozenBaselineFileMatchesCode` 双重守门 |
| 13 类必需指标采集 | 完成采样链路 | `tools/ci/collect-endurance-metrics.ps1` 输出 `metrics.jsonl`（18 项字段）；`MetricsReport.cs` 补齐进程 GC 次数、线程数、CPU 秒数三项 `/metrics` 指标；未覆盖字段显式标 `null` + `pendingFields`，不伪造 |
| 正式门槛门禁 | 完成 | `tools/ci/check-endurance-thresholds.mjs`：采集 P95 ≤ 基线 110%、内存增长 ≤10%、零容忍门、连续时长、正式模式、提交号、14 场景、`metrics.jsonl` 完整性 |
| 执行手册 | 完成 | `docs/quality/endurance/formal-runbook.md`：固定机准入、标定流程、三档精确命令、归档清单、中断处理 |
| 小型 8h / 中型 72h / 大型 168h 正式运行 | **未执行** | 等待固定测试机与采集 P95 基线标定；regression 冒烟档 38/38 通过但仅作链路验证 |

## 2. 代码审查证据（file:line）

| 位置 | 审查结论 |
|---|---|
| `docs/quality/endurance/baseline-freeze.json` | 三档规模/CPU/页面延迟/负载指纹、14 场景、10 固定脚本哈希、18 项必需指标字段与采集 P95 110% 门槛；`collectionP95BaselineMsByScale` 为 `null`（待固定机标定） |
| `tools/ci/check-endurance-freeze.mjs:1-62` | 校验脚本哈希、场景清单、冻结档位与 `EnduranceBaseline.cs` 一致；`--update` 用于评审后的有意变更；接入 `.github/workflows/ci.yml` `quality-docs` |
| `tools/ci/collect-endurance-metrics.ps1:1-120` | 按固定间隔采样 `/metrics`、`/api/health`、进程 PID 变化，写入 `metrics.jsonl`；`pendingFields` 明确标注未接入字段 |
| `src/Scada.Server/Reports/MetricsReport.cs:59-65` | 新增 `scada_process_gc_gen0/1/2_total`、`scada_process_thread_count`、`scada_process_cpu_seconds_total` |
| `tools/ci/check-endurance-thresholds.mjs:1-95` | 正式门槛门禁；regression 档直接标记为“不执行正式门槛判定” |
| `tests/Scada.Endurance.Tests/EnduranceBaselineTests.cs:164-191` | `FrozenBaselineFileMatchesCode` 锁定冻结 JSON 与代码基准一致 |
| `docs/quality/endurance/formal-runbook.md` | 固定机准入条件、标定步骤、三档命令与归档规范 |

## 3. 独立 probe 回放

| Probe | 观测结果 |
|---|---|
| 固定脚本篡改 | 修改临时冻结文件中 `run-endurance.ps1` 哈希 → `check-endurance-freeze.mjs` 退出码 1 并列出具体差异 |
| 正式门槛未标定拦截 | 将 regression 报告伪装成 small 正式档 → `check-endurance-thresholds.mjs` 退出码 1，列出：稳态内存 17.2% >10%、small 采集 P95 基线未标定、缺少 `metrics.jsonl` |
| 采样器输出格式 | 3 秒短采样 → `metrics.jsonl` 合法 JSON，18 项必需字段齐全，不可达时 `metricsEndpointReachable=false` 且 `pendingFields` 明确 |

## 4. 回归证据

| 命令 | 结果 |
|---|---|
| `dotnet build Scada.sln -c Release` | 0 错误 |
| `dotnet test tests/Scada.Endurance.Tests --filter EnduranceBaselineTests` | **7/7 通过**（含固定基线守门） |
| `pwsh tools/ci/run-endurance.ps1 -Mode run -Scale regression -ReportDir TestResults/endurance-b5-final -Commit 631332e` | **38/38 通过**（含新增固定基线守门），报告完整性校验通过：14/14 场景、结论“回归冒烟（非正式验收）” |
| `node tools/ci/check-endurance-freeze.mjs`、`check-endurance-thresholds.mjs --scale regression` | 通过 |
| `python tools/ci/check-workflows.py`、`node tools/ci/check-architecture.mjs` | 通过 |

## 5. 未达成与启动条件

1. **固定测试机就位**：需专用自托管 runner `[self-hosted, windows, scada-endurance]` 并冻结硬件规格到 `docs/quality/endurance/machine-freeze.json`。
2. **采集 P95 基线标定**：固定机上跑满三档各一次后回填 `collectionP95BaselineMsByScale`，再启用 ≤110% 门槛。
3. **指标字段补齐**：`runtimeDbBytes`、`historyWriteRateRowsPerSec`、`queryP95Ms/P99Ms`、`alarmTriggerLatencyMs`、`dataDuplicateCount` 当前显式为 `null`（`pendingFields`），分别来自 C# 耐力报告/浏览器延迟报告或后续 `/metrics` 扩展；正式运行前须在固定机确认这些字段有真实来源。
4. 三档正式长稳按 `formal-runbook.md` 执行；168h 中断后必须重新发起完整连续窗口，不得以调试覆盖运行替代。
