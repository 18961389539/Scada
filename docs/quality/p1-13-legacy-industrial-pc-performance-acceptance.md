# P1-13 老旧工业电脑性能验收方案

本文档落实 P1-13「增加老旧工业电脑性能验收」：把三类工控机规格、12 项运行体验指标、固定前端负载、自动化测量脚本与正式验收门槛固化为一套可重复执行的验收包。

> 当前仓库已完成自动化验收用例、报告门禁与本机冒烟基线；**低配/普通/高配三档真实目标机的正式验收尚未执行**，必须按第 6 节在对应机器上以 `SCADA_P1_13_FORMAL=1` 运行并归档证据，不得用本机冒烟结果替代现场验收结论。

## 1. 设备分档

| 档位 | 设备类型 | 建议配置 | 验收视口 | 配置键 |
|---|---|---|---|---:|
| low | 低配工控机 | 4 核 CPU、8 GB 内存、集成显卡 | 1024×768 | `SCADA_P1_13_PROFILE=low` |
| standard | 普通工控机 | 6～8 核 CPU、16 GB 内存、集成显卡/入门独显 | 1366×768 | `SCADA_P1_13_PROFILE=standard` |
| server | 高配服务器 | 8 核以上 CPU、32 GB 内存、集成显卡/独显 | 1920×1080 | `SCADA_P1_13_PROFILE=server` |

门槛唯一配置来源：`web/performance/p1-13-profiles.json`。`web/scripts/check-legacy-pc-performance.mjs` 会核对报告中的阈值与配置文件一致，防止报告侧偷偷放宽门槛。

## 2. 验收项目与门槛

| # | 验收项目 | 测量口径 | 低配工控机 | 普通工控机 | 高配服务器 |
|---:|---|---|---:|---:|---:|
| 1 | 首屏打开时间 | 新会话直接打开 `/alarms` 到列表就绪 | ≤ 8000 ms | ≤ 6000 ms | ≤ 4000 ms |
| 2 | 页面切换时间 | 应用内 `/alarms` ↔ `/config/tags` 切页到就绪 P95 | ≤ 3000 ms | ≤ 2000 ms | ≤ 1500 ms |
| 3 | 实时点位刷新压力 | 单画面 1000 个测点订阅，单批 ≤500，1000 值批量推送 P95 | ≤ 600 ms | ≤ 450 ms | ≤ 300 ms |
| 4 | 1000 个标签同时刷新 | 1000 个 value 图元同帧刷新，逐轮核对首尾图元 DOM 更新且无丢失 | 1000 标签 × 正式 100 轮 | 同左 | 同左 |
| 5 | 大表格滚动性能 | `/config/tags` 500 行/页虚拟列表连续滚动 P95 帧间隔；同时要求实际渲染行 <60 | ≤ 50 ms/帧 | ≤ 40 ms/帧 | ≤ 33 ms/帧 |
| 6 | 图表渲染性能 | `/trends` 2 测点 × 4000 点（共 8000 点）像素降采样并完成渲染 P95 | ≤ 5000 ms | ≤ 3500 ms | ≤ 2500 ms |
| 7 | 浏览器内存增长 | 预热后完成多轮切页，强制 GC 后 JS 堆增长比例 | ≤ 35% | ≤ 30% | ≤ 25% |
| 8 | 长时间运行内存泄漏 | 保持 1000 标签运行画面持续刷新，定期强制 GC 采样 JS 堆增长 | ≤ 30% | ≤ 25% | ≤ 20% |
| 9 | 浏览器断网恢复 | 已加载列表断网后保留数据并显示失联，恢复联网自动回 `ready` P95 | ≤ 8000 ms | ≤ 6000 ms | ≤ 4000 ms |
| 10 | 多标签页同时打开 | 同一浏览器上下文同时打开 3 个标签页均加载成功、列表可用 | 3 页全部就绪 | 3 页全部就绪 | 3 页全部就绪 |
| 11 | 低分辨率屏幕适配 | 1024×768 下检查报警、实时、测点、趋势、1000 点画面五个页面横向溢出 | ≤ 1 px | ≤ 1 px | ≤ 1 px |
| 12 | 触摸屏操作 | 1024×768 `hasTouch` 上下文，关键触控目标 ≥32px，勾选报警到批量计数更新响应 | ≥32px / ≤1200 ms | ≥32px / ≤1000 ms | ≥32px / ≤800 ms |

