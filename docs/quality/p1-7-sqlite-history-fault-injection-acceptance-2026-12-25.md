# P1-7 SQLite 历史库故障注入测试实施与验收记录（2026-12-25）

> 对应评审项 P1-7：在已有磁盘 spool、丢失统计、聚合与保留策略基础上，补齐 SQLite 历史库十类故障注入测试，
> 并保证「不静默丢数据、损失范围可量化、恢复过程可追踪、恢复后账目与真实数据库一致」。
> 结论只写本轮实际执行并保留原始日志的结果。原有 P1-5/P1-6 记录见
> [p1-5-postgresql-history-acceptance-2026-12-25.md](p1-5-postgresql-history-acceptance-2026-12-25.md)、
> [p1-6-history-streaming-query-acceptance-2026-12-25.md](p1-6-history-streaming-query-acceptance-2026-12-25.md)。

## 1. 任务与结果总览

| 故障注入项 | 状态 | 注入方式与实现结果 |
|---|---|---|
| 磁盘空间不足 | 完成 | 注入 `SQLITE_FULL(13)` + 真实 `HistorySpool` 可用空间探针低于拒收门槛（64KB < 1MB），内存上限缩至 3 条；`HistoryWriterService` 分类计数 `DiskFullFailures`，`SystemWatch` 产出 `history_disk_full`（severity=`critical`）；内存有界淘汰并逐条写入 `HistoryLossLog`，腾出空间后自动恢复，`Stored=Accepted-Lost`、`Unaccounted=0` |
| 数据库文件被占用 | 完成 | 注入 `SQLITE_BUSY(5)`；写入转入 spool 并保留 `DatabaseFailure(Pending)` 事件，解锁后自动补传，`Recoveries/LastRecoveredTs/LastRecoveryDurationMs` 更新，损失日志 `RecoveryCompleted`，真实 SQLite 点数与唯一时间戳逐条核对 |
| SQLite 文件损坏 | 完成 | 向目标月库 `raw_202701.db` 写入非 SQLite 内容触发真实 `SQLITE_NOTADB(26)`；`CorruptDatabaseFailures` 计数、`history_db_corrupt`（critical）告警、样本转 spool；修复 `HistoryDbFactory` 打开失败时释放 `DbContext` 的句柄泄漏，使 Windows 上 `ReleaseFile` 后可直接移除损坏月库；移除后自动建新库补传，`Unaccounted=0`、P1-6 统一查询可读回 4 点 |
| 进程突然终止 | 完成 | 在 `HistorySpool.PhaseAfterDbWrite` 注入 `HistorySpoolCrashException`：首批已提交数据库但断点未落盘，等同提交后突然终止；丢弃内存对象后用全新 factory/store/spool/writer 重启，批次账本跳过已提交批次（`SkippedAppliedBatches=1`），剩余 2 批补写，6 点无丢失无重复、`Balanced` |
| spool 文件被截断 | 完成 | 截断 v2 暂存分段最后一行尾部 12 字节；有效首批照常补传，截断尾部隔离为 `truncated_tail`，原始坏内容落盘可读、`TagIds/TimeFrom` 可提取、损失日志写入 `[q:<id>]` 区间；重复启动扫描不生成第二份隔离记录 |
| spool 文件校验失败 | 完成 | 新增信封 `v=2 + sha256`（批次 ID + 全部样本固定二进制字段 SHA-256）；保持合法 JSON 仅篡改一个样本值 → `checksum_mismatch`，删除 `sha256` → 同样隔离；两行分别记录 `MissingSamples=3/2`，损失日志计数合计 5；合法批次继续补传；原损坏信封校验不通过，修正为合法样本数组后 `ReimportAsync` 成功并把 3 条样本重新写入 spool 补传入库 |
| 机器时间回拨 | 完成 | `HistoryWriterService` 新增单调安全逻辑时钟：记录原始时钟高水位与 `Stopwatch` 单调经过时间，回拨时逻辑时间继续按单调速率前进并计数 `ClockRollbacks/MaxClockRollbackMs`；回拨 1 小时后 `SystemWatch` 产出 `history_clock_rollback`；数据库恢复但原始时钟仍落后 1 小时时，约 1 秒退避到点即完成补传（<3s 断言），恢复时长与损失日志可追踪 |
| 月库切换失败 | 完成 | 跨 10/11 月批次中令 `raw_202611.db` 路径被同名目录占据，10 月先提交、11 月建库失败；整批保留在 spool（4 条未丢），移除阻碍后重放：10 月由 `HistoryAppliedBatch` 账本跳过（`SkippedAppliedBatches=1`），11 月补写，两月各 2 点无重复 |
| 聚合任务中途退出 | 完成 | 材料写入 12:00 小时两个 5 分钟窗口；拦截 `WriteAggregate5MinAsync` 首个窗口提交后抛 `OperationCanceledException` 模拟进程中途退出：已提交 1 个 5 分钟聚合、两个待办仍保留在 `PendingAggregations`；新 `AggregationService` 重启 `RunOnceAsync` 补齐 2 个 5 分钟窗口与 1 个小时窗口（Avg=20/Min=10/Max=30/Count=2），再次运行返回 0 |
| 备份过程中写入数据 | 完成 | 真实 Config/Runtime/History SQLite + 共享 spool；后台任务持续写历史库并追加 spool 的同时执行 `BackupService.CreateAsync`（断言备份期间确有并发写入）；备份 `VerifyAsync` 合法、`Restored` 到全新目录 `Ok`、恢复出的月库 `PRAGMA integrity_check=ok` 且行数位于种子数与总写入数之间；恢复出的 spool 校验和全部有效、补传后读回备份前已存在的 777 样本 |

