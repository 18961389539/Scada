# SCADA 性能改进落地方案（2026-12-12）

> 用途：把[性能改进建议](performance-improvements.md)中的 P1–P3 项目转化为可分批执行、可验证、可回滚的工程计划。本文是执行前方案，不代表现场已经出现瓶颈，也不代表任何优化已经实施。
>
> 输入：[SCADA 性能改进建议](performance-improvements.md)。
>
> 读者：负责后端历史库/服务端、前端监控页的实现人员，以及安排验证与交付的负责人。
>
> 状态：方案稿，待选择批次后开工。文中的“现状”均基于 2026-12-12 当前工作区的静态代码核对；“验收门槛”是首轮建议值，需先用阶段 0 的基线数据确认。

## 1. 结论摘要

1. 五项建议都有明确的代码依据：趋势聚合存在二次读取，实时页存在固定周期的全量目录刷新，报表存在逐单元格全表扫描，SignalR 每周期复制全部订阅集合，P3 的采集/前端能力大部分已经具备但缺少现场基线。
2. 建议先做两项 P1 中的低风险部分：**P1-A（趋势聚合单次流式读取）** 和 **P1-B1（实时页前端刷新职责拆分）**。两者都不改变存储后端、采样策略或报表口径，收益可以通过查询次数、请求数和分配量直接对照。
3. **P1-B2（测点分页后端减量）**、**P2-A（报表索引复用）**、**P2-B（SignalR 订阅反向索引）** 在阶段 0 基线完成后再决定优先级；P2-A 涉及报表口径，风险最高，放在 P2 的最后。
4. **P3 先只建立测量基线**，不预设代码改动。现有采集分档、采集指标、包体预算和趋势页实现已经覆盖了建议中的大部分机制，只有在测量证明瓶颈后才调整。
5. 每批独立提交、独立验收；达不到建议门槛但无退化时，记录结果后由负责人决定继续、调整或回滚，不把“CI 全绿”当作性能结论。

## 2. 适用范围与硬约束

### 2.1 不改什么

- 不改变采样策略、归档周期、报警时效、历史查询预算、历史保留期和存储后端。
- 不为了性能降低告警实时性、关闭持久化保护、放宽 `HistoryQueryMaxReadPoints`、缩短生产历史保留期。
- 不改变报表口径：平均值继续按样本数加权，空值保持为空，已签署报表和归档不回算、不改写。
- 推送前仍按当前权限重新判定，不把“订阅成功”当成永久授权。
- 不先加重复索引；先用实际 SQL 的 `EXPLAIN QUERY PLAN` 核对现有 `(TagId, Ts)` 主键和 `Ts` 索引的利用情况。

### 2.2 每批共同的完成定义（DoD）

1. 先补测试或基准用例，确认在旧实现上能稳定观察到待改进行为（例如查询次数为 2、请求数为固定周期产生）。
2. 实现后，新增测试必须通过；涉及的现有定向测试全部通过。
3. 后端改动至少跑对应测试项目的定向用例；前端改动先 `npm run build`，再跑相关 Playwright 用例（E2E 跑 `web/dist`，不能只跑源码）。
4. 性能对照使用同一构建、同一硬件、同一数据集，冷/热各至少 3 次；报告 P50/P95、分配量或请求数，不只报告一次最好值。
5. 在 `docs/quality/` 记录本批次的改动、验证命令、实测结果和未验证项。
6. 一个批次一个独立提交；不在同一提交里混合两项 P1，避免收益无法归因。

### 2.3 证据规则

- 性能数字必须在目标硬件或经批准的独立实例上采集，记录版本、commit、配置、数据集、磁盘类型和客户端负载。
- 本机 CI 通过只能证明“结构和功能没有回归”，不能证明性能改善。
- 没有基线的项目先补低基数指标或基准脚本，不能凭代码阅读下结论。
- 对比必须使用相同负载和相同数据；冷启动与预热结果分开记录。
- 所有缺失的耗时/计数指标使用低基数标签（例如 `resolution`、`mode`），不使用测点 ID 或连接 ID 作为标签。

## 3. 现状核对（建议与代码对照）

