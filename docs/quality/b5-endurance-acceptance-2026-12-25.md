# B5 阶段实施与验收记录（2026-12-25）

> 历史验收时点基线：`main@d8379bd`（本记录为历史验收快照，不随当前基线更新；当前统一基线见 `build-info.json` 与 `docs/quality/status.md`）。本记录中回归命令按当时统一基线提交号执行；正式三档长稳仍未执行。
> 当前统一基线：`main@faf45d8`（历史记录保留原验收时点，不改变本记录结论）。
> 对应 `docs/quality/landing-plan-2026-12-25.md` 第 6 阶段（P0-2 正式性能与长期稳定性验收）。
> 本阶段完成**固定机准入、固定负载/脚本冻结、指标采样器与正式门槛门禁、执行手册**；三档正式长稳（8h/72h/168h）因固定测试机尚未就位**未执行**，不宣称性能达标。2026-12-26 按 P0-21 补齐文件句柄/线程/内存持续增长门禁、备份与主备心跳场景、浏览器 HMI 重连补充用例及 `p0-21-summary` 验收矩阵（见文末附录）。

## 1. 任务与结果总览

| 任务 | 状态 | 结果 |
|---|---|---|
| 固定机规格、配置、数据集、脚本冻结 | 完成（冻结机制） | `docs/quality/endurance/baseline-freeze.json` + 14 个固定脚本/用例文件 SHA-256 + 三档固定负载指纹 + 16 个必需场景；`check-endurance-freeze.mjs` 接入 CI，`EnduranceBaselineTests.FrozenBaselineFileMatchesCode` 双重守门 |
| 13 类必需指标采集 | 完成采样链路 | `tools/ci/collect-endurance-metrics.ps1` 支持 `-TargetPid` 进程树采样与 `/metrics` 服务端采样，输出 CPU、工作集、线程数、文件句柄、进程重启等字段；`MetricsReport.cs` 提供 GC 次数、线程数、CPU 秒数；未覆盖字段显式标 `null` + `pendingFields`，不伪造 |
| 正式门槛门禁 | 完成 | `tools/ci/check-endurance-thresholds.mjs`：采集 P95 ≤ 基线 110%、内存增长 ≤10%、持续单调增长门、零容忍门、连续时长、正式模式、提交号、16 场景、`metrics.jsonl` 完整性，并生成 P0-21 十项验收矩阵 |
| 执行手册 | 完成 | `docs/quality/endurance/formal-runbook.md`：固定机准入、标定流程、三档精确命令、归档清单、中断处理 |
| 小型 8h / 中型 72h / 大型 168h 正式运行 | **未执行** | 等待固定测试机与采集 P95 基线标定；regression 冒烟档可运行但仅作链路验证 |

## 2. 代码审查证据（file:line）

| 位置 | 审查结论 |
|---|---|
| `docs/quality/endurance/baseline-freeze.json` | 三档规模/CPU/页面延迟/负载指纹、16 场景、14 固定脚本/用例哈希、资源时间序列必需字段与采集 P95 110% 门槛；`status=awaiting-dedicated-machine`，`collectionP95BaselineMsByScale` 为 `null`（待固定机标定） |
| `tools/ci/check-endurance-freeze.mjs:1-62` | 校验脚本哈希、场景清单、冻结档位与 `EnduranceBaseline.cs` 一致；`--update` 用于评审后的有意变更；接入 `.github/workflows/ci.yml` `quality-docs` |
| `tools/ci/collect-endurance-metrics.ps1` | 支持 `-TargetPid` 进程树采样（正式长稳同起同止）与 `/metrics` 服务端采样，记录 CPU、内存、线程、句柄、重启计数；修复历史写入速率等字段映射 |
| `src/Scada.Server/Reports/MetricsReport.cs:59-65` | 新增 `scada_process_gc_gen0/1/2_total`、`scada_process_thread_count`、`scada_process_cpu_seconds_total` |
| `tools/ci/check-endurance-thresholds.mjs` | 正式门槛门禁；regression 档直接标记为“不执行正式门槛判定”；正式档输出 `p0-21-summary.json/.md` |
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
| `pwsh tools/ci/run-endurance.ps1 -Mode run -Scale regression -ReportDir TestResults/endurance-b5-final -Commit d8379bd` | **38/38 通过**（含新增固定基线守门），报告完整性校验通过：14/14 场景、结论“回归冒烟（非正式验收）” |
| `node tools/ci/check-endurance-freeze.mjs`、`check-endurance-thresholds.mjs --scale regression` | 通过 |
| `python tools/ci/check-workflows.py`、`node tools/ci/check-architecture.mjs` | 通过 |

## 5. 未达成与启动条件

1. **固定测试机就位**：需专用自托管 runner `[self-hosted, windows, scada-endurance]` 并冻结硬件规格到 `docs/quality/endurance/machine-freeze.json`。
2. **采集 P95 基线标定**：固定机上跑满三档各一次后回填 `collectionP95BaselineMsByScale`，再启用 ≤110% 门槛。
3. **可选指标来源**：服务端 `/metrics` 采样模式中 `runtimeDbBytes`、`queryP95Ms/P99Ms`、`alarmTriggerLatencyMs`、`dataDuplicateCount` 等仍可能为 `null`（`pendingFields`）；P0-21 正式门禁只要求进程资源时间序列与场景汇总中的真实字段，不得用估算值填充。
4. 三档正式长稳按 `formal-runbook.md` 执行；168h 中断后必须重新发起完整连续窗口，不得以调试覆盖运行替代。

## 附录：P0-21 补充治理（2026-12-26）

- 新增 2 个耐力场景：持续写入期间数据库备份/校验/还原（`BackupEnduranceTests`）、主备心跳租约反复切换零双主（`HaHeartbeatEnduranceTests`），必需场景总数为 16。
- `EnduranceMonitor` 增加线程数、文件句柄与 GC 采样及「内存/线程数/文件句柄持续单调增长」门禁；`run-endurance.ps1` 在同步/持久化运行中自动采集 `metrics/metrics.jsonl`（`fileHandleCount`、`threadCount`、`memoryWorkingSetBytes`、`processRestartCount` 等）。
- `check-endurance-thresholds.mjs` 生成 P0-21 十项验收矩阵：非预期进程退出、未处理异常、控制重复执行、严重数据丢失、关键报警丢失、内存/线程/句柄持续增长、历史写入可恢复、主备双主，全部为固定零容忍/趋势门。
- 浏览器补充用例输出 `browser-hmi-soak.json/.md`，记录 HMI 持续刷新次数、断网重连循环/失败数与页面未处理异常；正式窗口需用 `SCADA_ENDURANCE_BROWSER_SOAK_SECONDS` 设置为 28800/259200/604800 秒。
- 三档正式运行仍**未执行**，阻塞条件为专用固定机未就位及 `baseline-freeze.json` 未冻结（三档采集 P95 基线为 `null`）；正式执行记录见 `docs/quality/p0-21-stability-acceptance-2026-12-26.md`。
