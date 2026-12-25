# 长时间运行与故障注入测试方案（评审项 16）

本文档定义独立的长时运行/故障注入测试项目 `tests/Scada.Endurance.Tests` 的规模档位、故障注入方式、验收指标口径与 CI 分层执行策略。表中的验收指标是**建议目标**；按评审要求，需在固定测试机、固定归档频率和固定模拟器负载下完成标定后，再把正式结果回填到 `docs/quality/baseline-2026-12.md`。

> 评审建议五的统一基准表、固定负载指纹与 12 类故障注入验收矩阵（场景 → 验收要求 → 注入方式 → 具体验收用例）见 `docs/quality/fault-injection-acceptance.md`；本文档第 2、3 节与之一致，数值唯一来源为 `tests/Scada.Endurance.Tests/EnduranceBaseline.cs`。

## 1. 测试项目与职责

新增独立测试项目 `tests/Scada.Endurance.Tests/Scada.Endurance.Tests.csproj`，与现有 8 个测试项目并列：

| 文件 | 覆盖场景 | 故障注入 / 负载方式 |
|---|---|---|
| `LongRunningAcquisitionTests.cs` | 长时间连续采集、实时多客户端订阅、历史归档 | 按档位规模驱动仿真设备/测点持续采集；设备按固定采集周期分布分配（`PollIntervalForDevice`）；驱动链叠加固定网络延迟（`NetworkLatencyDriver`）与固定变化率（`ChangeRateDriver`），计时装饰器统计采集延迟，总线装饰器统计总线延迟（发布→UI 订阅端消费）；校验归档账目守恒、CPU/内存稳态 |
| `NetworkInterruptionTests.cs` | 真实 Modbus TCP 链路中断与恢复；仿真通讯故障注入 | `GoOffline` 停监听并断开所有 TCP 连接、原端口 `GoOnline` 自动重连；`SimulationRuntime.InjectFault(CommFailure, 1s)` 到期自愈并验证设备隔离 |
| `PowerLossFaultTests.cs` | PLC 突然断电隔离 | 3 台仿真设备中设备 1 经 `PowerCutDriver` 注入断电异常并断连，其余设备在故障循环内持续采集；复电后设备 1 自动恢复 |
| `DatabaseFailureTests.cs` | 历史数据库不可用期间降级与自动恢复 | `FaultInjectingHistoryDbFactory` 对真实 SQLite `HistoryDbFactory` 注入连接/磁盘异常，恢复后核对真实库逐条值与账目 |
| `StorageFaultTests.cs` | 数据库锁定（SQLITE_BUSY）暂存补传；磁盘写满（SQLITE_FULL）告警并受控降级 | `FaultInjectingHistoryStore` 按模式抛出 SQLITE_BUSY/SQLITE_FULL；锁定时验证 spool 暂存、解锁后逐条核对真实 SQLite 零丢失零重复；写满时同时令 spool 可用空间为 0，验证 `SystemWatch` 告警 `history_writer_degraded`、内存缓冲有界、`HistoryLossLog` 明确记录损失、`Unaccounted=0`、恢复后继续写入 |
| `HistoryRecoveryTests.cs` | 进程重启后历史 spool 自动补写与并发写入 | 故障期 spool 落盘 → 销毁写入器并新建实例 → 恢复数据库，边补写边接收新样本；核对有序、无丢失、无重复 |
| `AlarmFloodEnduranceTests.cs` | 多区域重复报警洪水耐久 | 4 区域 × 多规则多轮升/复报警；验证 ≤Warning 被洪水抑制、Critical 全部发声、首出正确、全部闭环 |
| `GatewayRecoveryTests.cs` | 网关中心离线、间歇故障与重启恢复 | 本地回环模拟中心：离线 503、连接中止、503、错误确认按周期注入；`GatewayCollectorJournal` 落盘、上传器自动重试、重启后序号连续 |
| `ControlLifecycleTests.cs` | 控制生命周期耐久 | 大量随机延迟点动；释放通信中断看门狗重试；重启恢复遗留租约。核对每租约仅一次确认释放、零重复控制 |
| `EnduranceBaseline.cs` / `EnduranceBaselineTests.cs` | 三档统一基准表、固定负载参数与负载指纹 | 定义每档规模、时长、CPU/内存/页面实时延迟阈值、零容忍门、采集周期分布、历史存储比例、变化率、数据库初值与模拟网络延迟；`EnduranceBaselineTests` 锁定三档数值、指纹、设备周期分配与 `EnduranceMonitor` 验收门名称/目标 |
| `EnduranceWorkload.cs` | 固定负载驱动装饰器 | `NetworkLatencyDriver` 在每次 `ReadAsync` 注入固定延迟；`ChangeRateDriver` 首轮透传、之后按 `(cycle*31 + tagId*17) % 100 < 变化率` 仅让固定比例测点取新值；`WorkloadDriverFactory` 组合两者 |
| `EnduranceProfile.cs` | 规模档位定义与环境变量解析 | 三档正式规模 + 提交检查用的 regression 冒烟档；提供基准/固定负载属性与 `PollIntervalForDevice` |
| `EnduranceMonitor.cs` | 统一观测与验收门 | 进程 CPU、工作集采样、按指标分类的延迟统计（蓄水池抽样全周期 + 最近 5 分钟固定桶直方图 + 每小时趋势）、死锁/等待超时、注入/观察故障计数、JSON/Markdown 报告；写入基准与负载计数器；拆分「未处理异常」「进程崩溃」两门；CPU 与端到端延迟门按档位阈值判定 |
| `LatencyStatistics.cs` / `LatencyStatisticsTests.cs` | 延迟统计引擎与统计验收 | Algorithm R 蓄水池抽样（20 万条容量，记录原始总数/实际抽样数与精确最大值）；100 万条已知分布 P95 误差验证、前半段高延迟注入验证、长时内存有界验证 |
| `BackupEnduranceTests.cs` | 持续写入期间数据库备份与恢复 | 真实 SQLite 历史写入器持续落盘时按档位循环 `BackupService.CreateAsync`、`VerifyAsync`，结束后从最新包还原到空白目录并核对历史库无丢失/无重复 |
| `HaHeartbeatEnduranceTests.cs` | 主备心跳与零双主 | 两个 `HaCoordinator` 共享第三方文件仲裁，按档位循环执行“主机停机释放租约 → 备机接管 → 旧主机重启回备机”，高频采样双方角色，双主次数必须为 0 |
| `web/tests/endurance-latency.spec.ts` | 真实浏览器端到端延迟 + HMI 刷新/重连 | 真实 Scada.Server + 仿真设备 + 真实 Chromium/Edge 页面；测量推送/渲染/端到端延迟并输出 `browser-end-to-end-latency.json/.md`；另执行 HMI 持续刷新与周期性断网重连，输出 `browser-hmi-soak.json/.md`（可用 `SCADA_ENDURANCE_BROWSER_SOAK_SECONDS` 设置为正式档位时长） |

