# Web 前端大数据量、弱网与页面状态验收（评审项 30 · P1）

> 对应 `docs/roadmap.md` §0「评审项 30 Web 前端、工作台与弱网体验」。代码位于 `web/`，验收用例为 `web/tests/web-weak-network.spec.ts`（自包含，不依赖 `Scada.Server`）。

## 1. 实现清单

| 方向 | 落地内容 | 主要文件 |
|---|---|---|
| 测点表 · 可视区渲染 | 新增 `useVirtualRows`（固定行高 48、overscan 6，按滚动容器可视区计算窗口）；每页条数 100/200/500 按用户记忆；行数 > 120 时进入虚拟模式（`.tags-virtual`，根节点 `aria-rowcount` = 当前页行数，仅渲染可见行 `.tags-virtual-row`），默认 100 行/页仍走原 `el-table` 以兼容既有 E2E | `src/composables/useVirtualRows.ts`、`src/views/TagsView.vue` |
| 报警列表 · 服务端分页 | 实时页 `offset/limit` + 后端 `total`；历史页 `hpage/hsize` 写回地址栏并在刷新/分享链接后恢复；每页条数按用户记忆 | `src/composables/useAlarmsView.ts`、`src/views/AlarmsView.vue` |
| 趋势 · 按像素降采样 | 新增 `pixelSampling`（按容器像素宽度取每桶极值/首尾，保留峰谷）；`trendChart` 接收 `pixelWidth`，返回 `pixelSampled/pixelOriginal/pixelKept`；`TrendsView` 用 `ResizeObserver` 跟随宽度变化，并展示 `data-test="trend-pixel-sampled"` 标记 | `src/components/pixelSampling.ts`、`src/components/trendChart.ts`、`src/views/TrendsView.vue` |
| 画面 · 分帧更新 | 新增 `frameBatcher`：订阅回调改为 `queueValue` 入批，按时间戳去重，每帧（`requestAnimationFrame`）合并应用一次；载入时清空、卸载时 `dispose`；轮询与回放仍同步 `applyValue` | `src/realtime/frameBatcher.ts`、`src/views/ScreenRuntime.vue` |
| 统一页面状态 | 新增 `derivePagePresence`，优先级 `forbidden > loading > error > disconnected > stale > refreshing > empty > ready`；`PageState` 新增 `disconnected`/`refreshing`；`hub.ts` 增加连接状态订阅与 `hubDiagnostics`（`main.ts` 挂 `window.__scadaHubDiagnostics`）；监听浏览器在线/离线；四个页面根节点（或表格/图表区域）带 `data-presence` | `src/composables/pagePresence.ts`、`src/composables/useHubConnectionState.ts`、`src/realtime/hub.ts`、`src/components/PageState.vue` |
| 弱网保留 | 测点表未提交的输入按路由写入 `sessionStorage`（`scada_catalog_draft:<route.path>`），刷新后从草稿恢复且不污染地址栏；已应用筛选写进地址栏，重连后自动补拉；断网时保留已加载数据并进入 `disconnected`，恢复联网自动回到 `ready` | `src/composables/useCatalogQuery.ts`、`useAlarmsView.ts`、`pagePresence.ts` |
| SystemView 拆分 | 系统页改为轻量壳（`el-tabs` + 权限 `v-if`），按页签 `defineAsyncComponent` 懒加载 `SystemUsersPanel`、`SystemLogsPanel`、`SystemHealthPanel`、`AccessManagement`；健康面板 10s 轮询只在面板挂载期间生效 | `src/views/SystemView.vue`、`src/views/system/*.vue` |

## 2. 验收用例

`web/tests/web-weak-network.spec.ts` 启动一个 Node 静态服务器（随机端口，指向 `web/dist`），用 `page.route('**/api/**')` 提供内存 API 替身，用 `page.routeWebSocket` 模拟 SignalR 实时 hub 握手与订阅回执，从而不依赖后端进程：

- 规模：**5,000 测点**、**8,000 报警**（其中 6,000 未确认）、**2 测点 × 4,000 历史点 = 8,000 点**、1 张运行画面（绑定 1 个测点）。
- `harness.setOffline(true/false)`：让 `/api/**` 返回 `internetdisconnected` 并派发 `offline/online` 事件。

