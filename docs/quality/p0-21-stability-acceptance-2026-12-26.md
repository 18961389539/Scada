# P0-21 正式稳定性测试治理与执行记录（2026-12-26）

> 历史验收时点基线：`main@d8379bda01976413cd304712d75f42ec63b432b6`（历史回归运行提交，本记录为历史验收快照）；当前统一基线：`main@faf45d8`（以 `build-info.json` 与 `docs/quality/status.md` 为准）。
> 结论先行：**8h / 72h / 168h 三档正式长稳尚未执行，未通过正式验收。**
> 本记录保留了已补齐的执行/采样/门禁代码与 regression 回归证据，同时明确列出正式启动的阻塞条件，禁止用 regression 或缩短覆盖运行替代正式结果。

## 1. 正式三档执行状态

| 档位 | 标准时长 | 固定负载 | 正式报告 | 状态 |
|---|---|---:|---|---|
| small | 8h（28,800s） | 10 设备 / 1,000 测点 / 3 客户端 | 无 | **未执行** |
| medium | 72h（259,200s） | 50 设备 / 10,000 测点 / 10 客户端 | 无 | **未执行** |
| large | 168h（604,800s） | 200 设备 / 50,000 测点 / 30 客户端 | 无 | **未执行** |

阻塞事实（逐项核验）：

1. `docs/quality/endurance/baseline-freeze.json` 的 `status` 仍为 `awaiting-dedicated-machine`，三档 `thresholds.collectionP95BaselineMsByScale` 均为 `null`。
2. 固定测试机尚未登记：缺少 `docs/quality/endurance/machine-freeze.json`；当前工作机为 Acer DK-ZHAN 650（i5-13400F，10 物理核 / 16 逻辑核，15.8 GB 内存，Windows 11 家庭版），不是连续 168h 占用的专用 `scada-endurance` runner。
3. 本机 `%ProgramData%\Scada\endurance` 不存在，`TestResults` 中也没有 `small/medium/large` 的正式 `run-report.json` 与连续 8h/72h/168h 指标流水。
4. `run-endurance.ps1` 会在正式档位结束时调用 `check-endurance-thresholds.mjs`；在基线未冻结/未标定时该门禁明确失败，系统不会把未标定运行显示为“正式验收通过”。

## 2. P0-21 测试内容与实现映射

| P0-21 测试内容 | 对应实现/场景 | 判定证据 |
|---|---|---|
| 采集连续运行 | `ContinuousAcquisitionStaysStableWithNoLossAndBoundedResources` | 跑满档位时长，账目守恒、总线/采集延迟、资源曲线 |
| 历史持续写入 | 连续采集主场景 + `HistoryDatabaseOutage...` / `RestartedWriter...` / `HistoryDatabaseLock...` | `Accepted == Stored + Lost + Pending`，真实 SQLite 核对无丢失/重复 |
| 报警持续产生和恢复 | `RepeatedAlarmFlood...` / `ThousandAlarmsWithinTenSeconds...` | 规则报警/关键报警不丢失、全部闭环；洪水系统级告警单独核对 |
| SignalR 持续连接 | C# 总线客户端 + `web/tests/endurance-latency.spec.ts` 真实浏览器 SignalR | 总线延迟、推送/渲染/端到端延迟、持续 DOM 刷新 |
| HMI 页面持续刷新 | `browser: HMI refresh and reconnect soak stays stable` | `browser-hmi-soak.json` 的 `RefreshCount`、`UnhandledPageErrors=0` |
| 数据库备份 | `BackupAndRestoreStayVerifiableDuringContinuousHistoryWrites` | 持续写入期间循环备份/校验，结束后从最新包还原 |
| 主备心跳 | `HeartbeatLeasePreventsDualPrimaryAcrossRepeatedFailovers` | 共享仲裁租约反复接管/回备，双主采样次数为 0 |
| 网关断网恢复 | `GatewaySpoolSurvivesCenterOutageIntermittentFaultsAndRestart` | 离线积压、间歇故障、重启、序号连续、确认值/哈希一致 |
| 浏览器重连 | `browser: HMI refresh and reconnect soak stays stable` + 前端 `hub-continuity/hub-reconnect-buffer/browser-crash-recovery` | 周期断网重连失败数为 0，恢复后继续刷新 |
| 设备周期性断线 | `ModbusLinkOutageAutoReconnects...` / `SimulationCommFailure...` / `PlcPowerLoss...` | 离线识别、隔离、自动重连、恢复出数 |
| 内存和句柄增长 | `EnduranceMonitor` + `metrics.jsonl` | 工作集、线程数、文件句柄数分桶单调性门禁与稳态增长 ≤10% |