测试程序集禁用并行执行（`AssemblyInfo.cs`），因为 CPU/内存指标是进程级的；每个用例内部仍可并发驱动被测算子。

## 2. 三种测试规模与统一验收基准

正式档位按**真实墙钟连续运行时长**执行（未覆盖时长时启用完整验收阈值），三档验收指标统一取自 `EnduranceBaseline.For(scale)`（与 `docs/quality/fault-injection-acceptance.md` 一致）：

| 指标 | 小型设备 | 中型产线 | 大型项目 |
|---|---:|---:|---:|
| 设备数量 | 10 | 50 | 200 |
| 测点数量 | 1,000 | 10,000 | 50,000 |
| 实时客户端（Web 客户端） | 3 | 10 | 30 |
| 历史存储比例（归档测点） | 50%（500 点） | 50%（5,000 点） | 50%（25,000 点） |
| 测点采集周期分布 | 500ms×30% + 1000ms×50% + 2000ms×20% | 1000ms×30% + 2000ms×40% + 5000ms×30% | 2000ms×20% + 5000ms×40% + 10000ms×40% |
| 测点变化率 | 20% | 20% | 20% |
| 历史数据库初始规模 | 0 行 | 0 行 | 0 行 |
| 模拟网络延迟 | 5 ms | 10 ms | 20 ms |
| 负载指纹 | `9A52159B401D0B39` | `E029A5C9D64BBE42` | `EA23F1E676EAC606` |
| 持续运行 | 8 小时 | 72 小时 | 168 小时 |
| 平均 CPU | ＜40% | ＜60% | ＜70% |
| 稳态内存增长 | ≤10% | ≤10% | ≤10% |
| 页面实时延迟 P95 | ＜300 ms | ＜500 ms | ＜1000 ms |
| 未解释数据丢失 | 0 | 0 | 0 |
| 重复控制 | 0 | 0 | 0 |
| 未处理异常 | 0 | 0 | 0 |
| 进程崩溃 | 0 | 0 | 0 |

固定负载口径（如需调整，须与固定测试机标定记录一并更新，并同步更新 `EnduranceBaseline` 与上方指纹）：

- **采集周期分布**：设备按表格占比分配到不同采集周期（小型 3 台 500ms / 5 台 1000ms / 2 台 2000ms；中型 15 台 1000ms / 20 台 2000ms / 15 台 5000ms；大型 40 台 2000ms / 80 台 5000ms / 80 台 10000ms），测点按设备均匀分配，在线仿真波形连续变化。按占比加权后小/中/大型理论采样速率不同，报告记录分布文本与加权平均周期。
- **历史存储比例与变化率**：仅前 50% 测点启用 `ArchiveMode.OnChange`，其余为 `None`；`ChangeRateDriver` 首轮透传全部真实样本，之后按 `(cycle*31 + tagId*17) % 100 < 20` 仅让 20% 测点取新值、其余返回旧值，使归档写入速率稳定在理论值（小/中/大型分别约 120 / 560 / 1,100 行/秒）。归档写入参数在用例中固定为 `ArchiveFlushIntervalMs=50`、`ArchiveBatchSize=256`、`HistoryMemoryMaxRecords=200,000`、`HistoryMemoryMaxBytes=128MB`、`HistorySpoolMaxBytes=256MB`（见 `LongRunningAcquisitionTests`），不同版本不得随意调整。
- **模拟网络延迟**：`NetworkLatencyDriver` 在每次 `IDeviceDriver.ReadAsync` 外层注入固定延迟（5 / 10 / 20 ms），模拟工业现场链路时延。
- **历史数据库初始规模**：每轮从 0 行空历史库开始，排除旧数据规模差异对写入吞吐的影响。
- **负载指纹**：报告计数器输出 `负载指纹`（对档位规模、时长、采集周期分布、归档比例、变化率、数据库初值与网络延迟做 SHA-256 前 8 字节十六进制大写）；跨版本对比结果前先核对指纹，指纹不同即负载口径已变、结果不可直接比较。
- “实时客户端”为订阅 RealtimeBus UI 通道的客户端消费者（与 Server 的 RealtimeHub 推送页面使用同一条总线路径）；该路径只测**总线延迟**（发布→订阅端消费），不再把“采集样本时间戳 → UI 订阅端收到时间”的混合差值标成“页面实时数据延迟”。页面侧推送/渲染/端到端延迟由真实浏览器用例单独测量、单独出报告，其中**页面实时延迟 P95** 验收门取端到端口径并按档位阈值（300 / 500 / 1000 ms）判定。
- 故障注入用例使用代表性归档点/批次规模（故障注入验证链路正确性），全量归档点数与并发由 `LongRunningAcquisitionTests` 的连续运行覆盖。