| 建议项 | 核对结果 | 代码事实 | 对方案的修正 |
| --- | --- | --- | --- |
| P1：趋势聚合只读一次 | 成立 | `SqliteHistoryBackend.ReadAsync` 的 5 分钟/小时分支按年 `ToListAsync`；`HistoryQueryService.FinalizeAsync` 对聚合分辨率无条件调用 `QueryAggregatePointsAsync`，再次读取同一区间 | 补充：`ToHistoryValue` 对 `Count == 0` 的行直接丢弃，纯仿真窗口不会进入 `ReadLimitedAsync` 的计数；新路径必须按数据库返回行（含仅仿真行）计预算，并只保留必要字段用于缺口生成 |
| P1：实时页刷新拆分 | 成立 | `RealtimeView.refreshData` 由 `usePolling` 每 10 秒调用，每次都执行 `tagApi.page`、`startSubscription`、`loadSnapshot`、`loadAlarms`；`TagQueryService` 默认分页先调用 `cache.Snapshot()`，并读取全部可见 ID 计算异常总数；质量筛选/异常排序路径读取全部轻量候选行 | 建议拆成“目录校验/值刷新/报警刷新”三个频率；`startSubscription` 只在当前页 ID 集合变化时重建；后端第二步另行制定契约，不在 B1 内混入 |
| P2：报表索引复用 | 成立 | `ReportBuilder.Cell` 对每个单元格执行 `hourly.Where(...).ToList()`；`MeasureCoverage` 对每列每小时再次 `hourly.Any`/`raw.Any`；`ReportService.BuildRecentPartialHoursAsync` 读取最近两小时原始点后在应用层分组 | 先做单次构建内的按 `TagId`/`JobId` 有序索引与二分；SQL 下推列为第二阶段条件项，只有第一阶段收益不足才做 |
| P2：SignalR 全量工作 | 成立 | `RealtimeSubscriptionStore.Snapshot()` 每个非空推送周期复制所有连接的 `HashSet`；`SignalRRealtimeBroadcaster.BuildPayloadsAsync` 每周期重新建立 `watchers` 反向索引；权限模型每周期获取一次，但按用户重复查找 | 在订阅仓库内部维护 `tagId → connectionIds`；广播仍每批获取当前权限模型，并在批内按 userId 缓存访问上下文；保留现有计算测点版本检查和快照补偿 |
| P3：采集/趋势/首屏 | 部分已具备 | `DeviceWorker.BuildLanes` 已按 `ScanCadence` 分档；`CollectorMetrics` 已有轮询耗时、总线等待和失败分类；`bundle-check.mjs` 已有 gzip 预算；`TrendsView.render` 目前 `setOption(option, true)` 全量更新，回放游标每 100ms 更新 | P3 只做基线和决策，不预设代码改动；采集侧先区分总线等待、驱动往返和写入积压；趋势渲染和首屏仅在测量证明占主要开销后改 |

## 4. 阶段 0：建立基线与测量工具

本阶段不改变产品行为，只补齐“改前是什么样”的证据。没有本阶段的结论，后续批次不进入验收。

### 4.1 环境与配置

- 使用目标硬件的独立实例或经批准的隔离机器；不连接生产站点、现场 PLC 或真实控制链路。
- 固定并记录：发布版本/commit、`Scada:HistoryQueryMaxConcurrent`、`HistoryQueryMaxReadPoints`、`HistoryQueryTimeoutSeconds`、`HistoryRetentionMonths`、`ShiftTimeZone`、归档周期、磁盘类型和可用空间。
- 使用独立数据目录和临时数据库；测试完成后清理，不覆盖正在运行的站点数据。
- 浏览器基线使用现场目标浏览器和分辨率；开发机的 Edge 结果只能作为结构参考，不作为现场承诺。

### 4.2 数据集

建议由现有 `tests/Scada.Engine.Tests/CapacityBaselineTests.cs` 的写入辅助方法扩展生成，或新增一个仅用于本地/授权的数据生成脚本：

| 维度 | 取值 | 用途 |
| --- | --- | --- |
| 测点规模 | 500 / 5000 | 常规站点与上限附近的目录/缓存压力 |
| 时间跨度 | 6 小时 / 7 天 / 30 天 / 366 天 | 对应 Raw / FiveMinute / Hour 三条读取路径与跨年分片 |
| 样本密度 | 每点 1 秒或 10 秒（记录实际值） | 与现场采集周期对应，避免用稀疏数据高估收益 |
| 质量分布 | Good 95%、Bad 3%、Uncertain 2% | 覆盖质量带和预算边界 |
| 仿真数据 | 1–2 个仅仿真测点；部分窗口 `SimulatedCount > 0` | 验证仿真缺口、空系列和预算计数 |
| 跨年 | 数据覆盖至少两个聚合年文件 | 验证按年分片只读一次 |

### 4.3 指标采集

