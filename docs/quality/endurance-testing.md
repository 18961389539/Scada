# 长时间运行与故障注入测试方案（评审项 16）

本文档定义独立的长时运行/故障注入测试项目 `tests/Scada.Endurance.Tests` 的规模档位、故障注入方式、验收指标口径与 CI 分层执行策略。表中的验收指标是**建议目标**；按评审要求，需在固定测试机、固定归档频率和固定模拟器负载下完成标定后，再把正式结果回填到 `docs/quality/baseline-2026-12.md`。

## 1. 测试项目与职责

新增独立测试项目 `tests/Scada.Endurance.Tests/Scada.Endurance.Tests.csproj`，与现有 8 个测试项目并列：

| 文件 | 覆盖场景 | 故障注入 / 负载方式 |
|---|---|---|
| `LongRunningAcquisitionTests.cs` | 长时间连续采集、实时多客户端订阅、历史归档 | 按档位规模驱动仿真设备/测点持续采集；订阅 RealtimeBus 测页面实时链路延迟；校验归档账目守恒、CPU/内存稳态 |
| `NetworkInterruptionTests.cs` | 真实 Modbus TCP 链路中断与恢复；仿真通讯故障注入 | `GoOffline` 停监听并断开所有 TCP 连接、原端口 `GoOnline` 自动重连；`SimulationRuntime.InjectFault(CommFailure, 1s)` 到期自愈并验证设备隔离 |
| `DatabaseFailureTests.cs` | 历史数据库不可用期间降级与自动恢复 | `FaultInjectingHistoryDbFactory` 对真实 SQLite `HistoryDbFactory` 注入连接/磁盘异常，恢复后核对真实库逐条值与账目 |
| `HistoryRecoveryTests.cs` | 进程重启后历史 spool 自动补写与并发写入 | 故障期 spool 落盘 → 销毁写入器并新建实例 → 恢复数据库，边补写边接收新样本；核对有序、无丢失、无重复 |
| `AlarmFloodEnduranceTests.cs` | 多区域重复报警洪水耐久 | 4 区域 × 多规则多轮升/复报警；验证 ≤Warning 被洪水抑制、Critical 全部发声、首出正确、全部闭环 |
| `GatewayRecoveryTests.cs` | 网关中心离线、间歇故障与重启恢复 | 本地回环模拟中心：离线 503、连接中止、503、错误确认按周期注入；`GatewayCollectorJournal` 落盘、上传器自动重试、重启后序号连续 |
| `ControlLifecycleTests.cs` | 控制生命周期耐久 | 大量随机延迟点动；释放通信中断看门狗重试；重启恢复遗留租约。核对每租约仅一次确认释放、零重复控制 |
| `EnduranceProfile.cs` | 规模档位定义与环境变量解析 | 三档正式规模 + 提交检查用的 regression 冒烟档 |
| `EnduranceMonitor.cs` | 统一观测与验收门 | 进程 CPU、工作集采样、延迟 P95、死锁/等待超时、注入/观察故障计数、JSON/Markdown 报告 |

测试程序集禁用并行执行（`AssemblyInfo.cs`），因为 CPU/内存指标是进程级的；每个用例内部仍可并发驱动被测算子。

## 2. 三种测试规模

正式档位按**真实墙钟连续运行时长**执行（未覆盖时长时启用完整验收阈值）：

| 指标 | 小型项目 | 中型项目 | 大型项目 |
|---|---:|---:|---:|
| 设备数量 | 10 | 50 | 200 |
| 测点数量 | 1,000 | 10,000 | 50,000 |
| Web 客户端 | 2 | 10 | 30 |
| 历史归档点 | 500 | 5,000 | 20,000 |
| 连续运行 | 8 小时 | 72 小时 | 168 小时 |

固定负载口径（如需调整，须与固定测试机标定记录一并更新）：

