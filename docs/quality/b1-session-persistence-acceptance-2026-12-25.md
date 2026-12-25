# B1 阶段实施与验收记录（2026-12-25）

> 对应 `docs/quality/landing-plan-2026-12-25.md` 第 2 阶段（P0-4 登录会话持久化与跨节点撤销）。
> 历史验收时点基线：`main@631332e` + B0 改动。本记录只写已实际执行并取得三层证据（代码审查 + 独立 probe 回放 + 回归）的结果。

## 1. 任务与结果总览

| 任务 | 状态 | 结果 |
|---|---|---|
| B1-T1 抽象接口 | 完成 | `IRefreshTokenStore` / `IRevokedSessionStore` / `ISessionEventBus`；内存实现保留为单测替身 |
| B1-T2 持久化模型与事务 | 完成 | 新增 5 张运行库表 + 迁移 `20261225005529_AddPersistentAuthSessions`；库中只存 SHA-256，轮换单事务原子完成 |
| B1-T3 跨节点撤销与 SignalR 治理 | 完成 | RuntimeDb 撤销事件总线 + 2 秒消费 worker；连接带 `NodeId` 与 `LastHeartbeatTs` 并落库 |
| B1-T4 7 场景验收 | 完成 | `CrossNodeSessionTests` 6 个用例覆盖 7 场景，全部通过 |

## 2. 代码审查证据（file:line）

| 位置 | 审查结论 |
|---|---|
| `src/Scada.Server/Auth/ISessionStores.cs:4-42` | 三个接口：`IRefreshTokenStore`、`IRevokedSessionStore`、`ISessionEventBus` 及撤销事件记录 |
| `src/Scada.Server/Auth/RefreshTokenStore.cs:24,139-165`、`RevokedSessionStore.cs:7,32-40` | 内存实现实现接口异步包装，既有同步 API 与单测行为不变 |
| `src/Scada.Core/Entities/AuthSessionEntities.cs:1-59` | 五实体：`AuthRefreshSession`（TokenHash 主键、RotatedTs/RevokedTs）、`AuthAccessSession`、`AuthRevokedSession`、`AuthRealtimeConnection`、`AuthSessionRevocationEvent` |
| `src/Scada.Data/RuntimeDbContext.cs:73-78,158-206` | 五 DbSet + 内联配置（保持配置发现计数不变）；唯一主键约束防止同一个刷新令牌被两个节点同时轮换 |
| `src/Scada.Data/Migrations/Runtime/20261225005529_AddPersistentAuthSessions.cs` | 真实 EF 迁移，三库模型漂移检查通过；`manifest.json` / `compatibility.json.current` / `migration-baseline.md` 已同步（Runtime 30 条） |
| `src/Scada.Server/Auth/PersistentRefreshTokenStore.cs:32,84-93,171-204` | `BeginTransactionAsync` + 条件 `ExecuteUpdateAsync(RotatedTs IS NULL)`：仅一个节点能完成轮换，失败方按重放吊销整个 Family；旧令牌失效与新令牌创建同事务提交 |
| `src/Scada.Server/Auth/PersistentRevokedSessionStore.cs:9-44` | 撤销 jti 幂等落 RuntimeDb，按过期时间清理，唯一键冲突视为幂等成功 |
| `src/Scada.Server/Auth/RuntimeDbSessionEventBus.cs:9-60` | `NodeId` 取 `Ha:NodeId`（独立部署回退 `standalone-<MachineName>`）；发布 user/session 两类撤销事件并支持按 Id 增量读取 |
| `src/Scada.Server/Auth/SessionRevocationCoordinator.cs:10-33` | 统一撤销入口：本地作废 + 断开本节点连接 + 广播跨节点事件 |
| `src/Scada.Server/Services/SessionRevocationEventWorker.cs:11-63` | 2 秒周期消费撤销事件并断开命中连接；1 小时窗口清理历史事件 |
| `src/Scada.Server/Services/SessionConnectionHeartbeatWorker.cs:10-66`、`Services/SessionRegistry.cs:9-80`、`Hubs/RealtimeHub.cs:57` | 连接登记含节点标识与最后心跳；Hub 提供 `Heartbeat()` 与订阅时 `Touch()`；心跳工作器落 `AuthRealtimeConnections` |
| `src/Scada.Server/Startup/ScadaSecurityServices.cs:78-81,103-106,194-197` | DI 切换持久化实现，`JwtBearer.OnTokenValidated` 改查持久化撤销表；注册两个后台 worker |
| `src/Scada.Server/Endpoints/AuthEndpoints.cs:49-67,88,201,280,373,417`、`Middleware/CsrfProtectionMiddleware.cs:18,52` | 登录/演示会话/刷新/登出/改密与 CSRF 校验全部改走接口与持久化存储 |
| `src/Scada.Data/RuntimeCleanup/RuntimeCleanupCatalog.cs:76-81` | 5 张新表登记为 `Retain`（安全会话/撤销留痕不随配置删除清理），由 `RuntimeCleanupCatalogTests` 守门 |

