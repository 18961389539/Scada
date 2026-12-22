# 桌面客户端长时间运行稳定性（评审项 19）

> 范围：`src/Scada.Desktop`（画面进程、WebView2 宿主、诊断导出），以及 `web/src` 中消费恢复标记与实时重连 nudge 的少量配合代码。
> 测试：`tests/Scada.Desktop.Tests`（`PageHeartbeatTests`、`WebViewRecoveryPolicyTests`、`ConnectivityMonitorTests`、`ClientResourceMetricsTests`、`RecoveryGuardTests`、`DesktopFaultPackageTests`、`DesktopLongRunStabilityTests`），前端 `web/src/composables/failoverRecovery.test.ts`。

## 1. 改进步骤与实现

| 改进步骤 | 实现 | 关键位置 |
|---|---|---|
| 增加 WebView2 进程异常监控 | `OnProcessFailed` 记录全部 `CoreWebView2ProcessFailedKind`（含 `Reason`）：渲染进程退出/无响应与子框架退出归为页面故障；浏览器进程退出归为整控件故障（直接重建）；GPU/Utility/SandboxHelper 等辅助进程归为软故障（先记录，5 分钟内 3 次才升级为页面恢复）。事件写入稳定性账本 `RecentEvents`（有界 40 条）并持久化到 `runtime-status.json` | `WebViewRecoveryPolicy.cs`、`ClientForm.OnProcessFailed` |
| 增加页面心跳超时诊断 | 每 5 秒通过 `ExecuteScriptAsync` 在渲染进程执行探测脚本，读取页面路由、`__scadaHubDiagnostics()` 的实时连接状态/已订阅数/请求订阅数、恢复守卫拦截数，单次 4 秒超时；连续 2 次未响应判定页面心跳超时，写入 `FailureCode=page_heartbeat_timeout`，诊断详情包含最后成功时间、连续超时次数、最后成功时的页面路由与实时连接状态 | `PageHeartbeatMonitor.cs`、`ClientForm.ProbePageHeartbeatAsync` |
| 页面异常时优先恢复页面 | 首次异常 `Reload` 当前页面（保留会话与 SPA 路由）；再次异常或浏览器进程丢失时 `RecreateWebView`（释放旧控件与事件订阅→重建 WebView2→导航回原视图 `RestoreViewTarget`）。恢复成功的确认条件是 `NavigationCompleted` 成功或恢复后心跳成功；成功后清除失败码并提示“画面已自动恢复（第 N 次恢复…）；未完成的设备操作不会自动提交，请核对现场后重新操作” | `PageRecoveryPolicy.Decide`、`ClientForm.RunRecoveryAsync/RecreateWebViewAsync/ConfirmPageRecoveryIfPending` |
| 增加多次恢复失败后的降级提示 | 同一 10 分钟窗口内累计 3 次恢复尝试后仍失败 → 进入降级：覆盖层标题“画面多次恢复失败”，列出最近原因、尝试次数、处理建议与自动重试时间；暂停心跳恢复判定；5 分钟冷却期结束后由定时器自动开启新一轮恢复（直接从重建 WebView 开始）。降级/重试周期写入 `Stability.DegradedCount/IsDegraded` 与事件日志 | `PageRecoveryPolicy`、`ClientForm.EnterDegradedMode/ScheduleDegradeRetry`、`DesktopRemediation.PageRecoveryFailedAdvice` |
| 统计客户端内存、GPU 进程、句柄数量 | 每 60 秒采样一次：画面进程工作集/私有内存/句柄/线程；通过 `CoreWebView2.Environment.GetProcessInfos()` 枚举 WebView2 子进程，汇总进程数、渲染进程数，以及 GPU 进程的进程数/工作集/私有内存/句柄（按 PID 读取失败时忽略已退出进程）。采样保存在有界历史（1440 条 = 24 小时），`runtime-status.json` 仅保留最近 30 条与峰值/趋势摘要 | `ClientResourceMetrics.cs`、`ClientForm.SampleResources` |
| 增加网络中断提示与自动恢复 | 每 3 秒 GET `api/auth/site-info`（3 秒超时、独立于 20 秒心跳客户端逻辑）探测服务端，连续 2 次失败判定离线：顶部持久横幅“网络连接异常：无法连接服务器，正在自动重试；恢复后将自动重新订阅数据…”并记录 `FailureCode=offline`。恢复后隐藏横幅、提示“网络已恢复，中断约 N 秒，正在自动重新订阅实时数据…”，立即触发一次心跳，并向页面注入脚本派发 `online` 事件 + 调用 `window.__scadaRealtimeNudge()`：`hub.ts` 清除退避等待并立即重建实时连接，沿用既有 `restore()` 流程重新订阅测点、对齐快照与回放缓冲。导航阶段的网络类错误（DNS/连接拒绝/超时/连接重置等）先交给连通性探测确认，断网时不消耗页面恢复次数，恢复后自动重新加载画面 | `ConnectivityMonitor.cs`、`ClientForm.ProbeConnectivityAsync`、`ServerApiClient.ProbeAsync`、`web/src/realtime/hub.ts`、`web/src/main.ts` |
| 恢复过程中禁止自动提交未完成的设备操作 | ① 桌面恢复路径只做重载/重建 WebView 与重新注入会话，不调用任何控制接口；② 恢复前生成的 `RecoveryMarker` 以 `submitBlocked=true` 写入 sessionStorage 键 `__scada_desktop_recovery`，写入位置在“本进程已注入过”的提前返回之前；③ 同一注入脚本安装 15 秒恢复守卫：`fetch`/`XMLHttpRequest` 对非 GET/HEAD/OPTIONS 且无用户手势（`navigator.userActivation.isActive !== true`）的 `/api/commands`、`/api/screens/{id}/actions`、`/api/control` 写接口（requests/sequences/runs/lockouts/points/modes/momentary）与 `/api/recipes/*/download(s)` 直接拒绝并计数；④ 前端 `recoverAfterPageRecovery` 消费标记后只做只读待处理控制重查并提示“未完成的设备操作不会自动提交”；⑤ 被守卫拦截的次数经页面心跳回传，计入 `Stability.RecoveryBlockedSubmissions` | `RecoveryGuard.cs`、`InjectionScript.Build`、`web/src/composables/failoverRecovery.ts`、`App.vue` |
| 支持导出客户端故障诊断包 | 托盘新增“导出故障诊断包…”；CLI 新增 `--export-fault-package [--output 文件或目录]`（沿用 `--export-diagnostics` 的 JSON 清单导出）。诊断包为单个 zip：`diagnostics.json`（含 `stability`/`resources` 与处理建议）、`summary.txt`（人可读摘要，含稳定性与资源行）、`stability.json`（稳定性/资源趋势）、`runtime-status.json`（若存在）、`logs/desktop-*.log`（最近 5 个、单个最多 512 KB 取末尾并标注截断）。不包含密码密文、令牌或 WebView2 用户数据目录 | `DesktopFaultPackage.cs`、`DiagnosticsCommand.cs`、`SupervisorContext.ExportFaultPackage` |