| 用例 | 验证内容 |
|---|---|
| `site-scale pages handle 20 rounds of switching and offline reconnects, then release subscriptions` | 冷启动打开报警列表；20 轮依次：报警列表（「未确认」筛选 → 回到全部活动：操作延迟）→ 断网（保留 100 行、`disconnected`）→ 恢复联网（自动回 `ready`，记录重连耗时）→ 趋势（8,000 点、像素降采样标记）→ 画面（`data-trust=live`，订阅数 1）→ 测点表（离开画面后订阅回收；200 行/页走可视区渲染，仅渲染 21 行；搜索 `PT-01234` 命中 1 条：操作延迟）；每轮记录 JS 堆内存（CDP `Performance.getMetrics` → `JSHeapUsedSize`）；报告写入 `web/test-results/web-weak-network-metrics.json` 并作为附件上传 |
| `weak network keeps unsubmitted drafts and applied filters, and restores them after reconnect and reload` | 测点表：未提交输入写入 `scada_catalog_draft:/config/tags` 草稿 → 断网后输入与草稿不丢、已加载数据保留并显示失联 → 断网中点查询，筛选进地址栏、输入保留 → 恢复联网自动补拉 1 条 → 整页刷新后从地址栏恢复筛选 → 清筛后只输入不提交再刷新，草稿恢复且地址栏无 `search`；报警页：离线填关键词 `#00077`（写入地址栏、显示错误态、输入保留）→ 恢复联网回 `ready` 且 1 行 → 整页刷新后 `ready`、关键词与结果仍在 |

## 3. 验收结果（2026-12-20，本机 msedge，单 worker）

环境：Windows 11 / PowerShell 7.6.4，`npx playwright test tests/web-weak-network.spec.ts`（未设 `PW_CHANNEL`，使用本机 msedge；本机未下载 Playwright chromium）。测试期间本机有其他会话在并发构建/测试，下列耗时为该负载下的观测值，偏保守。

| 指标 | 样本数 | 平均 | P95 | 最大 |
|---|---:|---:|---:|---:|
| 首屏 · 报警列表（含冷启动 15,772 ms） | 20 | 4,861 ms | 15,772 ms | 15,772 ms |
| 首屏 · 趋势（8,000 点降采样） | 20 | 2,431 ms | 5,214 ms | 5,214 ms |
| 首屏 · 画面（1 测点订阅） | 20 | 1,156 ms | 2,479 ms | 2,479 ms |
| 首屏 · 测点表（200 行/页，可视区渲染） | 20 | 930 ms | 1,924 ms | 1,924 ms |
| 断网 → 恢复联网到 `ready` | 20 | 1,983 ms | 2,842 ms | 2,842 ms |
| 操作延迟 · 测点搜索 `PT-01234` → 1 条 | 20 | 1,215 ms | 2,510 ms | 2,510 ms |
| 操作延迟 · 报警筛选「未确认」→ 6,000 条 | 20 | 4,424 ms | 6,051 ms | 6,051 ms |

| 其他观测 | 结果 |
|---|---|
| JS 堆内存 | 最小 50.0 MB / 最大 267.3 MB / 结束时 137.6 MB（20 轮采样，未做 GC 强制回收，存在波动） |
| 可视区渲染行数（200 行/页） | 最大 21 行（断言 0 < 行数 < 60，`aria-rowcount=200`） |
| 订阅回收（每轮离开画面后） | 20/20 轮：`tagSubscriptionCount=0`、`serverSubscribedCount=0`、`tagRefTotal=0`，`hasConnection=true` |
| 弱网保留用例 | 通过（1.3 min，15s 断言超时配置下）；重连与整页刷新后筛选、草稿、输入内容均保留 |
| 未打桩端点（记录进报告、不影响断言） | `GET /api/auth/site-info`、`GET /api/client-policy`、`GET /api/control/lockouts` |

自动化门禁：`npx vitest run` 82 文件 / 394 测试通过；`vue-tsc -b`、`i18n-check`、`npm run build`（含 `bundle-check`）通过；改动文件 `eslint` 无告警。

## 4. 复现步骤

```powershell
cd D:\code\scada\web
npm run build
# 本机未安装 Playwright chromium，不设 PW_CHANNEL 时自动使用 msedge
$env:PW_WORKERS='1'
npx playwright test tests/web-weak-network.spec.ts
```

指标文件：`web/test-results/web-weak-network-metrics.json`（`test-results/` 已在 `.gitignore`）。

## 5. 未覆盖与环境限制

- 依赖隔离 `dotnet` 服务的既有 Playwright 用例（含系统页 `polling-ux.spec.ts` 等）本次未在本机运行：并发会话占用下隔离服务启动超过 `fixtures.ts` 的 60s 超时；SystemView 拆分后通过三块面板的 `data-test` 钩子核对、vitest 单测、`vue-tsc -b` 与 `npm run build` 保障，待在空闲机器复跑相关 E2E。
- 验收用例使用内存 API 替身与模拟 SignalR hub，度量的是前端渲染、切页、订阅回收与状态切换开销，不含真实后端查询与网络时延；真实站点规模下的端到端时延需在现场或压测环境复测。
- 内存为主线程 JS 堆（`JSHeapUsedSize`），不是浏览器进程总 RSS；趋势/报警首屏耗时包含 Playwright 等待与并发负载影响。