### 2.1 延迟指标口径与统计方法（评审项 07）

五个延迟指标按测量范围拆分，报告不得混用名称：

| 指标 | 测量范围 | 建议目标 | 测量位置 |
|---|---|---|---|
| 采集延迟 | 驱动读取开始 → 采集完成（样本时间戳） | 按协议制定（报告仅记录） | `LongRunningAcquisitionTests` 的 `TimingDriverFactory` 包裹 `IDeviceDriver.ReadAsync` |
| 总线延迟 | `RealtimeBus.Publish` 入口 → UI 订阅端消费 | P95 < 50 ms | `LatencyProbeBus` 在发布时记录时间戳、订阅端消费时计算差值（不含 SignalR、浏览器与渲染） |
| 推送延迟 | 服务端经 WebSocket 发出 → 浏览器 WebSocket 收到 | P95 < 200 ms | `web/tests/endurance-latency.spec.ts`：WebSocket 代理在服务端帧到达时打 Node 高分辨率时钟时间戳，浏览器 `message` 事件解析后回执到同一进程计时 |
| 渲染延迟 | 浏览器收到推送 → 页面 DOM 更新 | P95 < 100 ms | 浏览器内 WebSocket 探针 + 测点行 `MutationObserver`（RealtimeView 在 `requestAnimationFrame` 刷新表格） |
| 端到端延迟 | 采集完成时间戳（`TagValue.ts`）→ 页面 DOM 显示 | 按档位：小型 P95 < 300 ms / 中型 < 500 ms / 大型 < 1000 ms（页面实时延迟验收门） | 浏览器 DOM 变更时间减去样本 `ts` |

统计方法（实现见 `tests/Scada.Endurance.Tests/LatencyStatistics.cs`）：

- **全周期**：每个指标独立使用标准蓄水池抽样（Algorithm R，容量默认 200,000 条），第 n 个样本以 `capacity/n` 的概率替换池内随机样本；池内始终是全量数据的均匀随机样本，长时间运行不会偏向最近数据。同时精确记录原始总样本数、实际抽样数（蓄水池容量）与最大值；P50/P95/P99 使用近邻秩（nearest-rank）。
- **最近 5 分钟**：30 个 10 秒滚动桶，每桶一个固定内存对数线性直方图（相对桶宽 1%，3600 个 int 桶，约 14 KB）；按窗口合并桶计数求 P50/P95/P99，最大值为桶内精确最大值。即使早期注入过异常，5 分钟窗口也能与全周期分开反映当前状态。
- **每小时趋势**：按小时分桶的固定内存直方图，默认最多保留 200 个小时桶（覆盖 168h 档位），超出后淘汰最旧小时，内存不随运行时长增长。
- **内存有界**：全周期蓄水池固定 20 万条（约 1.6 MB/指标），滚动窗口固定 30 个直方图，小时趋势桶数有上限；报告同时输出 `TotalSamples`（原始总样本数）与 `SampledSamples`（实际参与统计的样本数/窗口总数）。长时记录路径不随样本数产生堆分配。
- **报表字段**：`EnduranceMetrics.Latencies` 按 `采集延迟/总线延迟/推送延迟/渲染延迟/端到端延迟/报警触发延迟` 分条输出 `Metric`、`MeasurementScope`、`Target`、`FullPeriod`、`Last5Minutes`、`HourlyTrend`；Markdown 报告渲染“延迟指标（全周期 / 最近 5 分钟）”与“每小时延迟趋势”两张表，明确写明总线延迟不含 SignalR/浏览器/渲染、与页面延迟口径不同。
- **验收用例**：① 100 万条 `U(0,1000)ms` 已知分布样本验证全周期与最近 5 分钟 P95 相对误差 ≤5%（理论 P95=950ms）；② 前半段注入 200ms 高延迟、后半段 45 万条低延迟后，全周期 P95 仍落在高延迟区（旧的随机槽位覆盖算法会指数级遗忘早期样本），最近 5 分钟与后续小时趋势显示已恢复；③ 100 万条稳态记录堆分配 <8KB，跨 400 小时后小时桶数不超过上限、蓄水池容量固定；④ 报告字段与 Markdown/JSON 明确区分总线延迟与页面延迟。

提交检查默认使用 **regression 冒烟档**（2 设备 / 40 测点 / 2 Web 客户端 / 20 归档点 / 6 秒，故障循环 2 次、报警洪水 6 轮、24 次点动），只验证功能不变量与明显回归；它不是正式验收结果。

## 3. 验收指标（建议目标与判定口径）

