# 外部 REST API v1 与 MCP 安全回归基线（P1-15）

本文档描述 `/api/v1` 外部集成契约、治理能力，以及 MCP / 外部 REST 的安全回归测试矩阵。自动化用例位于：

- `tests/Scada.Server.Tests/ExternalRestSecurityRegressionTests.cs`
- `tests/Scada.Server.Tests/McpSecurityRegressionTests.cs`
- `tests/Scada.Server.Tests/McpAuthorizationTests.cs`
- `tests/Scada.Server.Tests/McpResilienceTests.cs`
- `tests/Scada.Server.Tests/GatewayMtlsTests.cs`

## 1. 认证、版本与通用响应头

| 项目 | 规则 |
|---|---|
| 路由版本 | `/api/v1/*`；未知版本路径不注册，返回 404 |
| 认证 | `X-Api-Key: scada_...` 或 `Authorization: Bearer scada_...`；`External:Rest:AllowJwt=true` 时也接受登录 JWT |
| 作用域 | API Key `Scopes`（`ReadTags` / `ReadHistory` / `ReadAlarms` / `Write`），缺权限返回 `403 forbidden` |
| 区域 | API Key `AreaIds` 限定到区域集合；外部 REST 的列表、实时、历史、报警、命令、导出和 Webhook 都按区域裁剪 |
| 版本头 | 所有 `/api/v1` 响应带 `X-Api-Version: v1` 与 `X-Scada-Api-Version: 1` |
| 请求追踪 | 全局 `TraceIdMiddleware` 生成/透传 32 位十六进制 W3C TraceId（优先当前 Activity，其次合法 `traceparent`、32 位十六进制 `X-Trace-Id`，否则随机生成）；响应带 `X-Trace-Id` 与 `X-Correlation-Id`，`ProblemDetails.traceId`、日志与审计 `CorrelationId` 同值 |
| 错误体 | `application/problem+json`，含 `status/code/category/message/title/detail/traceId/retryable/details`（错误码目录见 `docs/api-errors.md`） |
| 限速头 | 成功和 429 都带 `X-RateLimit-Limit/Remaining/Reset` 与 `RateLimit-Limit/Remaining/Reset`；429 另带 `Retry-After` |
| 请求大小 | `External:Rest:MaxRequestBytes`（默认 64 KiB），内容长度已声明与 chunked 请求均在同一上限内校验，超限 `413 payload_too_large` |
| 响应大小 | `External:Rest:MaxResponseBytes`（默认 1 MiB），JSON 结果超限 `413 output_limit_exceeded`；CSV 导出单独按同一上限检查 |
| 关闭开关 | `External:Rest:Enabled=false` 时 `/api/v1/*`、`/openapi/external-v1.json` 都不注册，返回 404 |

`GET /api/v1/meta` 返回当前版本、OpenAPI/SDK 位置、限速与大小限制、弃用策略和已支持能力清单。

## 2. 端点

| 方法与路径 | 作用域 | 说明 |
|---|---|---|
| `GET /api/v1/meta` | 已认证 | 版本、能力、限制、弃用策略 |
| `GET /api/v1/health` | 已认证 | 节点健康与主备角色 |
| `GET /api/v1/tags` | `ReadTags` | 兼容列表（区域/作用域过滤） |
| `GET /api/v1/tags/page` | `ReadTags` | 游标分页（见 §3） |
| `GET /api/v1/tags/{id}` | `ReadTags` | 单测点；无权区域返回 404 |
| `GET /api/v1/realtime`、`POST /api/v1/realtime/batch` | `ReadTags` | 当前值，过期值质量降为 `Bad` 且 `stale=true` |
| `GET /api/v1/history` | `ReadHistory` | 历史查询；跨区域返回 403 |
| `GET /api/v1/alarms` | `ReadAlarms` | 兼容列表（最多 2000） |
| `GET /api/v1/alarms/page` | `ReadAlarms` | 游标分页（见 §3） |
| `POST /api/v1/commands` | `Write` | 走现场控制闭环；需 `requestId`（或 `commandId`/`Idempotency-Key`） |
| `POST /api/v1/exports` | `ReadHistory` | 提交异步历史导出，返回 `202` |
| `GET /api/v1/exports/{id}` | `ReadHistory` | 查询导出进度；仅创建者密钥/用户可见 |
| `GET /api/v1/exports/{id}/result?format=json\|csv` | `ReadHistory` | 获取结果；未完成返回 `202 + Retry-After` |
| `POST /api/v1/exports/{id}/cancel` | `ReadHistory` | 取消导出 |
| `POST /api/v1/webhooks` | `Write` | 创建报警 Webhook 订阅，返回一次性签名密钥 |
| `GET /api/v1/webhooks`、`GET /api/v1/webhooks/{id}` | `Write` | 仅列出/读取当前调用方自己的订阅，不回显密钥 |
| `DELETE /api/v1/webhooks/{id}` | `Write` | 删除当前调用方的订阅 |
| `POST /api/v1/webhooks/{id}/test` | `Write` | 测试投递 |

