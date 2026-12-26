# 工业级性能验收基准与故障注入验收矩阵（评审建议五）

本文档落实评审建议「五、建议建立统一的工业级性能验收基准」：把长时运行验收统一为三档固定基准，冻结影响结果可比性的负载参数，并把 12 类故障场景逐项映射到可重复执行的自动化验收用例。基准数值的唯一代码来源是 `tests/Scada.Endurance.Tests/EnduranceBaseline.cs`，`EnduranceBaselineTests` 对本文档所有数值做断言锁定，修改基准必须同时更新本文档、`docs/quality/endurance-testing.md` 与基线标定记录。

## 1. 三档工业级性能验收基准

| 指标 | 小型设备 | 中型产线 | 大型项目 |
|---|---:|---:|---:|
| 设备数量 | 10 | 50 | 200 |
| 测点数量 | 1,000 | 10,000 | 50,000 |
| 实时客户端 | 3 | 10 | 30 |
| 持续运行 | 8 小时 | 72 小时 | 168 小时 |
| 平均 CPU | ＜40% | ＜60% | ＜70% |
| 稳态内存增长 | ≤10% | ≤10% | ≤10% |
| 页面实时延迟 P95 | ＜300 ms | ＜500 ms | ＜1000 ms |
| 未解释数据丢失 | 0 | 0 | 0 |
| 重复控制 | 0 | 0 | 0 |
| 未处理异常 | 0 | 0 | 0 |
| 进程崩溃 | 0 | 0 | 0 |

判定口径与实现对应关系：

- **平均 CPU**：`进程 CPU 时间增量 / (墙钟时长 × 逻辑核数)`，验收门名「平均 CPU」，阈值取档位 `CpuPercentLimit`（小型 40 / 中型 60 / 大型 70）；`regression` 冒烟档仅放宽到 85%，不代表正式验收。
- **稳态内存增长**：运行 ≥48h 时比较最后 24h 均值相对前 24h 均值；不足 48h（含小型 8h 档）比较预热后末段 25% 均值相对中前段 25% 均值；上限 10%。
- **页面实时延迟 P95**：口径为「采集完成时间戳 `TagValue.ts` → 页面 DOM 显示」（端到端），由 `web/tests/endurance-latency.spec.ts` 在真实浏览器中测量，按档位取 `SCADA_ENDURANCE_PAGE_P95_MS` 覆盖值或 `SCADA_ENDURANCE_SCALE` 对应档位阈值（small 300 / medium 或默认 500 / large 1000）；C# 耐力报告的端到端延迟门同步使用档位阈值。推送延迟（＜200 ms）、渲染延迟（＜100 ms）、总线延迟（＜50 ms）等分项指标口径见 `endurance-testing.md` 第 2.1 节，不替代页面实时延迟验收门。
- **零容忍门**：`未解释数据丢失`（`Unaccounted` 与真实库逐条比对）、`非预期重复控制`、`未处理异常`、`进程崩溃` 四门在三档均要求为 0；`EnduranceMonitor` 将原先合并的「进程异常退出」拆为「未处理异常」和「进程崩溃」两门分别判定。
- **验收模式**：仅当 `small`/`medium`/`large` 未覆盖时长与故障循环、实际连续运行达到标准时长且全部门通过时，报告才给出正式验收结论；覆盖参数或 `regression` 档统一标注为非正式验收。

## 2. 固定负载口径（跨版本可比性）

仅固定规模与阈值不足以让不同版本的测试结果可比，以下负载参数同样冻结并写入报告计数器；报告同时输出**负载指纹**（对档位规模、持续时长、采集周期分布、归档比例、变化率、数据库初值、网络延迟做 SHA-256 取前 8 字节十六进制大写）。跨版本比较时先核对指纹：指纹不同即负载口径已变，结果不可直接对比。

