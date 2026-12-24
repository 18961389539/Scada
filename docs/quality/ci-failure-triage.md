# CI 失败分诊报告（run #146 / a21744c）

> 范围：最近一次失败流水线（run_number **146**，run id `51369699510`，提交 `a21744cb17e61b54d15f57ca8d439d57ee5ad87a`，2026-12-23，workflow `.github/workflows/ci.yml`）。
>
> 目标：为重点关注的后端测试类、Playwright 用例以及测试服务器清理失败 / `ECONNREFUSED` 给出可核对的根因分类；无法确定的写明需补日志与复现命令。**本次只新增本文件，未修改任何业务逻辑或测试代码。**

## 1. 结论摘要

本轮失败**不能统一归因为“环境问题”**：既有测试宿主/CI 资源不足导致的 30 秒请求超时与固定等待超时，也有明确的测试数据时效污染、测试顺序依赖、测试基线过期，以及疑似服务端未处理异常（500）和认证状态不一致（401）。

失败作业概览：

| 作业 | Job ID | 结果 | 关键统计 |
| --- | --- | --- | --- |
| `backend-server` | `158711170058` | failure | `Failed: 79, Passed: 1039, Total: 1118`，耗时 3h10m；最后一条测试 18:35 结束，testhost 在清理阶段无输出超过 10 分钟，被 `--blame-hang-timeout 10m` 判 `Test Run Aborted` |
| `smoke` | `158711169905` | failure | 15 次执行（5 个用例 × `--repeat-each=3`）：2 failed、6 flaky、7 passed；失败集中在 `core-smoke.spec.ts` |
| `e2e` | `158711169709` | cancelled | 90 分钟作业超时被取消；已打印 564/907 个测试；结束时 44 failed、2 interrupted、52 flaky；清理失败、端口不可用、批量 `ECONNREFUSED` 均发生在取消时刻附近 |

后端 79 条失败的分类统计（明细见附录 A）：

| 分类 | 数量 | 说明 |
| --- | --- | --- |
| 外部依赖超时（含测试宿主/CI 资源不足导致的请求超时、启动超时） | 47 | 含 AiFaultDiagnosis 19、AssetApi 12、QualityInsight 5，以及夹具初始化 504 级联等 |
| 产品代码缺陷（含“疑似，待堆栈确认”与产品英文资源缺失） | 27 | 含 3 处待确认的 `/api/auth/login` 500 级联、2 处业务接口 500、英文翻译缺失、行为断言回归嫌疑 |
| 测试数据污染 | 4 | AiFaultDiagnosis case 22 时间敏感种子；McpApiTests 基线过期；TagUsageTests 契约基线不一致 |
| 测试顺序依赖 | 1 | `AuthorizationTests.SignalRSnapshotReturnsAuthorizedLatestValuesWithTimestamps` |

重点关注项速览：

| 失败项 | 数量 | 主分类 | 根因判断（简版） | 置信度 |
| --- | --- | --- | --- | --- |
| `AiFaultDiagnosisTests` | 20 | 外部依赖超时 ×19；测试数据污染 ×1 | 19 条因 CI 下请求 30–92s 触发 30s 读超时/响应截断（本地全类 53/53 通过、测试历时 5s）；case 22 因种子快照时间在类初始化时固定，慢跑 >60s 后判 stale → `partial` | 高（超时）；高（case 22） |
| `AssetApiTests` | 12 | 外部依赖超时 | 共享夹具 `AuthorizationTests.Site.InitializeAsync()` 在 `POST /api/devices`（line 305）返回 504，夹具异常被 xUnit 缓存 → 12 条均为 `[1 ms]` 级联 | 高 |
| `QualityInsightTests` | 5 | 外部依赖超时 | 同一共享夹具在 `POST /api/users`（line 313 → `CreateUserAsync`，PBKDF2 600,000 次哈希）返回 504 → 5 条 `[1 ms]` 级联 | 高 |
| `ProjectSyncTests` | 3 | 外部依赖超时 ×2；产品代码缺陷（疑似）×1 | 2 条在自建 `Site.InitializeAsync()` 的 `POST /api/tags` / `POST /api/auth/login` 处 504；1 条在 `POST /api/auth/login` 返回 500（traceId `b3d73b21d180b1d0ec87f7f32dcc97ff`），需补堆栈 | 高（504）；中（500 待日志） |
| `DeliveryStationFixtureTests` | 1 | 产品代码缺陷（疑似，待堆栈） | 用例内 `POST /api/industry-packs/templates/vacuum-cleaner-test/preview` 返回 500 `internal_error`（traceId `bf36bbf60a711abd909f9b4d4da62758`）；服务端异常堆栈未进入 CI 控制台，本地通过 | 低（未确定，需日志） |
| `core-smoke.spec.ts` | 2 个用例失败（共 6 次失败尝试） | 外部依赖超时（慢登录/固定 5s 等待）；其中 1 次 401 为产品代码缺陷（疑似认证状态） | `toHaveURL(/overview/)` 默认 5s 超时、测试 30s 总超时；一次同一 JWT 先成功、数秒后 `/api/annunciators/status` 返回 401 `invalid_token` 并 refresh 401，非超时，需认证日志 | 高（超时）；待定（401） |
| `password-change.spec.ts` | 2 个用例失败尝试（retry 均通过） | 外部依赖超时 ×1；端口冲突/测试服务器生命周期 ×1 | repeat0 因登录 20.9s + 页面守卫超过 30s 测试超时；repeat2 在 isolatedServer 启动 57.3s 并报告 ready 后首个请求即 `ECONNREFUSED 127.0.0.1:18581` | 高（超时）；高（连接被拒现象，根因待完整日志） |
| 测试服务器清理失败 / `ECONNREFUSED` | e2e 中 1 条 cleanup failed、2 条端口 18591 不可用、2 条启动超时、18 条 `ECONNREFUSED` | 端口冲突/测试服务器生命周期为主，启动超时归外部依赖超时 | 最新 run 的 `smoke` 作业**没有** `Test server cleanup failed`；它出现在 `e2e` 作业 17:01:50 被 90 分钟超时取消时。取消触发夹具 15s 停止超时 → `forcedStop`/非零退出码 → `fixtures.ts:77` 抛清理失败；取消瞬间在途请求打到已停止的 18581 → 批量 `ECONNREFUSED`；18591 为前一个 server 未在 15s 内释放端口 | 中高（取消因果明确，单条 wrapper 退出原因需补完整日志） |

---

## 2. 证据基线

### 2.1 CI 日志的关键时间线（backend-server）

- 15:35 开始执行测试；前 7m51s 没有任何失败（首条失败 15:42:57）。
- 16:50 起开始出现大量 500/504；17:22 起夹具初始化阶段的登录/建点请求开始出现 30–90s 超时，随后同类中其余测试以 `[1 ms]` 失败（xUnit `IClassFixture` 的 `InitializeAsync` 抛异常后，该类所有测试复用同一异常）。
- 18:35 最后一条测试失败；18:47 `Test Run Aborted`（所有测试跑完后的 teardown 阶段 testhost 无输出超过 10 分钟，被 Blame 收集器结束）。
- 整轮 `Duration: 3 h 10 m`，测试宿主以 `Development` 环境 + EF Core Debug 日志启动，EF 日志量极大；单个测试宿主启动/销毁本身耗时数十秒（本地亦如此）。

### 2.2 本地定向复现结果

本机环境：.NET 10.0.302、Node v22.23.2，使用已有的 Release 构建产物；命令均为**只读测试**，未改动源码。

| 命令（`D:\code\scada` 下执行） | 结果 | 耗时 | 说明 |
| --- | --- | --- | --- |
| `dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~AiFaultDiagnosisTests" --logger "console;verbosity=minimal"` | **53/53 通过** | 测试历时 5s；命令总耗时 70.7s | 诊断端点本身不慢；CI 的 20 条失败（19 超时 + 1 数据时效）无法在本地复现 |
| `dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~AssetApiTests\|FullyQualifiedName~QualityInsightTests\|FullyQualifiedName~ProjectSyncTests"` | **25/25 通过** | 测试历时 52s；命令总耗时 133.6s | 3 个类共 20 条 CI 失败（12+5+3）本地均通过；宿主启动/销毁开销约 80s，说明夹具初始化本身很重 |
| `dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~DeliveryStationFixtureTests"` | **2/2 通过** | 测试历时 23s；命令总耗时 27.3s（单测版本曾耗时 44s） | 本地通过**不能**排除该 500 是竞态/资源相关产品缺陷，需按 §3.4 补日志 |