### 2.1 游标分页

- `GET /api/v1/tags/page?limit=50&cursor=...&keyword=&deviceId=&dataType=&unit=&writable=`
- `GET /api/v1/alarms/page?limit=50&cursor=...&activeOnly=false&from=&to=`
- 返回 `{ items, nextCursor, hasMore }`，同时带 `X-Scada-More: true|false`，有下一页时带 `X-Scada-Next`。
- 游标为不透明 keyset 游标（测点按 `Id` 升序；报警按 `StartTs desc, Id desc`），绑定调用方与筛选条件指纹；非法、篡改或换了筛选条件复用返回 `400 invalid_cursor`。
- `limit` 范围 1～200。游标模式下不会跨区域泄漏数据。

### 2.2 幂等键

- 所有标记为配置/现场控制的写端点支持 `Idempotency-Key` 请求头（最长 128 字符），统一由 `UnifiedIdempotencyMiddleware` 处理。
- 相同作用域 + 相同键 + 相同请求体：重放首次 2xx 响应并带 `Idempotency-Replayed: true`；相同键但不同请求体返回 `409 idempotency_key_conflict`。
- 业务失败（非 2xx 或 `success=false` / `isError=true`）不缓存，可由同一键重试。
- `/api/v1/commands` 还支持 body 内 `requestId` / `commandId` 作为统一业务命令号。
- 异步导出每次提交产生唯一 `HJ-*` 任务号；提交幂等由调用方业务键控制。

### 2.3 异步导出

`POST /api/v1/exports` 请求体：

```json
{
  "tagIds": [1, 2],
  "from": 1760000000000,
  "to": 1760003600000,
  "resolution": "FiveMinute",
  "maxPoints": 5000
}
```

- 复用 `HistoryJobService`：持久化到配置目录下 `history-jobs/`、单用户/全站排队上限、成本控制配额、并发与结果大小上限、重启恢复。
- 返回 `202`，`Location: /api/v1/exports/{id}`、`Retry-After: 2`，任务按 API Key/用户隔离，其他密钥读取返回 404。
- 结果支持 `format=json`（默认，结构化 `HistoryRangeResponse`）或 `format=csv`（表头 `tagId,ts,value,quality,text,simulated`）。

### 2.4 Webhook

- Webhook 复用既有 `NotificationChannel`（`Type=Webhook`）与 `NotificationRoute`，从而继承：
  - Data Protection 加密保存签名密钥，接口只在创建响应返回一次；
  - `NotificationOutboundPolicy` 出站校验（拒绝链路本地 `169.254/16`/`fe80::/10`、URL 内嵌账号口令）；
  - 持久化 `NotificationOutbox` 的重试、退避、租约与 `Idempotency-Key` 投递头。
- 创建时请求头为 `X-Scada-Webhook-Secret`，`SupportsIdempotency=true`；区域受限密钥必须指定自己有权访问的 `areaId`。
- 订阅内部名称带调用方前缀，列表/读取/删除/测试都按调用方过滤，跨调用方访问返回 404。

## 3. 客户端密钥轮换

管理端接口（`global-system` 权限）：

```http
POST /api/external/keys/{id}/rotate
{ "gracePeriodMinutes": 60 }
```