| 负载参数 | 小型设备 | 中型产线 | 大型项目 | regression 冒烟 |
|---|---|---|---|---:|
| 测点采集周期分布 | 500ms×30% + 1000ms×50% + 2000ms×20% | 1000ms×30% + 2000ms×40% + 5000ms×30% | 2000ms×20% + 5000ms×40% + 10000ms×40% | 100ms×100% |
| 设备周期分配 | 3 台 500ms / 5 台 1000ms / 2 台 2000ms | 15 台 1000ms / 20 台 2000ms / 15 台 5000ms | 40 台 2000ms / 80 台 5000ms / 80 台 10000ms | 2 台 100ms |
| 历史存储比例（归档测点） | 50%（500 点） | 50%（5,000 点） | 50%（25,000 点） | 50%（20 点） |
| 历史数据库初始规模 | 0 行（每轮从空库开始） | 0 行 | 0 行 | 0 行 |
| 测点变化率（归档触发比例） | 20% | 20% | 20% | 20% |
| 模拟网络延迟（每次驱动读取） | 5 ms | 10 ms | 20 ms | 0 ms |
| 理论归档行速率（50% 归档 × 20% 变化） | 120 行/秒 | 560 行/秒 | 1,100 行/秒 | — |
| 负载指纹 | `9A52159B401D0B39` | `E029A5C9D64BBE42` | `EA23F1E676EAC606` | — |

实现方式（`EnduranceProfile.cs` / `EnduranceWorkload.cs` / `LongRunningAcquisitionTests.cs`）：

- **采集周期分布**：设备按比例分配到各周期档（`PollIntervalForDevice`），不是所有设备同一周期；报告记录分布文本与按占比加权后的理论速率。
- **历史存储比例**：仅前 `HistoryStoragePercent` 的测点启用 `ArchiveMode.OnChange`，其余为 `None`；三档统一 50%。
- **变化率（`ChangeRateDriver`）**：首轮所有测点透传真实采样值；之后按 `(cycle*31 + tagId*17) % 100 < 20` 仅让 20% 测点更新为新值，其余返回旧值，使 `OnChange` 归档写入速率不随随机波形漂移。
- **模拟网络延迟（`NetworkLatencyDriver`）**：在每次 `IDeviceDriver.ReadAsync` 外层注入固定延迟（5/10/20 ms），模拟工业现场链路时延，使采集延迟/吞吐口径在版本间一致。
- **数据库规模**：每轮从 0 行空历史库开始，避免旧数据规模差异影响写入吞吐与查询耗时。
- **归档写入参数**：长时用例固定 `ArchiveFlushIntervalMs=50`、`ArchiveBatchSize=256`、`HistoryMemoryMaxRecords=200,000`、`HistoryMemoryMaxBytes=128MB`、`HistorySpoolMaxBytes=256MB`（见 `LongRunningAcquisitionTests`）；测试机要求（CPU/内存/磁盘/OS/电源计划/后台负载）见 `endurance-testing.md` 第 5 节。

## 3. 故障注入验收矩阵（12 类）

故障注入用例验证链路正确性与受控降级，不要求跑满 8h/72h/168h；长时稳定性由三档连续运行用例覆盖。每类故障场景均对应可重复执行的自动化用例，验证结果随测试报告归档。

