# 正式性能与长期稳定性验收执行手册（B5 / P0-2 / P0-21）

> 目标：在**固定机器、固定配置、固定脚本、固定数据集**上完成小型 8h / 中型 72h / 大型 168h 三档正式验收。
> 当前状态：**固定机尚未就位，三档正式长稳未执行**；`docs/quality/endurance/baseline-freeze.json` 仍为 `awaiting-dedicated-machine`，`thresholds.collectionP95BaselineMsByScale` 三档均为 `null`。不得将 regression 冒烟档、调试覆盖时长或开发机临时结果当作正式验收。

## 1. 固定测试机准入条件

| 项 | 要求 | 采集/固化方式 |
|---|---|---|
| 机器角色 | 专用自托管 runner，标签 `[self-hosted, windows, scada-endurance]`，不与其他构建共享 | `.github/workflows/endurance.yml` |
| 硬件规格 | CPU 型号/物理核/逻辑核、内存、系统盘型号与剩余空间固定并留档 | `run-endurance.ps1` 的 `Get-MachineConfiguration` 写入 `run-report.json.machineConfig` |
| 软件版本 | `.NET SDK 10.0.302`、Node 22、PowerShell 7.x、时区固定 | 同上；`global.json` 锁定 SDK |
| 负载口径 | 三档固定负载指纹 `9A52159B401D0B39` / `E029A5C9D64BBE42` / `EA23F1E676EAC606` | `docs/quality/endurance/baseline-freeze.json` 与 `EnduranceBaselineTests` 双重锁定 |
| 脚本与场景 | 14 个固定脚本/用例文件 SHA-256、16 个必需场景 | `node tools/ci/check-endurance-freeze.mjs` |

## 2. 固定机标定（首次执行前必做）

1. 在固定机检出目标提交，运行 `node tools/ci/check-endurance-freeze.mjs` 确认脚本/场景一致。
2. 在固定机先做一轮**标定运行**（完整覆盖该档标准时长，不覆盖 `DurationSeconds/FaultCycles`），从 `run-report.json` 与场景 `Latencies[Metric="采集延迟"].FullPeriod.P95Ms` 取该档采集 P95 基线。
3. 将三档基线回填到 `docs/quality/endurance/baseline-freeze.json` 的 `thresholds.collectionP95BaselineMsByScale`，将 `status` 改为 `frozen`，并把固定机硬件规格写入 `docs/quality/endurance/machine-freeze.json`（包含 `machineConfig` 与 `commit`）。
4. 标定完成后，正式运行门槛为采集 P95 ≤ 基线 × 1.10；未回填或 `status` 未冻结前 `check-endurance-thresholds.mjs` 会明确失败，不宣称达标。

## 3. 三档正式执行命令

```powershell
# 提交检查冒烟（秒级，非正式验收）
pwsh tools/ci/run-endurance.ps1 -Mode run -Scale regression -Configuration Release -ReportDir TestResults/endurance-regression
& ./tools/ci/verify-endurance-report.ps1 -ReportDir TestResults/endurance-regression -RequirePassed -ExpectedCommit <commit>

# 小型 8h：同步执行；脚本会自动启动进程树采样器写出 metrics/metrics.jsonl，
# 结束后执行报告完整性、阈值与 P0-21 验收矩阵门禁。
pwsh tools/ci/run-endurance.ps1 -Mode run -Scale small -Configuration Release -ReportDir TestResults/endurance-small -Commit <commit> -MetricsIntervalSeconds 60
& ./tools/ci/verify-endurance-report.ps1 -ReportDir TestResults/endurance-small -RequireAcceptance -RequirePassed -ExpectedCommit <commit>
node tools/ci/check-endurance-thresholds.mjs --report-dir TestResults/endurance-small --scale small --commit <commit>

# 中型 72h
pwsh tools/ci/run-endurance.ps1 -Mode run -Scale medium -Configuration Release -ReportDir TestResults/endurance-medium -Commit <commit> -MetricsIntervalSeconds 60
& ./tools/ci/verify-endurance-report.ps1 -ReportDir TestResults/endurance-medium -RequireAcceptance -RequirePassed -ExpectedCommit <commit>
node tools/ci/check-endurance-thresholds.mjs --report-dir TestResults/endurance-medium --scale medium --commit <commit>

# 大型 168h：独立持久化进程，脱离工作流作业生命周期；worker 每 60s 采样写入 metrics/metrics.jsonl
pwsh tools/ci/run-endurance.ps1 -Mode start -Scale large -Commit <commit> -MetricsIntervalSeconds 60
pwsh tools/ci/run-endurance.ps1 -Mode status
# ...等待 168h 完成...
pwsh tools/ci/run-endurance.ps1 -Mode collect -ReportDir TestResults/endurance-large
& ./tools/ci/verify-endurance-report.ps1 -ReportDir TestResults/endurance-large/reports -RequireAcceptance -RequirePassed -ExpectedCommit <commit>
node tools/ci/check-endurance-thresholds.mjs --report-dir TestResults/endurance-large/reports --scale large --commit <commit>
```

