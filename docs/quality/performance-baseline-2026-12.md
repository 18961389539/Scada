# SCADA 性能基线记录（2026-12-12）

> 用途：记录本轮性能改进的可重复基线，作为后续对照与回归依据。本文区分“本机可测”和“目标硬件/现场待测”，不把本机结果当作现场性能承诺。
>
> 环境：Windows 11、.NET 10.0.401、SQLite、本机磁盘；E2E 使用项目默认 msedge；未连接真实 PLC 或生产站点。
>
> 代码基线：2026-12-12 工作区，含本轮 P1/P2 改动。容量回归使用 Release 构建。

## 1. 历史容量基线

命令：

```powershell
dotnet test tests/Scada.Engine.Tests/Scada.Engine.Tests.csproj -c Release --filter "Category=Capacity" --logger "console;verbosity=detailed"
```

| 测点 | 样本数 | 并发读 | 查询数 | 查询 P95 | 归档总耗时 | 归档吞吐 | 单批最大耗时 | 工作集增长 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 100 | 100 | 2 | 40 | 23.2 ms | 422 ms | 23,435 样本/秒 | 61.5 ms | 43.5 MB |
| 5000 | 100 | 4 | 138 | 2431.9 ms | 20,664 ms | 23,955 样本/秒 | 331.9 ms | 76.4 MB |

结论与边界：

- 两种规模下归档吞吐接近（约 2.4 万样本/秒），说明写入路径没有随测点线性退化。
- 5000 测点时查询 P95 明显升高，主要来自每查询覆盖的序列数和 SQLite 读取；这是容量基线，不是站点 SLA。
- 本机结果只用于同一硬件上的前后对照；目标现场需要按 `docs/history-capacity.md` 的负载矩阵重跑。

### 1.1 P1-A 改造前后对比（20 测点 × 31 天小时聚合，14,880 点）

同一数据集上对比“旧路径（聚合序列 + 缺口二次读取，共 2 次）”与“新流式路径（单次读取）”：

| 轮次 | 旧路径耗时 | 新路径耗时 | 旧路径分配 | 新路径分配 |
| --- | --- | --- | --- | --- |
| 预热 | 401 ms | 54 ms | 12.37 MB | 6.38 MB |
| 第 2 次 | 64 ms | 34 ms | 10.07 MB | 6.26 MB |
| 第 3 次 | 52 ms | 37 ms | 10.07 MB | 6.26 MB |

预热后稳定值约 52 ms → 37 ms（约 29% 改善），分配约 10.07 MB → 6.26 MB（约 38% 改善）；读取次数由 2 次降为 1 次。验证代码：`tests/Scada.Engine.Tests/HistoryAggregatePerformanceTests.cs`（`Category=Performance`，不纳入 CI 门禁）。

## 2. 前端包体基线

命令：

```powershell
cd web
npm run build
```

| 指标 | 实测 | 预算 |
| --- | --- | --- |
| 初始静态闭包 | 204,356 gzip bytes / 38 files | 由 `bundle-check.mjs` 约束 |
| LoginView | 255,615 gzip bytes | 380,928 |
| OverviewView | 382,951 gzip bytes | 524,288 |
| 最大路由增量 | 498,665 gzip bytes（LayoutPreviewView） | 655,360 |

结论：PWA 预缓存 289 个文件、约 4,579 KiB；Monaco 与 ECharts 仍为惰性分包，未进入初始闭包。首屏请求数和长任务需在真实终端采集，本机包体只能作为结构回归。

## 3. 实时页刷新节奏

本轮实现后的固定节奏：

| 刷新职责 | 触发 | 周期 |
| --- | --- | --- |
| 目录/成员校验 | 常规 | 30 秒 |
| 目录/成员校验 | 质量筛选、异常排序、离线视图 | 10 秒 |
| 当前页快照 | 页面可见且连接健康 | 10 秒（同一时刻最多一个在途请求） |
| 关联报警 | 页面可见且有权限 | 20 秒 |
| 手动刷新/切页/筛选/解冻/重连 | 用户或连接事件 | 立即全量 |

已由 `web/tests/realtime-usability.spec.ts` 与 `web/tests/hub-recovery.spec.ts` 覆盖。每客户端实际请求数需在目标浏览器和网络下用 Network/Performance 面板采集 60–120 秒；本轮未做现场计数，不能据此宣称请求量下降比例。

## 4. 采集、趋势渲染与首屏