## 2. 代码审查证据（file:line）

| 位置 | 审查结论 |
|---|---|
| `src/Scada.Engine/History/HistorySpool.cs:554-593` | 暂存信封升级 `v=2` 并写 `sha256`；`ComputeChecksum(batchId, samples)` 对批次 ID、样本数及每样本 `TagId/Ts/Value(double bits)/Quality/Text/Simulated` 做 SHA-256（与 JSON 属性顺序/空白/大小写无关），v1/原始数组保持兼容 |
| `src/Scada.Engine/History/HistorySpool.cs:637-665` | 解析 `v>=2` 时强制校验非空 `id` 与 64 位十六进制 `sha256`；重算不一致或缺校验和即返回 `checksum_mismatch` 且 `Samples=null`，绝不进入数据库写入路径；明细声明样本数与原因（内容被修改/缺少有效校验和） |
| `src/Scada.Engine/History/HistorySpool.cs:948-984,1094-1106` | 损坏行累计声明样本数；隔离落盘并推进断点后按声明值扣减 `PendingSamples`，校验和失败记录 `MissingSamples=corruptSamples`，避免虚假积压或“丢失数未知” |
| `src/Scada.Engine/History/HistorySpool.cs:1212-1235` | `RecordQuarantineGaps` 对已知样本数的隔离记录把条数写入缺口日志 `Count` 与详情（`隔离样本 N 条（按批次声明值…）`），未知样本仍明确标注“丢失样本数未知”，事件号 `quarantine:<id>` 可追踪/修复后可移除 |
| `src/Scada.Engine/History/HistoryQuarantine.cs:19-27` | 新增隔离错误类型 `ChecksumMismatch = "checksum_mismatch"`；既有隔离存储/修复校验/重导入 API 复用 |
| `src/Scada.Engine/History/HistoryWriterService.cs:38-54` | `HistoryWriterDiagnostics` 追加向后兼容可选字段 `DiskFullFailures/CorruptDatabaseFailures/ClockRollbacks/MaxClockRollbackMs` |
| `src/Scada.Engine/History/HistoryWriterService.cs:172-205` | 单调安全 `ClockNow()`：首次读取初始化；原始时钟回退时累计次数与最大回拨毫秒，逻辑时间取 `max(raw, 上次逻辑时间 + Stopwatch 单调经过毫秒)`，退避/重试/恢复时长/日志节流全部改用逻辑时间，回拨不会把重试期限推到“未来” |
| `src/Scada.Engine/History/HistoryWriterService.cs:673-745` | `OnDbFailure/OnOutageFailure` 先 `NoteFailureKind` 分类；异常链与消息同时识别 `SQLITE_FULL/13`、`SQLITE_CORRUPT/NOTADB/11/26`、`not a database/malformed`、可用空间低于拒收门槛/暂存上限，分别累加计数；不把普通 busy 误报为磁盘满或损坏 |
| `src/Scada.Engine/Maintenance/SystemWatch.cs:162-180` | `EvaluateCore` 新增可操作告警：`history_disk_full`(critical)、`history_db_corrupt`(critical)、`history_clock_rollback`（含次数与最大秒数），并保留既有 `history_writer_degraded` |
| `src/Scada.Engine/History/HistorySpoolCheckpoint.cs:145-167` | 断点原子替换 `File.Replace/File.Move` 对 Windows 共享冲突/锁冲突（`0x80070020/0x80070021`，例如杀毒或外部备份扫描刚写出的 `.tmp`）做有界退避重试（最多 8 次，总等待约 180ms），避免把瞬时文件占用误判为断点持久化失败导致误报“有待补传批次”；真实持久化失败仍返回 `false` 并由上层保留原断点 |
| `src/Scada.Data/Infrastructure/HistoryDbFactory.cs:352-381` | 修复损坏/占用月库打开失败时 `DbContext` 未释放的连接句柄泄漏：`Create/CreateAsync` 在 `EnsureCreated(Async)` 抛异常时 `Dispose(Async)` 后再抛出，使 Windows 上 `ReleaseFile` 可清池并移走损坏月库（由真实文件损坏测试暴露） |
| `tests/Scada.Engine.Tests/HistoryFaultInjectionTests.cs:34-894` | 新增 10 个 P1-7 故障注入用例及测试替身（`ControlledStore` 仅对指定 SQLite 错误码/聚合写入后退出做注入，其余走真实 SQLite/真实备份/真实 `SystemWatch`/真实损失日志） |
| `tests/Scada.Engine.Tests/HistoryOutageResilienceTests.cs:343-345` | 修正既有 `WriterLimitsSingleDrainAndKeepsServingNewSamples` 的等待条件：`Stored` 在批次写库回调内先递增，需同时等待 `spool.PendingBytes==0`（分段删除完成）后再断言，消除调度抖动（原断言仍保留且不放宽） |

