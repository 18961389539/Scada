# HMI 大数据量与弱网体验验收（B7-T6，2026-12-26）

> 对应 `docs/quality/landing-plan-2026-12-25.md` 的 **B7-T6 HMI/趋势/大数据量**：大表格虚拟滚动、趋势服务端降采样、查询取消、游标分页、弱网缓存、过期/质量/缺口提示、断线禁危险控制、重连自动恢复订阅与快照；50,000 测点页与 100,000 行表格实测不卡死。

## 1. 验收标准结论

| 验收标准 | 结论 | 实测证据（2026-12-26，本机 headless msedge，单 worker） |
|---|---|---|
| 50,000 个测点页面可以打开 | **通过** | `web/tests/hmi-big-data-weak-network.spec.ts` 用例 1：内存 API 提供 50,000 测点（服务端分页 500 行/页 + `X-Total-Count=50000`），测点表 `aria-rowcount=500`，DOM 仅渲染 **21 行**，首屏到 `data-presence=ready` + 总数 **1,715 ms**（断言 <20,000 ms） |
| 100,000 行表格滚动不卡死 | **通过** | 趋势原始记录表经 `/api/history/rows` 游标分页 20 页 × 5,000 行加载到 **100,000 行**（`aria-rowcount=100000`），DOM 仅 **29 行**；在 100,000 行画布上连续 68 帧随机跳转滚动：平均 **17.0 ms/帧**、P95 **17.2 ms/帧**、最大 17.9 ms（断言 P95 <100 ms）。报警表 100,000 条总量、500 行/页时虚拟表 DOM **16–22 行**（见 §2）。 |
| 30 秒断网后自动恢复 | **通过** | 用例 2：真实断开 mock WebSocket 并让 `/hubs/realtime/negotiate` 持续返回 503 达 **30,000 ms**；期间诊断 `state=reconnecting`、`pagePresence=disconnected`；恢复联网后 **1,536 ms** 内自动 `connected`、重新订阅（`serverSubscribedCount=1`）、重新拉取快照（Snapshot 0→1）、`data-trust=live`、`pagePresence=ready` |
| 过期数据有明显标识 | **通过** | 趋势页 `data-test="trend-stale-badge"`（刷新失败/离线且仍有旧曲线时显示「数据已过期」警告徽标）+ 既有 `PageStatusBar`/`data-presence=stale|disconnected`；趋势缺口层 `data-test="trend-gap-layer"`、`gap-legend-Disconnected` 与质量图例可见（E2E 断言）；实时页/画面 `DataTrustBadge[data-state=stale|disconnected|bad-quality]`、报警/测点 `data-presence` 状态沿用并回归 |
| 断线期间不能提交危险控制 | **通过** | 新增 `web/src/realtime/controlLink.ts`：浏览器离线（`navigator.onLine=false`/offline 事件）或共享实时连接曾连上后进入 `reconnecting/disconnected` 时 `assertControlLinkOpen()` 立即抛 `ControlLinkBlockedError`，不发出 HTTP；接入 `commandApi.write`、`screenApi.command`（点动 release 安全动作除外）与 `controlApi.approve/start/setMode/placeLockout/removeLockout/fieldCheck`；ScreenRuntime/RealtimeView/ControlView 同步禁用按钮并显示 `controlLink.paused`/`blocked*` 警告。E2E：断线时实时写对话框提交按钮禁用，强制点击后 `/api/commands` 请求数仍为 **0**；恢复后按钮重新可用。`controlLink.test.ts` 2/2 通过 |
| 前端内存不会随重连次数持续增长 | **通过** | E2E 在 30 秒断网恢复后再执行 **4 轮** 短断网重连，每轮均重新订阅成功；CDP `HeapProfiler.collectGarbage` 后 JS 堆 **28.4 MB → 29.0 MB（+0.6 MB）**（断言增长 <40 MB）。既有 `web/tests/hub-reconnect-buffer.spec.ts` 6/6 通过：100 轮重连每轮 200 测点 ×5 变化，缓存归零、定时器释放、强制 GC 后堆增量远低于 12 MB 阈值 |

## 2. 实施内容对照