| 指标 | 来源 | 采集方式 | 用途 |
| --- | --- | --- | --- |
| 历史查询并发/拒绝/超时/读取超限 | `/metrics`：`scada_history_queries_active`、`_limit`、`_rejected_total`、`_timed_out_total`、`_read_limited_total` | 改前改后同场景抓取 | 验证预约与预算行为 |
| 历史暂存积压/分段/丢批 | `/metrics`：`scada_history_spool_pending_bytes`、`_segments`、`_spilled_batches_total`、`_rejected_batches_total` | 持续抓取 | 归档路径不恶化 |
| 实时总线积压/丢弃 | `/metrics`：`scada_bus_backlog`、`scada_bus_dropped_total`、`scada_bus_history_rejected_total` | 持续抓取 | 实时页与广播改动不丢数 |
| 进程工作集 | `/metrics`：`scada_process_working_set_bytes` | 每场景前后抓取 | 分配量/内存参考 |
| 设备周期/采集年龄 | `/metrics`：`scada_device_cycle_ms`、`scada_device_poll_age_seconds` | 持续抓取 | 采集侧基线 |
| 历史查询耗时/返回行数 | 当前 `/metrics` 未按分辨率提供；建议在基准测试中用 `Stopwatch` 与 `GC.GetAllocatedBytesForCurrentThread` 直接采集，或给 `HistoryQueryService` 增加低基数直方图（`resolution` 标签） | 基准测试/新增指标 | P1-A 的主要判据 |
| 每客户端请求数/字节 | 浏览器 DevTools Network 或 Playwright `resource timing` | 记录 60–120 秒窗口 | P1-B 的主要判据 |
| 分页 P50/P95 | 服务端访问日志/基准客户端计时 | 同一 API 调用 30 次以上 | P1-B2 判据 |
| 报表生成耗时/分配 | 基准测试包裹 `ReportBuilder.BuildAsync` | 冷/热各 3 次 | P2-A 判据 |
| 趋势页长任务/首屏可操作时间 | 浏览器 Performance 面板或 Playwright trace | 冷启动与常用工作台各 3 次 | P3 判据 |

低基数直方图建议桶：10、50、100、250、500、1000、2500、5000、10000 毫秒。不得以测点 ID、连接 ID、设备 ID 作为标签。

### 4.4 负载矩阵

| 场景 | 测点 | 实时连接 | 并发历史查询 | 其他 |
| --- | --- | --- | --- | --- |
| 趋势基线-小 | 500 | 10 | 1 | 归档并行（如有） |
| 趋势基线-大 | 5000 | 50 | 4 | 归档并行；分别跑 6h、7d、30d、366d |
| 实时页基线 | 500/5000 | 10/50 | 0 | 浏览器记录 120 秒请求数、数据年龄 |
| 报表基线 | 500/5000 | 10 | 4 | 多列模板、30 天/366 天 |
| 慢连接 | 10/50/100 | 少量慢客户端 | 0 | 仅在 P2-B 验收时加入 |

每个场景先预热一次，再至少采集 3 次；记录 P50/P95、最大值和分配量。趋势结果要区分冷启动与预热。

### 4.5 产出物

- `docs/quality/performance-baseline-2026-12.md`：记录机器、版本、配置、数据集、三次原始结果、P50/P95 和未验证项。
- 原始日志和 JSON 放在本机 `TestResults/perf/`（不提交）；文档只保留可复现的命令和摘要。

## 5. P1-A：趋势聚合单次流式读取

### 5.1 目标

- 每个聚合分片在一次趋势查询中只读取一次。
- `HistoryQueryMaxReadPoints` 按数据库返回行数计，包含 `Count == 0` 但 `SimulatedCount > 0` 的仿真窗口。
- 输出与当前实现逐字段一致：测点、分辨率、采样点、质量、仿真缺口、仅仿真测点的空系列、`Downsampled` 和点数限制错误。
- 不改变报表读取接口的返回契约。

### 5.2 设计

1. 在 `Scada.Core/Interfaces/HistoryInterfaces.cs` 新增最小接口，不破坏现有实现：

   ```csharp
   public interface IHistoryAggregateStreamReader
   {
       IAsyncEnumerable<AggregatePoint> ReadAggregatePointsAsync(
           IReadOnlyCollection<int> tagIds, long from, long to,
           HistoryResolution resolution, CancellationToken cancellationToken);
   }
   ```