## 3. 本轮独立执行证据

原始输出位于 [`docs/quality/evidence/2026-12-25-p1-7/03-regression/`](evidence/2026-12-25-p1-7/03-regression/)：

| 文件 | 命令/范围 | 结果 |
|---|---|---|
| `00-build-engine-tests.log` | `dotnet build tests/Scada.Engine.Tests/Scada.Engine.Tests.csproj -c Release` | **成功，0 错误**；2 个警告均为既有 `AlarmNotificationDispatcher` 字段警告，不在本任务文件 |
| `01-history-fault-injection.log` | `dotnet test ... --filter "FullyQualifiedName~HistoryFaultInjectionTests"`（配 `sequential.runsettings`） | **10/10 通过，总时长 15.61s** |
| `02-engine-history-regression.log` | Engine 既有历史/聚合/备份回归：`HistoryReliabilityTests`、`HistorySpoolProgressConsistencyTests`、`HistorySpoolStreamingDrainTests`、`HistoryOutageResilienceTests`、`HistoryGovernanceTests`、`AggregationRecoveryTests`、`HistoryWriterPathTests`、`HistorySpoolHaTests`、`BackupRecoveryTests`（串行集合） | **99/99 通过，总时长 1m4s** |

### 3.1 新增 10 个用例逐项观测（`HistoryFaultInjectionTests`）