### 2.3 共同放大机制（测试宿主与超时边界）

这些是放大因素，不等同于“纯环境问题”，具体数值和代码位置如下：

1. **服务端 30 秒读超时**：`src/Scada.Server/Startup/ScadaResilience.cs` 默认读请求超时为 30s（`ReadRequestTimeoutSeconds`），超时直接返回 `504 GatewayTimeout`。CI 下测试宿主请求经常耗到 30–92s，于是出现大量 504 与夹具初始化失败。
2. **PBKDF2 600,000 次迭代**：`src/Scada.Core/Security/PasswordHasher.cs` 的 `Iterations = 600_000`。测试夹具每次建用户（`POST /api/users`）与登录（`POST /api/auth/login`）都做高开销哈希；在 CPU 被 `dotnet-coverage` 插桩和并行 Playwright 争抢时，单次登录/建用户可放大到数秒至数十秒（Playwright trace 中登录 POST 实测 0.3–22.7s）。
3. **测试宿主过重**：`AuthorizationTests.Site` 每个测试类都启动完整 `WebApplicationFactory`（Development 环境、约 60 个 hosted service），且每个夹具初始化还要连续发多个 HTTP 写请求（登录、建测点、建用户、授权等）；`tests/Scada.Server.Tests/TestAssembly.cs` 设置了 `DisableTestParallelization = true`，1118 个测试串行跑完本身即 3 小时量级。
4. **Development EF Core Debug 日志刷屏**：测试宿主日志大量输出 `Microsoft.EntityFrameworkCore.Database.Command` Debug 行，把 Playwright `isolated-server.log` 的 64KB 尾部切片完全淹没，导致关键启动/退出/认证错误被截断（影响 §3.5、§3.6 的取证）。
5. **夹具资源泄漏（测试代码问题）**：`DeliveryStationFixtureTests` 每个用例 `new AuthorizationTests.Site(); await site.InitializeAsync();` 后没有 `DisposeAsync()`，每个用例留下一个完整宿主和后台服务；随着测试推进，资源逐步累积，与 15:35→16:50 后失败逐步增多的现象一致。
6. **固定等待时间对慢启动不敏感**：Playwright 侧 `web/tests/fixtures.ts` 服务器启动超时 60s、端口释放等待 15s、清理等待 15s；`core-smoke.spec.ts` 使用默认 5s `toHaveURL`、`password-change.spec.ts` 默认测试超时 30s。慢启动/慢登录时直接触发超时。
7. **e2e 规模**：`smoke` 跑 5 个用例 ×3 次；`e2e` 作业用 `npx playwright test --grep-invert "core:|@smoke"` 在 4 workers 下每用例独立启停一套 `Scada.Server`（`web/tests/fixtures.ts` 的 `isolatedServer`），总测试数 907，作业超时 90 分钟，未跑完即被取消。

---

## 3. 重点失败逐项根因判断

### 3.1 `AiFaultDiagnosisTests`（CI 失败 20 条）

**失败构成**

- 17 条：`/api/ai/diagnose/*` 请求耗时 30–92s 后返回 `504 GatewayTimeout`（用例：caseId 1, 4, 8, 9, 10, 11, 12, 13, 17, 42, 43, 44, 47, 49 及 3 个非参数化用例）。
- 1 条：caseId 32 `参数-操作员A本区可算/跨区测点403`（耗时 46s），响应 JSON 中途截断：`JsonReaderException ... BytePositionInLine: 14753`。
- 1 条：caseId 45 `日报-文本格式六段`（耗时 47s），`AiFaultDiagnosisTests.cs:863 Assert.True(resp.IsSuccessStatusCode)` 失败（非 2xx 响应；从耗时判断高概率为 504/中断响应，需补响应状态日志确认）。
- 1 条：caseId 22 `设备-管理员最差设备评分10096`（行 612）：`Expected: "answered"`，`Actual: "partial"`。

**根因判断**

- **19 条超时/截断类（分类：外部依赖超时）**：不是诊断业务逻辑回归。本地隔离运行全类 **53/53 通过，测试历时 5s**；CI 中同一批只读 GET 端点却要 30–92s，说明是测试宿主/CI 运行器被覆盖率插桩与同机负载拖慢，触发 `ScadaResilience.cs` 的 30s 请求超时；caseId 32 的响应截断与超时中断/连接提前关闭一致。caseId 45 需补 `resp.StatusCode` 与响应体前缀确认是否为 504。
- **caseId 22（分类：测试数据污染，时间敏感种子数据）**：`DiagnosisSite` 在类初始化时一次性写入 `CollectorDeviceStatus` 时间戳；设备诊断用“超过 5 个轮询周期/60 秒未更新”判 stale（`src/Scada.Server/Ai/AiFaultDiagnosis.Device.cs:131,218`），stale 时最终 verdict 变为 `partial`。CI 中该类前序用例已耗时远超 60s，轮到 case 22 时快照过期，于是得到 `partial`。本地快速跑（全类 5s）和单跑单个 case 均不会复现；这是测试种子数据的时间基准问题，不是诊断逻辑缺陷。

**需要补充的日志 / 复现确认**

- 为 caseId 45 记录 `resp.StatusCode`、`resp.ReasonPhrase` 与响应体前 200 字符；为 caseId 32 记录响应头 `Content-Length`/传输是否被取消。
- 复现命令（分类见 §4）：
  - 本地对照：`dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~AiFaultDiagnosisTests"`
  - CI 等价插桩：`dotnet-coverage collect -f cobertura -o TestResults/server.xml "dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --blame-hang --blame-hang-timeout 10m --results-directory TestResults/Scada.Server.Tests"`

### 3.2 `AssetApiTests`（12 条）与 `QualityInsightTests`（5 条）

**根因判断（分类：外部依赖超时）**

- 两者都通过 `IClassFixture<AuthorizationTests.Site>` 共享类夹具（`AssetApiTests.cs:12`、`QualityInsightTests.cs:16`）。
- CI 中夹具初始化在创建种子数据阶段返回 504，而非 Asset/Quality 功能断言失败：
  - `AssetApiTests`：`AuthorizationTests.Site.InitializeAsync()` line 305 → `POST /api/devices`（创建设备 DeviceB）返回 `GatewayTimeout`；
  - `QualityInsightTests`：`InitializeAsync()` line 313 → `CreateUserAsync(admin, "watchA")` → `POST /api/users`（line 333/337/329）返回 `GatewayTimeout`。建用户需要执行 PBKDF2 600,000 次迭代，在 CI 负载下最易超过 30s。
- xUnit 在类夹具 `InitializeAsync` 失败后会缓存异常，该类 12/5 条测试均在 `[1 ms]` 内报同一 `GatewayTimeout`，属于级联表现。
- 本地隔离运行 25/25 通过（§2.2），支持“非 Asset/Quality 业务回归”的判断；但夹具初始化反复触发 504 本身说明 CI 上测试宿主超时预算/资源不足，需在测试基础设施层治理（非本次修改范围）。

**需要补充的日志 / 复现确认**

- 若需定位 `POST /api/devices` 在 504 前卡在哪一步：在 CI 开启服务端 `Microsoft.AspNetCore`/EF 日志落盘，记录请求开始/结束时间与 traceId。
- 复现命令见 §4.5；单独跑：
  - `dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~AssetApiTests"`
  - `dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~QualityInsightTests"`

### 3.3 `ProjectSyncTests`（3 条）

**根因判断**

三条失败都发生在用例**自建** `new AuthorizationTests.Site()` 的 `InitializeAsync()` 阶段，尚未进入项目同步逻辑：

1. `LockRuleChange_InvalidatesOldPreviewPlanAndPendingPackage_RequiresRepreview`（4m34s，ProjectSyncTests.cs:484）→ `InitializeAsync()` line 308 `POST /api/tags` 返回 `GatewayTimeout` → **外部依赖超时**。
2. `SyncFlow_PackageGenerationDoesNotAdvance_ApplyReceiptIsIdempotent_AndFailedApplyKeepsOriginalBaseline`（1m19s，ProjectSyncTests.cs:246）→ `TokenAsync` line 368 `POST /api/auth/login` 返回 `GatewayTimeout` → **外部依赖超时**。
3. `SyncPreview_CreatesBaselineFromTemplateAndRejectsDisabledSitePublish`（1m08s，ProjectSyncTests.cs:627）→ `POST /api/auth/login` 返回 `500 internal_error`（traceId `b3d73b21d180b1d0ec87f7f32dcc97ff`）→ **分类：产品代码缺陷（疑似，服务端未处理异常）**。500 不能归为超时：该响应由全局异常处理中间件生成，说明登录处理链抛出了未处理异常；但 CI 未输出对应 ILogger 堆栈，需确认是否为 SQLite busy/locked/磁盘或真正的登录代码缺陷。