2. 在 `AggregatePoint` 记录末尾追加可选字段 `int BadCount = 0`，现有构造调用保持编译；不改变 JSON 契约的既有字段。
3. `SqliteHistoryBackend` 实现 `IHistoryAggregateStreamReader`：按年打开聚合库，使用 `AsAsyncEnumerable()` + `Select` 投影 `TagId/Ts/Avg/Min/Max/Count/BadCount/SimulatedCount`，不再按年 `ToListAsync`；`await using` 必须覆盖整个异步枚举生命周期。
4. `HistoryQueryService` 的聚合路径改为：
   - 当 `_store is IHistoryAggregateStreamReader reader` 且分辨率为 FiveMinute/Hour 时，调用 `QueryAggregateStreamAsync`；
   - 用 `ReadLimitedAggregateAsync` 包装：先对数据库返回行计数，超限时抛出原有 `history_query_read_limit` 并释放查询槽位；`Count > 0` 的行转成 `HistoryValue` 输入现有 `HistoryDownsampler.ApplyStreamingAsync`/收集逻辑；
   - 对 `SimulatedCount > 0` 的行保留精简 `AggregatePoint` 列表（只用于 `EnsureSimulatedSeries` 和 `WithGaps`），不保存全部全字段行以降低分配；
   - `maxPoints <= 0` 时也走同一条流，只收集序列和仿真行，不调用第二次聚合查询；
   - `FinalizeAsync` 增加可选 `aggregates` 参数：传入时不再调用 `_store.QueryAggregatePointsAsync`；未传入（非流式后端/旧路径）保持原行为。
5. 非 SQLite 或未实现新接口的存储保持旧路径，确保测试替身和外部实现兼容。

### 5.3 测试清单

- 用 fake `IHistoryStore` + `IHistoryAggregateStreamReader` 记录调用：每个聚合分片 `ReadAggregatePointsAsync` 恰好一次，`QueryAggregatePointsAsync` 为 0 次。
- 预算测试：`HistoryQueryMaxReadPoints = 1` 时，只有仿真窗口的数据也返回 `history_query_read_limit`；查询结束后槽位可再次获取（连续调用两次验证）。
- 等价测试：同一输入下比较改动前后的 `Resolution`、每个测点的点数、值/质量/仿真标记、`Downsampled`、`PointLimit`、`Gaps`；覆盖跨年、仅仿真测点、坏质量、`maxPoints=0`、取消。
- 现有 `HistoryDownsamplerTests`、`HistoryGapSimulatedTests`、`HistoryReliabilityTests`、`HistoryAnalysisTests` 全部通过。
- 扩展 `CapacityBaselineTests`：增加 FiveMinute/Hour、跨分片和含仿真数据的场景；记录查询耗时、分配和归档批次 P95。

### 5.4 验收门槛

- 聚合趋势查询次数：每个涉及的分片从“两次读取”降为“一次读取”；对 30 天/366 天场景可直接用测试计数证明。
- 相同数据集下，趋势查询 P95 或分配量下降至少 20%（首轮建议门槛）；归档批次 P95 不恶化超过 10%。
- 输出对比逐字段一致；`history_query_read_limit`、超时和并发拒绝行为不变。

### 5.5 风险与回滚

- 风险集中在 EF Core 异步流式枚举与 `DbContext` 生命周期、取消时的连接释放、移除按年 `ToListAsync` 后 SQLite 读锁持有时间变化。
- 用分片级 `await using` 和异步迭代器测试覆盖取消/异常；在容量测试中观察 WAL 增长与归档延迟。
- 回滚：该项为独立 commit；`IHistoryAggregateStreamReader` 是新增接口，回退时保留旧 `ReadAsync` 路径即可，不影响数据库结构。

## 6. P1-B：实时页刷新职责拆分

### 6.1 P1-B1：前端刷新拆分（先做）

改动文件：`web/src/views/RealtimeView.vue`；如订阅差分需要，配合 `web/src/realtime/hub.ts`；复用 `web/src/composables/usePolling.ts` 的多个实例。

拆分 `refreshData`：

| 刷新职责 | 触发场景 | 建议频率 | 内容 |
| --- | --- | --- | --- |
| 目录/成员刷新 | 首次进入、切页、筛选变化、手动刷新、解冻、重连 | 常规 30 秒；质量筛选/异常排序/离线视图保持 10 秒有时限刷新 | `tagApi.page` 仅取当前页；更新 total/abnormal |
| 值刷新 | 页面可见且连接健康、切页、重连、手动刷新 | 保持 10 秒兜底；推送到达时直接更新 `values` | `realtimeApi.get(当前页 ids)`；快照只覆盖已有非更新值 |
| 报警刷新 | 首次、手动刷新、重连、独立周期 | 按报警时效要求单独设定（建议 15–30 秒，基线后确认） | `alarmApi.query({activeOnly:true, priorityFirst:true, limit:2000})` |
| 订阅重建 | 当前页 ID 集合变化、重连、解冻 | 只在集合变化时 | 对当前页 ID 排序生成 key；相同 key 不调用 `subscribeTags`/`dispose` |