正式档位（`small`/`medium`/`large` 且未覆盖时长）按完整阈值判定：平均 CPU 按档位取 `CpuPercentLimit`（小型 <40%、中型 <60%、大型 <70%），页面实时延迟（端到端）P95 按档位取 `PageRealtimeP95LimitMs`（小型 <300 ms、中型 <500 ms、大型 <1000 ms），零容忍门（未解释数据丢失 / 重复控制 / 未处理异常 / 进程崩溃）全部要求 0；regression 冒烟档 CPU 采用宽松阈值（<85%），稳态内存增长门因运行过短仅记录不判定；采集链路用例的总线延迟按 P95 < 50 ms 判定，冒烟档结果在报告中注明，仅用于提交检查。

| 验收项目 | 建议目标 | 测试判定口径 |
|---|---|---|
| 稳态内存增长 | ≤10% 且无持续单调增长 | 运行 ≥ 48h：最后 24h 工作集均值相对前 24h 均值增长 ≤10%；不足 48h（含 8h 小型档）：预热后末段 25% 均值相对中前段 25% 均值增长 ≤10%；同时用预热后最多 12 桶均值检测持续单调增长，门禁名为「内存持续单调增长」；`metrics.jsonl` 再做一次独立复核 |
| 线程数/文件句柄 | 无持续单调增长 | 运行满档位时长的场景与 `metrics.jsonl` 均按分桶均值计算非递减比例（≥80% 且增长达到阈值即判定持续增长）；门禁名为「线程数持续单调增长」「文件句柄持续单调增长」 |
| 平均 CPU | 小型 <40% / 中型 <60% / 大型 <70% | `进程 CPU 时间增量 / (墙钟时长 × 逻辑核数)`；验收门名「平均 CPU」，阈值按档位取 `EnduranceBaseline.CpuPercentLimit`（regression 冒烟档 <85%） |
| 未处理异常 | 0 次 | 未收集到未处理异常或异常等待任务（验收门「未处理异常」） |
| 进程崩溃 | 0 次 | 用例结束进程存活、运行期间无进程崩溃（验收门「进程崩溃」；与「未处理异常」分开判定），`metrics.jsonl` 的 `processRestartCount` 必须为 0 |
| 未解释数据丢失 | 0 条 | 历史：`Accepted == Stored + Pending + Lost` 且 `Unaccounted == 0`，真实 SQLite 逐条核对；实时：客户端收到数一致且总线下游无丢弃；网关：服务端确认值/哈希与发送值逐批一致（验收门「非预期数据丢失」） |
| 重复控制 | 0 次 | 每次点动恰有一次按下写入与一次成功确认释放；重试命令号互不相同；重启恢复不重新下发按下；按测点写入序列严格 `1,0,1,0...`（验收门「非预期重复控制」） |
| 线程死锁 | 0 次 | 主循环推进停滞检测、所有停止/等待均有超时并计为死锁；调度器与租约清零 |
| 数据库恢复 | 自动完成 | 故障期间 `Degraded=true`、样本进入 spool、`Lost=0`；撤除故障后无需人工操作自动补写，`Recoveries >= 循环数` 且恢复 `Degraded=false`；数据库锁定（SQLITE_BUSY）与磁盘写满（SQLITE_FULL + spool 拒收）分别由 `StorageFaultTests` 验证暂存补传与告警降级；持续写入期间的备份/校验/还原由 `BackupEnduranceTests` 覆盖 |
| 网络恢复 | 自动重连 | Modbus TCP 停止监听再恢复后不重启采集引擎自动回到 `Online` 并继续出数；网关上传器自动重试到待传为 0；PLC 断电时其他设备不受影响、复电自动恢复（`PowerLossFaultTests`） |
| 采集延迟 | 按协议制定（仅记录） | 驱动 `ReadAsync` 开始到返回的耗时（含固定模拟网络延迟 5/10/20 ms），报告输出全周期与最近 5 分钟 P50/P95/P99/最大及每小时趋势 |
| 总线延迟 | P95 < 50 ms | `RealtimeBus.Publish` 入口到 UI 订阅端消费的耗时；与采集耗时、SignalR、浏览器、渲染严格分离 |
| 推送延迟 | P95 < 200 ms | 真实浏览器用例：服务端经 WebSocket 发出到浏览器收到；与总线延迟分开报告 |
| 渲染延迟 | P95 < 100 ms | 真实浏览器用例：浏览器收到推送到页面 DOM 更新 |
| 端到端延迟（页面实时延迟） | 小型 <300 ms / 中型 <500 ms / 大型 <1000 ms | 真实浏览器用例：采集完成时间戳（`TagValue.ts`）到页面 DOM 显示；阈值由 `SCADA_ENDURANCE_PAGE_P95_MS` 覆盖或按 `SCADA_ENDURANCE_SCALE` 取档位值（small 300 / medium 及默认 500 / large 1000）；C# 耐力报告的同口径端到端延迟门同步按档位阈值判定 |
| 关键异常 | 全部可追踪 | 注入故障计数 == 观察到故障的计数（离线状态、降级状态、HTTP 异常/重试、`ReleaseFailed`/恢复诊断等）；异常统一登记到报告 |
| 关键报警丢失 | 0 条 | 报警洪水场景单独统计规则报警/关键报警与洪水系统级告警，关键报警被抑制或未落库均计为丢失（场门「关键报警丢失」） |
| 主备双主 | 0 次 | `HaHeartbeatEnduranceTests` 反复心跳续租、停机交接、旧主回备，高频采样双主次数必须为 0（场门「主备双主」「主备心跳」） |
| 基准与固定负载计数器 | 与基准表一致 | 报告写入负载指纹、基准规模、采集周期分布、历史存储比例、测点变化率、初始历史库行数、模拟网络延迟计数器，供跨版本比对 |