### 1.1 内存趋势算法

- **稳态增长**：跳过前 10 分钟磨合期；基线取磨合期后最初 3 个样本工作集的中位数，当前值取最近 3 个样本的中位数；`增长比例 = (当前 - 基线) / 基线 ≤ 10%` 视为正常（`ResourceMetricsSnapshot.SteadyStateGrowthOk`）。中位数用于抑制 GC 锯齿与单次尖峰。
- **画面切换线性增长**：对去重后的 `(累计画面切换次数, 客户端工作集)` 采样做最小二乘回归；`R² ≥ 0.75` 且按斜率推算的总增长超过基线 10% 判为持续线性增长（`PageSwitchLinearGrowth`）。页面切换次数来自页面心跳返回的 `route = pathname + search + hash` 变化计数；心跳本身不额外占用页面内存，桌面侧历史全部采用有界集合。

### 1.2 网络异常时间预算

- 探测周期 3 秒、单次超时 3 秒、失败阈值 2 次；最坏情况（断网发生在一次成功探测刚结束、探测不重叠）为 `3s 周期等待 + 2 × 3s 超时 = 9s`，满足“网络断开后 10 秒内显示连接异常”。连接被拒绝时通常 2 个周期（约 6 秒）内提示。
- 单次失败不提示（避免瞬时抖动误报），下一次探测成功即清零失败计数。

### 1.3 恢复状态机

```
正常 ──页面异常──▶ 尝试1: Reload ──未确认/再异常──▶ 尝试2: RecreateWebView
                                                   └─再异常──▶ 尝试3: RecreateWebView
                                                                  └─再异常──▶ 降级（提示 + 暂停自动恢复）
                                                                                 └─5 分钟冷却──▶ 新一轮 RecreateWebView
任意恢复尝试得到 NavigationCompleted 成功或恢复后心跳成功 ──▶ 恢复正常（清空窗口计数与降级状态，弹恢复提示）
```

辅助进程（GPU/Utility/SandboxHelper/Unknown）退出只记录并在 5 分钟窗口内计数，达到 3 次才升级进入上面的页面恢复流程。恢复/导航进行中有 20~25 秒心跳宽限，超时仍未完成则由心跳超时推动下一步；网络离线时暂缓恢复，恢复在线后继续。

## 2. 运行状态与诊断清单新增字段