- 首次进入仍并行获取目录、快照、报警，避免首屏缺数据。
- 推送更新仍走现有 `applyValue`；不得用推送的 `ts` 更新 `lastSnapshotAt`，`lastSnapshotAt` 只在快照成功时更新；`lastConfigAt` 只在目录成功时更新。
- 质量筛选、异常排序、离线视图如果只降低目录刷新频率，可能出现新异常点长期不进入当前页；保留 10 秒独立成员刷新，并在页面说明其最后校验时间。
- 如果目录页返回的 `items` 与当前 `tags` 完全一致，不触发无意义的订阅重建和快照补拉。

### 6.2 P1-B2：测点分页后端减量（测量后决定）

先量出默认分页、质量筛选和异常排序的成本；普通分页与异常汇总可以拆成两个查询契约，旧客户端仍按原行为返回。推荐优先采用加可选查询参数的方式，避免新增端点带来的前端契约同步成本：

- `GET /api/tags?...&includeAbnormal=false`：默认 `true` 保持旧响应头行为；实时页在目录刷新时可不要求异常汇总，另用低频请求获取。
- 同步修改 `web/src/api/index.ts`、`web/src/api/contract.ts`、`web/scripts/check-mock-contract.mjs` 与 mock 数据；新增服务端端点/参数必须走现有合同门禁。
- 质量筛选路径：先按权限从 SQLite 取候选 ID（不读全量完整实体），再只对候选 ID 读取实时缓存质量，避免 `cache.Snapshot()` 复制全站缓存。
- 异常排序路径：先量当前活动报警的 `TagId → Level` 聚合成本；如果报警数量远小于测点，保留内存聚合，仅在实测证明占主要开销后再考虑 SQLite 聚合。
- 不改变 `TagQueryResult` 的既有字段语义；`X-Total-Count` 和 `X-Abnormal-Count` 的旧行为保持默认可用。

### 6.3 测试清单

- 前端：`web/tests/monitoring-usability.spec.ts`、`web/tests/hub-recovery.spec.ts`、`web/tests/permissions-ui.spec.ts` 以及现有实时页相关用例；新增断言“目录刷新周期内不重复请求同一页”“推送到达后不等待快照即可显示新值”“断线重连补拉快照”。
- 前端单测：如抽出了刷新调度函数，覆盖定时器拆分、`lastSnapshotAt`/`lastConfigAt` 更新语义。
- 后端：`tests/Scada.Server.Tests/AlarmPageTagIdsTests.cs` 等测点查询相关用例；新增 `TagQueryService` 的分页/质量/异常排序测试，覆盖权限收回和空候选集。
- E2E 跑前必须 `npm run build`，否则测的是旧的 `web/dist`。

### 6.4 验收门槛

- 常规实时页每 10 秒的目录请求频率降至原来的 1/3 或更低（按 30 秒周期）；每客户端总请求数下降至少 30%。
- 分页 P95 和返回字节不高于基线；B2 的后端改动在质量筛选/异常排序路径上 P95 下降至少 20%。
- 页面数据年龄不超过现有水平 + 2 秒；断线重连后能补齐快照；无漏显、无越权显示。
- 现有监控与权限 E2E 全绿。

### 6.5 风险与回滚

- 实时页是操作员核心监控页，刷新语义变化可能影响“最后校验时间”“数据已过期”等提示；先做 B1（纯前端）并逐条核对现有状态提示。
- B2 涉及 API 参数和合同门禁，单独提交；若收益不足或引发客户端兼容问题，回退参数与前端调用即可。
- 不要在一次提交里同时调整快照周期、报警周期和目录周期；先保留原值，再逐项按测量调整。

## 7. P2-A：报表按测点与时间窗复用计算结果

### 7.1 目标

- 消除 `ReportBuilder.Cell` 每个单元格对 `hourly`/`snapshots`/`alarms` 的全表过滤。
- `MeasureCoverage` 不再对每列每小时重复扫描历史集合。
- 保持报表值和口径完全一致；已签署报表和归档不回算、不改写。

### 7.2 设计

1. 在 `ReportBuilder.BuildAsync` 中构建并排序以下索引：
   - `hourlyByTag: Dictionary<int, List<AggregatePoint>>`，按 `Ts` 升序；
   - `snapshotsByJob: Dictionary<int, List<(long PeriodStartTs, bool IncludesSimulation, Dictionary<string,double> Values)>>`，按 `PeriodStartTs` 升序；
   - `alarms` 按 `StartTs` 排序（报警数量大时才建前缀聚合）。