- 返回 `{ key, secret, previousSecretValidUntilTs }`；`secret` 只返回一次，不落库明文。
- 新密钥立即生效；轮换前正在使用的旧密钥在宽限期内（默认 `External:Rest:SecretRotationGraceMinutes=60`，可传 0 立即失效）继续通过认证。
- 宽限期后旧密钥自动失效，REST 返回 401、MCP 返回 403；吊销/停用密钥会同时清除新旧密钥缓存。
- 仅保留最近一把旧密钥；再次轮换会覆盖未到期的上一把旧密钥。
- 密钥对象新增 `keyVersion` 与 `previousKeyExpiresTs` 供管理端展示轮换状态。

## 4. OpenAPI、SDK 与弃用策略

- 外部专用 OpenAPI：匿名 `GET /openapi/external-v1.json`。只包含 `/api/v1/*` 路径，声明 `ApiKey` 与 `Bearer` 两种安全方案，描述中写明限速头、追踪号、游标、幂等键与弃用策略。
- 内部全量契约仍为 `/openapi/v1.json`；AI 契约仍为 `/openapi/ai.json`。
- JavaScript/ESM SDK：`sdk/external-rest/scada-client.mjs`（类型声明 `scada-client.d.ts`），零运行时依赖，支持 API Key/Bearer、追踪号、`Idempotency-Key`、429 `Retry-After` 自动重试、限速头读取、游标自动翻页、Webhook 与异步导出。自测：`node --test sdk/external-rest/scada-client.test.mjs`。
- 弃用策略：
  - 端点通过 `ExternalDeprecationMetadata` / `.WithExternalDeprecation(...)` 声明 `Since`、`Sunset`、`Successor`；
  - 弃用期间响应带 `Deprecation`、`Sunset`、`Link: <successor>; rel="successor-version"`（可附 `Warning`）；
  - 版本/端点退役至少提前 180 天公告，`/api/v1/meta` 的 `deprecationPolicy` 对外声明该承诺。

## 5. MCP 区域边界收口

API Key 的 `AreaIds` 现在对所有 MCP 入口生效，不再只限于故障诊断工具：

- 只读查询：`search_tags`、`get_device_status`、`get_realtime`、`query_history`、`query_alarms` 均按区域过滤；显式请求其他区域测点/设备返回 `forbidden` 或 `not_found`。
- 分析/治理：`analyze_alarms`、`analyze_history`、`query_aggregates`、`get_collector_diagnostics`、报警汇总/规则/时间线、区域目录、生产目录、OEE、停机、追溯、报表、运维上下文、网关概览均按区域裁剪；站点级 `query_health`/`query_audit_log` 对区域受限密钥 fail-closed。
- 资源：`scada://tags/{id}`、`scada://devices/{id}`、`scada://areas` 同样按区域裁剪。
- 写工具：在预览和确认两个阶段都执行 `McpAccess.AssertWriteAllowedAsync`，覆盖主数据、生产记录、工程发布和现场控制；区域受限密钥不能创建/移动到其他区域，也不能操作全局工程资源（HMI 布局/对象模板）。

## 6. 安全回归测试矩阵