| # | 故障场景 | 验收要求 | 注入方式 | 验收用例（自动化） |
|---:|---|---|---|---|
| 1 | PLC 突然断电 | 其他设备正常采集 | 3 台仿真设备中设备 1 注入断电异常并断连，故障循环内其他设备持续出数；复电后设备 1 自动恢复 | `Scada.Endurance.Tests`：`PowerLossFaultTests.PlcPowerLossIsolatesFaultyDeviceWhileOtherDevicesContinue` |
| 2 | 网络中断 | 明确显示离线状态 | ① 真实 Modbus TCP 服务停止监听并断开连接，再恢复监听；② 仿真通讯故障 `CommFailure` 注入 | `NetworkInterruptionTests.ModbusLinkOutageAutoReconnectsAndResumesWithoutRestart`、`NetworkInterruptionTests.SimulationCommFailureExpiresAndRecoversWhileOtherDevicesContinue`（断言 `Online=false`、`CommFailure` 质量与离线告警） |
| 3 | 数据库锁定 | 暂存或明确记录拒收 | 历史存储注入 `SQLITE_BUSY(5)`，记录写入器转入 spool 暂存；解锁后自动补传 | `StorageFaultTests.HistoryDatabaseLockSpoolsUntilUnlocked`（新增，锁定期 `Degraded=true`、`Lost=0`、`Unaccounted=0`，解锁后逐条核对真实 SQLite 零丢失零重复）；补充：`DatabaseFailureTests.HistoryDatabaseOutageSpoolsAndAutoRecoversWithoutLoss` |
| 4 | 磁盘写满 | 系统告警并进入受控降级 | 历史存储注入 `SQLITE_FULL(13)`，同时 spool 可用空间探针返回 64 KB（低于拒收门槛 `minFreeMb=1`；探针返回 0 按“未知”fail-open 不触发拒收），并缩小内存/暂存上限以触发有界淘汰 | `StorageFaultTests.DiskFullRaisesAlarmAndDegradesInControlledFashion`（新增，校验 `SystemWatch` 产生 `history_writer_degraded` 告警、内存缓冲受限、`HistoryLossLog` 明确记录损失、`Unaccounted=0`、腾出空间后告警消除并继续写入） |
| 5 | 服务异常退出 | 重启后恢复持久化状态 | 故障期 spool 落盘后销毁写入器并新建实例补写；控制租约在重启后恢复并释放 | `HistoryRecoveryTests.RestartedWriterReplaysSpoolInOrderWithoutLossOrDuplicates`、`ControlLifecycleTests.RestartRecoversPersistedLeaseAndReleasesExactlyOnce` |
| 6 | 网关断网 | 正常暂存和恢复补传 | 本地回环模拟中心离线 503、连接中止、间歇故障与重启；`GatewayCollectorJournal` 落盘、上传器自动重试 | `GatewayRecoveryTests.GatewaySpoolSurvivesCenterOutageIntermittentFaultsAndRestart`（逐批核对确认值与哈希、重启后序号连续） |
| 7 | 主服务器断电 | 按租约机制完成接管 | 主实例被终止（进程 Kill）/分区与 witness 故障，备用实例在租约到期后接管；旧主恢复后不产生双主 | `Scada.Server.Tests`：`HaTakeoverSimulationTests.PartitionWitnessOutageAndOldPrimaryRejoinKeepSingleWriterAndRecordTakeoverWindow`；补充：`HaClusterTests.TwoInstancesElectReplicateSwitchOverAndFailOverWithoutDualPrimary` |
| 8 | 浏览器崩溃 | 客户端能够恢复 | 真实浏览器打开 `/realtime` 并注入登录会话，通过 CDP `Page.crash`（失败回退关闭页面）模拟标签页崩溃，在同一 context 新开页面重新进入 `/realtime` | `web/tests/browser-crash-recovery.spec.ts`（新增，校验不回到登录页、测点值继续刷新、`/api/auth/me` 会话仍有效） |
| 9 | 系统时间跳变 | 控制超时逻辑正常 | 注入可前后跳变的系统时钟，验证点动反馈等待时长不受墙钟跳变影响 | `Scada.Engine.Tests`：`ControlFeedbackTimeoutTests.SystemClockJumpingForwardOrBackwardDoesNotChangeWaitDuration` |
| 10 | 报警洪水 | 关键报警不静默丢失 | ① 4 区域 × 多规则多轮重复报警洪水；② 10 秒内突发 1000 条报警 | `AlarmFloodEnduranceTests.RepeatedAlarmFloodSuppressesLowLevelKeepsCriticalAndStaysBounded`（≤Warning 被抑制、Critical 抑制数为 0、全部闭环、首出正确）；`AlarmFloodEnduranceTests.ThousandAlarmsWithinTenSeconds_AreAllTraceableAndSurviveFloodAnalysis`（1000 条报警全部可追踪且洪水分析存活） |
| 11 | 配置损坏 | 拒绝加载并保留可用版本 | 配置库 `config.db` 写入损坏字节后触发 `ConfigSnapshot.Reload` | `Scada.Data.Tests`：`ConfigSnapshotCorruptionTests.CorruptedConfigReloadIsRejectedAndKeepsLastUsableSnapshot`（新增，重载抛异常但版号/加载时间/设备/测点保持上次可用快照；恢复备份后重载成功） |
| 12 | AI 接口异常 | 核心业务正常运行 | 测试中间件拦截 `/api/ai/*` 并持续返回 500（模拟 AI 接口内部异常被宿主异常处理收口为 500）；同步访问核心接口 | `Scada.Server.Tests`：`AiInterfaceFailureTests.AiInterfaceExceptionDoesNotAffectCoreBusiness`（新增，`/api/health/live`、`/api/health`、登录、`/api/devices`、`/api/realtime`、`/api/alarms` 均正常） |