补充断言：报警洪水用例要求 ≤Warning 抑制数 >0、Critical 被抑制数 ==0、全部报警恢复闭环且首出记录存在；网关用例要求重试报文与首次发送哈希一致；历史恢复用例要求时间戳单调递增且最终行数与预期完全一致。

## 4. 运行方式

### 4.1 提交检查（普通回归）

- `ci.yml` 的 `endurance-regression` 作业在每次 push/PR 运行，固定 `SCADA_ENDURANCE_SCALE=regression`，`--blame-hang-timeout 5m`，上传 `TestResults` 与冒烟报告。
- 本地等价命令（在仓库目录外调用，绕开 `global.json` 的精确 SDK 限制）：

```powershell
pwsh D:\code\scada\tools\ci\run-endurance.ps1 -Scale regression
```

### 4.2 夜间 / 发布前长时档（按档位区分执行策略）

| 档位 | 连续运行 | 执行方式 | 工作流 timeout | 说明 |
|---|---:|---|---:|---|
| `small` | 8h（480min） | `-Mode run` 同步作业 | 540min（9h） | 每日 02:00（北京时间，UTC 18:00）定时 + `workflow_dispatch` |
| `medium` | 72h（4320min） | `-Mode run` 同步作业 | 4500min（75h） | 固定自托管测试机（标签 `self-hosted, windows, scada-endurance`） |
| `large` | 168h（10080min） | `-Mode start` 发起独立测试机持久化进程 | 20min（仅发起作业） | 工作流只负责任务发起、状态查询与结果收集；作业结束或超时不会终止测试进程 |

- 自托管 runner 单作业上限为 5 天（7200min），168h=10080min 超过该上限，因此 `large` 不能放进单个工作流作业同步执行：`-Mode start` 会在独立测试机上把 `run-endurance.ps1 -Mode worker` 作为脱离作业对象的持久化进程拉起（优先 WMI `Win32_Process.Create`，回退计划任务），工作流作业只等待 worker 登记成功后即结束，正式测试进程继续运行。
- 持久化运行期间：
  - 每 5 分钟追加一条运行指标到 `<StateRoot>/runs/<runId>/metrics/metrics.jsonl`（测试进程树工作集/CPU、系统内存、进度）；
  - 每个采集用例在 `<runDir>/reports/` 每 5 分钟写 `{Scale}-{TestName}.progress.jsonl` 与最新 `*.progress.json` 快照；
  - 每小时生成阶段报告 `phases/phase-NNN.md`（阶段报告明确标注非最终结论）；
  - 所有已产生的数据（metrics/phases/reports/日志）保留在运行目录中。
- 状态查询与结果收集：`workflow_dispatch` 选择 `operation=status` 查询当前/最近一次运行状态（可填 `run_id` 指定），`operation=collect` 将报告、指标、阶段报告与日志收集到 `TestResults/endurance-collected` 并上传 artifact。
- 中断识别与重跑：状态查询、结果收集、新一次 `start` 都会检查运行中记录——测试机重启（当前启动时间晚于运行开始时记录的启动时间）、worker 进程消失或心跳超时都会把该次运行标记为 `interrupted` 并保留已产生的数据；正式 168h 测试中断后**不能续跑**，必须重新发起新的完整连续窗口（新 `start` 自动生成新 runId、目标时长仍为 168h，旧 runId 的中断记录与数据保留）。

```powershell
# 小型档 8h（工作流同步作业或测试机本机执行）
pwsh tools/ci/run-endurance.ps1 -Mode run -Scale small -ReportDir TestResults/endurance
# 中型档 72h
pwsh tools/ci/run-endurance.ps1 -Mode run -Scale medium -ReportDir TestResults/endurance
# 大型档 168h：发起独立测试机持久化进程（不在工作流作业内同步执行）
pwsh tools/ci/run-endurance.ps1 -Mode start -Scale large -Commit <sha>
pwsh tools/ci/run-endurance.ps1 -Mode status
pwsh tools/ci/run-endurance.ps1 -Mode collect -ReportDir TestResults/endurance-collected
```

调试用环境变量（同步脚本参数透传）：`SCADA_ENDURANCE_SCALE=regression|small|medium|large`、`SCADA_ENDURANCE_DURATION_SECONDS`（覆盖连续运行秒数，拓扑不变）、`SCADA_ENDURANCE_FAULT_CYCLES`（覆盖故障注入循环次数）、`SCADA_ENDURANCE_REPORT_DIR`（报告目录）。工作流对应输入为 `duration_seconds` 与 `fault_cycles`。**调试运行与正式验收明确区分**：只要覆盖了运行时长或故障循环次数，验收分类即为“调试运行（非正式验收）”（`AcceptanceMode=Debug`、`FullAcceptance=false`），本次运行报告、状态查询与阶段报告均明确标注“非正式验收”，不得显示为正式验收通过；正式验收档位仅在未覆盖参数且实际连续运行时长达到标准时长（small≥8h、medium≥72h、large≥168h）且全部验收门通过时才给出“正式验收通过”。

### 4.3 报告与归档（含完整性校验，评审项 08）