## 3. 独立 probe 回放（`tests/Scada.Server.Tests/CrossNodeSessionTests.cs`）

| 验收场景 | 用例 | 观测结果 |
|---|---|---|
| 重启 Server 后会话规则有效 | `RestartPreservesValidSessionsAndRevocations` | 三次启停：重启后正常会话可轮换；已登出令牌与刷新 Cookie 仍被拒绝 |
| 两节点刷新只有一个成功轮换 | `TwoNodesRotatingSameRefreshTokenAllowExactlyOneWinner` | 双 `PersistentRefreshTokenStore` 并发轮换同一令牌：仅 1 个 `Issue` 非空，竞争失败方返回 `jti-original` 吊销列表，胜出方新令牌立即失效 |
| A 节点登出 → B 节点旧会话失效 | `RevocationOnNodeAInvalidatesNodeBSessionAndAbortsSignalRWithinFiveSeconds` | B 节点 `IsRevokedAsync` 立即为真；2 秒消费周期内 B 节点连接 `Abort()` 被调用，总耗时 < 5 秒；事件表记录发起节点 `node-A` |
| 改密 → 用户全部会话失效 | `PasswordChangeRevokesAllUserSessionsAcrossNodes` | 旧 Access Token 401、旧刷新 Cookie 401；旧刷新摘要带 `RevokedTs`，仅改密后新会话 1 条活动行 |
| 重放旧令牌 → 整族吊销 | `ReplayingOldTokenRevokesEntireFamilyAndNeverStoresPlaintextRefreshToken` | 旧令牌重放后最新令牌不能续期 |
| 数据库无明文 refresh token | 同上 | `AuthRefreshSessions` 不含明文刷新令牌，`TokenHash = SHA256(token)` 命中 1 行 |
| SignalR 连接节点标识与心跳 | `SignalRConnectionHeartbeatPersistsNodeIdentityAndHeartbeat` | `AuthRealtimeConnections` 落库 `NodeId=node-B`、`SessionId`、`LastHeartbeatTs>0` |

## 4. 回归证据

| 命令 | 结果 |
|---|---|
| `dotnet build Scada.sln -c Release` | 0 错误 |
| `dotnet ef migrations has-pending-model-changes`（三个上下文） | 均无待迁移模型变更 |
| `dotnet test tests/Scada.Server.Tests --filter "CrossNodeSessionTests\|BrowserSessionSecurityTests\|SessionSecurityTests\|RuntimeSessionTrustTests\|SecurityConfigurationTests"` | **32/32 通过**（含新增 6 个） |
| `dotnet test tests/Scada.Server.Tests --filter "RealtimeHubSubscriptionTests\|CalculatedValueBroadcastTests\|DemoSessionTests\|AuthorizationTests\|KioskMonitorSessionStoreTests"` | **37/37 通过** |
| `dotnet test tests/Scada.Data.Tests`（全量） | **51/51 通过** |
| `manifest.py --check`、`check_compatibility.py`、`check-architecture.mjs`、`check-test-projects.mjs`、`check-workflows.py` | 全部通过 |

> TRX 原始结果：`%TEMP%/scada-b1/tests/session.trx`、`%TEMP%/scada-b1/related/related.trx`、`%TEMP%/scada-b1/data/data.trx`。
> 修复过程记录：首轮两处失败均为验收断言写错（竞争重放返回 `RefreshRotation(Issue=null, ...)` 对象；改密端点按既有设计会立即签发新会话），并非实现缺陷；同时通过回归发现新运行库实体需登记 `RuntimeCleanupCatalog`，已补齐并复跑全绿。

## 5. 边界与后续

- 跨节点撤销事件总线首版基于 RuntimeDb 2 秒轮询，满足 ≤5 秒断开目标连接的验收门槛；若后续节点规模扩大，可在不改变 `ISessionEventBus` 接口的前提下替换为 Redis/消息总线。
- Server 全量 1356 用例仍未在本轮完整串行跑完（耗时 >30 分钟），CI `backend-server` 作业会在主分支执行完整套件；本轮不宣称 Server 全量测试全绿。