| 实施项 | 落地内容 | 主要文件 |
|---|---|---|
| 测点表使用虚拟滚动 | 既有 `TagsView` 大页可视区渲染（>120 行切换，500 行/页仅挂载视口附近行）保留；新增测点页请求 `AbortSignal`：筛选/翻页/卸载时取消上一在途 `GET /api/tags`，旧响应不再覆盖新页 | `web/src/views/TagsView.vue`、`web/src/api/index.ts` |
| 报警表使用虚拟滚动 | `AlarmsView` 在桌面临界大页（`alarms.length > 200`，即 500 行/页档）切换自研虚拟表：固定 72px 行高、overscan 6、`aria-rowcount=alarms.length`，DOM 仅渲染 20 行上下；支持勾选、确认、故障分析、处理记录入口，保留默认 50/100/200 行的既有 `el-table` 路径与全部既有选择器；列被 `useVirtualRows` 驱动、切换数据/页码自动回到顶部 | `web/src/views/AlarmsView.vue` |
| 趋势查询使用服务端降采样 | 既有 `historyApi.query` 传绘图区 `pixelWidth`；后端 `HistoryQueryService.QueryAsync/StreamSeriesAsync` 用 `HistoryDownsampler.ResolvePointBudget(tagCount,maxPoints,pixelWidth)` 在流式读取阶段抽稀（单曲线 ≤5000 点、每像素最多 2 点），响应返回 `resolution/downsampled/pointLimit/gaps/holds`；E2E 断言请求 `pixelWidth>0`、`downsampled=true` 显示为「原始数据（已抽稀）」 | `web/src/views/TrendsView.vue`、`web/src/api/index.ts`、`src/Scada.Engine/History/HistoryQueryService.cs`（既有 P1-6 能力本轮回归验证） |
| 所有长查询支持取消 | 趋势：`query`/`rawRowsPage`/`export`/`analysis`/`alarmMarks` 各自持有 `AbortController`，新查询、清空、切点、卸载立即 `abort()`；`TrendDriftPanel` 漂移/校验请求支持取消（关闭抽屉/重复请求/卸载）；测点表 `tagApi.page`、报警 `useAlarmsView` 列表/历史/汇总/时间线均传 `AbortSignal` 并取消旧请求；`CommissioningView` 的会话详情、报告列表、监视启停、评估、导入预览/执行、生成报告、查看/导出报告、验收关联全部接入 `AbortSignal`，工具栏新增「取消」按钮 (`data-test="commissioning-cancel"`)，卸载时统一中止；后端 `HistoryQueryService` 全链透传 `CancellationToken`（Pg `CancelRequest` / SQLite 逐行检查，既有 P1-6 测试），新增原始行分页同样透传 | `web/src/views/TrendsView.vue`、`web/src/components/TrendDriftPanel.vue`、`web/src/views/TagsView.vue`、`web/src/composables/useAlarmsView.ts`、`web/src/views/CommissioningView.vue`、`web/src/api/index.ts`、`web/src/api/commissioning.ts`、`src/Scada.Engine/History/HistoryQueryService.cs` |
| 明确显示数据过期、质量异常和数据缺口 | 趋势元信息区新增 `trend-stale-badge`：有旧数据但后台刷新失败/查询失败/浏览器离线时以警告色 `el-tag` 明示「数据已过期：当前显示上次成功查询结果，请重试刷新」；既有缺口层（按 kind 计数、Estimated/Recovered 提示）、质量图例（坏质量虚线/仿真点线/缺口色块）、`PageStatusBar`、统一 `data-presence` 状态与实时页/画面 `DataTrustBadge`（live/waiting/stale/bad-quality/simulated/disconnected/unverified/unreadable）继续生效 | `web/src/views/TrendsView.vue`、`web/src/i18n/locales/zh-CN.json`、`en-US.json`（沿用 `pagePresence.ts`、`DataTrustBadge.vue`、`dataTrust.ts`） |
| 断线时自动禁止危险控制操作 | 新增 `controlLink.ts`（离线优先、hub 曾连接后掉线保持禁止、online+connected 自动解除）及 `useControlLink()`；API 层 `assertControlLinkOpen()` 在 `commandApi.write`、`screenApi.command`（`phase==='release'` 安全释放除外）与 `controlApi.approve/start/setMode/placeLockout/removeLockout/fieldCheck` 执行前同步校验；画面运行 `canCommandTag`/`canControlRecipeTemplate`/`openRecipeDownload`/`startScript`/`startSequence`/`activateCommand` 统一拒绝并反馈；实时页写按钮与对话框提交禁用并显示 `realtime-control-blocked`；控制页批准/挂牌/摘牌/就地远程切换/顺控执行与批量执行/重跑/现场核对禁用并显示 `control-link-blocked`（中止/拒绝等安全方向操作不拦截） | `web/src/realtime/controlLink.ts`（新）、`web/src/realtime/controlLink.test.ts`（新）、`web/src/api/index.ts`、`web/src/api/control.ts`、`web/src/api/screens.ts`、`web/src/components/ScreenRuntime.vue`、`web/src/views/RealtimeView.vue`、`web/src/views/ControlView.vue` |
| 重连后自动恢复订阅和快照 | 共享 hub 既有自定义退避 `HUB_RECONNECT_DELAYS_MS=[0,1000,2000,3000,5000,5000,5000,10000,10000,10000,15000]`（覆盖 30 秒中断，5 分钟窗口后 5 秒兜底重试）；`onreconnecting` 清理订阅/对齐并保留期望集合，`onreconnected` 重新同步订阅 → 按 `(Ts,Id)` 对齐快照 → 重放缓冲增量 → `connected` 并触发 `onHubReconnected` 让页面补拉；对齐缓存 `Map<tagId, latest>` 按测点合并、带上限与 15 秒超时，重连成功/退役/卸载统一清理缓冲、定时器与回调。本轮 E2E 实测 30 秒断网后订阅与快照均自动恢复（§1） | `web/src/realtime/hub.ts`（既有能力回归验证）、`docs/quality/web-reconnect-buffer.md`、`web/tests/hub-reconnect-buffer.spec.ts`、`web/tests/hmi-big-data-weak-network.spec.ts` |
| 大查询统一使用游标分页 | 新增 `HistoryQueryService.QueryRawRowsPageAsync(tagIds, from, to, afterTagId, afterTs, limit, ct)`：按 `(TagId, Ts)` 稳定升序键集分页，只装配当前页 `limit+1` 行即停止流式读取；游标测点只读取 `afterTs+1` 之后的行，不重扫前面测点；非法页大小/负数游标抛稳定错误；新增 `GET /api/history/rows?tagIds&from&to&cursor&limit`（`limit` 1–5000、区间 ≤6 小时、`RequireTagsAsync` 权限与跨区域拒绝、响应 `{items,nextCursor,hasMore,limit}` + `X-Scada-More/X-Scada-Next`，非法游标 400 `invalid_cursor`）；趋势页原始表面板从旧 `queryRaw` 全量拉取改为 `rawRowsPage` 逐页追加（每页 5000，硬上限 100,000 行）。既有外部 REST 游标、控制页 `before` 游标保持。测点/报警管理列表继续有界分页（标签 `skip/take`、报警 `offset/limit ≤500`）+ 虚拟滚动，内存不随总量增长 | `src/Scada.Engine/History/HistoryQueryService.cs`、`src/Scada.Server/Endpoints/HistoryEndpoints.cs`、`web/src/api/index.ts`、`web/src/types.ts`、`web/src/views/TrendsView.vue` |