- 每个用例生成 `{Scale}-{TestName}.json` 与 `.md`；持久化/同步运行生成总报告 `run-report.json` 与 `run-report.md`。报告包含：**提交版本、测试档位、运行时长（标准/计划/实际）、验收模式与结论、测试机器配置**（主机名、OS、CPU 型号与物理核/逻辑核、内存、系统盘型号/容量/剩余空间、.NET SDK、PowerShell、时区、启动时间）、CPU 平均、工作集起始/峰值/结束、稳态内存增长与窗口、按指标分类的延迟统计（口径、目标、全周期/最近 5 分钟 P50/P95/P99/最大、总样本数/实际抽样数、每小时趋势）、死锁/未处理异常、注入/观察故障计数、全部验收门（目标/实际/结果）、用例计数明细与阶段报告列表。
- **报告清单 `manifest.json`**：每次运行在报告目录根下生成（`EnduranceReportStore`），记录 `schemaVersion=1`、提交编号 `commitSha`/`commitShort`、运行 ID、运行模式 `mode=Acceptance|Development`、档位、起止时间、必需场景清单与每个场景的独立结论、`complete` 完整性标记、报告文件名、SHA-256 哈希及错误信息。必需场景清单见 `tests/Scada.Endurance.Tests/endurance-scenarios.json`（16 个正式场景，C# 存储与校验脚本共用同一份清单；在原有 14 个场景基础上补齐持续写入期间数据库备份/校验/还原与主备心跳零双主两个场景；P0-21 验收矩阵由 `tools/ci/check-endurance-thresholds.mjs` 汇总生成 `p0-21-summary.json/.md`）。
- **独立测试结论（与验收门分离）**：每个场景报告与 `manifest.json` 都带 `Conclusion`/`conclusion` 字段，仅允许四种取值：
  - `Passed`：用例完整执行到 `FinishAndAssert` 且全部验收门通过，报告成功落盘；
  - `Failed`：用例完整执行到 `FinishAndAssert` 但存在未通过的验收门（JSON/Markdown/manifest/`dotnet test` 结果一致为失败）；
  - `Aborted`：用例未调用 `FinishAndAssert` 即退出（断言失败、异常或取消），或运行在场景执行中被中断。`Dispose` 生成的兜底快照固定为 `Aborted`、`Complete=false`，并追加未通过的“场景完整执行”验收门；兜底指标不得被当作完整测试结果；
  - `Incomplete`：必需场景尚未执行/缺少结果，或报告写入失败导致结果不完整。
  总体结论 `overallConclusion` 由各场景结论汇总：任一 `Failed` → `Failed`；否则存在 `Aborted`/运行中 → `Aborted`；否则存在 `Incomplete`/缺少必需场景 → `Incomplete`；全部 `Passed` 且 `complete=true` → `Passed`。
- **原子写入**：JSON、Markdown 与 `manifest.json` 均先写入同目录临时文件（唯一 `*.tmp`），`Flush(flushToDisk:true)` 后再 `File.Move(..., overwrite:true)` 原子替换；任一文件写入失败会清理临时文件并在正式验收下判失败。用例开始时清理当前档位的旧报告与旧 `manifest.json`，防止上次运行结果冒充本次结果。
- **普通开发测试 vs 正式验收**：`regression` 档、或覆盖了 `duration_seconds`/`fault_cycles` 的调试运行属于普通开发测试（`mode=Development`）；报告写入失败只打印告警、不改变用例断言，但带报告门禁的脚本/工作流仍会判失败。正式验收（`small`/`medium`/`large` 且未覆盖参数，`mode=Acceptance`）要求：必须通过 `-ReportDir` 指定可写报告目录；目录不可写/缺少提交编号在用例开始即失败；报告写入失败（即使验收门全部通过）也抛出失败；报告失败时异常消息先保留原始验收门失败明细再附报告错误，不得覆盖原始测试异常。
- **校验脚本 `tools/ci/verify-endurance-report.ps1`**：校验 `manifest.json` 存在且 `schemaVersion=1`、`expectedScenarios` 与 `endurance-scenarios.json` 完全一致、每个必需场景都有结果、结论为 `Passed/Failed/Aborted` 的场景 JSON 与 Markdown 文件齐全且 SHA-256 与 manifest 一致、JSON/Markdown/manifest 三处 `Conclusion` 与 `Complete` 一致、总体结论与场景汇总一致；`-RequireAcceptance` 要求 `mode=Acceptance`/正式档位/可识别提交编号且全部通过；`-ExpectedCommit <sha>` 按提交编号核对（支持 7 位以上前缀）；`-TestExitCode <code>` 校验 `dotnet test` 退出码与报告结论一致（0 必须为 `Passed`，非 0 不得为 `Passed`）。任一校验失败脚本以非 0 退出并列出全部问题。
- **脚本与工作流门禁**：`tools/ci/run-endurance.ps1` 在同步运行（`-Mode run`）和持久化 worker 结束前调用校验脚本；正式验收缺少 `-ReportDir`、目录不可写、缺少任意必需场景报告、或校验失败时整体判失败（并保留原始测试失败信息）。`endurance.yml` 的 `small-medium` 作业在测试步骤后（`if: always()`）执行校验步骤并上传报告，`collect` 作业对已结束的正式运行校验收集到的 `reports/`；上传 artifact 改为 `if-no-files-found: error`，缺少报告时验收不得通过。报告 artifact 名称包含提交编号：`endurance-{scale}-{sha}-report-{run_id}`，可按提交编号检索对应验收报告；单份报告 JSON 的 `Commit`、Markdown 的“提交编号”与 `manifest.json` 的 `commitSha`/`commitShort` 同样可用于定位。
- **本地校验命令**：