## 4. 执行与门禁

- 故障注入用例中新增的三个耐力场景（`PowerLossFaultTests.PlcPowerLossIsolatesFaultyDeviceWhileOtherDevicesContinue`、`StorageFaultTests.HistoryDatabaseLockSpoolsUntilUnlocked`、`StorageFaultTests.DiskFullRaisesAlarmAndDegradesInControlledFashion`）已登记到 `endurance-scenarios.json`，正式耐力场景清单由 10 个增至 14 个（另含 10 秒内 1000 条报警洪水可追踪性场景 `AlarmFloodEnduranceTests.ThousandAlarmsWithinTenSeconds_AreAllTraceableAndSurviveFloodAnalysis`）；`verify-endurance-report.ps1` 与 `EnduranceReportIntegrityTests` 同步校验 14 个场景齐全。
- `web/tests/browser-crash-recovery.spec.ts`、`ConfigSnapshotCorruptionTests`、`AiInterfaceFailureTests` 在普通测试项目/浏览器 E2E 中随常规回归执行，不进入耐力报告清单。
- 正式 `small`（8h）/`medium`（72h）/`large`（168h）运行仍需在固定测试机上完成标定并回填 `docs/quality/baseline-2026-12.md`；固定测试机到位前，基准阈值作为统一验收目标使用，不宣称已达成正式性能标准。

## 5. SQLite 历史库专项故障注入补充（P1-7）

在既有 12 类故障矩阵之外，P1-7 针对 SQLite 历史库新增 `tests/Scada.Engine.Tests/HistoryFaultInjectionTests.cs`（10/10 通过，99 个历史/聚合/备份定向回归 99/99 通过，证据见 [P1-7 验收记录](p1-7-sqlite-history-fault-injection-acceptance-2026-12-25.md)），补充矩阵如下：

| # | 故障场景 | 验收要求 | 注入方式 | 验收用例（自动化） |
|---:|---|---|---|---|
| 1 | 磁盘空间不足 | 明确告警、内存有界、损失量化、可恢复 | 注入 `SQLITE_FULL(13)` + spool 空间探针 64KB < 拒收门槛 1MB，内存上限 3 条 | `HistoryFaultInjectionTests.DiskFullRaisesCriticalAlarmQuantifiesLossAndRecovers`（`history_disk_full` critical、`Stored+Lost=Accepted`、`Unaccounted=0`） |
| 2 | 数据库文件被占用 | 暂存补传且恢复可追踪 | 注入 `SQLITE_BUSY(5)` | `BusyDatabaseSpoolsReplaysAndRecoveryIsTraceable`（`DatabaseFailure(Pending)→RecoveryCompleted`、`Recoveries/LastRecoveredTs/LastRecoveryDurationMs`） |
| 3 | SQLite 文件损坏 | 明确告警、保留数据、修复后自动恢复 | 写入非 SQLite 内容的真实月库文件触发 `SQLITE_NOTADB(26)` | `CorruptSqliteMonthFileRaisesAlarmSpoolsAndRecoversAfterRemoval`（`history_db_corrupt` critical、移走损坏库后自动建库补传） |
| 4 | 进程突然终止 | 重启恢复未写入数据且不重复 | `PhaseAfterDbWrite` 抛 `HistorySpoolCrashException`，丢弃内存对象后全新依赖重启 | `SuddenTerminationDuringReplayRecoversCommittedAndUnwrittenBatchesWithoutDuplicates`（`SkippedAppliedBatches=1`、6 点无丢失无重复） |
| 5 | spool 文件被截断 | 不静默丢数据、可追踪 | 截断 v2 分段末行尾部 12 字节 | `TruncatedSpoolFileQuarantinesTailAndKeepsValidBatchesRecoverable`（`truncated_tail` 隔离记录/原始坏内容/损失日志 `[q:id]`，重启不重复隔离） |
| 6 | spool 文件校验失败 | 不静默丢弃、损失范围量化、可修复 | 合法 JSON 内篡改样本值 / 删除 `sha256` | `ChecksumMismatchQuarantinesTamperedBatchesQuantifiesSamplesAndAllowsRepairReimport`（`checksum_mismatch`、`MissingSamples=3/2`、修复数组重导入后补传） |
| 7 | 机器时间回拨 | 重试不卡死并告警 | 可控时钟回拨 1 小时且数据库恢复时原始时钟仍落后 | `ClockRollbackKeepsRetriesMonotonicRaisesWarningAndRecoversWhileClockStillBehind`（`history_clock_rollback`、`MaxClockRollbackMs=3,600,000`、<3s 恢复） |
| 8 | 月库切换失败 | 已提交月不重复、失败月保留补写 | 目标 `raw_202611.db` 被同名目录占据 | `MonthRolloverFailureKeepsFailedMonthQueuedAndReplayIsIdempotent`（`SkippedAppliedBatches=1`，两月各 2 点） |
| 9 | 聚合任务中途退出 | 未确认窗口保留并在重启回补 | 首个 5 分钟聚合提交后抛取消异常 | `AggregationTaskExitMidRunLeavesPendingWindowsAndRestartBackfillsWithoutDuplicates`（待办保留，重启后 5 分钟/小时聚合完整且不重复） |
| 10 | 备份过程中写入数据 | 备份可校验、可恢复、数据一致 | 持续写真实历史库与 spool 同时执行真实备份 | `BackupWhileHistoryAndSpoolAreWrittenVerifiesAndRestoresConsistentData`（校验通过、恢复 `Ok`、`integrity_check=ok`、恢复 spool 补传成功） |