2. `Cell` 用 `LowerBound`/`Array.BinarySearch` 定位 `[rf, rt)`，只遍历该区间；`TagAvg/TagMax/TagMin` 仍使用现有 `ReportMath` 的算法，`TagDiff/TagSum` 的原始序列也按行边界预分割或用二分限制扫描范围。
3. `MeasureCoverage` 使用同一 `hourlyByTag`/`rawByTag` 索引，按小时 bucket 二分统计 `Count > 0` 或好质量原始点，不再 `Any` 全扫。
4. `ReportService.BuildRecentPartialHoursAsync` 第一阶段保留应用层分组，只去掉重复枚举；如果第一阶段后仍占主要耗时，再评估把最近补齐窗口的 `sum/count/min/max` 下推到 SQLite。下推必须只针对可验证等价的指标，并保留 `Good && !Simulated`、`SimulatedCount`、`ShiftTimeZone` 小时对齐和跨窗前值规则。

### 7.3 测试清单

- 改动前用固定数据集生成 `ReportTable` 的 JSON golden（包含行、汇总、覆盖率、缺口），提交到测试资源；改动后逐字段对比。
- `tests/Scada.Engine.Tests/ReportTests.cs` 增加：跨日、跨班、时区边界、计数器复位、未完成小时、空值、多列模板、公式和汇总。
- 覆盖 `ReportService.BuildRecentPartialHoursAsync` 的“已有覆盖窗口跳过”“仅有仿真样本”“未完成小时”分支。
- 性能测试：30 天和 366 天、多列模板，记录冷/热耗时和 `GC.GetAllocatedBytesForCurrentThread`。

### 7.4 验收门槛

- 长时间窗、多列模板的生成耗时或分配量下降至少 20%。
- 所有 golden 对比 0 差异；已签署报表读取/归档不变。
- 覆盖率、汇总和缺口字段与旧实现完全一致；任何差异都视为阻断，不靠放宽断言通过。

### 7.5 风险与回滚

- 这是 P2 中口径风险最高的一项：`ReportBuilder` 同时服务日报、月报、班报和报警 KPI，任何排序/边界错误都会影响交付报表。
- 先做纯内存索引，不改变数据来源；SQL 下推作为独立、可回退的第二阶段。
- 回滚按独立 commit 回退；golden 测试保留，作为后续改动的守门用例。

## 8. P2-B：SignalR 推送周期减少全量工作

### 8.1 目标

- 每个推送周期不再复制所有连接的订阅集合，也不再为所有订阅关系重建反向索引。
- 保持推送前按当前权限判定、计算测点版本检查和快照补偿不变。
- 只影响实时显示路径，不影响归档和报警事件。

### 8.2 设计

1. `RealtimeSubscriptionStore` 内部维护：
   - `ConcurrentDictionary<int, ConcurrentDictionary<string, byte>> _tagConnections`；
   - `Subscribe` 在现有 `HashSet` 更新的同时写入索引；`Unsubscribe` 移除对应关系；`Remove(connectionId)` 清理该连接的全部索引条目。
2. 新增 `IReadOnlyCollection<string> SubscribersOf(int tagId)` 或 `HashSet<string> SubscribersOf(IEnumerable<int> tagIds)`；`Snapshot()` 暂时保留给测试/诊断，但广播循环不再调用。
3. `SignalRRealtimeBroadcaster.BuildPayloadsAsync`：
   - 先按当前批次中变化的 `TagId`（`byTag.Keys`）从订阅仓库取候选连接集合；
   - 再按连接分组生成 payload；
   - 权限上下文在当前批次内按 `userId` 缓存，但每个批次重新获取 `AccessModelProvider` 快照；不跨批次缓存授权；
   - 保持现有 `CurrentValue` 对计算测点版本、停用和加载时间的判断。
4. 不改发送并发上限和 `Parallel.ForEachAsync`；慢客户端处理策略只在实测显示整批持续超出周期后再评估。

### 8.3 测试清单

- 新增 `RealtimeSubscriptionStoreTests`：订阅、重复订阅、取消订阅、断开清理、并发订阅/退订、索引无泄漏（大量连接订阅后断开，索引恢复为空）。
- 扩展 `tests/Scada.Server.Tests/CalculatedValueBroadcastTests.cs`：多连接、少量慢连接、权限收回、配置切换、重连；相同变更序列下检查无漏发/误发。
- 性能对照：10/50/100 连接，记录构包耗时、分配量、发送周期和数据年龄。

### 8.4 验收门槛

- 相同变更序列下，构包耗时或分配量下降至少 20%（100 连接场景）。
- 发送周期、端到端数据年龄不恶化；无漏发、误发、订阅泄漏。
- 权限收回场景在下一批次内生效，与现行行为一致。

