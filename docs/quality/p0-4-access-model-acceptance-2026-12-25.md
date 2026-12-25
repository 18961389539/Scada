# P0-4 AccessModelProvider 版本化改造实施与验收记录（2026-12-25）

> 目标：消除 3 秒 TTL 导致的重复全量读取与多节点旧模型窗口，补齐版本/耗时/命中率/失效原因可观测性，并把权限过滤下推到数据库。
> 状态：阶段 1～4 机制与定向用例已落地；生产多节点真机（Redis / 网关广播）按接口接入即可，当前默认采用数据库版本轮询 + 通知表 + SignalR 管理消息。

## 1. 代码证据

| 阶段 | 实现 | 位置 |
|---|---|---|
| 1 可观测性 | `AccessModelCacheDiagnostics` 暴露 `Version / ChangedAt / BuildDurationMs / MaxBuildDurationMs / ItemCount / HitRate / Hits / Misses / Rebuilds / Invalidations / VersionChecks / VersionCheckFailures / FailClosedCount / LastInvalidationReason / Degraded / CacheKey`；失效、重建与 fail-closed 结构化日志；`/metrics` 新增 `scada_access_model_*` 指标 | `src/Scada.Data/AuthorizationVersion.cs`、`src/Scada.Data/AccessModelProvider.cs`、`src/Scada.Server/Reports/MetricsReport.cs` |
| 2 版本表 | `AuthorizationModelVersion`（Id/Version/ChangedAt/ChangedBy/ChangeType，单行 Id=1）+ 21 个 SQLite `AuthVersion_*` 触发器覆盖 `User / AccessRole / UserRoleAssignment / Area / Device / Tag / TagDependency` 的 INSERT/UPDATE/DELETE；失败写入随事务回滚，版本不递增；授权端点用 `AuthorizationModelVersionStore.MarkChangeAsync` 补记操作人 | `src/Scada.Core/Entities/AuthorizationModelVersion.cs`、`src/Scada.Data/ConfigDbContext.cs`、`src/Scada.Data/Migrations/Config/20261225154806_AddAuthorizationModelVersion.cs`、`src/Scada.Server/Endpoints/{Access,User}Endpoints.cs` |
| 3 版本化缓存与跨节点失效 | 缓存键 `AccessModel:{siteId}:{version}`；200ms 版本监听 `AuthorizationModelVersionWatcher` + `ConfigDbAuthorizationVersionSource`；通知表 `AuthorizationModelChangeEvent`（`Version` 唯一，每版本至多一条）；`IAuthorizationChangePublisher` 抽象及 `DatabaseAuthorizationChangePublisher`、`SignalRAuthorizationChangePublisher`（管理消息 `accessModelChanged`），Redis Pub/Sub / 网关广播可按同一接口接入；构建前后双版本校验防并发写入污染缓存 | `src/Scada.Data/AccessModelProvider.cs`、`src/Scada.Data/AuthorizationModelVersionWatcher.cs`、`src/Scada.Data/AuthorizationVersion.cs`、`src/Scada.Data/DataServiceCollectionExtensions.cs`、`src/Scada.Server/Auth/SignalRAuthorizationChangePublisher.cs`、`src/Scada.Server/Startup/ScadaServerServices.cs` |
| 4 权限过滤下推 | `AccessQueryFilters.WhereAreaAllowed` / `WhereDeviceAreaAllowed` 生成 `WHERE AreaId IN (...)` 与 `EXISTS` 子查询；已用于设备列表/采集路径/总线影响范围、通道设备明细、资产列表；`TagVisibility` 下推测点导出 | `src/Scada.Core/Security/AccessQueryFilters.cs`、`src/Scada.Server/Devices/Queries/DeviceQueries.cs`、`src/Scada.Server/Endpoints/ChannelEndpoints.cs`、`src/Scada.Server/Assets/Queries/AssetQueries.cs`、`src/Scada.Server/Infrastructure/Authorization/TagVisibility.cs` |
| Fail-closed | 版本读取失败（或版本表缺行）时清空并拒绝授权，返回无任何授权的空模型，不沿用旧模型；恢复后按已确认版本重建，绝不放大权限；触发器与业务写入同事务，权限变更失败不会推进版本 | `src/Scada.Data/AccessModelProvider.cs:TryReadVersionAsync/FailClosed`、`src/Scada.Data/Migrations/Config/20261225154806_AddAuthorizationModelVersion.cs` |
| 构建性能 | `AccessModel.Build` 消除每测点一个 `HashSet` 的分配，复用 `visiting` 与依赖字典，单测点仅一次字典查找 | `src/Scada.Core/Security/Access.cs:Build` |

## 2. 验收用例与回放

`tests/Scada.Data.Tests/AccessModelVersionTests.cs`（7/7 通过）：

| 验收项 | 用例 | 结果 |
|---|---|---|
| 权限/设备/标签/区域变更递增版本、回滚与失败写入不推进版本 | `AuthorizationWritesBumpVersionAtomicallyAndFailedWritesDoNot` | 通过 |
| 权限变更在所有节点生效 < 1s、多实例不使用旧权限模型 | `TwoNodesSeePermissionRevocationWithinOneSecondAndKeepHighHitRate`（双 Provider + 双 Watcher 共享 SQLite 库，授权/撤权各测一次） | 通过（200ms 监听周期内收敛） |
| 缓存命中率 > 95% | `TwoNodes...`（100 次连续读）+ `StableVersionKeepsHitRateAbove95PercentWithoutRepeatedLoads`（500 次读仅 1 次构建） | 通过（稳定期 100%，且无 3 秒 TTL 重复全量读库） |
| 10000 设备 + 100000 标签模型构建时间可接受 | `BuildsAccessModelFor10000DevicesAnd100000TagsWithinAcceptableTime` | 通过，`BuildAsync = 336ms`（含 10 万测点读取与依赖解析） |
| 失效/重建有日志和指标 | 日志字段 `Site/Reason/Generation/CacheKey/DurationMs/Devices/Tags/Users`；`/metrics` 指标见代码证据 | 通过 |
| 权限变更失败不放大权限；版本不可验证 fail-closed | `AuthorizationWritesBumpVersionAtomicallyAndFailedWritesDoNot`、`VersionSourceFailureFailsClosedAndNeverExpandsPermissionsOnRecovery` | 通过 |
| 数据库通知表幂等、权限过滤 SQL 下推 | `VersionedPublisherIsIdempotentPerVersion`、`AccessQueryFiltersPushAreaRestrictionsIntoSql` | 通过 |

回放：`dotnet test tests/Scada.Data.Tests/Scada.Data.Tests.csproj -c Release --nologo --filter "FullyQualifiedName~AccessModelVersionTests"`。

## 3. 门禁与说明

- `py -3 tools/migration-baseline/manifest.py --check`：通过（Config 34 / Runtime 32 / History 1，与 `docs/quality/migration-baseline.md` 及 `compatibility.json.current` 一致）。
- `dotnet ef migrations has-pending-model-changes --context ConfigDbContext`：通过。
- 3 秒兜底 TTL 仅保留在自定义 loader 构造（无版本源的单测替身）；生产依赖 DI 注入的版本源，不再按 TTL 重建。
- Redis Pub/Sub 与网关广播当前未接真实中间件，通过 `IAuthorizationChangePublisher` 预留接入点；默认数据库版本轮询 + 通知表 + SignalR 管理消息已满足无额外中间件的跨节点收敛。
