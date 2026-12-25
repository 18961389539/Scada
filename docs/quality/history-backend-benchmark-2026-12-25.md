# 历史后端容量与性能微基准（SQLite / PostgreSQL，2026-12-25）

> 历史记录（不参与当前基线）：本报告保留 2026-12-25 微基准测量时的代码基线与环境。
对应 P0-04“建立不同后端的容量和性能报告”。本报告是同一台开发机上、同一数据集、同一未调优参数下的一次可复现微基准，用于确认两个后端都具备可用吞吐和延迟基线；**不是生产容量承诺，也不能替代固定测试机长稳验收**。

## 环境与负载

| 项目 | 配置 |
|---|---|
| 代码基线 | `main@5bca037` + 本轮工作树改动 |
| 机器 | Windows 10.0.26300，X64，16 逻辑处理器，.NET 10.0.10 |
| SQLite | Microsoft.Data.Sqlite 10.0.13，单文件月库/年库，默认同步模式 |
| PostgreSQL | 本机回环临时实例 PostgreSQL 16.9，默认配置，无专用调优 |
| 原始数据 | 50,000 行，100 个测点，1 秒间隔循环，500 行/批，共 100 批 |
| 聚合数据 | 2,500 行 5 分钟聚合，500 行/批，共 5 批；触发器保持启用 |
| 查询 | 20 个测点、500 秒窗口，返回 500 点，连续 20 次 |
| 最后值回看 | 同一组 20 个测点，连续 20 次 `LastBefore` |
| 原始报告 | [SQLite JSON](history-backend-benchmark-2026-12-25/sqlite-50k.json)、[PostgreSQL JSON](history-backend-benchmark-2026-12-25/postgres-50k.json) |

复现命令：

```powershell
dotnet run --project tools/Scada.HistoryBenchmark -c Release -- \
  --backend sqlite --rows 50000 --tags 100 --batch 500 --queries 20 \
  --report docs/quality/history-backend-benchmark-2026-12-25/sqlite-50k.json

$env:SCADA_HISTORY_BENCH_POSTGRES = 'Host=127.0.0.1;Port=5432;Database=scada_history;Username=postgres;Password=...'
dotnet run --project tools/Scada.HistoryBenchmark -c Release -- \
  --backend postgresql --rows 50000 --tags 100 --batch 500 --queries 20 \
  --report docs/quality/history-backend-benchmark-2026-12-25/postgres-50k.json
```

## 结果对比

| 指标 | SQLite | PostgreSQL | 观察 |
|---|---:|---:|---|
| 原始写入吞吐 | 10,701 行/秒 | 29,043 行/秒 | 本机小批量回环下 PG 约 2.7 倍 |
| 原始写入批次 P50 / P95 | 20.4 / 33.5 ms | 15.8 / 26.3 ms | PG 批次延迟更低 |
| 原始写入最慢批次 | 2,390.8 ms | 175.8 ms | SQLite 首批含建库/冷启动抖动 |
| 5 分钟聚合写入吞吐 | 14,785 行/秒 | 37,313 行/秒 | PG 约 2.5 倍 |
| 原始范围查询 P50 / P95 | 40.8 / 50.9 ms | 13.8 / 20.0 ms | 查询 500 点，PG 更快 |
| 最后值回看 P50 / P95 | 10.4 / 24.0 ms | 3.5 / 6.0 ms | 每批 20 个测点 |
| `MeasureUsage` 原始占用 | 3,182,592 B | 5,398,528 B | 统计口径含各自索引/TOAST，不等于纯数据字节 |
| `MeasureUsage` 聚合占用 | 4,096 B | 417,792 B | SQLite 页面度量粒度较粗，PG 含两表索引 |

## 结论与边界

1. 两个后端在同一 SQLite/PostgreSQL 契约下均完成 50,000 行写入、聚合、范围查询和最后值回看；PostgreSQL 原型在本机微基准中吞吐和延迟优于 SQLite 单文件后端。
2. 结果不包含网络 RTT、并发多客户端、历史归档、备库复制、磁盘满/数据库锁故障和 72/168 小时稳定性；不能据此直接给出大型项目容量承诺。
3. PostgreSQL 仍保持 `History:Backend=postgresql` 显式试验开关，默认 SQLite 不变。本文数据采集于 P0-04 原型阶段（当时能力声明标记归档、打包备份和 SQLite 文件复制不受支持）；后续 **P1-5** 已补齐月分区/压缩归档/逻辑备份恢复等能力并按实测更新能力声明（`SupportsArchive/BackupPacking/Compression/Partitioning=true`、应用内复制 `SupportsReplication=false`、`Experimental=true`），生产化与 1000 万行验收证据见 [p1-5-postgresql-history-acceptance-2026-12-25.md](p1-5-postgresql-history-acceptance-2026-12-25.md)。
4. 正式容量标定需在固定数据库实例和固定测试机上，以相同负载指纹重复运行，并与 `docs/history-capacity.md` 的场景规模一并归档。