- `DesktopRuntimeStatus.Stability`（`StabilitySnapshot`）：`StartedUtc/UptimeSeconds/UnhandledExceptionCount/PageProcessFailures/RendererFailures/GpuProcessFailures/BrowserProcessFailures/SoftProcessFailures/RecoveryAttempts/RecoverySucceeded/RecoveryFailed/DegradedCount/IsDegraded/LastRecovery*/RecoveryAttemptsInWindow/PageHeartbeatTimeouts/LastPageHeartbeatUtc/LastPageHeartbeatLatencyMs/LastPageRoute/LastHubState/ServerSubscribedCount/RequestedSubscriptionCount/RecoveryBlockedSubmissions/PageSwitches/NetworkOutages/IsNetworkOnline/LastNetworkOutage*/RecentEvents`。`RecentEvents` 上限 40 条。
- `DesktopRuntimeStatus.Resources`（`ResourceMetricsSnapshot`）：`Latest`、峰值工作集/句柄/GPU 工作集、基线、稳态增长比例与是否达标、画面切换线性增长结论、趋势说明文本、最近 30 条采样。
- 诊断清单（`--export-diagnostics` 与诊断包里的 `diagnostics.json`）新增 `stability`、`resources`，`summary.txt` 新增“稳定性：…”与“资源：…”两行；处于降级状态时处理建议追加 `PageRecoveryFailedAdvice`。
- 未处理异常：`Program.WireExceptionHandlers` 在界面线程异常与进程未处理异常退出前调用 `DesktopStabilityLedger.RecordUnhandledException` 累加 `UnhandledExceptionCount` 并追加事件。

## 3. 验收标准对照

| 验收标准 | 实现 / 测试证据 | 说明 |
|---|---|---|
| 连续运行 168 小时无未处理异常 | 未处理异常计数落入运行状态与诊断包；`DesktopLongRunStabilityTests.Simulated168HourSoak...` 以虚拟时钟模拟 10,080 分钟，覆盖 20 次网络中断、14 次渲染进程退出、1000 次画面切换，断言 `UnhandledExceptionCount=0`、全部恢复成功、事件与采样有界 | **真实墙钟 168 小时现场连续运行尚未执行**，需按 §4 在测试机/现场完成并导出诊断包留档；本环境验证为加速模拟 |
| WebView2 渲染进程异常退出后能够恢复或明确提示 | `WebViewRecoveryPolicyTests`：首次 `Reload`、再次 `RecreateWebView`、3 次后 `Degrade`，降级冷却后重试并成功；`DesktopLongRunStabilityTests.RepeatedRecoveryFailuresDegradeWithClearPrompt...` 校验降级事件、提示文案与冷却重试后恢复 | 真实 WebView2 进程结束可通过任务管理器结束对应渲染进程手工验证（§4） |
| 网络断开后 10 秒内显示连接异常 | `ConnectivityMonitorTests`：最坏时间预算 9s；最坏调度模拟 9s 判定离线；连接拒绝 6s；离线横幅在 `WentOffline` 转换时显示；断网时诊断 `FailureCode=offline`、`Stability.IsNetworkOnline=false` | 横幅为非阻塞顶部条，不遮挡页面最后有效值 |
| 网络恢复后自动重新订阅数据 | `ConnectivityScript.RealtimeNudge` 派发 `online` 并调用 `window.__scadaRealtimeNudge()`（`hub.ts` 的 `nudgeRealtimeReconnect`：清退避并立即 `ensureConnection()`→既有 `restore()` 重新订阅/对齐快照/回放增量）；`ConnectivityMonitorTests` 校验脚本内容；恢复时立即发送心跳与页面重加载判断 | 前端 `failoverRecovery.test.ts`（9/9 通过，含新增恢复标记用例）、改动文件 ESLint 与 `i18n:check` 通过；整仓 `vue-tsc -b`/`vite build` 未在本次执行 |
| 连续切换画面 1000 次，内存无持续线性增长 | `ClientResourceMetricsTests.OneThousandPageSwitches...`（锯齿波动判无线性增长、每次 40KB 泄漏可检出）；`DesktopLongRunStabilityTests` 模拟 1000 次切换断言 `PageSwitchLinearGrowth=false` | 实际站点的画面切换计数来自心跳路由变化，持续运行可在诊断包 `resources` 查看结论 |
| 长时间运行后稳态内存增长不超过 10% | `ClientResourceMetricsTests`：168h 稳态/泄漏对比用例；`DesktopLongRunStabilityTests` 断言 `SteadyStateGrowthOk=true` 且 `GrowthRatio∈[-10%,10%]` | 以客户端工作集为口径；GPU/子进程工作集同步采集但不参与 10% 判定 |
| 恢复过程不会重复提交控制命令 | `RecoveryGuardTests`：控制写路由规则矩阵（`/api/commands`、`/api/screens/{id}/actions`、`/api/control` 写接口、配方下装等；GET 与只读检查接口放行）；恢复标记与守卫先于 boot 提前返回写入；普通注入不包含恢复标记/守卫；恢复相关脚本不含控制提交。前端 `recoverAfterPageRecovery` 仅只读重查并提示；`DesktopLongRunStabilityTests` 14 次恢复期间控制提交计数为 0 | 桌面端恢复流程本身不调用任何控制接口；守卫在恢复后 15 秒内仅拦截无用户手势的写请求，操作员主动点击不受影响 |