## 6. 主备高可用故障演练专项（P1-18）

P1-18 在既有主备、租约、心跳、见证节点与接管能力上增加真实故障演练与可归档报告，验收记录见 [p1-18-ha-fault-drill-acceptance-2026-12-26.md](p1-18-ha-fault-drill-acceptance-2026-12-26.md)。演练矩阵覆盖 15 个场景：主节点断电/进程被杀/网络隔离、备节点网络隔离、两节点同时失联、见证不可用、时钟偏移、租约超时、数据库/网关连接断开、网络恢复重新加入、双主风险，以及接管期间控制请求/报警事件/历史写入。验收标准 8 项：单写者、接管状态明确、失败不抖动、旧主被 fence、控制不重复、报警不重复、日志/接口可确认、报告可归档校验。

| 能力 | 自动化验收 |
| --- | --- |
| 真实双进程故障演练 | `Scada.Server.Tests`：`HaTakeoverSimulationTests`（共享文件见证 + 双向 TCP 代理 + `Process.Kill` + 重启回归 + 网关握手重定向 + 控制/报警/历史一致性 + API 归档/读取/磁盘校验），1/1 通过 |
| 确定性故障注入 | `HaCoordinatorFaultDrillTests`：时钟偏移/租约边界、接管时数据库断开重试不抖动且任期不变、双实例时钟偏差内无双主，3/3 通过 |
| 演练报告归档 | `HaFaultDrillArchiveTests`：JSON/Markdown/`checksums.sha256`、列表/读取/校验、篡改拒绝、无效/重复报告拒绝，2/2 通过 |
| 归档接口 | `GET /api/ha/fault-drills`、`GET /api/ha/fault-drills/{id}`、`POST /api/ha/fault-drills/archive`；`global-system` 权限、写分类、`OperationLog` 审计；OpenAPI 契约 `api:types:check` 通过（59 个契约文件一致，509/919 有响应类型） |
| 报告归档目录 | `<StateDir>/fault-drills/ha-fault-drill-<时间>-<Id>/`：`ha-fault-drill.json`、`ha-fault-drill.md`、`checksums.sha256`；原子落盘，保留最近 100 份 |

运行脚本/CI 建议直接按类过滤 `HaTakeoverSimulationTests`、`HaCoordinatorFaultDrillTests`、`HaFaultDrillArchiveTests`；双进程用例在测试机约 1–2 分钟。演练为单机多进程共享见证与代理模拟，生产上线前仍需在真实双机执行预检与切换演练并导出报告外置归档。