| 用例 | 关键断言 |
|---|---|
| `DiskFullRaisesCriticalAlarmQuantifiesLossAndRecovers` | `Accepted=12`、内存峰值≤3、`Lost>0`、`DiskFullFailures>0`、`CorruptDatabaseFailures=0`；`history_disk_full` severity=`critical` 且含 `SQLITE_FULL`；损失日志实际丢失合计=`Lost`；恢复后 `Stored=Accepted-Lost`、`Balanced`、`Unaccounted=0`、真实库点数=`Stored` 且时间戳唯一 |
| `BusyDatabaseSpoolsReplaysAndRecoveryIsTraceable` | 故障期 `Accepted=16`、`PendingSpoolRecords≥12`、`Lost=0`、`Unaccounted=0`；损失日志有 `DatabaseFailure(Pending)`；恢复后 `Recoveries≥1`、`LastRecoveredTs/LastRecoveryDurationMs` 非空；损失日志 `RecoveryCompletedWindows≥1`、`RecoveryPendingWindows=0`；真实库 16 点无重复且前 4 值保持 |
| `CorruptSqliteMonthFileRaisesAlarmSpoolsAndRecoversAfterRemoval` | 真实现象触发 `CorruptDatabaseFailures>0`、`history_db_corrupt` critical、`Lost=0`、样本进 spool、损失日志待恢复；移除损坏文件后自动恢复 `Stored=8`、`Unaccounted=0`；2027-01 新库读回 50..53，2026-12 4 点保持，`RecoveryCompletedWindows≥1` |
| `SuddenTerminationDuringReplayRecoversCommittedAndUnwrittenBatchesWithoutDuplicates` | 崩溃后首段 2 点已入库、分段仍在、`PendingSamples=6`；重启 writer 后 `SkippedAppliedBatches=1`、`Stored=6`、`Balanced`、`Unaccounted=0`、`!Degraded`；真实库按序 1..6 共 6 点无重复，spool 清零且 0 损坏 |
| `TruncatedSpoolFileQuarantinesTailAndKeepsValidBatchesRecoverable` | 首段 2 点补传成功、截断批 0 写入；`CorruptLines=1`、隔离唯一记录 `truncated_tail`、`TagIds` 含 2、`TimeFrom=2000`、原坏内容与 payload 文件一致；损失日志 `quarantine:<id>` 且详情声明“丢失样本数未知”；重启再扫描仍单条记录、不重复写首批 |
| `ChecksumMismatchQuarantinesTamperedBatchesQuantifiesSamplesAndAllowsRepairReimport` | 合法第 1/3 批共 3 点照常入库，篡改第 2 批与缺 `sha256` 第 4 批均不写入；`CorruptLines=2`，两隔离记录均 `checksum_mismatch` 且 `MissingSamples=3/2`，详情分别识别“内容被修改或损坏/缺少有效校验和”；损失日志隔离窗口 2 个、Count 合计 5；重启不重复隔离；`Validate` 原信封失败，修复数组校验通过，`ReimportAsync` 返回 `Ok`、`ImportedSamples=3`、状态 `Reimported`，补传后读回 10/20/30 且对应隔离缺口被移除 |
| `ClockRollbackKeepsRetriesMonotonicRaisesWarningAndRecoversWhileClockStillBehind` | 回拨前 `ClockRollbacks=0`；回拨 3,600,000ms 后 `ClockRollbacks≥1`、`MaxClockRollbackMs=3,600,000`、`history_clock_rollback` 告警含 3600；数据库恢复但原始时钟仍落后≥3,500,000ms 时恢复完成（耗时<3s）、`LastRecoveryDurationMs≥800`、`RecoveryPendingWindows=0`、`RecoveryCompletedWindows≥1`，真实库 1..4 完整 |
| `MonthRolloverFailureKeepsFailedMonthQueuedAndReplayIsIdempotent` | 首次跨月 drain 抛异常：spool 仍 4 条待补、10 月已 2 点、`SkippedAppliedBatches=0`；修复路径后重放：spool 清零、`SkippedAppliedBatches=1`、10 月仍 10/11 两点、11 月新增 20/21 两点、新库文件已创建 |
| `AggregationTaskExitMidRunLeavesPendingWindowsAndRestartBackfillsWithoutDuplicates` | 中途退出后 raw 待办 ≥2 个 5 分钟窗口、聚合库已提交 1 个 Avg=10/Count=1 的窗口、尚无小时行；重启 `RunOnceAsync` 处理≥3，待办清空，5 分钟 2 窗口 Avg=10/30，小时 Avg=20/Min=10/Max=30/Count=2；再次运行返回 0 |
| `BackupWhileHistoryAndSpoolAreWrittenVerifiesAndRestoresConsistentData` | 3 次尝试内确证备份调用期间并发写入计数增长；`VerifyAsync.Valid=true` 且 `HistoryFiles≥1`；全新目录 `RestoreAsync.Ok=true`；恢复月库 `PRAGMA integrity_check=ok`、行数∈[200, 200+并发写入数]；恢复 spool `PendingSamples≥1`、补传后 `CorruptLines=0`、隔离为空、备份前暂存点值 777 可查 |