新增/调整后的正式场景清单共 **16 个**（`tests/Scada.Endurance.Tests/endurance-scenarios.json`）。`EnduranceMonitor` 增加了线程、文件句柄、GC 采样及「内存持续单调增长」「线程数持续单调增长」「文件句柄持续单调增长」门禁；只有真正跑满档位时长的场景才判定资源稳态，短故障注入场景仍记录指标但不因启动抖动误判。

## 3. 指标采样与 P0-21 验收矩阵

- `tools/ci/run-endurance.ps1`：
  - 同步 `small/medium` 运行会自动拉起 `collect-endurance-metrics.ps1 -TargetPid <test pid> -StopWhenProcessExits`，测试与采样同起同止；
  - 持久化 `large` worker 每 60s 采样测试进程树；
  - 两者统一写出 `metrics/metrics.jsonl`，至少包含 `tsUtc`、`cpuSeconds`、`memoryWorkingSetBytes`、`threadCount`、`fileHandleCount`、`processRestartCount`；
  - 正式档位写报告后自动调用 `check-endurance-thresholds.mjs`，失败会把 `run-report.json` 更新为 `failed`。
- `tools/ci/check-endurance-thresholds.mjs` 在原有报告完整性、连续时长、采集 P95 基线门槛之外，输出 `p0-21-summary.json/.md`，校验十项硬指标：
  1. 非预期进程退出 = 0
  2. 未处理异常 = 0
  3. 控制命令重复执行 = 0
  4. 严重数据丢失 = 0
  5. 关键报警丢失 = 0
  6. 内存无持续单调增长且稳态增长 ≤10%
  7. 线程数无持续单调增长
  8. 文件句柄无持续单调增长
  9. 历史写入错误可追踪且可恢复（含持续写入期间备份）
  10. 主备双主 = 0
- 同时检查 `metrics.jsonl` 的时间覆盖（≥标准时长 98%）、采样空洞、进程重启计数与三资源趋势。
- `collect-endurance-metrics.ps1` 修复了历史写入速率等 `/metrics` 字段映射，缺失字段只写 `null` 并在 `pendingFields` 标注。
- `web/tests/endurance-latency.spec.ts` 新增 HMI 持续刷新 + 周期断网重连用例，输出 `browser-hmi-soak.json/.md`，可用 `SCADA_ENDURANCE_BROWSER_SOAK_SECONDS` 设为 28,800 / 259,200 / 604,800 秒。

## 4. 本次已验证证据（非正式验收）

以下均为 regression/链路验证，按规则**不得**作为 P0-21 正式通过结论：