## 4. 现场 / 测试机验证步骤

1. 构建并运行桌面客户端（需已配置站点），确认 `%LOCALAPPDATA%\Scada\Desktop\runtime-status.json` 中出现 `stability` 与 `resources`，`resources.latest` 含 `clientWorkingSetBytes/clientHandleCount/gpuWorkingSetBytes/gpuHandleCount`。
2. **渲染进程异常**：任务管理器 → 详细信息，找到命令行含 `--type=renderer` 且用户数据目录属于 Scada 桌面客户端的 `msedgewebview2.exe`，结束该进程。预期：覆盖层显示“正在恢复画面（第 1 次，重新加载页面）”，随后自动回到原画面并弹出恢复提示；`stability.recoveryAttempts/recoverySucceeded` 递增，`recoveryBlockedSubmissions` 若页面在恢复期间尝试自动提交控制则递增且不产生命令记录。连续结束 4 次（10 分钟内）应看到“画面多次恢复失败”降级提示，5 分钟后自动重试。
3. **断网 10 秒内提示**：禁用终端网卡或断开网络。用秒表记录，10 秒内顶部应出现“网络连接异常…”横幅；恢复网络后横幅消失、出现“网络已恢复，中断约 N 秒，正在自动重新订阅实时数据…”提示，页面实时数据恢复刷新，`stability.lastNetworkOutageSeconds`、`lastNetworkRecoveredUtc` 更新，`pageHeartbeat` 中 `serverSubscribedCount` 恢复为非 0。
4. **1000 次画面切换与内存**：在工作台/画面之间连续切换 1000 次（可脚本循环点击导航），等待至少 10 分钟磨合后查看诊断包 `stability.json` 中的 `resources.steadyStateGrowthOk` 应为 `true`、`pageSwitchLinearGrowth` 应为 `false`、`latest.pageSwitches` ≥ 1000。
5. **导出故障诊断包**：右键托盘图标 → “导出故障诊断包…”，或执行 `Scada.Desktop.exe --export-fault-package --output D:\diag\`。预期生成 `D:\diag\desktop-fault-<yyyyMMdd-HHmmss>.zip`，解压含 `diagnostics.json`、`summary.txt`、`stability.json`、`runtime-status.json` 与 `logs/desktop-*.log`，不含密码、令牌。
6. **168 小时连续运行**：保持客户端运行 7×24 小时（可按 `docs/quality/operator-diagnostics.md` 的现场值守流程），期间可按计划制造网络闪断与渲染进程重启演练；结束后导出故障诊断包，核对：
   - `diagnostics.json.stability.uptimeSeconds ≥ 604800`；
   - `unhandledExceptionCount == 0`；
   - `degradedCount` 不持续增长且当前 `isDegraded == false`；
   - `resources.steadyStateGrowthOk == true`，`steadyStateGrowthRatio ≤ 0.10`；
   - `pageSwitches`、`networkOutages`、`recoverySucceeded` 与演练记录一致。

## 5. 已知边界与未完成事项

- 本环境未执行真实墙钟 168 小时连续运行与真实渲染进程/断网演练；`DesktopLongRunStabilityTests` 为虚拟时钟加速模拟（10,080 个分钟采样），现场仍需按 §4 验证并留存诊断包。
- 前端已运行 `npx vitest run src/composables/failoverRecovery.test.ts`（9/9 通过）、改动文件 ESLint 与 `node scripts/i18n-check.mjs`（6830 keys / 426 files 通过）；整仓 `vue-tsc -b`/`vite build` 未在本次执行，合入前按常规流水线验证。
- 页面心跳依赖 `ExecuteScriptAsync` 与 4 秒 `WaitAsync` 超时：极端情况下底层 COM 调用卡死时该任务会被放弃等待并释放探测占用，后续探测仍按代次与超时独立判断，可能短暂遗留一个未完成的 COM 任务直到渲染进程重建。
- 资源采样中的 GPU/子进程明细依赖 `CoreWebView2.Environment.GetProcessInfos()`，旧版 WebView2 Runtime 不支持或进程已退出时对应字段为 0，不影响客户端自身内存/句柄/线程统计。
- 网络探测每 3 秒访问一次匿名 `GET /api/auth/site-info`；大规模客户端接入时需评估该端点负载或后续增加专用轻量探测端点。