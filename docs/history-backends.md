# 历史数据后端扩展（SQLite 默认 / PostgreSQL 可选）

对应 P0-04。SQLite 仍是唯一默认后端，未配置 `History:Backend` 时行为与原版本一致。本任务新增能力声明、共用契约测试、PostgreSQL 原型后端和迁移工具原型。

## 1. 后端契约与能力声明

`IHistoryBackend` 保留原有写入、查询、保留、备份、复制与待聚合接口，并新增 `Capabilities`：

- 原始值、5 分钟聚合、小时聚合
- 保留策略预演、归档、打包备份、复制、幂等批次写入
- 压缩、分区、并发查询

调用方必须按能力降级，不应按 `HistoryRoot` 下的 SQLite 文件名推断行为。SQLite 声明除压缩和数据库级并发读外均支持。

## 2. 统一语义

两种后端共用 `HistoryBackendContractTests` 验证：

- 查询时间范围为闭区间 `[from, to]`；聚合计算源窗口沿用左闭右开 `[from, to)`。
- 同一批同一 `(TagId,Ts)` 保留最后一条；跨批质量优先级为 `CommFailure > Bad > Uncertain > Good`，更差质量覆盖，更好质量不能洗白坏点。
- 正式样本覆盖同时间戳仿真样本并清除仿真标记；仿真样本不能覆盖已落盘正式点。
- 字符串值保存在 `Text`，不参与数值聚合；原始值、聚合值、坏质量计数、仿真计数与缺口语义保持一致。
- `WriteRawBatchAsync(batchId,...)` 的数据与批次账本同事务提交，重复批次跳过。
- `Accepted = Stored + Pending + Lost` 由 `HistoryWriterService` 与 `HistorySpool` 账目维持；后端故障时仍写本地 spool，恢复后按序补传，批次账本防止重复入库。

## 3. PostgreSQL 原型后端

启用方式（仅试验环境）：

```bash
History__Backend=postgresql
SCADA_SECRET_HISTORY_POSTGRES_CONNECTION_STRING="Host=...;Database=...;Username=...;Password=..."
```

连接串同样纳入 Secret Provider，文件名为 `secrets/history-postgres-connection-string`。后端自动建表 `"HistoryValue"`、`"Agg5Min"`、`"AggHour"`、`"HistoryAppliedBatch"`、`"PendingAggregation"`、`"AggregateState"`，并创建触发器把原始/5 分钟写入排入聚合待办。

能力边界（已写入 `Capabilities`，不静默假装支持）：

- 支持原始/5 分钟/小时写入与查询、最后值回看、保留清理与预演、幂等批次、并发查询。
- 不支持 SQLite 文件复制协议（主备历史复制需数据库级方案）；不支持 SQLite 式文件打包备份；归档仍由外部/后续实现负责。
- CI 使用 `postgres:16` 服务容器运行同一契约测试；2026-12-24 另在本地临时 PostgreSQL 16.9 上实跑 SQLite/PostgreSQL 契约与迁移原型（预览、断点恢复、校验、回滚）全部通过。本地未配置 `SCADA_TEST_POSTGRES` 时该用例会自动返回，不应当作已实测证据。
- 同一机器、同一 50,000 行/100 测点负载的历史后端微基准见 [history-backend-benchmark-2026-12-25.md](quality/history-backend-benchmark-2026-12-25.md)，原始 JSON 已随仓库归档。

因此 PostgreSQL 后端目前是**可编译、可契约验证的可选原型**，不是默认生产后端；在补全备份、复制、归档与真实容量压测前不得把现场默认切到 PostgreSQL。

## 4. 迁移工具原型

`tools/Scada.HistoryMigrate` 提供：

```bash
export SCADA_HISTORY_MIGRATE_TARGET='Host=...;Database=...;Username=...;Password=...'
dotnet run --project tools/Scada.HistoryMigrate -- preview  --source data/history
dotnet run --project tools/Scada.HistoryMigrate -- migrate  --source data/history --run-id 20261224-01
dotnet run --project tools/Scada.HistoryMigrate -- migrate  --source data/history --run-id 20261224-01 --resume
dotnet run --project tools/Scada.HistoryMigrate -- verify   --source data/history --run-id 20261224-01
dotnet run --project tools/Scada.HistoryMigrate -- rollback --source data/history --run-id 20261224-01
```

- 预览：统计原始/聚合分片与行数，生成源指纹，目标非空时拒绝开始。
- 迁移：只读扫描 SQLite，按 `(TagId,Ts)` 游标分批写入 PostgreSQL；进度表记录分片、表和最后键，可断点恢复；源指纹变化时拒绝恢复旧断点。
- 校验：对比三张表行数及规范化行内容摘要。
- 回滚：失败或校验不一致时自动清空本次目标表；未完成运行可人工回滚。已完成运行不会被工具自动清除，避免误删已验收或已产生新写入的数据。

迁移工具只接受空目标库，不做 SQLite 文件复制；上线切换前仍需停机窗口、源库留存、目标库备份与回切演练。