### 3.2 测试环境说明

- 默认并行集合首轮运行中，既有内存敏感用例 `HistorySpoolStreamingDrainTests.StreamingDrainOfLargeBacklogKeepsPrivateMemoryBoundedAndCountsExact` 因同进程其他历史测试并发分配导致 GC 后托管堆净增 70.3MB 超过其既有阈值而失败；该用例单独运行通过，最终全部 99 个历史回归在 `sequential.runsettings`（禁用测试集并行）下 **99/99 通过**。本任务未修改该内存断言。
- 复测期间 Windows 对临时断点文件的瞬时占用（`File.Replace` 报 `0x80070020` 共享冲突）在既有 `HistorySpool*` 用例中偶发出现，导致“断点持久化失败”误报；已对瞬时共享/锁冲突增加有界重试（见 §2），并修正了 `WriterLimitsSingleDrain...` 的等待竞态，随后复跑全套 99 个历史回归 **99/99 通过**。
- 本轮尝试构建 `tests/Scada.Endurance.Tests` 时，工作区另一个正在运行的任务的 `.NET Host` 进程锁定了 `src/Scada.Server/bin/Release/...` 输出文件，导致 MSBuild 复制 DLL 失败；因此本轮未重跑耐力项目（`StorageFaultTests`/`HistoryRecoveryTests`/`BackupEnduranceTests` 保留既有覆盖，不计入本轮通过证据）。新增 Engine 用例已独立覆盖相同故障面并通过真实 SQLite 断言。

## 4. 验收标准逐条对照

| # | 验收标准 | 结论 | 证据 |
|---:|---|---|---|
| 1 | 进程异常退出后可以恢复未写入数据 | 通过 | `SuddenTerminationDuringReplay...`：提交后崩溃不丢已提交批（账本跳过重放）、未写入 2 批重启补写，6 点无丢失无重复；`HistorySpoolProgressConsistencyTests` 中断矩阵与 100 轮随机中断回归通过 |
| 2 | spool 文件损坏时不会静默丢弃数据 | 通过 | 截断尾部隔离 `truncated_tail`、校验失败隔离 `checksum_mismatch`，坏内容落盘可读且在 `Quarantine.List()` 可查；合法批次继续补传；损失日志记录 `[q:id]`；重启不重复隔离；修复后可重导入 |
| 3 | 磁盘满时产生明确报警 | 通过 | `DiskFullRaisesCriticalAlarm...`：`history_disk_full` severity=`critical`（含次数与处理建议）+ `history_writer_degraded`；写入器进入降级但内存有界，恢复后可读回 `Stored` 点 |
| 4 | 历史写入服务可以恢复 | 通过 | 磁盘满、BUSY、真实损坏月库移除、时间回拨场景均在不重启进程下自动补传并回到 `Balanced/Unaccounted=0/!Degraded`；崩溃/月库切换场景由新 writer/重放恢复 |
| 5 | 数据丢失范围可量化 | 通过 | 磁盘满：`Lost` 与损失日志 `Count` 合计相等；校验失败：`MissingSamples=3/2` 写入隔离记录与损失日志 `Count` 合计 5；截断尾部：隔离记录保留测点/时间范围并明确未知样本数；各恢复场景 `Unaccounted=0`、`Stored+Lost=Accepted` |
| 6 | 恢复过程可追踪 | 通过 | 损失日志 `DatabaseFailure(Pending)→RecoveryCompleted` 与 `RecoveryPendingWindows/RecoveryCompletedWindows`；`HistoryWriterDiagnostics.Recoveries/LastRecoveredTs/LastRecoveryDurationMs/Retries`；`SystemWatch` 告警码；隔离记录/事件号 `quarantine:<id>` 与重导入状态/操作者备注 |