补充硬门：

- 第 8 项除总增长外，还检查强制 GC 后采样序列的非递减次数，避免“缓慢持续上涨但总增长低”的泄漏被平均掉。
- 内存口径是浏览器主线程 JS 堆 `JSHeapUsedSize`（CDP `Performance.getMetrics`，采样前调用 `HeapProfiler.collectGarbage`），不是浏览器进程总 RSS。
- 性能测试关闭 Playwright trace 录制，避免 screencast 与快照开销污染首屏、切页和滚动帧率。
- 正式验收使用 `web/performance/p1-13-profiles.json` 的 `formal` 负载：20 轮切页、5 轮图表、100 轮 1000 标签刷新、10 轮断网恢复、30 分钟长稳采样（`formalSoakSeconds=1800`）；冒烟模式仅用于提交前检查和开发基线，不构成正式验收。

## 3. 固定前端负载

验收用例 `web/tests/legacy-pc-performance.spec.ts` 与 `web/tests/legacy-pc-harness.ts` 自包含启动 `web/dist` 静态服务器，用内存 API 替身和模拟 SignalR hub 驱动真实构建产物，不依赖 `dotnet` 后端，便于在三类工控机上直接复现：

| 数据/场景 | 规模 |
|---|---:|
| 测点目录 | 5,000 个测点（分页 500 行/页走虚拟滚动） |
| 报警列表 | 8,000 条报警（每页 100 行） |
| 历史趋势 | 2 个测点 × 4,000 点 = 8,000 点 |
| 运行画面压力 | 1 张画面 × 1,000 个绑定测点的 value 图元，SignalR 单帧推送 1,000 值 |
| 实时订阅批次 | 客户端按 500 点/批拆分；验收核对单批上限与 1000 点全部订阅成功 |
| 多标签页 | 同一 context 同时打开 3 个 `/alarms` 标签页 |
| 低分辨率/触控 | 1024×768，`hasTouch: true`，检查 5 个关键页面与报警行选择触控目标 |

## 4. 自动化入口

```powershell
cd D:\code\scada\web

# 开发/提交前冒烟：构建前端 + 运行 P1-13 用例
$env:SCADA_P1_13_PROFILE = 'standard'
npm run perf:p1-13

# 校验最新报告（12 项齐全、全部通过、阈值未放宽）
npm run perf:p1-13:check
```

报告输出到 `web/test-results/p1-13-legacy-pc-<profile>-<mode>.json` 与同名 `.md`，并作为 Playwright 测试附件保存。

正式目标机验收：

```powershell
cd D:\code\scada\web
$env:SCADA_P1_13_PROFILE = 'low'        # low / standard / server
$env:SCADA_P1_13_FORMAL = '1'
$env:SCADA_P1_13_MACHINE_VERIFIED = '1' # 测试人确认此机就是该档目标工控机
$env:SCADA_P1_13_REPORT_DIR = 'D:\acceptance\p1-13'  # 可选：独立归档目录，避免被下次 Playwright 运行清空
npm run perf:p1-13
npm run perf:p1-13:check -- --formal D:\acceptance\p1-13\p1-13-legacy-pc-low-formal.json
```

正式验收前准备：