**需要补充的日志 / 复现确认**

- 用 traceId `b3d73b21d180b1d0ec87f7f32dcc97ff` 搜索服务端 Serilog 日志中 `未处理的异常 POST /api/auth/login` 的完整异常与堆栈；同时保留测试宿主 `Scada:LogRoot` 输出（见 §5）。
- 复现命令：`dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~ProjectSyncTests"`（本地 3/3 通过，说明 500 非稳定复现）。

### 3.4 `DeliveryStationFixtureTests`（1 条：`ThreeStationsInstallIndependentlyFromSameFixture`）

**根因判断（分类：产品代码缺陷（疑似，未确定））**

- 失败信息：`POST /api/industry-packs/templates/vacuum-cleaner-test/preview` 返回 `500 internal_error`，`traceId=bf36bbf60a711abd909f9b4d4da62758`（用例耗时 43s）。
- 这不是 504 超时：500 来自服务端全局异常处理中间件，表示端点处理链抛出未处理异常；43s 是整条用例含宿主启动/清理的总耗时。可能原因包括 SQLite `busy/locked`（资源竞争）或预览端点自身的特定输入/状态缺陷；现有 CI 日志没有服务端堆栈（xUnit 控制台不输出 `ILogger`，而 Playwright/附件切片方式也不适用后端测试），**无法确定根因**。
- 本地 2/2 通过（测试历时 23s），不能据此判为纯环境问题，也不能在没有堆栈时直接定为产品缺陷。按“疑似产品代码缺陷”跟踪，优先补齐日志。

**需要补充的日志 / 复现命令**

1. 在 CI 或本地把服务端 ILogger 落盘后重跑，按 traceId `bf36bbf60a711abd909f9b4d4da62758` 检索 `UnhandledExceptionHandler` 的 `未处理的异常 POST` 记录（完整 exception + inner exception）。
2. 记录该次 `POST /preview` 的请求体、响应体与 SQLite 异常（`SqliteException` 错误码 5/6 `SQLITE_BUSY/SQLITE_LOCKED`），并保存测试宿主 `Scada:LogRoot` 目录。
3. 复现（建议在 CI 等价覆盖率命令下重复多次）：
   - `dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~DeliveryStationFixtureTests"`
   - 循环 5 次观察偶现：`1..5 | ForEach-Object { dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~DeliveryStationFixtureTests.ThreeStationsInstallIndependentlyFromSameFixture" }`

### 3.5 `core-smoke.spec.ts`（2 个用例失败，共 6 次失败尝试；含 1 次 401）

**用例与失败明细（smoke job 日志 + Playwright trace）**

| 用例 / 尝试 | 失败表现 | 分类 | 根因判断 |
| --- | --- | --- | --- |
| `live value` repeat0（34.5s，retry #1 28.7s 亦失败） | `core-smoke.spec.ts:72` `toHaveURL(/overview/)` 默认 5s 超时，实际仍停在 `/login` | 外部依赖超时 | trace 显示 UI 登录 `POST /api/auth/login` 为 4.15s 级慢响应，加上前端路由跳转超过 5s；后续 repeat 以 8.3s / 5.5s 通过 |
| `login-save` repeat0（31.2s） | 测试 30s 总超时；失败信息显示上下文关闭时正在 line 19 `POST /api/devices` | 外部依赖超时 | 前置登录/`toHaveURL` 已消耗大量时间，慢宿主下剩余时间不足以完成设备创建；retry 14.8s 通过 |
| `login-save` repeat1（15.4s） | `page.goto('/config/devices')` 被重定向到 `/login?redirect=%2Foverview&expired=1`；`/api/annunciators/status` 返回 `401 invalid_token`，随后 `/api/auth/refresh` 也 401 | **产品代码缺陷（疑似，认证状态/缓存时序）** | 同一 JWT（jti `81b5852ac1e14cf6ad046ad042a5e932`，15:41:45 签发）在 15:41:45–15:41:50 多次请求均为 200，15:41:52 同一 token 突然被 `WWW-Authenticate: Bearer error="invalid_token"` 拒绝；不是慢超时（401 在毫秒级返回）。可能涉及 `TokenUserCache`（5s TTL）失效分支、`RevokedSessionStore`、凭证版本变化或服务进程重启导致 Development 临时 JWT 签名密钥变化（`ScadaSecurityServices.cs:39-49`）；现有 `isolated-server.log` 仅末 64KB 且全是 EF Debug 日志，无法判定具体分支 |
| `login-save` repeat2（31.4s，retry #1 30.6s 亦失败） | line 18 `toHaveURL(/overview/)` 5s 超时，实际 `/login` | 外部依赖超时 | UI 登录响应慢于 5s 等待窗口（登录本身耗时约 24s）；后续重试 11.8s 通过 |

**需要补充的日志 / 复现确认**

- 开启服务端认证日志（`Microsoft.AspNetCore.Authentication.JwtBearer` Debug）并在 `ScadaSecurityServices.OnTokenValidated` 失败处保留失败原因（用户不存在/禁用/角色/credentialsVersion/会话已撤销/JWT 签名或有效期）及 `TokenUserCache`、`RevokedSessionStore` 的命中/失效日志。
- 保存完整 `isolated-server.log`（当前 `web/tests/fixtures.ts` 仅 `slice(-65536)`），并确认该用例期间 server 是否发生过重启/退出以及是否切换了随机 JWT key。
- 复现命令：`cd web && $env:CI='true'; npx playwright test tests/core-smoke.spec.ts --repeat-each=5 --workers=4 --retries=0`。

### 3.6 `password-change.spec.ts`（2 个失败尝试，retry 均通过）

| 尝试 | 失败表现 | 分类 | 根因判断 |
| --- | --- | --- | --- |
| repeat0（#7，34.7s） | `password-change.spec.ts:18` 等待 `input[data-test="change-current"]` 可见时触发 `Test timeout of 30000ms exceeded` | 外部依赖超时 | trace 显示登录 `POST /api/auth/login` 耗时 20.9s，随后页面守卫/跳转再耗时，总时长超过 Playwright 默认 30s；retry #1 18.5s 通过、repeat1 12.3s 通过，说明功能本身可用 |
| repeat2（#16，511ms） | line 6 `request.post('/api/auth/login')` 报 `connect ECONNREFUSED 127.0.0.1:18581` | 端口冲突 / 测试服务器生命周期 | trace 显示 `isolatedServer` 夹具启动阶段耗时 57.3s 并向测试发出 ready，紧接着首个请求即连接被拒；附件日志尾部只看到 15:43:06–08 的 EF Debug 日志，无法确认此时 server 子进程已退出、仍在重启切换，还是 wrapper 误报 ready。现象是“无监听进程”，不是 `EADDRINUSE` 端口被占用 |

**需要补充的日志 / 复现确认**

- 将 `web/tests/fixtures.ts` 的日志收集改为失败时保存完整 `isolated-server.log`（而非末 64KB），并记录 `start-server.mjs` 的退出码、`stop`/`forcedStop` 时间线、子进程 `dotnet` 退出码与 stderr。
- 检查端口 18581 在失败瞬间是否有残留进程/被释放：失败后立即执行 `Get-NetTCPConnection -LocalPort 18581,18591 -ErrorAction SilentlyContinue | Format-Table`。
- 复现命令：`cd web && $env:CI='true'; npx playwright test tests/password-change.spec.ts --repeat-each=10 --workers=4 --retries=0`（重点观察启动接近 60s 的用例与 `ECONNREFUSED`）。

### 3.7 测试服务器清理失败与 `ECONNREFUSED`

**先澄清日志归属**