```powershell
pwsh tools/ci/verify-endurance-report.ps1 -ReportDir TestResults/endurance -RequireAcceptance -RequirePassed -ExpectedCommit <sha>
```
- 真实浏览器延迟报告：`web/tests/endurance-latency.spec.ts` 输出 `browser-end-to-end-latency.json` 与 `.md`（默认在 `web/test-results/endurance-latency/`，设置 `SCADA_ENDURANCE_REPORT_DIR` 时归档到该目录），包含推送延迟、渲染延迟、端到端延迟的全周期 P50/P95/P99/最大、样本数、测量口径与门禁结果，并显式注明总线延迟由 C# 耐力报告单独测量、两者口径不同不得互相替代。
- 持久化运行同时保留 `metrics/metrics.jsonl`（每 5 分钟）、`phases/phase-NNN.md`（每小时）、`reports/*.progress.jsonl`（每 5 分钟用例进度快照）与日志；阶段报告包含当时的提交版本、档位、进度、最新指标与机器配置。
- 夜间/发布前工作流按 90 天保留报告 artifact；正式标定后将汇总结果回填到 `docs/quality/baseline-2026-12.md`。

### 4.4 真实浏览器端到端延迟测试

`web/tests/endurance-latency.spec.ts` 使用真实 Scada.Server、仿真设备测点（`Constant` 波形叠加 10% 噪声，100ms 采集周期）与真实 Chromium/Edge 页面（`/realtime` 表格）测量页面侧三项延迟：

- 推送延迟：Playwright `routeWebSocket` 透明代理在收到服务端 `values` 帧时以 Node 进程高分辨率时钟打时间戳并原样转发；页面内 WebSocket 探针在 `routeWebSocket` 之后注册以包装应用实际使用的 WebSocket，在 `message` 事件解析到样本后通过 Playwright 绑定回执到 Node 进程，两者差值即代理转发→页面收到并回执耗时（同机时钟；含代理转发与回执通道开销，口径偏保守，不依赖跨进程时钟对齐）；
- 渲染延迟：测点行 `MutationObserver` 捕获 DOM 更新时刻，减去浏览器收到该样本的时刻；
- 端到端延迟：DOM 更新时刻减去该样本的采集完成时间戳 `TagValue.ts`，覆盖采集完成→SignalR 推送→浏览器→Vue 更新→渲染全链路。

```powershell
# 需要先构建服务端 Release 与 web dist：npm run test:e2e:build
cd D:\code\scada\web
$env:PW_CHANNEL = 'chromium'   # 未安装 Playwright 浏览器时可省略以使用本机 Edge
npx playwright test tests/endurance-latency.spec.ts
```

推送延迟/渲染延迟沿用 `P95 < 200 / 100 ms`，端到端延迟（页面实时延迟）按档位判定（`SCADA_ENDURANCE_PAGE_P95_MS` 优先，否则按 `SCADA_ENDURANCE_SCALE`：small<300 ms、medium 或未指定<500 ms、large<1000 ms），并输出 `browser-end-to-end-latency.json/.md`；为覆盖真实推送节拍，用例通过 `PW_PUSH_INTERVAL_MS=100` 启动服务端（`PushIntervalMs` 下限为 100ms），不修改其他用例的默认配置。
## 5. 固定测试机标定要求（正式标准确定前）

