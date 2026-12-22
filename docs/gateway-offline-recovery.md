# 网关离线补传恢复能力与可视化

> 对应评审改进项 10。本文说明网关断网恢复、补传限速、剩余容量预测、异常包隔离和恢复报告的运行方式与验收口径。

## 1. 保留机制与本地数据结构

- 保留既有流编号 `StreamId`、单调递增 `Sequence`、会话头 `X-Scada-Session`、负载摘要 `X-Scada-Payload-Sha256` 和确认响应校验；错误确认序号不会删除队首数据，也不能跳过未确认数据。
- `GatewayAgentStore` 原地升级到 schema v3，在既有 `Outbox`/`CommandJournal`/`SpoolFlow`/`PauseIntervals` 之外新增：
  - `RecoveryRuns`：每轮恢复的开始/完成时间、初始与总待补传批数/字节、已恢复批数/字节、最后确认时间；网关重启后继续沿用未完成轮次。
  - `Quarantine`：损坏数据包的序号、原始内容、摘要、错误原因、隔离时间、人工处理时间与说明。
  - `LaneFlow`：按秒分桶记录实时上传（Realtime）与历史补传（Backfill）的批数和字节数，用于分流统计与补传吞吐估算。
- v1/v2 网关库升级只新增表并保留既有待传包，不改变流编号与序号续接。

## 2. 实时上传与历史补传的资源预算

网关宿主配置（`GatewayAgentOptions`）：

| 配置项 | 默认值 | 说明 |
|---|---|---|
| `TelemetryUploadIntervalMs` | 100 | 实时上传最小间隔；独立于补传预算 |
| `BackfillUploadIntervalMs` | 250 | 历史补传基准间隔 |
| `BackfillBytesPerSecond` | 1048576（1 MiB/s） | 历史补传 1 秒桶字节令牌桶容量；设为 0 表示不限制字节 |
| `BackfillThresholdMs` | 15000 | 首次积压包按落盘时间超过该阈值判定为历史补传 |

- 实时上传与历史补传分别维护下一次发送时刻；补传等待不会阻塞新到的实时包。
- 一旦存在未完成恢复轮次，后续批次按历史补传计费，直到队列清空、恢复轮次完成。
- 补传字节预算按 1 秒令牌桶执行；`GetBudgetStatus()` 暴露中心负载级别、生效间隔/字节预算、是否降速、累计限速等待时长与实时保留比例。

### 中心负载调速

中心 `GatewayCenterService` 根据持久收件箱待处理压力计算 `GatewayServerLoad`（1 秒缓存），随 `hello` 与 `heartbeat` 回执下发给网关：

- `score = clamp(max(待处理字节 / MaxInboxPendingBytes, 待处理批数 / 2000), 0, 1)`。
- `score >= 0.75` → `Overloaded`：建议补传间隔 5000 ms，实时保留比例 0.9，网关闭环间隔 ×4、补传字节预算 ×0.25。
- `score >= 0.3` → `Busy`：建议补传间隔 1500 ms，实时保留比例 0.75，网关闭环间隔 ×2、补传字节预算 ×0.5。
- 其余 → `Normal`：建议 0 ms，实时保留比例 0.5，倍率均 1。

生效补传间隔取 `max(基准间隔 × 负载倍率, 中心建议间隔)`，上限 600000 ms。实时上传仍按独立预算运行。

## 3. 补传进度与剩余暂存空间预测

`GatewayStorageReport`（随心跳/状态上报，页面与恢复报告展示）新增：

- `RemainingQueueBytes` / `RemainingDiskBytes` / `RemainingCapacityBytes`：剩余队列容量、扣除磁盘预留后的可用磁盘空间，以及两者较小值（还能继续暂存的字节数）。
- `Backfill`：`GatewayBackfillProgress`，包含恢复状态 `Idle/Waiting/Recovering/Completed`、初始/累计/已恢复/待补传批数与字节、进度比例、实测或按预算估算的吞吐（`ThroughputSource = measured/budget/none`）、预计剩余秒数与完成时间戳。
- `UploadFlow`：最近 60 秒实时/补传分流统计。
- `UploadBudget`：当前上传预算与中心负载状态。
- `Quarantine`：本地隔离待处理数、累计数与最早待处理时间。
- 保留原有 `EstimatedOfflineSeconds` 与 `LimitSource`（`queue`/`disk`），用于预测剩余可离线时长。

吞吐优先取最近 60 秒 `LaneFlow` 的实测补传确认字节数计算；没有实测流量时按当前生效补传预算估算；两者都没有时不给 ETA（返回空值及提示）。