- 最新 run 的 `smoke` 作业日志中**没有** `Test server cleanup failed`；该错误出现在 `e2e` 作业（job `158711169709`）。
- `e2e` 作业在 90 分钟处被 GitHub Actions 取消（日志末尾 `##[error]The operation was canceled.`，时间 17:01:50）。取消时已打印到第 564 个测试（共 907 个，4 workers）；最终 44 failed、2 interrupted、52 flaky。
- 取消时刻集中出现：
  - `Error: Test server cleanup failed (1)` ×1（`layouts.spec.ts:163` 被 `Test was interrupted`，错误位于 `web/tests/fixtures.ts:77`）；
  - `Error: Test port 18591 did not become available` ×2（`waitForPortFree` 15s 超时）；
  - `Error: Test server startup timed out` ×2（60s 启动超时）；
  - `connect ECONNREFUSED 127.0.0.1:18581` ×18（取消瞬间在途请求/断言失败等待打到已停止的 worker0 服务器）。

**根因判断**

- **分类：端口冲突 / 测试服务器生命周期（测试夹具问题，非业务逻辑）**：
  - `fixtures.ts` 的 `finally` 中，当 `forcedStop || code !== 0` 即抛 `Test server cleanup failed`。正常收尾是向 `start-server.mjs` 发 `stop`，等待 15s，超时则 `child.kill()` 并置 `forcedStop=true`；作业被取消时子进程/测试被同时终止，wrapper 退出码为 1（日志中可见 `start-server.mjs:102` 的 `fetch` 失败 `UND_ERR_SOCKET`），于是清理错误掩盖了原始 `interrupted` 状态。
  - 端口 18591 不可用：上一个使用该 worker 端口的服务器未在 15s 内释放监听（被取消/进程退出慢），不是新进程抢占；`start-server.mjs` 的 `assertFree` 绑定检查可排除正常启动前的占用。
  - 18 条 `connect ECONNREFUSED 127.0.0.1:18581`（17 个 `apiRequestContext.post`、1 个 `apiRequestContext.get`，涉及 `alarm-workflow-usability.spec.ts:95`、`console-navigation-improvements.spec.ts:56`、`endurance-latency.spec.ts:149`、`health-uptime.spec.ts:6` 等）：全部打印于 17:01:50.339–17:01:50.715 的同一时间窗口，与作业取消/服务器被杀时刻完全重合，属于进程已退出后的连接被拒，不是端口冲突占用。
  - 2 条 60s 启动超时：`fixtures.ts:55` 规定 60s 未收到 ready 即失败；在 4 个 server 同时冷启动且 CPU 争抢下，完整服务冷启动 + EF Debug 日志可超过 60s。smoke 作业中 `configuration-workflow.spec.ts:287`（`@smoke`）也出现 2 次 60s startup timed out（retry 20s 通过），与之一致。
  - 另外，smoke 中 `password-change` repeat2 的 `ECONNREFUSED 18581`（§3.6）发生在声明 ready 之后 511ms，属于另一种生命周期竞态：ready 探测成功到首个请求之间监听进程消失（需完整 server 日志与进程退出码确认，当前未定位到 wrapper 是否记录了子进程异常退出）。
- **e2e 被取消的根因**：单测均独立启停完整服务，冷启动在共享 runner 上常达数十秒，907 个测试 × 4 workers 无法在 90 分钟内完成；超时取消进一步制造清理失败与 `ECONNREFUSED` 噪声。此结论属于**测试编排/超时预算**问题，不应把这些错误当作产品功能失败。

**需要补充的日志 / 复现命令**

- 完整 `isolated-server.log`（取消 `slice(-65536)`，至少保留最后 50 万字符或单独落盘）；`start-server.mjs` 的 `exit`/`error`/signal 记录；测试结束后 `netstat -ano | findstr :18581 :18591` 残留进程快照。
- 复现命令（分类见 §4.4）：
  - `cd web && $env:CI='true'; npx playwright test --workers=4`（或限定子集 `--grep "core:|@smoke" --repeat-each=3 --workers=4 --retries=1`；观察启动超时/取消时的 `Test server cleanup failed`、`ECONNREFUSED`）
  - 端口不可用复现：先占用 18591 再以 worker 1 运行单个测试（见 §4.4）。

---

## 4. 五类失败定义与复现命令

> 每个分类至少给出一条可直接执行的复现/验证命令（Windows PowerShell 语法；路径均相对仓库根 `D:\code\scada`）。部分失败是间歇性的，命令中包含重复跑法；无法本地复现的，命令用于对照或取证。

### 4.1 产品代码缺陷（含疑似未决服务端异常、产品资源缺失）

**包含**：`DeliveryStationFixtureTests` preview 500；`ProjectSyncTests.…SyncPreview…` 登录 500；`ScreenVersionHistoryTests` 16 条登录 500 级联；`TemplateCommandDualEntryTests` 3 条登录 500 级联；`ProjectApiTests` import/preview 500；`IndustryPackTests.EveryBuiltInTemplate…` install 500；`LocalizationTests` 英文资源缺失；`RecipeTests`、`OpsTests`、`ControlConfirmationTests.RecipeDownload…` 行为断言回归嫌疑；`core-smoke.spec.ts` login-save repeat1 的 401 `invalid_token` 认证状态异常（疑似）。

**复现 / 取证命令**

```powershell
cd D:\code\scada
# 1) DeliveryStation preview 500（本地通过，需循环 + 服务端日志）
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~DeliveryStationFixtureTests"
# 2) 登录 500（ProjectSync 与本地稳定通过对照）
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~ProjectSyncTests"
# 3) 英文翻译缺失（确定性失败）
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~LocalizationTests"
# 4) 行为断言回归嫌疑
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~RecipeTests|FullyQualifiedName~OpsTests|FullyQualifiedName~ControlConfirmationTests"
# 5) e2e 401 认证状态（高并发重复）
cd web
$env:CI='true'; npx playwright test tests/core-smoke.spec.ts --grep "login, save configuration" --repeat-each=5 --workers=4 --retries=0
```

**需补日志**：服务端 `UnhandledExceptionHandler` 的完整异常堆栈（按 traceId `bf36bbf60a711abd909f9b4d4da62758`、`b3d73b21d180b1d0ec87f7f32dcc97ff`、`0c889d81b53c7305936de7c18a0eab3e`、`3f2e65f4916977184d32e9754509ca01`、`32b989b8d7b3461f50668094be4920b9`、`70f7224b2da1eb0e4146cf8ba7f99d28` 检索）；认证日志（JwtBearer Debug、`TokenUserCache`、`RevokedSessionStore`）。

### 4.2 测试数据污染（时间敏感种子数据、过期测试基线）

**包含**：
- `AiFaultDiagnosisTests.PresetCase(caseId: 22, …)`：`CollectorDeviceStatus` 种子时间在类初始化时固定，类运行超过 60s 后快照被判 stale → `partial`；隔离快速跑或单跑 case 不复现。
- `McpApiTests` 2 条：工具清单/数量断言仍为 61，实际 69（新增 `ask_fault_diagnosis` 等 AI 诊断工具后基线未更新）。
- `TagUsageTests.PublishWarnsForMissingOeeLineAndBlocksMissingSequence`：旧断言期望 200 警告列表，当前接口返回 409 `warnings_require_confirmation`（契约/基线未同步，待专项确认是否属于产品契约变更）。

**复现命令**

```powershell
cd D:\code\scada
# AiFault 时效污染：快速隔离跑全类应通过（53/53，约 5s 测试历时），说明慢跑才触发过期
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~AiFaultDiagnosisTests"
# MCP 基线过期：应稳定复现 Expected 61 / Actual 69
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~McpApiTests"
# TagUsage 契约基线
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~TagUsageTests"
```

**需补日志**：case 22 无需额外服务端日志，确认只需用“整类慢跑（例如 CI 等价 `dotnet-coverage` 命令）vs 单独跑”的耗时对比；若要复现 AI 诊断 stale，可临时在测试侧把种子时间写为 `UtcNow` 或伪造时钟（属测试修改，本次不做）。

### 4.3 测试顺序依赖

**包含**：`AuthorizationTests.SignalRSnapshotReturnsAuthorizedLatestValuesWithTimestamps`：同一 `AuthorizationTests.Site` 类夹具内前序用例撤销了 `watchA` 的授权/订阅且未恢复，后续该用例期望收到最新值（`Expected: [1]`，`Actual: []`）。

**复现命令**

```powershell
cd D:\code\scada
# 单独跑该用例（预期通过），再整类跑对比（若整类失败，确认顺序依赖）
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~AuthorizationTests.SignalRSnapshotReturnsAuthorizedLatestValuesWithTimestamps"
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~AuthorizationTests"
```