1. 固定 CPU 型号/逻辑核数、内存容量、系统盘类型（NVMe/SATA）、操作系统与 .NET SDK（10.0.302）、电源计划（高性能）、后台负载（关闭自动更新/杀毒扫描等）。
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
- 2026-12-22 评审项 08 报告完整性校验验证：`Scada.Endurance.Tests` Release 构建 0 error（增量构建），新增 `EnduranceReportIntegrityTests` 8/8 通过（覆盖原子写入与 `manifest.json`、正式验收不可写目录即失败、报告失败保留原始验收门失败信息、未收尾兜底指标固定为 `Aborted`/`Complete=false`、缺少必需场景总体为 `Incomplete`、全部预期场景通过总体为 `Passed`、开发运行报告失败不改变用例结果、场景清单 14 项与所有正式场景一致）；`verify-endurance-report.ps1` 对 14 场景合成正式验收报告正向校验通过（`-RequireAcceptance -RequirePassed -ExpectedCommit 01234567 -TestExitCode 0`），负向校验（缺场景/缺报告/篡改 Markdown 结论/非正式验收/退出码不一致/报告目录不可写或缺失）全部判失败；完整 regression 真实全绿受并行会话在途改动阻断，固定测试机正式档位长跑待执行。
- 2026-12-22 评审项 06 分档执行策略验证：`pwsh tools/ci/run-endurance.ps1` 语法解析通过；`EnduranceProfileTests` 5/5 通过（标准档位 8h/72h/168h、regression 非正式、时长/故障循环覆盖均为调试运行非正式验收）；`-Mode status` 对伪造状态目录正确识别测试机重启并将运行标记 `interrupted`、保留数据并提示正式 168h 须重跑完整窗口，`-Mode collect` 归档完整；`-Mode start -Scale regression -DurationSeconds 1 -SkipBuild` 通过 WMI（`launch.json` method=wmi）拉起持久化 worker 自检，状态心跳/指标采样（`metrics/metrics.jsonl` 6 条，自检时加快采样与阶段间隔以验证机制）/阶段报告（`phases/phase-001.md`、`phase-002.md`）/最终 `run-report.md` 均生成且含提交版本、档位、时长与机器配置；完整 regression 用例因并行会话在途 EF 迁移差异（`PendingModelChangesWarning`）与新增 `latency-report-shape` 自测污染共享报告清单暂未全绿，固定测试机正式 small/medium/large 标定待执行。
- 2026-12-22 评审项 07 延迟统计方法验证：`Scada.Endurance.Tests` Release 构建通过；`LatencyStatisticsTests` 4/4 通过（100 万条 U(0,1000) 全周期/最近 5 分钟 P95 误差、前半段 200ms 高延迟注入后全周期仍反映异常、100 万条稳态记录堆分配 <8KB 与 400 小时小时桶有界、报告延迟表/JSON/门禁及总线与页面口径区分）；regression `LongRunningAcquisitionTests` 通过（报告含采集/总线延迟全周期、最近 5 分钟 P50/P95/P99/最大、总/抽样样本数与每小时趋势，总线延迟 P95 7.5ms < 50ms）；`web/tests/endurance-latency.spec.ts` 在真实 Scada.Server + Edge 上 1/1 通过并生成 `web/test-results/endurance-latency/browser-end-to-end-latency.json/.md`（117 对样本：推送 P95 16.05ms < 200ms、渲染 P95 4.6ms < 100ms、端到端 P95 97.9ms < 500ms，报告注明总线延迟由 C# 报告单独测量）；完整 regression 其余 6 项失败由并发会话在途改动引起（历史库恢复/磁盘写满/报警洪水/控制释放/报告完整性），与延迟统计改动无关。
- 2026-12-22 评审建议五 统一基准与故障注入矩阵验证：`EnduranceBaselineTests` 6/6 通过（三档规模/时长/CPU/内存/页面 P95/零容忍门、固定采集周期分布与设备分配 3/5/2、15/20/15、40/80/80、历史存储 50%、变化率 20%、初始库 0 行、模拟网络延迟 5/10/20ms、负载指纹与理论归档速率 120/560/1,100 行/秒、`EnduranceMonitor` 门名称/目标与计数器）；`PowerLossFaultTests` 1/1 通过（PLC 断电隔离，其他设备持续采集并复电恢复）；`StorageFaultTests` 2/2 通过（SQLITE_BUSY 锁定暂存解锁补传、真实 SQLite 逐条核对零丢失零重复；SQLITE_FULL 磁盘写满触发 `history_writer_degraded` 告警、内存缓冲受限、`HistoryLossLog` 明确记录损失且 `Unaccounted=0`，恢复后告警消除并继续写入）；`ConfigSnapshotCorruptionTests` 1/1 通过（配置库损坏拒绝重载并保留上次可用快照）；`AiInterfaceFailureTests` 1/1 通过（`/api/ai/*` 持续 500 时健康检查、鉴权、设备、实时数据、报警均正常）；`web/tests/browser-crash-recovery.spec.ts` 1/1 通过（Edge，页面渲染进程崩溃后新开浏览器上下文凭持久化存储自动进入 `/realtime` 且测点值持续刷新、`/api/auth/me` 会话有效）；`web/tests/endurance-latency.spec.ts` 1/1 通过（Edge，页面实时延迟 P95 门默认 500ms，支持 `SCADA_ENDURANCE_SCALE=small|large` 与 `SCADA_ENDURANCE_PAGE_P95_MS` 按档位判定）；`Scada.Endurance.Tests` regression 全量 37/37 通过（14 个正式耐力场景清单含本次新增的 PLC 断电/数据库锁定/磁盘写满，`EnduranceReportIntegrityTests` 全部通过）；正式 small（8h）/medium（72h）/large（168h）档位仍待固定测试机标定后回填正式标准。详见 `docs/quality/fault-injection-acceptance.md`。

## 8. P0-21 正式稳定性测试补充治理（2026-12-26）

- 必需场景从 14 个扩展到 **16 个**：新增 `BackupEnduranceTests.BackupAndRestoreStayVerifiableDuringContinuousHistoryWrites`（持续写入期间备份、校验、还原）与 `HaHeartbeatEnduranceTests.HeartbeatLeasePreventsDualPrimaryAcrossRepeatedFailovers`（主备心跳续租、交接、旧主回备、零双主）。
- `EnduranceMonitor` 增加文件句柄/线程/GC 采样与「内存持续单调增长」「线程数持续单调增长」「文件句柄持续单调增长」门禁；资源趋势只对真正跑满档位时长的场景判定，避免短故障注入场景启动抖动误判。
- `run-endurance.ps1` 在同步与持久化运行中自动产出 `metrics/metrics.jsonl`，字段含 `tsUtc`、`cpuSeconds`、`memoryWorkingSetBytes`、`threadCount`、`fileHandleCount`、`processRestartCount`；`collect-endurance-metrics.ps1` 支持按 `-TargetPid` 采样进程树并修复历史写入速率等 /metrics 字段映射。
- `check-endurance-thresholds.mjs` 增加 P0-21 十项验收矩阵（进程退出、未处理异常、重复控制、严重数据丢失、关键报警丢失、内存/线程/句柄持续增长、历史写入可恢复、主备双主），校验 `metrics.jsonl` 时间覆盖/采样空洞/重启计数/资源趋势，并输出 `p0-21-summary.json/.md`。
- `web/tests/endurance-latency.spec.ts` 增加真实浏览器 HMI 持续刷新 + 断网重连用例，输出 `browser-hmi-soak.json/.md`；正式档位需通过 `SCADA_ENDURANCE_BROWSER_SOAK_SECONDS` 设置与档位一致的时长。
- 正式三档（8h/72h/168h）仍**未执行**：固定测试机未就位、`baseline-freeze.json.status=awaiting-dedicated-machine`、三档采集 P95 基线为 `null`；任何 regression/调试运行不得当作正式结果。执行与阻塞记录见 `docs/quality/p0-21-stability-acceptance-2026-12-26.md`。