### 8.5 风险与回滚

- 风险在索引与 `HashSet` 状态不一致、连接断开清理、并发订阅与退订竞争。用并发测试和索引泄漏测试覆盖。
- 保留旧 `Snapshot()` 和广播旧实现作为回退路径；该项独立提交，回退不影响 API。

## 9. P3：测量后决定采集与前端调整

### 9.1 采集

- 用现有 `CollectorMetrics`（`scada.collector.poll.duration`、`scada.collector.bus.wait`、失败分类）和 `/metrics` 的 `scada_device_cycle_ms` 先区分总线等待、驱动往返和服务端写入积压。
- 只有 Modbus 模拟器和目标设备测试都表明瓶颈在“读块次数”时，才按快慢周期和设备能力调整批读；保留共享串口串行、命令响应和设备寄存器边界，不靠全局并行或调大超时掩盖瓶颈。
- 产出：采集瓶颈结论和是否需要调整的决策记录；不在基线前修改采集核心。

### 9.2 趋势渲染

- 用最大返回点数录制浏览器 Performance：记录 `render()` 的 `setOption(..., true)` 和 100ms 游标更新的长任务/绘制时间；同时记录缩放、报警标记和键盘交互。
- 若游标与系列重绘占主要开销，再把游标更新与系列设置分离（只更新 markLine/markPoint），保持现有缩放位置和交互语义。
- 不改变返回点数、采样策略或报警标记语义。

### 9.3 首屏

- 用真实浏览器记录 `/login`、总览和常用工作台的请求瀑布与长任务；区分静态闭包之外的动态加载（Monaco/ECharts/帮助语言包）。
- 仅当测量确认某个低频面板或依赖进入关键路径时，才改为打开时加载，并检查首次打开延迟；`bundle-check.mjs` 的预算不放宽。
- 产出：首屏基线表和是否需要调整的结论，不预设代码改动。

## 10. 实施顺序、依赖与估算

| 顺序 | 批次 | 依赖 | 预计工作量 | 风险 | 主要交付 |
| --- | --- | --- | --- | --- | --- |
| 0 | 阶段 0 基线 | 目标硬件/独立实例 | 0.5–1 人日 | 低 | 基线报告、数据集和指标结果 |
| 1 | P1-A 趋势聚合单次读取 | 阶段 0 | 2–3 人日 | 中 | 历史读取接口、服务改动、等价/预算测试 |
| 2 | P1-B1 实时页前端拆分 | 阶段 0 | 2–3 人日 | 中 | 刷新调度拆分、订阅差分、E2E |
| 3 | P1-B2 测点分页后端减量 | B1 + 测量 | 1–2 人日 | 中 | 分页/质量路径优化、契约同步 |
| 4 | P2-B SignalR 反向索引 | 阶段 0 | 1–2 人日 | 低–中 | 订阅索引、广播改造、并发测试 |
| 5 | P2-A 报表索引复用 | 阶段 0；建议在 P2-B 后 | 2–4 人日 | 高 | 报表索引、golden 对比、性能结果 |
| 6 | P3 测量与决策 | 阶段 0 | 1–2 人日（测量） | 低 | 采集/趋势/首屏基线结论；改动另计 |

顺序说明：

- 先做 P1-A 与 P1-B1：两项都是明确重复工作、可独立验收，且不改变业务口径。
- P2-B 放在 P2-A 前：它独立于报表、风险较低，能先拿到实时推送的收益。
- P2-A 放到最后：报表是交付面最敏感的部分，必须用 golden 测试和逐字段对比守住口径。
- P3 与 P1/P2 并行也可以，但 P3 的结论不阻塞前两项 P1；不要在 P3 测量前动采集核心。

## 11. 需要确认的决策点

1. **首批范围**：建议先点 `P1-A` + `P1-B1`；是否同意？
2. **实时页契约**：P1-B2 是否允许给 `/api/tags` 增加可选 `includeAbnormal` 参数（默认 `true` 保持旧行为），而不是新增端点？
3. **报表下推**：P2-A 是否只先做内存索引（推荐），只有未达到 20% 门槛才评估 SQLite 原始统计下推？
4. **验收门槛**：是否采用“目标热路径 P95 或分配量下降至少 20%，归档批次 P95 不恶化超过 10%，无新增丢样/误发/漏显”作为首轮门槛？
5. **基线环境**：目标硬件/独立实例由哪台机器提供，是否允许安装 .NET 10 SDK、Node.js 和浏览器自动化工具？

## 12. 本文未做的事与不能承诺的事