- 模拟器采集周期默认：小型 1,000 ms、中型 2,000 ms、大型 5,000 ms；测点按设备均匀分配，在线仿真波形连续变化。
- 归档点仅前 `历史归档点` 个测点启用 `ArchiveMode.OnChange`，其余为 `None`；归档刷盘间隔 50 ms、批大小 256。
- “Web 客户端”为订阅 RealtimeBus UI 通道的客户端消费者（与 Server 的 RealtimeHub 推送页面使用同一条总线路径）；页面实时数据延迟按**采集样本时间戳 → UI 订阅端收到时间**统计，不含浏览器渲染；端到端浏览器渲染延迟需在固定测试机上另行用 Playwright 采样。
- 故障注入用例使用代表性归档点/批次规模（故障注入验证链路正确性），全量归档点数与并发由 `LongRunningAcquisitionTests` 的连续运行覆盖。

提交检查默认使用 **regression 冒烟档**（2 设备 / 40 测点 / 2 Web 客户端 / 20 归档点 / 6 秒，故障循环 2 次、报警洪水 6 轮、24 次点动），只验证功能不变量与明显回归；它不是正式验收结果。

## 3. 验收指标（建议目标与判定口径）

正式档位（`small`/`medium`/`large` 且未覆盖时长）按完整阈值判定；regression 冒烟档 CPU 采用宽松阈值（<85%），稳态内存增长门因运行过短仅记录不判定，页面实时延迟仅在采集链路用例按 <500ms 判定；冒烟档结果在报告中注明，仅用于提交检查。

| 验收项目 | 建议目标 | 测试判定口径 |
|---|---|---|
| 进程异常退出 | 0 次 | 用例结束进程存活且未收集到未处理异常/异常等待任务 |
| 非预期数据丢失 | 0 条 | 历史：`Accepted == Stored + Pending + Lost` 且 `Unaccounted == 0`，真实 SQLite 逐条核对；实时：客户端收到数一致且总线下游无丢弃；网关：服务端确认值/哈希与发送值逐批一致 |
| 非预期重复控制 | 0 次 | 每次点动恰有一次按下写入与一次成功确认释放；重试命令号互不相同；重启恢复不重新下发按下；按测点写入序列严格 `1,0,1,0...` |
| 线程死锁 | 0 次 | 主循环推进停滞检测、所有停止/等待均有超时并计为死锁；调度器与租约清零 |
| 数据库恢复 | 自动完成 | 故障期间 `Degraded=true`、样本进入 spool、`Lost=0`；撤除故障后无需人工操作自动补写，`Recoveries >= 循环数` 且恢复 `Degraded=false` |
| 网络恢复 | 自动重连 | Modbus TCP 停止监听再恢复后不重启采集引擎自动回到 `Online` 并继续出数；网关上传器自动重试到待传为 0 |
| 稳态内存增长 | 最后 24 小时增长不超过 10% | 运行 ≥ 48h：最后 24h 工作集均值相对前 24h 均值增长 ≤10%；不足 48h（含 8h 小型档）：预热后末段 25% 均值相对中前段 25% 均值增长 ≤10%（口径见 `EnduranceMonitor.ComputeSteadyStateGrowth`） |
| 正常负载 CPU | 平均低于 60% | `进程 CPU 时间增量 / (墙钟时长 × 逻辑核数)` |
| 页面实时数据延迟 | P95 低于 500ms，按约定采集周期测试 | 采集样本时间戳到 UI 订阅端收到时间的 P95；每个采集周期均产生样本 |
| 关键异常 | 全部可追踪 | 注入故障计数 == 观察到故障的计数（离线状态、降级状态、HTTP 异常/重试、`ReleaseFailed`/恢复诊断等）；异常统一登记到报告 |

补充断言：报警洪水用例要求 ≤Warning 抑制数 >0、Critical 被抑制数 ==0、全部报警恢复闭环且首出记录存在；网关用例要求重试报文与首次发送哈希一致；历史恢复用例要求时间戳单调递增且最终行数与预期完全一致。

## 4. 运行方式

### 4.1 提交检查（普通回归）

- `ci.yml` 的 `endurance-regression` 作业在每次 push/PR 运行，固定 `SCADA_ENDURANCE_SCALE=regression`，`--blame-hang-timeout 5m`，上传 `TestResults` 与冒烟报告。
- 本地等价命令（在仓库目录外调用，绕开 `global.json` 的精确 SDK 限制）：

```powershell
pwsh D:\code\scada\tools\ci\run-endurance.ps1 -Scale regression
```

### 4.2 夜间 / 发布前长时档