**需补日志**：若单独跑也失败，保留 Seed 授权变更记录与 SignalR 快照返回（确认是否为授权过滤逻辑而非顺序依赖）。

### 4.4 端口冲突 / 测试服务器生命周期

**包含**：
- `password-change.spec.ts` repeat2：服务器报告 ready 后首个请求 `ECONNREFUSED 127.0.0.1:18581`；
- `e2e` 作业取消时的 `Test server cleanup failed (1)`、`Test port 18591 did not become available` ×2、18 条 `ECONNREFUSED 18581`、2 条 60s 启动超时（末者也可归入外部依赖超时，此处按夹具启动生命周期一并复现）。

**复现命令**

```powershell
cd D:\code\scada\web
# 1) 高并发重复跑，观察 isolatedServer ready 后 ECONNREFUSED / 端口未释放
$env:CI='true'; npx playwright test tests/password-change.spec.ts --repeat-each=10 --workers=4 --retries=0
# 2) 复现端口 18591 未释放（另开终端先占住 18591 15s 以上，再运行 worker 1 的测试）
#    终端 A：
node -e "const s=require('net').createServer().listen(18591,'127.0.0.1');setTimeout(()=>s.close(),60000)"
#    终端 B：
$env:TEST_PARALLEL_INDEX='1'; npx playwright test tests/core-smoke.spec.ts --workers=1 --retries=0
# 3) 取消/清理路径：跑完整 e2e 规模并在超时前 Ctrl+C 或触发 90 分钟取消，观察 Test server cleanup failed
$env:CI='true'; npx playwright test --grep-invert "core:|@smoke" --workers=4 --retries=1
# 4) 失败后检查残留监听进程
Get-NetTCPConnection -LocalPort 18581,18591 -ErrorAction SilentlyContinue | Format-Table LocalAddress,LocalPort,State,OwningProcess
```

**需补日志**：完整 `isolated-server.log`（非末 64KB）、`start-server.mjs` wrapper 退出码/信号/`stop` 时序、测试失败瞬间的端口监听快照与残留 `dotnet` 进程 PID/命令行。

### 4.5 外部依赖超时（含测试宿主/CI 资源不足、固定等待窗口、外部 Modbus 端点）

**包含**：`AiFaultDiagnosisTests` 19 条（超时/截断/47s 非 2xx 断言）；`AssetApiTests` 12 条；`QualityInsightTests` 5 条；`ProjectSyncTests` 2 条；`IndustryPackTests` 2 条；`RealtimeFreshnessTests` 2 条；`Iec61850SclEndpointTests` 1 条；`StandbyGateTests` 1 条；`ControlConfirmationTests.TextCheckEnforcesPermitExpression`（连接 Modbus `127.0.0.1:1502` 超时导致 CommFailure）；`HaClusterTests`/`HaTakeoverSimulationTests` 选主时序敏感（初步归此，待 HA 日志确认）；`core-smoke.spec.ts` 的 live value 与 login-save 的慢等待失败；`password-change.spec.ts` repeat0 30s 测试超时；`smoke`/`e2e` 的 60s 启动超时与 e2e 90 分钟作业取消。

**复现命令**

```powershell
cd D:\code\scada
# 1) 后端重点类隔离跑（预期全部通过，与 CI 失败对照）
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~AiFaultDiagnosisTests"
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~AssetApiTests|FullyQualifiedName~QualityInsightTests|FullyQualifiedName~ProjectSyncTests"
# 2) CI 等价：覆盖率插桩 + Blame（本地耗时会显著拉长，用于验证 30s 超时/慢宿主）
dotnet-coverage collect -f cobertura -o TestResults/Scada.Server.Tests/coverage.cobertura.xml "dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --blame-hang --blame-hang-timeout 10m --blame-hang-dump-type none --results-directory TestResults/Scada.Server.Tests"
# 3) Modbus 外部端点超时用例
dotnet test tests/Scada.Server.Tests -c Release --no-build --nologo --filter "FullyQualifiedName~ControlConfirmationTests.TextCheckEnforcesPermitExpression"
# 4) 前端核心冒烟与密码修改慢等待（CI 等价：4 workers + repeat3 + retry1）
cd web
$env:CI='true'; npx playwright test --grep "core:|@smoke" --repeat-each=3 --workers=4 --retries=1
$env:CI='true'; npx playwright test tests/core-smoke.spec.ts tests/password-change.spec.ts --repeat-each=3 --workers=4 --retries=1
```

**需补日志**：若 CI 仍复现 504，记录测试宿主每个请求耗时分布（特别是 `AuthorizationTests.Site.InitializeAsync` 每一步）、`ScadaResilience` 超时中间件日志中的 traceId/path、进程 CPU/内存与同时运行的作业；`ControlConfirmationTests.TextCheckEnforcesPermitExpression` 需确认本地 `127.0.0.1:1502` 是否应有模拟器实例（当前缺失或未就绪）。

---

## 5. 如何在 CI 中补齐缺失日志（供后续取证）

1. **保留服务端 ILogger 输出**：当前 xUnit 控制台不打印 `ILogger`；`UnhandledExceptionHandler` 记录了带 traceId 的 `未处理的异常`，但测试宿主默认输出丢失。建议在 CI 将 `Scada:LogRoot` 指向 `TestResults/server-logs` 并在失败时上传 artifact；或在测试宿主为 `ITestOutputHelper` 注入日志 sink（仅测试基础设施改动，不改业务逻辑）。
2. **降低测试宿主 EF Debug 日志噪声**：CI 中 `Development` 下 EF Core `Database.Command` Debug 日志占据绝大部分输出；建议测试配置把 `Microsoft.EntityFrameworkCore.Database.Command` 调到 Warning，避免 64KB 日志切片被淹没。
3. **Playwright 失败保存完整服务器日志**：`web/tests/fixtures.ts` 的 `output.slice(-65536)` 会丢掉启动/退出/认证关键行；失败时保留完整 `isolated-server.log`，并记录 `start-server.mjs` 退出码/信号与端口监听快照。
4. **为 500 traceId 建立检索命令**：CI 上传的 Serilog 文件中执行 `Select-String -Pattern "bf36bbf60a711abd909f9b4d4da62758|b3d73b21d180b1d0ec87f7f32dcc97ff|0c889d81b53c7305936de7c18a0eab3e|3f2e65f4916977184d32e9754509ca01|32b989b8d7b3461f50668094be4920b9|70f7224b2da1eb0e4146cf8ba7f99d28"` 即可定位异常堆栈。
5. **AIFault case 45 / case 32 响应断言取证**：在测试失败信息中保留 `StatusCode`、`Content-Type` 与响应体前 200 字符（若后续允许改测试断言日志；本次未改）。

---

## 附录 A：backend-server 79 条失败逐条分类

> 名称来自 CI 日志的 `Failed Scada.Server.Tests.…` 条目；为保持表格可读，按“同一分类 + 同一根因”合并展示测试名，A 节部分参数化用例使用简写，**逐条完整名称与分类以附录 B 为准（79/79 条已核对）**。

### A.1 `AiFaultDiagnosisTests`（20 条：外部依赖超时 19 + 测试数据污染 1）