| 验证 | 结果 | 产物/命令 |
|---|---|---|
| 16 场景报告完整性 | 通过（16/16，manifest Passed） | `TestResults/endurance-p0-21-regression-final2`；`verify-endurance-report.ps1 -RequirePassed -ExpectedCommit d8379bda`（历史验收时点基线提交） |
| 耐力测试项目单测 | **41/41 通过** | `dotnet test tests/Scada.Endurance.Tests ... --no-build`（regression 档，日志见证据目录） |
| 解决方案构建 | 0 错误（10 个既有/并发改动警告） | `dotnet build Scada.sln -c Release --no-restore` |
| 控制相关定向回归 | Engine 控制/点动用例 **71/71 通过** | `dotnet test tests/Scada.Engine.Tests ... --filter "FullyQualifiedName~Control|FullyQualifiedName~Momentary"` |
| 同步运行采样链路 | 通过（4 条 `metrics.jsonl`，含线程/句柄/重启字段） | `run-endurance.ps1 -Mode run -Scale regression -MetricsIntervalSeconds 10` |
| 持久化运行/收集链路 | 通过（17 条 `metrics.jsonl`、7 份阶段报告，collect 后 16/16 报告校验） | `-Mode start/-Mode status/-Mode collect` 短时探针 |
| 采样器独立探针 | 通过（6 条样本，目标进程退出后自动停止） | `collect-endurance-metrics.ps1 -TargetPid <pid> -StopWhenProcessExits` |
| P0-21 门槛正向/负向探针 | 通过（冻结基线+合成 16 场景报告退出码 0；`status=awaiting-dedicated-machine` 或双主=1 退出码 1） | `TestResults/p0-21-checker-probe` |
| 真实浏览器延迟 | 通过：推送 P95 2.38ms / 渲染 P95 4.5ms / 端到端 P95 114ms（119 对样本） | `TestResults/browser-latency-p0-21/browser-end-to-end-latency.json` |
| 真实浏览器 HMI 持续刷新/重连 | 通过：20.05s，刷新 73 次，重连 3 次，失败 0，未处理页面错误 0 | `TestResults/browser-latency-p0-21/browser-hmi-soak.json` |
| 冻结门禁 | 通过：16 个场景、14 个固定文件哈希一致 | `node tools/ci/check-endurance-freeze.mjs` |

归档证据目录：`docs/quality/evidence/2026-12-26-p0-21/`（`03-regression/` 为本次 regression/浏览器证据，`02-probe-replay/` 为门禁合成探针；`06-environment.json` 记录机器与工具版本）。

## 5. 正式启动与执行步骤

1. 准备专用固定 Windows runner（`[self-hosted, windows, scada-endurance]`），按 `docs/quality/endurance/formal-runbook.md` 冻结硬件、系统、SDK、时区与后台负载，写 `docs/quality/endurance/machine-freeze.json`。
2. 检出目标提交，先运行 `node tools/ci/check-endurance-freeze.mjs`。
3. 在固定机上完成三档完整标定运行，将采集 P95 回填 `baseline-freeze.json` 的 `thresholds.collectionP95BaselineMsByScale`，把 `status` 改为 `frozen`；随后用 `--update` 更新固定文件哈希。
4. 依次执行 8h（small）→ 72h（medium）→ 168h（large）**完整连续窗口**；每档保存 `run-report.json/.md`、16 个场景 JSON/MD、`manifest.json`、`metrics/metrics.jsonl`、`p0-21-summary.json/.md`。
5. 在相同的三个档位窗口设置 `SCADA_ENDURANCE_BROWSER_SOAK_SECONDS` 执行浏览器 HMI 持续刷新/重连，并归档 `browser-end-to-end-latency.json` 与 `browser-hmi-soak.json`。
6. 任意正式窗口出现中断、进程重启、空洞、场景失败、指标缺失或采集 P95 超基线 110% 时，必须归档失败证据并重新发起新的完整窗口；不得拼接中断窗口，不得以 regression/debug 输出替代。

## 6. 当前待办

- [ ] 固定测试机就位并冻结到 `machine-freeze.json`
- [ ] 三档采集 P95 基线标定并回填 `collectionP95BaselineMsByScale`
- [ ] 正式执行 small 8h 并归档 `p0-21-summary.json`
- [ ] 正式执行 medium 72h 并归档 `p0-21-summary.json`
- [ ] 正式执行 large 168h 并归档 `p0-21-summary.json`
- [ ] 三档对应时长的真实浏览器 HMI soak 证据归档