## 5. 变更文件

- 修改：`src/Scada.Engine/History/HistorySpool.cs`、`HistoryQuarantine.cs`、`HistorySpoolCheckpoint.cs`、`HistoryWriterService.cs`、`src/Scada.Engine/Maintenance/SystemWatch.cs`、`src/Scada.Data/Infrastructure/HistoryDbFactory.cs`、`tests/Scada.Engine.Tests/HistoryOutageResilienceTests.cs`。
- 新增：`tests/Scada.Engine.Tests/HistoryFaultInjectionTests.cs`、本验收记录、`docs/quality/evidence/2026-12-25-p1-7/03-regression/`（构建日志、新用例日志、回归日志、`sequential.runsettings`）。
- 文档更新：`docs/history-capacity.md`、`docs/history-backends.md`、`docs/quality/fault-injection-acceptance.md`、`docs/quality/landing-plan-2026-12-25.md`。

## 6. 边界与说明

1. **注入边界**：磁盘写满使用真实 `SQLITE_FULL(13)` 异常路径 + spool 空间探针低值，未在测试机物理填满磁盘；机器时间回拨使用可控逻辑时钟回拨（未修改宿主系统时钟）；进程突然终止使用 `PhaseHook` 抛出`HistorySpoolCrashException` 并丢弃所有内存对象后用全新依赖重建（未在测试进程内 `FailFast`/Kill 宿主，避免中断测试运行器）。真实文件损坏、真实 SQLite 月库创建/删除占用、真实备份/恢复与真实恢复后的 SQLite 查询均为实库执行。
2. **告警保持**：`history_disk_full`/`history_db_corrupt`/`history_clock_rollback` 使用累计计数器触发，事件处理后告警可在当前进程内继续可见供排障，直至进程重启；如需“处理后自动消警”应按维护操作时间或显式确认再扩展，本轮未改变既有 `history_writer_degraded` 的清除语义。
3. **暂存信封兼容**：新写入为 `v=2 + sha256`，旧 `v=1` 信封与旧原始样本数组继续可读并按既有损坏/隔离/账本规则处理；`CopyToAsync` 扁平快照仍输出旧数组格式供外部恢复兼容（不含校验和字段），整库备份使用 `CopyDirectoryToAsync` 原样复制 v2 分段从而保留校验和并在恢复后验证。
4. **`HistoryDbFactory` 句柄修复**：仅覆盖 `Create/CreateAsync` 在 `EnsureCreated(Async)` 失败时释放上下文；正常成功返回的上下文由调用方 `await using` 释放，与原契约一致。该修复不改变历史库 schema/迁移。
5. **聚合中途退出**：本轮使用写后取消抛出 `OperationCanceledException` 模拟任务在已提交与确认之间退出；既有 `AggregationRecoveryTests` 的失败/提交后崩溃/取消/源窗口变更与保留等待用例全部回归通过。