| 测试 | 分类 | 根因 / 证据 |
| --- | --- | --- |
| `AiFaultDiagnosisTests.PresetCase(caseId: 1, name: "停机-管理员-单线锚定日")`；`caseId: 4`；`caseId: 8`；`caseId: 9`；`caseId: 10`；`caseId: 11`；`caseId: 12`；`caseId: 13`；`caseId: 17`；`caseId: 42`；`caseId: 43`；`caseId: 44`；`caseId: 47`；`caseId: 49`；`FixedStructure_IsPresentForAllSevenScenarios`；`Permissions_AreEnforced_ForJwtAndApiKey_AndMcpCallerIdentityRespectsScope`；`ReadOnlyGuarantees_DiagnoseRoutesAreGetOnly_AndNeverWritePlc` | 外部依赖超时 | `/api/ai/diagnose/*` 请求 30–92s 后 504 GatewayTimeout；超 30s 读超时；本地全类 53/53 通过、测试历时 5s |
| `AiFaultDiagnosisTests.PresetCase(caseId: 32, name: "参数-操作员A本区可算/跨区测点403")` | 外部依赖超时 | 46s 后响应 JSON 在 `BytePositionInLine: 14753` 截断（慢宿主下响应中断） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 45, name: "日报-文本格式六段")` | 外部依赖超时 | 47s 后 `Assert.True(resp.IsSuccessStatusCode)` 失败，疑似 504/非 2xx；需补响应状态日志确认 |
| `AiFaultDiagnosisTests.PresetCase(caseId: 22, name: "设备-管理员最差设备评分10096")` | 测试数据污染 | 种子 `CollectorDeviceStatus` 时间戳固定；CI 慢跑 >60s 后超过 5 周期/60s 判 stale → verdict `partial`（`AiFaultDiagnosis.Device.cs:131,218`） |

### A.2 `AssetApiTests`（12 条：全部外部依赖超时）

| 测试 | 分类 | 根因 / 证据 |
| --- | --- | --- |
| `AssetApiTests.AlarmCandidatesMergeByDeviceAndFaultCodeAndConvertOnce`；`CompletionReviewShowsDowntimeReasonConsumablesAndRecurrence`；`SamePartRequestNoSubmittedConcurrentlyDeductsStockOnlyOnce`；`HoldAndUnspecifiedCompletionDoNotRestoreAsset`；`CreatingRetiredAssetRequiresReasonAndWritesAudit`；`TwoWorkOrdersCompetingForLastStockOnlyOneSucceeds`；`OverdueFilterRunsBeforePagingAndSortsByAge`；`AssetDetailAndMaintenancePlanReuseWork`；`WorkOrderHoldAndAssetRetirementRequireReason`；`WorkOrderLifecycleIssuesPartsAndSyncsAssetStatus`；`AssetAndWorkOrderPermissionsFollowArea`；`SparePartPutRequiresReasonAndWritesAdjustmentWhenStockChanges` | 外部依赖超时 | 共享 `AuthorizationTests.Site.InitializeAsync()` 在 `POST /api/devices`（line 305）504，夹具异常缓存导致全部 `[1 ms]` 级联；本地全通过 |

### A.3 `QualityInsightTests`（5 条：全部外部依赖超时）

| 测试 | 分类 | 根因 / 证据 |
| --- | --- | --- |
| `QualityInsightTests.InspectionContextLinksProcessUnitRecipeAlarmsAndTrend`；`OpenDispositionSummaryAndDrillKeepScopeConsistent`；`PassedRequiresRequiredStandardItemsAndMarksOptionalUnmeasured`；`SummarySeparatesFirstPassFromFinalAndAddsProcessUnitDimension`；`SummaryKeepsEmptyDaysAndExposesFactoryDayBounds` | 外部依赖超时 | 共享夹具 `InitializeAsync()` line 313 → `CreateUserAsync` → `POST /api/users`（PBKDF2 600k）504，5 条 `[1 ms]` 级联；本地全通过 |

### A.4 `ProjectSyncTests`（3 条：外部依赖超时 2 + 产品代码缺陷（疑似）1）

| 测试 | 分类 | 根因 / 证据 |
| --- | --- | --- |
| `ProjectSyncTests.LockRuleChange_InvalidatesOldPreviewPlanAndPendingPackage_RequiresRepreview` | 外部依赖超时 | 自建 Site `InitializeAsync()` line 308 `POST /api/tags` 504（4m34s） |
| `ProjectSyncTests.SyncFlow_PackageGenerationDoesNotAdvance_ApplyReceiptIsIdempotent_AndFailedApplyKeepsOriginalBaseline` | 外部依赖超时 | 自建 Site `TokenAsync` `POST /api/auth/login` 504（1m19s） |
| `ProjectSyncTests.SyncPreview_CreatesBaselineFromTemplateAndRejectsDisabledSitePublish` | 产品代码缺陷（疑似） | 自建 Site `POST /api/auth/login` 500（traceId `b3d73b21d180b1d0ec87f7f32dcc97ff`，1m08s），需补服务端堆栈 |

### A.5 其余测试类（39 条）

| 测试 | 分类 | 根因 / 证据 |
| --- | --- | --- |
| `DeliveryStationFixtureTests.ThreeStationsInstallIndependentlyFromSameFixture` | 产品代码缺陷（疑似） | `POST /api/industry-packs/templates/vacuum-cleaner-test/preview` 500（traceId `bf36bbf60a711abd909f9b4d4da62758`）；需补 ILogger 堆栈；本地通过 |
| `AuthorizationTests.SignalRSnapshotReturnsAuthorizedLatestValuesWithTimestamps` | 测试顺序依赖 | 同夹具前序用例撤销 watchA 授权未恢复：Expected `[1]` / Actual `[]` |
| `McpApiTests.Official_Sdk_Can_Connect_List_And_Call_With_Structured_Content`；`McpApiTests.Initialize_And_List_Expose_Accurately_Annotated_Tools` | 测试数据污染 | 工具基线未同步：Expected 61 / Actual 69；工具列表新增 `ask_fault_diagnosis` |
| `ProjectApiTests.ConflictsCanOverwriteSkipOrRenameAndFailuresRollBackEverything` | 产品代码缺陷（疑似） | `POST /api/project/import/preview` 37s 后 500（traceId `0c889d81b53c7305936de7c18a0eab3e`），需堆栈 |
| `LocalizationTests.EveryUserFacingBackendMessageHasAnEnglishTranslation` | 产品代码缺陷（资源缺失） | `messages.en-US.json` 缺少新增后端提示英文翻译 |
| `RecipeTests.PublishedVersionKeepsFrozenTagBindingWhenTemplateChanges` | 产品代码缺陷（疑似） | 行为断言不符：Expected `Completed` / Actual `Rejected`（line 608） |
| `OpsTests.MetricsRequireTokenOrSystemPermissionAndCoverOperationalSignals` | 产品代码缺陷（疑似） | 输出缺少指标 `scada_bus_ui_queue_capacity 20000` |
| `HaTakeoverSimulationTests.PartitionWitnessOutageAndOldPrimaryRejoinKeepSingleWriterAndRecordTakeoverWindow` | 外部依赖超时 | 18s 后 `Assert.True` 失败，疑似 HA 接管时序敏感；需 HA 日志确认 |
| `HaClusterTests.TwoInstancesElectReplicateSwitchOverAndFailOverWithoutDualPrimary` | 外部依赖超时 | 两节点均 `Standby`（term 5/4）且 `primaryUrl:null`，疑似选主超时；需 HA 日志确认 |
| `TagUsageTests.PublishWarnsForMissingOeeLineAndBlocksMissingSequence` | 测试数据污染 | 测试基线/契约不一致：期望 200 警告，当前返回 409 `warnings_require_confirmation`（待确认产品契约） |
| `ControlConfirmationTests.RecipeDownloadRequiresCheckChallengeBoundToUserVersionAndSingleUse` | 产品代码缺陷（疑似） | 断言不符：Expected Not `Rejected` / Actual `Rejected`（line 203） |
| `ControlConfirmationTests.TextCheckEnforcesPermitExpression` | 外部依赖超时 | 测点质量 `CommFailure`：连接 Modbus `127.0.0.1:1502` 超时 |
| `IndustryPackTests.EveryBuiltInTemplateInstallsOfflineWithValidBindingsAndSimulation` | 产品代码缺陷（疑似） | `POST /api/industry-packs/templates/test-bench/install` 500（traceId `3f2e65f4916977184d32e9754509ca01`），需堆栈 |
| `IndustryPackTests.SameTemplateCreatesMultipleIndependentStationsAndDoesNotOverwriteExistingConfig`；`IndustryPackTests.PreviewAndInstallAValidatedIndustryPack` | 外部依赖超时 | 夹具 `Site.InitializeAsync()` 登录/建点 504，耗时 1m–2m |
| `TemplateCommandDualEntryTests.LayoutPublishIsTransactionalAndAuditedOnBothEntries`；`TemplateCommandDualEntryTests.ReportTemplateSaveWritesAuditThroughBothEntries`；`TemplateCommandDualEntryTests.ObjectTemplateSaveAndPublishWriteAuditThroughBothEntries` | 产品代码缺陷（疑似） | `McpConfigurationTests.Site.InitializeAsync()` `POST /api/auth/login` 500（traceId `32b989b8d7b3461f50668094be4920b9`），3 条 `[1 ms]` 级联 |
| `RealtimeFreshnessTests.ReturnsThresholdFromTagScanRateOverride`；`RealtimeFreshnessTests.DoesNotReturnTagsOutsideTheCallersArea` | 外部依赖超时 | 夹具 `Site.InitializeAsync()` 504，2 条 `[1 ms]` 级联 |
| `Iec61850SclEndpointTests.ParseDeclaresTheBodyLimitAndReturnsTheTruncationCount` | 外部依赖超时 | 夹具 `Site.InitializeAsync()` 504（line 314），`[1 ms]` 级联 |
| `StandbyGateTests.StandbyRefusesControlChecksAndWrites` | 外部依赖超时 | `ControlSite.InitializeAsync()` 夹具 504，`[1 ms]` 级联 |
| `ScreenVersionHistoryTests` 16 条：`HistoryAndRollbackRequireGlobalConfigurationButRuntimeRemainsReadable(user: "cfgA"/"opA")`；`RollbackAppendsFrozenPublicationAndPreservesTheNewerDraftAndAllEarlierJson`；`RollbackRevalidatesHistoricalReferencesAndAssetsWithoutLeavingSuccessfulRecords(failure: "out-of-range-command"/"malicious-svg"/"deleted-navigation"/"deleted-tag"/"readonly-command")`；`LegacyHistoryIsInspectableButCannotBeRolledBackWithoutRepublishing(kind: "symbol"/"template")`；`ConcurrentDuplicateRevisionCanSucceedOnlyOnce(operation: "rollback"/"publish")`；`HistoryUsesDescendingExclusiveRevisionPagingAndClampsTheRequestedLimit`；`ProjectImportAndProjectRollbackAppendLocalHistoryThatSurvivesRestartWithoutCopyingSourceHistory`；`PublicationRetainsOnlyTheNewestVersionsPerScreen`；`NotesAreTrimmedAndInvalidOrStaleRequestsCannotChangePublicationOrHistory` | 产品代码缺陷（疑似） | `ControlSite.InitializeAsync()` 登录 500（traceId `70f7224b2da1eb0e4146cf8ba7f99d28`），16 条 `[1 ms]` 级联 |

### A.6 前端 smoke / e2e 失败的分类补充

| 测试 / 现象 | 分类 | 说明 |
| --- | --- | --- |
| `core-smoke.spec.ts` → live value；`login-save` repeat0/repeat2 | 外部依赖超时 | 登录/页面跳转超过 `toHaveURL` 默认 5s 或测试总超时 30s；retry 多次通过 |
| `core-smoke.spec.ts` → `login-save` repeat1（401 `invalid_token`） | 产品代码缺陷（疑似） | 同一 token 先 200 后 401，refresh 401 导致重定向 `/login?expired=1`；非超时，需补认证日志 |
| `password-change.spec.ts` repeat0 | 外部依赖超时 | 登录 20.9s + 页面守卫超过 30s 测试超时；retry 通过 |
| `password-change.spec.ts` repeat2（`ECONNREFUSED 18581`） | 端口冲突 / 测试服务器生命周期 | isolatedServer 启动 57.3s 报告 ready 后首个请求连接被拒；需完整 isolated-server.log 与 wrapper 退出码 |
| e2e 作业 44 failed / 2 interrupted / 52 flaky（长度受限未逐条展开） | 外部依赖超时为主；取消相关的 1 条 cleanup failed、2 条端口 18591 不可用、18 条 `ECONNREFUSED` 为端口/测试服务器生命周期 | 作业 90 分钟超时被取消前仅跑到 564/907；取消与 60s 启动超时共同制造失败/清理错误；个别 401 跳转过测试需按 §3.5 单独取证 |
---

## 附录 B：79 条 backend-server 失败精确对照表

> 逐条来自 CI 日志的失败测试全名（含参数化参数）；共 79 条，与 §A 分组汇总一致。

| 测试名（CI 日志原文） | 分类 | 根因 / 证据 |
| --- | --- | --- |
| `DeliveryStationFixtureTests.ThreeStationsInstallIndependentlyFromSameFixture` | 产品代码缺陷（疑似） | POST /api/industry-packs/templates/vacuum-cleaner-test/preview 500（traceId bf36bbf60a711abd909f9b4d4da62758），需 ILogger 堆栈；本地通过 |
| `AuthorizationTests.SignalRSnapshotReturnsAuthorizedLatestValuesWithTimestamps` | 测试顺序依赖 | 共享夹具前序用例撤销 watchA 授权未恢复，Expected [1] / Actual [] |
| `McpApiTests.Official_Sdk_Can_Connect_List_And_Call_With_Structured_Content` | 测试数据污染 | 工具清单/数量基线未同步：Expected 61 / Actual 69（新增 ask_fault_diagnosis） |
| `McpApiTests.Initialize_And_List_Expose_Accurately_Annotated_Tools` | 测试数据污染 | 工具清单/数量基线未同步：Expected 61 / Actual 69（新增 ask_fault_diagnosis） |
| `ProjectApiTests.ConflictsCanOverwriteSkipOrRenameAndFailuresRollBackEverything` | 产品代码缺陷（疑似） | POST /api/project/import/preview 37s 后 500（traceId 0c889d81b53c7305936de7c18a0eab3e），需堆栈 |
| `LocalizationTests.EveryUserFacingBackendMessageHasAnEnglishTranslation` | 产品代码缺陷（资源缺失） | messages.en-US.json 缺少新增后端提示英文翻译 |
| `RecipeTests.PublishedVersionKeepsFrozenTagBindingWhenTemplateChanges` | 产品代码缺陷（疑似） | 行为断言不符：Expected Completed / Actual Rejected（line 608） |
| `OpsTests.MetricsRequireTokenOrSystemPermissionAndCoverOperationalSignals` | 产品代码缺陷（疑似） | 缺少指标 scada_bus_ui_queue_capacity 20000 |
| `HaTakeoverSimulationTests.PartitionWitnessOutageAndOldPrimaryRejoinKeepSingleWriterAndRecordTakeoverWindow` | 外部依赖超时 | HA 接管模拟 Assert.True false（18s），时序敏感，待 HA 日志确认 |
| `HaClusterTests.TwoInstancesElectReplicateSwitchOverAndFailOverWithoutDualPrimary` | 外部依赖超时 | 两节点均 Standby（term 5/4）且 primaryUrl 空，疑似选主超时，待 HA 日志确认 |
| `TagUsageTests.PublishWarnsForMissingOeeLineAndBlocksMissingSequence` | 测试数据污染 | 测试基线/契约不一致：期望 200 警告，当前 409 warnings_require_confirmation |
| `ControlConfirmationTests.RecipeDownloadRequiresCheckChallengeBoundToUserVersionAndSingleUse` | 产品代码缺陷（疑似） | 行为断言不符：Expected Not Rejected / Actual Rejected（line 203） |
| `ControlConfirmationTests.TextCheckEnforcesPermitExpression` | 外部依赖超时 | 测点质量 CommFailure：连接 Modbus 127.0.0.1:1502 超时 |
| `IndustryPackTests.EveryBuiltInTemplateInstallsOfflineWithValidBindingsAndSimulation` | 产品代码缺陷（疑似） | POST /api/industry-packs/templates/test-bench/install 500（traceId 3f2e65f4916977184d32e9754509ca01），需堆栈 |
| `IndustryPackTests.SameTemplateCreatesMultipleIndependentStationsAndDoesNotOverwriteExistingConfig` | 外部依赖超时 | 夹具 Site.InitializeAsync 登录或建点 504（1m–2m） |
| `IndustryPackTests.PreviewAndInstallAValidatedIndustryPack` | 外部依赖超时 | 夹具 Site.InitializeAsync 登录或建点 504（1m–2m） |
| `TemplateCommandDualEntryTests.LayoutPublishIsTransactionalAndAuditedOnBothEntries` | 产品代码缺陷（疑似） | McpConfigurationTests.Site 初始化 POST /api/auth/login 500（traceId 32b989b8d7b3461f50668094be4920b9），3 条 [1 ms] 级联 |
| `TemplateCommandDualEntryTests.ReportTemplateSaveWritesAuditThroughBothEntries` | 产品代码缺陷（疑似） | McpConfigurationTests.Site 初始化 POST /api/auth/login 500（traceId 32b989b8d7b3461f50668094be4920b9），3 条 [1 ms] 级联 |
| `TemplateCommandDualEntryTests.ObjectTemplateSaveAndPublishWriteAuditThroughBothEntries` | 产品代码缺陷（疑似） | McpConfigurationTests.Site 初始化 POST /api/auth/login 500（traceId 32b989b8d7b3461f50668094be4920b9），3 条 [1 ms] 级联 |
| `RealtimeFreshnessTests.ReturnsThresholdFromTagScanRateOverride` | 外部依赖超时 | 夹具 Site.InitializeAsync 504，2 条 [1 ms] 级联 |
| `RealtimeFreshnessTests.DoesNotReturnTagsOutsideTheCallersArea` | 外部依赖超时 | 夹具 Site.InitializeAsync 504，2 条 [1 ms] 级联 |
| `Iec61850SclEndpointTests.ParseDeclaresTheBodyLimitAndReturnsTheTruncationCount` | 外部依赖超时 | 夹具 Site.InitializeAsync 504（line 314），[1 ms] 级联 |
| `StandbyGateTests.StandbyRefusesControlChecksAndWrites` | 外部依赖超时 | ControlSite.InitializeAsync 夹具 504，[1 ms] 级联 |
| `ScreenVersionHistoryTests.HistoryAndRollbackRequireGlobalConfigurationButRuntimeRemainsReadable(user: "cfgA")` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.HistoryAndRollbackRequireGlobalConfigurationButRuntimeRemainsReadable(user: "opA")` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.RollbackAppendsFrozenPublicationAndPreservesTheNewerDraftAndAllEarlierJson` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.RollbackRevalidatesHistoricalReferencesAndAssetsWithoutLeavingSuccessfulRecords(failure: "out-of-range-command")` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.RollbackRevalidatesHistoricalReferencesAndAssetsWithoutLeavingSuccessfulRecords(failure: "malicious-svg")` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.RollbackRevalidatesHistoricalReferencesAndAssetsWithoutLeavingSuccessfulRecords(failure: "deleted-navigation")` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.RollbackRevalidatesHistoricalReferencesAndAssetsWithoutLeavingSuccessfulRecords(failure: "deleted-tag")` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.RollbackRevalidatesHistoricalReferencesAndAssetsWithoutLeavingSuccessfulRecords(failure: "readonly-command")` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.LegacyHistoryIsInspectableButCannotBeRolledBackWithoutRepublishing(kind: "symbol")` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.LegacyHistoryIsInspectableButCannotBeRolledBackWithoutRepublishing(kind: "template")` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.ConcurrentDuplicateRevisionCanSucceedOnlyOnce(operation: "rollback")` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.ConcurrentDuplicateRevisionCanSucceedOnlyOnce(operation: "publish")` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.HistoryUsesDescendingExclusiveRevisionPagingAndClampsTheRequestedLimit` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.ProjectImportAndProjectRollbackAppendLocalHistoryThatSurvivesRestartWithoutCopyingSourceHistory` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.PublicationRetainsOnlyTheNewestVersionsPerScreen` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `ScreenVersionHistoryTests.NotesAreTrimmedAndInvalidOrStaleRequestsCannotChangePublicationOrHistory` | 产品代码缺陷（疑似） | ControlSite.InitializeAsync 登录 500（traceId 70f7224b2da1eb0e4146cf8ba7f99d28），16 条 [1 ms] 级联 |
| `AiFaultDiagnosisTests.PresetCase(caseId: 1, name: "停机-管理员-单线锚定日")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 32, name: "参数-操作员A本区可算/跨区测点403")` | 外部依赖超时 | 46s 后响应 JSON 在第 14753 字节截断 |
| `AiFaultDiagnosisTests.PresetCase(caseId: 17, name: "报警-B区密钥只见B区")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 42, name: "日报-管理员昨日全量")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 11, name: "产量-自定义时段对比")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 8, name: "产量-白班对比夜班+200")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 47, name: "日报-无排班区域数据不足")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 10, name: "产量-自然语言夜班比白班少200")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 9, name: "产量-夜班对比白班少200")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 45, name: "日报-文本格式六段")` | 外部依赖超时 | 47s 后 IsSuccessStatusCode 失败，疑似 504/非 2xx，待补响应状态日志 |
| `AiFaultDiagnosisTests.PresetCase(caseId: 49, name: "自然语言-七类示例问法路由")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 22, name: "设备-管理员最差设备评分10096")` | 测试数据污染 | 种子快照时间固定，CI 慢跑 >60s 后 stale → partial（AiFaultDiagnosis.Device.cs:131,218） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 13, name: "产量-无班次产线数据不足")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 12, name: "产量-区域汇总双产线")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 4, name: "停机-无事件返回0次")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 44, name: "日报-B区密钥范围")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.PresetCase(caseId: 43, name: "日报-A区密钥范围")` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.FixedStructure_IsPresentForAllSevenScenarios` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.Permissions_AreEnforced_ForJwtAndApiKey_AndMcpCallerIdentityRespectsScope` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AiFaultDiagnosisTests.ReadOnlyGuarantees_DiagnoseRoutesAreGetOnly_AndNeverWritePlc` | 外部依赖超时 | 请求 30–92s 后 504 GatewayTimeout；本地全类 53/53 通过（测试历时 5s） |
| `AssetApiTests.AlarmCandidatesMergeByDeviceAndFaultCodeAndConvertOnce` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `AssetApiTests.CompletionReviewShowsDowntimeReasonConsumablesAndRecurrence` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `AssetApiTests.SamePartRequestNoSubmittedConcurrentlyDeductsStockOnlyOnce` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `AssetApiTests.HoldAndUnspecifiedCompletionDoNotRestoreAsset` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `AssetApiTests.CreatingRetiredAssetRequiresReasonAndWritesAudit` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `AssetApiTests.TwoWorkOrdersCompetingForLastStockOnlyOneSucceeds` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `AssetApiTests.OverdueFilterRunsBeforePagingAndSortsByAge` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `AssetApiTests.AssetDetailAndMaintenancePlanReuseWork` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `AssetApiTests.WorkOrderHoldAndAssetRetirementRequireReason` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `AssetApiTests.WorkOrderLifecycleIssuesPartsAndSyncsAssetStatus` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `AssetApiTests.AssetAndWorkOrderPermissionsFollowArea` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `AssetApiTests.SparePartPutRequiresReasonAndWritesAdjustmentWhenStockChanges` | 外部依赖超时 | 共享 Site 夹具在 POST /api/devices 处 504，夹具异常级联 [1 ms] |
| `QualityInsightTests.InspectionContextLinksProcessUnitRecipeAlarmsAndTrend` | 外部依赖超时 | 共享 Site 夹具在 POST /api/users 处 504，夹具异常级联 [1 ms] |
| `QualityInsightTests.OpenDispositionSummaryAndDrillKeepScopeConsistent` | 外部依赖超时 | 共享 Site 夹具在 POST /api/users 处 504，夹具异常级联 [1 ms] |
| `QualityInsightTests.PassedRequiresRequiredStandardItemsAndMarksOptionalUnmeasured` | 外部依赖超时 | 共享 Site 夹具在 POST /api/users 处 504，夹具异常级联 [1 ms] |
| `QualityInsightTests.SummarySeparatesFirstPassFromFinalAndAddsProcessUnitDimension` | 外部依赖超时 | 共享 Site 夹具在 POST /api/users 处 504，夹具异常级联 [1 ms] |
| `QualityInsightTests.SummaryKeepsEmptyDaysAndExposesFactoryDayBounds` | 外部依赖超时 | 共享 Site 夹具在 POST /api/users 处 504，夹具异常级联 [1 ms] |
| `ProjectSyncTests.LockRuleChange_InvalidatesOldPreviewPlanAndPendingPackage_RequiresRepreview` | 外部依赖超时 | 自建 Site 初始化 POST /api/tags 或 POST /api/auth/login 504（1m08s–4m34s） |
| `ProjectSyncTests.SyncFlow_PackageGenerationDoesNotAdvance_ApplyReceiptIsIdempotent_AndFailedApplyKeepsOriginalBaseline` | 外部依赖超时 | 自建 Site 初始化 POST /api/tags 或 POST /api/auth/login 504（1m08s–4m34s） |
| `ProjectSyncTests.SyncPreview_CreatesBaselineFromTemplateAndRejectsDisabledSitePublish` | 产品代码缺陷（疑似） | 自建 Site 初始化 POST /api/auth/login 500（traceId b3d73b21d180b1d0ec87f7f32dcc97ff），需堆栈 |