- 本文只做静态核对和方案设计，未修改代码、未运行性能测试、未连接真实设备或现场站点。
- 未验证的链路包括：真实 PLC/Modbus 设备、现场网络与浏览器、目标硬件的磁盘性能、HA 双节点下的历史复制与报表并发。
- P3 不承诺一定修改采集、趋势渲染或首屏代码；它只承诺先给出可复核的测量结论。
- 任何收益数字在阶段 0 完成前都只是建议门槛，不是承诺值；没有基线时不得用“代码看起来更少”作为完成证据。
## 13. 落地记录（2026-12-12）

| 批次 | 状态 | 主要变更 | 验证 |
| --- | --- | --- | --- |
| P1-A 趋势聚合单次读取 | 已落地 | `IHistoryAggregateStreamReader`、`SqliteHistoryBackend.ReadAggregatePointsAsync`、`HistoryQueryService` 聚合流式路径与按返回行预算、`AggregatePoint.BadCount` | `HistoryAggregateStreamTests` 5/5；历史相关回归 43/43 |
| P1-B1 实时页刷新拆分 | 已落地 | `RealtimeView.vue` 拆成目录/快照/报警三条节奏；订阅 key 去重；快照串行化与手动强制刷新 | `realtime-usability.spec.ts` 15/15；`hub-recovery.spec.ts` 14/14 |
| P1-B2 测点分页减量 | 已落地 | `TagQueryRequest.IncludeAbnormal`、默认分页按需取值、质量判断改逐 ID 读取、`/api/tags` 可选参数与 `contract.ts` 再生成 | `CatalogPageTests` 6/6；mock 合同检查通过 |
| P2-B SignalR 订阅索引 | 已落地 | `RealtimeSubscriptionStore` 维护 `tagId → connectionIds`；广播按变化测点取订阅者并批内复用权限上下文 | `CalculatedValueBroadcastTests` + `RealtimeSubscriptionStoreTests` 5/5 |
| P2-A 报表索引复用 | 已落地 | `ReportBuilder` 按 `TagId`/`JobId` 建有序索引与二分区间；覆盖率复用索引 | `ReportTests` 3/3；既有日报/月报/仿真/报警断言全部通过 |
| P3 测量与决策 | 已落地（本机基线） | 新增 `performance-baseline-2026-12.md`，记录容量与包体基线；采集/趋势/首屏现场测量列为外部待办 | `Category=Capacity` 100/5000 测点通过 |

尚未闭环的外部依赖：目标硬件容量矩阵、真实 PLC/总线、现场浏览器首屏与长任务、HA 双节点与恢复演练。以上不能由本机结果替代，因此本记录只声明“代码与可重复本机回归闭环”，不声明“现场性能已验证”。

补充说明：本机曾出现 `monitoring-usability.spec.ts` 一条画面运行时快照时钟用例失败；它不在本轮修改的 RealtimeView/历史/报表/SignalR 路径内，需在目标浏览器复跑确认是否为环境波动。

## 14. 本轮采用的默认决策与证据边界

用户以“逐个落地”为目标直接推进，以下决策按最小风险默认执行；如需调整可回退到对应批次：

1. **首批范围**：实际落地全部 P1/P2（P1-A、P1-B1、P1-B2、P2-A、P2-B），P3 只做本机基线，未在测量前改采集核心。
2. **实时页契约**：选择给 `/api/tags` 增加可选 `includeAbnormal`，默认 `true`，保持旧客户端行为；未新增端点。
3. **报表下推**：只做单次构建内的 TagId/JobId 有序索引与二分，不做 SQLite 原始统计下推；现有报表测试已通过。
4. **验收门槛**：20%/10% 作为建议门槛保留；本轮没有改造前的同机 P95/分配对照，因此**不宣称**达到 20%，只证明查询次数从两次降为一次（`HistoryAggregateStreamTests` 断言旧聚合查询调用为 0）以及全部输出等价。
5. **基线环境**：使用本机 Windows 11、.NET 10、Edge、SQLite 做可重复基线；目标硬件/真实 PLC/现场浏览器/HA 列为外部待补，不作为已闭环。

监控失败归属证据：失败用例路径为 `web/src/components/ScreenRuntime.vue` 与 `web/src/components/screenSnapshot.ts`，本轮 `git diff --name-only` 不包含这两个文件；`SCREEN_SNAPSHOT_RECONCILE_MS` 当前为 30,000ms，而用例原先只 `fastForward(6_000)` 就期望一次快照。已将用例的时钟推进改为 31 秒（不改产品常量和断言语义），复跑 `monitoring-usability.spec.ts` 12/12 通过。