| 项 | 现有观测 | 本轮结论 |
| --- | --- | --- |
| 采集 | `CollectorMetrics`：`scada.collector.poll.duration`、`scada.collector.bus.wait`、失败分类；`/metrics` 的 `scada_device_cycle_ms`、`scada_device_poll_age_seconds` | 指标已具备，未在目标设备上采集；不预设批读调整 |
| 趋势渲染 | `TrendsView` 全量 `setOption(..., true)`；回放游标每 100ms 更新 | 需用浏览器 Performance 面板记录长任务后再决定是否拆分游标重绘 |
| 首屏 | `bundle-check.mjs` 静态闭包与路由增量预算；PWA 预缓存 | 包体已记录；首屏可操作时间需真实浏览器冷启动记录 |

本机 Edge（headless，`localhost:5080`，开发数据，单次冷启动）补充基线：

| 页面 | FCP | DOMContentLoaded | 资源数 | 传输字节 | 长任务 |
| --- | --- | --- | --- | --- | --- |
| `/login` | 212 ms | 98 ms | 64 | 398,354 | 1 条 / 65 ms |
| 登录后 `/overview`（SPA 切换，累计值） | 212 ms | 98 ms | 127 | 475,276 | 1 条 / 65 ms |
| `/trends?tagId=1`（演示数据 1 点） | 未测得稳定 FCP | — | 133 | — | 2 条 / 101 ms、79 ms |

这些数字只是本机开发机的冷启动参考，未做网络限速、未在目标终端复测；趋势页在最大返回点数下的长任务和首屏可操作时间仍需现场浏览器测量。

## 5. 待补的外部基线

以下项目需要目标硬件、目标浏览器或现场设备，不能由本机结果替代：

- 真实 PLC/Modbus/OPC UA 设备的总线等待、驱动往返和写入积压。
- 现场浏览器与网络下的首屏可操作时间、长任务、每客户端请求数。
- HA 双节点下的历史复制、报表并发和切换后的数据年龄。
- 现场磁盘类型、容量余量和长期 WAL 增长。

用户已确认按此边界结束本轮代码落地：代码与本机回归作为已完成验收，现场项按 `performance-field-baseline-checklist.md` 由现场执行并回填。

## 6. 本轮验证记录

| 验证 | 命令 | 结果 |
| --- | --- | --- |
| 历史聚合流等价与预算 | `dotnet test tests/Scada.Engine.Tests --filter FullyQualifiedName~HistoryAggregateStreamTests` | 5/5 通过 |
| 历史查询回归 | 同项目，筛选 `HistoryReliabilityTests`、`HistoryDownsamplerTests`、`HistoryGapSimulatedTests`、`HistoryAnalysisTests` | 43/43 通过 |
| 报表回归 | 同项目，筛选 `ReportTests` | 3/3 通过 |
| 历史引擎全量 | `dotnet test tests/Scada.Engine.Tests -c Debug --no-build` | 597/597 通过（含新增性能用例） |
| P1-A 改造前后对比 | `dotnet test tests/Scada.Engine.Tests --filter FullyQualifiedName~HistoryAggregatePerformanceTests` | 1/1；预热后耗时约 52→37ms、分配约 10.07→6.26MB |
| SignalR 订阅与广播 | `dotnet test tests/Scada.Server.Tests --filter FullyQualifiedName~CalculatedValueBroadcastTests|FullyQualifiedName~RealtimeSubscriptionStoreTests` | 5/5 通过 |
| 测点分页契约 | `dotnet test tests/Scada.Server.Tests --filter FullyQualifiedName~CatalogPageTests` | 6/6 通过 |
| 服务端全量 | `dotnet test tests/Scada.Server.Tests -c Debug --no-build` | 794/794 通过（14m58s） |
| 前端单元/合同 | `cd web && npm run test:unit` | 208 通过；mock 合同 541 处全部匹配 |
| 前端构建与包体 | `cd web && npm run build` | 通过；预算内 |
| API 合同 | `cd web && npm run api:types:check` | 契约一致；响应覆盖 83/464 |
| 实时页 E2E | `npx playwright test tests/realtime-usability.spec.ts` | 15/15 通过（多次复跑中的最后一次全绿） |
| 重连 E2E | `npx playwright test tests/hub-recovery.spec.ts` | 14/14 通过 |
| 监控可用性 E2E | `npx playwright test tests/monitoring-usability.spec.ts` | 12/12 通过（快照对账用例已按 30s 常量修正为 31s 时钟推进） |

监控可用性套件曾有一条画面运行时快照时钟用例失败：`SCREEN_SNAPSHOT_RECONCILE_MS=30_000`，用例原先只推进 6 秒却期望一次快照；本轮未修改 `ScreenRuntime.vue`/`screenSnapshot.ts`，只将该用例的时钟推进改为 31 秒，复跑 12/12 全绿。