> `run-endurance.ps1` 在正式运行中会自动调用 `check-endurance-thresholds.mjs`；上面的手动命令用于复核/归档。正式参数未覆盖时，采样器与测试同起同止，`metrics.jsonl` 必须包含 `memoryWorkingSetBytes`、`threadCount`、`fileHandleCount`、`cpuSeconds`、`processRestartCount` 时间序列；若使用独立 `collect-endurance-metrics.ps1` 抓取 `/metrics`，缺失字段只在 `pendingFields` 标注，不得用估算值填充。

### 3.1 浏览器 HMI 持续刷新与重连补充证据

P0-21 要求 HMI 持续刷新、SignalR 持续连接与浏览器重连。`web/tests/endurance-latency.spec.ts` 同时输出真实浏览器延迟与 `browser-hmi-soak.json/.md`：

```powershell
cd D:\code\scada\web
# 默认 20s 冒烟；正式证据按档位设置为 28800 / 259200 / 604800 秒，建议在独立固定客户端上执行并归档
$env:SCADA_ENDURANCE_SCALE = 'small'
$env:SCADA_ENDURANCE_BROWSER_SOAK_SECONDS = '28800'
$env:SCADA_ENDURANCE_REPORT_DIR = 'D:\code\scada\TestResults\browser-latency'
npx playwright test tests/endurance-latency.spec.ts
```

正式 8h/72h/168h 结果必须同时留存 `browser-hmi-soak.json`（`RefreshCount`、`ReconnectCycles`、`ReconnectFailures=0`、`UnhandledPageErrors=0`），不得以默认 20s 冒烟替代。

## 4. 必须记录与归档的证据

每档报告目录包含：
- `run-report.json` / `run-report.md`：提交号、档位、标准/实际时长、验收模式与结论、机器规格、CPU、工作集、线程数、延迟全周期/最近 5 分钟 P50/P95/P99、每小时趋势、全部验收门。
- 16 个场景独立 `{Scale}-{TestName}.json/.md` 与 `manifest.json`（哈希一致），新增“持续写入期间数据库备份/校验/恢复”与“主备心跳租约反复切换零双主”。
- `metrics/metrics.jsonl`：CPU 秒、工作集/私有内存、线程数、文件句柄数、进程重启次数；服务端采样模式附带 GC 次数、数据库大小、历史写入速率、查询指标、采集超时与网关积压等可选字段。
- `p0-21-summary.json/.md`：由门槛门禁自动生成的 10 项 P0-21 验收矩阵（未通过原因、实际值、证据来源）。
- `browser-end-to-end-latency.json/.md`：真实浏览器推送/渲染/端到端延迟（由 `endurance.yml` 的 `browser-latency` 作业产出）。
- `browser-hmi-soak.json/.md`：真实浏览器 HMI 持续刷新与断网重连证据（正式窗口按档位时长执行）。
- 环境信息：固定机规格、SDK/Node/PowerShell 版本、提交号、固定脚本哈希（归档到 `docs/quality/evidence/YYYY-MM-DD-B5/`）。

## 5. 验收门槛（与方案第 2 节一致）

| 门槛 | 标准 |
|---|---|
| 进程稳定性 | 三档期间无异常退出、无进程重启 |
| 零容忍门 | 严重数据丢失 0、关键报警丢失 0、重复控制命令 0、未处理异常 0、进程崩溃 0、主备双主 0 |
| 历史连续性 | 无无法解释的时间断点（`Accepted == Stored + Pending + Lost` 且 `Unaccounted == 0`） |
| 内存 | 稳态增长 ≤10%，且分桶趋势无持续单调增长 |
| 线程/句柄 | 分桶趋势无持续单调增长（主场景与 `metrics.jsonl` 双重检查） |
| 备份/恢复 | 持续写入期间备份校验全部通过，可从最新备份还原到空目录 |
| 主备心跳 | 反复释放租约/接管/旧主回备全程双主 0 次 |
| 浏览器 | HMI 持续刷新、断网重连失败 0、页面未处理异常 0 |
| 采集 P95 | ≤ 固定机基线 × 110% |
| CPU 与页面延迟 | 小型 <40% / <300ms、中型 <60% / <500ms、大型 <70% / <1000ms |
| 失败证据 | 日志、时间点、关联 ID、复现脚本齐全 |

## 6. 中断与失败处理

- 大型 168h 测试中断（`interrupted`）后保留已产生数据，但**必须重新发起完整连续 168h 窗口**，不得拼接两段结果。
- 任何失败保留 `TestResults` 与 `metrics.jsonl` 原样归档；不得以覆盖时长/故障循环（`DurationSeconds` / `FaultCycles`）的调试运行冒充正式验收（报告会明确标记“调试运行（非正式验收）”）。
- 固定脚本或负载参数需变更时，评审后执行 `node tools/ci/check-endurance-freeze.mjs --update`，并在标定记录中说明新旧负载指纹不可直接对比。