## 4. 异常数据包隔离与人工处理入口

- 读取队首包时校验摘要、流编号与序号：发现损坏/不可解析/不一致包时，将其移入 `Quarantine` 并记录 `SkippedSequences`，继续读取下一个正常包，不再让整条 Outbox 卡死。
- 下一个正常包上传时附带 `X-Scada-Skipped-Sequences: 2,3` 形式的严格递增序号清单；只有成功确认当前正常包后才清除跳过清单；错误确认或重试失败时保留隔离状态与跳过清单，供重发。
- 中心 `GatewayCenterService.AcceptAsync` 只接受与 `ReceivedThrough + 1 .. Sequence - 1` 完全一致的连续隔离序号：
  - 列表格式非法/不严格递增 → 400；
  - 缺失序号、不连续或与范围不符 → 409；
  - 完全一致时允许跳跃并记入操作审计（`异常数据包已隔离，显式跳过序号：from～to`）。
- 人工处理入口（网关宿主命令行）：

```powershell
Scada.Gateway.Host.exe --Quarantine=list
Scada.Gateway.Host.exe --Quarantine=resolve --QuarantineId=3 --QuarantineResolution="人工确认磁盘损坏，记录后废弃"
```

`list` 返回隔离项（编号、序号、摘要、错误、隔离/处理时间与说明）；`resolve` 为人工确认后的记录标记，不修改原始 Outbox 的流编号与序号。页面详情展示本地隔离待处理数与累计数。

## 5. 网关恢复报告与页面

- 新增 `GET /api/gateways/{id}/recovery-report`，返回 `GatewayRecoveryReport`：网关会话与连接状态、补传状态/进度/吞吐/预计恢复时间、剩余暂存空间与可离线时长、存储暂停统计、本地隔离与中心死信、最近 24 小时中心收件/历史完成/死信批数、上传预算与分流统计、最近一次存储报告，以及中文 `Notes` 摘要。
- 页面 `GatewaysView.vue`：
  - 网关列表显示补传简要状态、剩余待传量与预计恢复时间；
  - 详情显示补传进度与 ETA、剩余暂存空间、实时/补传预算、中心负载、上传分流统计、本地异常隔离数与完整恢复报告，支持手动刷新与错误提示；
  - 前端契约类型与中英文文案已同步，`contractDrift.ts` 已登记新增同名 DTO 的漂移检查。

## 6. 验收对照

| 验收项 | 实现与验证 |
|---|---|
| 模拟断网 24 小时容量充足不丢数据 | `GatewayCenterTests.TwentyFourHourOfflineBackfillSurvivesReconnectDropsRestartAndDuplicates`：按 10 分钟 1 批压缩为 144 批模拟 24 小时积压，容量充足全部落盘，恢复后 144 批全部入库历史且值逐一对应 |
| 补传过程中再次断网，恢复后续传 | 同上：首轮补传 40 批后 503/中止模拟再次断网，已确认数量保持，重启后继续传完剩余批次 |
| 重复发送相同包不产生重复业务数据 | 同上：同一包重复 `AcceptAsync` 返回原确认（序号 1），收件箱 144 条、历史 144 点、轨迹序号去重后 144 条；`GatewayRecoveryEnhancementTests` 覆盖错误确认保留待传包 |
| 错误确认序号不得删除待上传数据 | `GatewayRecoveryEnhancementTests.WrongAcknowledgementKeepsQuarantineSkipRecoveryProgressAndPendingPacket`：确认序号不等于队首时抛错，待传批数、隔离跳过清单与恢复进度保持不变 |
| 网关重启后待补传数量准确 | `GatewayRecoveryEnhancementTests.RecoveryProgressSurvivesRestartAndReportsRemainingDataEtaAndCapacity`、`GatewaySpoolHealthTests.SchemaOneIsUpgradedInPlaceWithoutLosingQueuedPackets` 及 24 小时用例（重开 SQLite 后待传量/已恢复批数一致） |
| 补传期间实时采集周期增幅不超过 10% | `GatewayRecoveryEnhancementTests.BackfillUploadDoesNotDelayRealtimeAcquisitionCycleByMoreThanTenPercent`：实时落盘循环与 400 ms 慢补传请求并行，按 200 ms 周期对照基线与补传中耗时（≤ 基线×1.10 + 25 ms），并核对补传期间单次落盘中位耗时 |
| 页面可查看剩余数据量及预计恢复时间 | 网关列表与详情展示 `Backfill`/`Remaining*`/ETA；前端 `vue-tsc`、`i18n:check` 通过，契约已含 `/api/gateways/{id}/recovery-report` |