## 3. 新增与修改文件

- 后端：`src/Scada.Engine/History/HistoryQueryService.cs`、`src/Scada.Server/Endpoints/HistoryEndpoints.cs`
- 前端：`web/src/types.ts`、`web/src/api/index.ts`、`web/src/api/control.ts`、`web/src/api/screens.ts`、`web/src/api/commissioning.ts`、`web/src/realtime/controlLink.ts`（新）、`web/src/views/TrendsView.vue`、`web/src/views/TagsView.vue`、`web/src/views/AlarmsView.vue`、`web/src/views/RealtimeView.vue`、`web/src/views/ControlView.vue`、`web/src/views/CommissioningView.vue`、`web/src/components/ScreenRuntime.vue`、`web/src/components/TrendDriftPanel.vue`、`web/src/composables/useAlarmsView.ts`、`web/src/i18n/locales/zh-CN.json`、`en-US.json`
- 测试：`web/src/realtime/controlLink.test.ts`（新）、`web/tests/hmi-big-data-weak-network.spec.ts`（新）、`tests/Scada.Engine.Tests/HistoryStreamingQueryTests.cs`（新增 `RawRowsCursorPagesCoverEveryRowOnceInStableOrderAndStopAtPageBoundary`）、`tests/Scada.Server.Tests/HistoryRawRowsEndpointTests.cs`（新）

## 4. 验证命令与结果

```powershell
# 前端类型检查：本轮改动完成后一度 exit=0；最终复跑见下方边界说明
cd web
npx vue-tsc --noEmit -p tsconfig.app.json

# i18n 键完整性：i18n ok: 8811 keys, 578 files
node scripts/i18n-check.mjs

# B7 大数据量/弱网 E2E（使用 E2E 构建产物；2 passed，1.4 分钟）
npx vite build --mode e2e
$env:PW_WORKERS='1'
npx playwright test tests/hmi-big-data-weak-network.spec.ts
# 指标写入 web/test-results/hmi-big-data-weak-network-metrics.json

# 控制安全闸单测（2/2 通过）；既有虚拟滚动单测（5/5 通过）
npx vitest run src/realtime/controlLink.test.ts src/composables/useVirtualRows.test.ts

# 后端：Engine 游标分页测试 + Server 端点测试
dotnet test tests/Scada.Engine.Tests/Scada.Engine.Tests.csproj -c Debug --no-restore --filter "FullyQualifiedName~HistoryStreamingQueryTests"
dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Debug --no-restore --filter "FullyQualifiedName~HistoryRawRowsEndpointTests"
```