| 范围 | 覆盖用例 |
|---|---|
| 未登录访问 | `McpSecurityRegressionTests.Unauthenticated_InvalidKey_And_ExpiredJwt_AreRejected`；REST 401、外部管理 401、MCP 无效 Key 403 |
| 过期令牌访问 | 同上（过期 JWT 401）；`McpSecurityPreviewExpiryTests` / `McpPreviewExpiryTests`（确认令牌过期） |
| 错误作用域访问 | `McpSecurityRegressionTests.WrongScope_IsForbidden_ForRestAndMcp_AndHiddenFromToolsList`；`McpAuthorizationTests.ProductionRecordOnlyKey_CannotListOrCallPublishAndControlTools` |
| 过期确认令牌 | `McpSecurityPreviewExpiryTests.ExpiredConfirmationToken_IsRejected_AndTargetIsUnchanged` |
| 重复确认令牌 | `McpSecurityRegressionTests.Confirmation_RejectsChangedArguments_ExpiredOrStaleTarget_AndReplaysOnlyOnce`；`McpAuthorizationTests.Confirmation_IsBound_To_Caller_Arguments_And_Repeated_Submission_Changes_Once` |
| 修改后重放确认令牌 | 同上的参数变更 `preview_invalid` 与目标版本变更 `preview_stale`；`McpAuthorizationTests.ObjectVersionChange_InvalidatesOldPreview` |
| 越权访问其他区域 | `McpSecurityRegressionTests.AreaRestrictedKey_IsConfinedAcrossMcpReadsResourcesAndWrites`；`ExternalRestSecurityRegressionTests.CursorPagination_IsStable_AreaScoped_AndRejectsTamperingOrFilterSwitch` / `AsyncExport_QueuesRunsFormatsAndEnforcesOwnershipAndAreas`；`ExternalRestApiTests.ApiKey_ReadTags_Realtime_History_Alarms_And_WriteThroughControl` |
| 超大请求 | `McpSecurityRegressionTests.MaliciousArguments_ReturnStableErrors_AndOversizedMcpBodyIsRejected`；`McpApiTests.Body_Limit_*` / `Chunked_Body_*`；`ExternalRestLimitsSecurityTests.OversizedRequestAndResponse_Return413_WhilePagedRequestSucceeds` |
| 超大响应 | `ExternalRestLimitsSecurityTests.OversizedRequestAndResponse_Return413_WhilePagedRequestSucceeds`；`McpExtendedTests.Result_Size_Limit_Rejects_Oversized_Tools_And_Resources_With_Failed_Audits` |
| 高频请求 | `ExternalRestSecurityRegressionTests.RateLimitHeaders_AreEmitted_AndThirdCallReturns429WithRetryAfter`；`McpRateLimitTests.Anonymous_Rate_Limit_And_Audit_Use_Connection_Address_Not_Forwarded_Headers` |
| 恶意参数 | `McpSecurityRegressionTests.MaliciousArguments_ReturnStableErrors_AndOversizedMcpBodyIsRejected`；`ExternalRestSecurityRegressionTests.MalformedRestInputs_ReturnClientErrors_NotServerErrors` |
| 并发写入 | `McpSecurityRegressionTests.Confirmation_RejectsChangedArguments_ExpiredOrStaleTarget_AndReplaysOnlyOnce`（8 路并发确认）；`ExternalRestSecurityRegressionTests.IdempotencyKey_ReplaysWebhookCreationOnce_AndRejectsDifferentPayload`（5 路并发幂等创建）；`McpResilienceTests.Concurrent_Calls_With_The_Same_Request_Id_Execute_Once` |
| 审计写入失败 | `McpSecurityRegressionTests.AuditStoreFailure_DoesNotChangeMcpOrRestResponse_AndIsCounted`；`McpResilienceTests.Audit_Write_Failure_Is_Counted_And_Never_Thrown` |
| 控制写入失败 | `McpSecurityRegressionTests.ControlWriteFailure_IsStructured_AndAuditedWithoutFieldChange`；`ExternalRestSecurityRegressionTests.ExternalControlWriteFailure_IsStructured_AndDoesNotMarkSuccess`；`UnifiedIdempotencyTests.FailedRequestsAreNotCachedAndSameKeyCanRetryAfterConditionChanges` |
| 网关转发权限 | `GatewayMtlsTests.Proxy_Forwarded_Certificate_Requires_Trusted_Proxy`（未显式开启/非可信代理/坏证书编码全部拒绝，Strict 模式不可回退令牌） |

## 7. 配置项

| 配置键 | 默认 | 说明 |
|---|---|---|
| `External:Rest:Enabled` | `true` | 关闭后不注册 `/api/v1/*` 与外部 OpenAPI |
| `External:Rest:AllowApiKey` | `true` | 是否允许 `X-Api-Key` / `Bearer scada_...` 访问 `/api/v1` |
| `External:Rest:AllowJwt` | `true` | 是否允许登录 JWT 访问 `/api/v1` |
| `External:Rest:DefaultRateLimitPerMinute` | `120` | 新建密钥默认额度与 JWT 外部调用窗口额度 |
| `External:Rest:MaxRequestBytes` | `65536` | 请求体上限（1024～16 MiB） |
| `External:Rest:MaxResponseBytes` | `1048576` | 响应上限（1024～64 MiB） |
| `External:Rest:SecretRotationGraceMinutes` | `60` | 管理员未显式传宽限期时的默认旧密钥宽限（0～1440） |
| `Mcp:AllowedCidrs` | 回环 | MCP 来源网段；`*` 仅用于显式放开 |
| `Mcp:PreviewTtlSeconds` | `300` | MCP 预览/确认令牌有效期（1～3600） |