- 夜间：`.github/workflows/endurance.yml` 每日 02:00（北京时间，UTC 18:00）在固定自托管测试机（标签 `self-hosted, windows, scada-endurance`）运行 `small` 档 8 小时。
- 发布前：`workflow_dispatch` 选择 `medium`（72h）或 `large`（168h）；也可在固定测试机上直接执行脚本：

```powershell
# 小型档 8h
pwsh tools/ci/run-endurance.ps1 -Scale small -ReportDir TestResults/endurance
# 中型档 72h
pwsh tools/ci/run-endurance.ps1 -Scale medium -ReportDir TestResults/endurance
# 大型档 168h（需确认测试机可用磁盘/电源计划与作业时长）
pwsh tools/ci/run-endurance.ps1 -Scale large -ReportDir D:\endurance-reports
```

调试用环境变量（脚本参数透传）：`SCADA_ENDURANCE_SCALE=regression|small|medium|large`、`SCADA_ENDURANCE_DURATION_SECONDS`（覆盖连续运行秒数，拓扑不变）、`SCADA_ENDURANCE_FAULT_CYCLES`（覆盖故障循环次数）、`SCADA_ENDURANCE_REPORT_DIR`（报告目录）。覆盖时长/循环的运行标记为非正式验收，报告中仍记录实际档位与时长。

### 4.3 报告与归档

设置 `SCADA_ENDURANCE_REPORT_DIR` 后，每个用例生成 `{Scale}-{TestName}.json` 与 `.md`，包含：运行时长、CPU 平均、工作集起始/峰值/结束、稳态内存增长与窗口、延迟 P95 与样本数、死锁/未处理异常、注入/观察故障计数、全部验收门（目标/实际/结果）与用例计数明细。夜间工作流按 90 天保留 `endurance-*-report` artifact；正式标定后将汇总结果回填到 `docs/quality/baseline-2026-12.md`。

## 5. 固定测试机标定要求（正式标准确定前）

1. 固定 CPU 型号/逻辑核数、内存容量、系统盘类型（NVMe/SATA）、操作系统与 .NET SDK（10.0.401）、电源计划（高性能）、后台负载（关闭自动更新/杀毒扫描等）。
2. 冻结模拟器负载：设备数、测点数、采集周期、归档点数、归档刷盘间隔/批大小、故障注入节奏（本文第 2 节默认值）。
3. 记录并核查空载基线（同机空跑测试进程的资源占用），再执行 `small`（8h）一次；通过后再执行 `medium`（72h）/`large`（168h）作为发布前检查。
4. 若固定机与默认口径不同，更新 `EnduranceProfile` 默认值与本文档口径表，并保留标定记录；在未完成标定前，所有阈值仅作为建议目标，不得宣称已达成正式性能标准。

## 6. 测试项目门禁

`tools/ci/check-test-projects.mjs` 已扩展为三类清单校验：

- 普通测试项目（非 `*.Endurance.Tests`）必须恰好出现在两个覆盖率分片之一；
- `*.Endurance.Tests` 必须出现在 `ci.yml` 的 `endurance-regression` 冒烟清单中且不得混入覆盖率分片；
- `*.Endurance.Tests` 必须登记进 `.github/workflows/endurance.yml`，该工作流必须保留 `schedule` 定时触发并调用 `tools/ci/run-endurance.ps1`。

## 7. 验证记录

- 2026-12-21 本地 Windows 验证：`pwsh tools/ci/run-endurance.ps1 -Scale regression -Configuration Debug -ReportDir tests/Scada.Endurance.Tests/TestResults/endurance-script` 构建 0 警告 0 错误，10/10 用例通过（连续运行 3 次均通过，单次约 25–34 秒）；覆盖采集/实时订阅、Modbus TCP 断线重连、仿真通信故障、历史库故障降级恢复、进程重启 spool 补写、报警洪水、网关离线/间歇故障/重启、点动随机延迟/释放重试/重启恢复。
- `node tools/ci/check-test-projects.mjs` 通过（8 个覆盖率分片测试项目 + 1 个长时回归项目）。
- 正式 `small`（8h）/`medium`（72h）/`large`（168h）档位尚未在固定测试机上标定运行；按第 5 节要求在固定测试机执行后再回填 `baseline-2026-12.md` 并确定正式标准。