1. 目标机接通电源计划设为「高性能」，关闭无关后台程序与同步盘，确保磁盘可用 ≥20 GB。
2. 确认 CPU/内存/显卡与所选档位一致；记录机器资产编号、Windows/Linux 版本、Edge/Chromium 版本、屏幕分辨率与缩放比例。
3. 使用 `npm run build` 生成对应提交的 `dist` 后再运行；不要把开发机 `npm run dev` 的 HMR 开销计入验收。
4. 正式验收期间只运行本验收脚本，不接受其他会话并发构建/测试。
5. 归档报告 JSON/Markdown、测试机截图、测试人签字与提交编号；正式报告必须带 `formalAcceptance=true` 且 `check --formal` 返回 0。Playwright 每次运行会清空默认 `test-results/`，正式验收建议设置 `SCADA_P1_13_REPORT_DIR` 指向独立归档目录。

## 5. 本机冒烟基线（非正式目标机验收）

2026-12-26 在开发机 Windows 11、16 核 / 15.8 GB、Edge 159（headless Chromium 159）、1366×768，以 `SCADA_P1_13_PROFILE=standard` 冒烟模式执行 `npm run perf:p1-13`（1 个用例，35.9 s，关闭 trace），12/12 项通过：

| 指标 | 冒烟实测 |
|---|---:|
| 首屏打开时间 | 1561 ms |
| 页面切换 P95（4 样本） | 759 ms |
| 1000 标签同时刷新 P95（5 轮） | 147.1 ms，订阅 1000 点，单批 ≤500 |
| 大表格滚动 P95 帧间隔 | 18.2 ms（500 行页，实际渲染 15 行） |
| 图表渲染 P95（8000 点） | 347 ms |
| 切页后 JS 堆增长 | 1.7%（58.2 → 59.2 MB） |
| 15 s 长稳 JS 堆增长 | 3.3%（24 轮，4 次采样） |
| 断网恢复 P95 | 304 ms |
| 多标签页 | 3/3 页就绪，各 100 行 |
| 1024×768 低分辨率溢出 | 0 px（5 个关键页） |
| 触摸屏最小目标/操作 | 32 px / 283 ms |

同机冒烟报告：`web/test-results/p1-13-legacy-pc-standard-smoke.json`（`test-results/` 不入库）。

说明：开发机基线高于普通工控机实际负载，且使用内存 API 替身，不含真实后端查询与现场网络延迟；它用于验证验收工具本身可用、固定负载可重复执行，不能替代三类目标机正式数据。

## 6. 既有相关验收的复用关系

| 已有用例/文档 | 与本项关系 |
|---|---|
| `web/tests/web-weak-network.spec.ts`、`docs/quality/web-weak-network-acceptance.md` | 5,000 测点 / 8,000 报警 / 8,000 历史点、20 轮切页与断网重连的回归基线；P1-13 复用其负载口径并补充三档门槛、1000 标签同帧刷新、多标签页与触控验收 |
| `web/tests/realtime-performance.spec.ts` | 5,000 测点实时目录与最新搜索优先，防大目录查询回归 |
| `web/tests/touch-targets.spec.ts` | 1024×768 触控目标尺寸与桌面鼠标尺寸隔离 |
| `web/tests/mobile-overflow-audit.spec.ts` | 390px 全导航页横向溢出审计 |
| `web/tests/endurance-latency.spec.ts` | 真实后端 + 仿真测点的推送/渲染/端到端延迟与 HMI 刷新重连长稳 |
| `web/tests/browser-crash-recovery.spec.ts` | 浏览器渲染进程崩溃后的会话与实时恢复 |
| `web/scripts/bundle-check.mjs`、`web/bundle-budget.json` | 构建包体与路由增量的静态门禁，与 P1-13 的运行体验验收互补 |

## 7. 正式验收记录（待三类目标机回填）

| 档位 | 目标机资产编号 | CPU/内存/显卡 | OS / Edge 版本 | 报告文件与 SHA-256 | 测试人/日期 | 结论 |
|---|---|---|---|---|---|---|
| 低配工控机 | 待填 | 4 核 / 8 GB / 集成显卡 | 待填 | 待填 | 待填 | 待执行 |
| 普通工控机 | 待填 | 6～8 核 / 16 GB | 待填 | 待填 | 待填 | 待执行 |
| 高配服务器 | 待填 | 8 核以上 / 32 GB | 待填 | 待填 | 待填 | 待执行 |