**实测指标（E2E 运行输出）**

| 指标 | 实测 |
|---|---|
| 50,000 测点页打开（至 ready + 总数） | **1,715 ms**；虚拟行 **21 行** / 500 行页 |
| 报警 100,000 总量、500 行/页虚拟表 | 滚动前后 DOM 行 **16 / 22 行**，`aria-rowcount=500` |
| 100,000 行原始记录表 | 20 次游标页（5000/页）全部加载，`aria-rowcount=100000`，DOM **29 行** |
| 100,000 行滚动帧间隔（68 帧） | 平均 **17.0 ms**、P95 **17.2 ms**、最大 **17.9 ms** |
| 30 秒断网恢复 | 离线 **30,000 ms** 后恢复 **1,536 ms**；`stateDuringOutage=reconnecting`；Snapshot **0→1**；重订阅 **1 测点**；`data-trust=live` |
| 断线期间提交的危险控制 | **0**（提交按钮禁用；强制点击后 `/api/commands` 请求数 0）；恢复后按钮重新启用 |
| 4 轮短断网重连 JS 堆（强 GC 后） | **28.4 MB → 29.0 MB（+0.6 MB）** |
| 未打桩端点（不影响断言） | `GET /api/client-policy`、`GET /api/hmi/components`（由其他并行改动页面调用；本验收替身回退 `[]`） |

**后端测试结果**：`HistoryStreamingQueryTests`（含新增 1 例）通过；`HistoryRawRowsEndpointTests` 1/1 通过（3 页游标 `limit=2` 覆盖 5 行、`nextCursor`/`X-Scada-More`/`X-Scada-Next`、仿真标志、非法游标 400 `invalid_cursor`、>6h 400、操作员跨区域 403、匿名 401）。

## 5. 边界与未完成现场项

1. 本 E2E 用内存 API 替身与模拟 SignalR 通道验证**前端**渲染、虚拟滚动、状态切换、断线禁用与重连恢复，不等同于真实服务器 + 真实操作系统断网/丢包 30 秒的端到端时延；真实后端 `/api/history/rows` 由 Server 测试覆盖，真实网络弱网（代理延迟/丢包/真实进程重启）需在目标工控机现场复测并记录。
2. 100,000 行实测为趋势原始记录表（真实游标分页追加 20 页）；报警表因服务端页大小上限 500，虚拟滚动覆盖 500 行/页、总量 100,000 的翻页场景（`aria-rowcount=500`）。
3. 内存指标为 headless 浏览器主线程 JS 堆（CDP 强制 GC 后）；完整 100 轮重连与 60 秒快照延迟场景见既有 `hub-reconnect-buffer.spec.ts` 6/6 通过记录（`docs/quality/web-reconnect-buffer.md`）。
4. 本机 Node v25.2.0 的 jsdom `localStorage` 初始化限制使依赖 `src/i18n` 的既有 vitest 用例在本地直接运行出现 `SecurityError`（非本次代码改动引入）；`controlLink.test.ts` 通过 mock i18n 隔离验证，全量 `vitest`/`npm run test:unit` 需在 CI 基线 Node 版本复跑。
5. 生产构建 `vue-tsc -b && vite build` 已成功生成产物；`npm run check:bundle` 报告 PWA 预缓存总量 6,402,150 字节超过既有基线 6,384,742 字节 17,408 字节（工作区存在其他并行改动的页面/组件；E2E 使用的是 `vite build --mode e2e` 产物），未调整全局包体基线，需合并后统一核对或经评审调整基线。
6. 最终复跑 `npx vue-tsc --noEmit -p tsconfig.app.json` 时，并行会话正在修改的 `src/api/contractDrift.ts` 引用了尚未生成的 10 个契约 schema（`BusinessRuleVersionView`、`FactoryCalendarVersionView`、`CalendarVersionPublishRequest`、`RuleVersionPublishRequest`、`OeeRecomputeRequest`、`SpcRecomputeRequest`、`TraceabilityRecomputeRequest`、`RecomputeDifference`、`RecomputeRunView`、`HistoryRawRow`）并报 TS2339，全部为该并行文件；本任务修改的视图/API/组合式文件在此前完整 `vue-tsc` 检查中 0 错误，且 `vite build --mode e2e` 成功。新增后端 `HistoryRawRow` 等 DTO 的生成契约需在并行契约重生成时一并更新 `src/api/generated/`。
