# API 变更日志与兼容策略

本文是内部 REST API（`/api/*`）及对外集成 API（`/api/v1/*`）的变更日志与正式兼容周期说明。公开的机读兼容元数据由 `GET /api/system/api-compatibility` 返回（匿名只读），字段包含当前版本、版本生命周期、错误码目录版本、分页/幂等/ETag 约定与弃用策略。

## 兼容策略

1. **稳定版本内只做向后兼容变更**：可以为请求增加可选字段、为响应增加可选字段、增加新的端点或新的错误码；不得删除/重命名既有字段、改变字段语义或把 `2xx` 改成 `4xx`。破坏性变更必须提升 `X-Scada-Api-Version` 大版本。
2. **明确版本生命周期**：当前版本 `1` 处于 `active`，最低支持承诺至 **2027-12-31**。版本登记在 `ApiLifecycle.Versions`（`IntroducedOn`、`MinimumSupportUntil`、`DeprecatedOn`、`SunsetOn`、`Successor`）。
3. **正式弃用周期**：任何版本或端点弃用至少提前 **180 天**公告；弃用期间响应带 RFC 兼容的 `Deprecation`、`Sunset`、`Link: <successor>; rel="successor-version"` 响应头；`Sunset` 日期到期后请求返回 `410` 与稳定错误码 `api_version_sunset`，不会静默改变行为。
4. **稳定错误码**：所有错误使用 `application/problem+json`，机器分支只依赖 `code/category/retryable/details`，不依赖可翻译文案。错误码目录版本为 `1`，目录见 [api-errors.md](api-errors.md)；新增码追加、旧码不改名，`/api/system/api-compatibility` 暴露目录规模与版本。
5. **统一分页/游标**：新分页端点统一使用 `cursor` + `limit`（兼容 `pageSize`）与响应信封 `{ items, nextCursor, hasMore }`；响应头统一 `X-Scada-Page-Size`、`X-Scada-Has-More`、`X-Scada-Query-Time-Ms`、`X-Scada-More`、`X-Scada-Next`。历史端点返回数组 + 上述响应头的旧形态在 v1 保留兼容。
6. **统一幂等键**：所有配置/现场写端点接受 `Idempotency-Key`（最长 128 字符，兼容别名 `CommandId`/`RequestId`/`X-Scada-Command-Id`）；同键同请求重放首次 2xx 结果并带 `Idempotency-Replayed: true`，不同请求返回 `409 idempotency_key_conflict`，进行中返回 `409 idempotency_in_progress`，无效键返回 `400 invalid_idempotency_key`。
7. **统一 ETag 与配置版本并发**：带 `revision`/`version` 的单资源成功响应自动带强 ETag `"rev-<revision>"`；`GET/HEAD` 支持 `If-None-Match` 返回 `304`；配置写请求支持 `If-Match: "rev-<revision>"`，统一转换为现有 `revision` 字段并发校验：版本落后返回 `409 config_revision_conflict`，弱 ETag/格式非法/与正文 revision 不一致返回 `400 invalid_precondition`。旧的正文 `revision` 字段继续兼容。
8. **契约门禁**：`web/scripts/check-api-contract.mjs` 在 OpenAPI 漂移检查之外，校验 `/api/system/api-compatibility` 元数据、弃用 Sunset 完整性与本变更日志的当前版本章节，防止契约更新漏写变更记录。

## Internal API v1

### 当前状态

- 状态：`active`
- 引入日期：2026-12-21
- 最低支持至：2027-12-31
- 当前无已弃用版本；未来若发布 v2，v1 将按上述 180 天公告规则进入 `deprecated` 并登记明确 `SunsetOn`。

### 2026-12-26 — 内部 API 兼容策略收口

- 新增匿名只读兼容性元数据端点：`GET /api/system/api-compatibility`。
- 新增版本生命周期与弃用响应头机制，新增稳定错误码 `api_version_sunset`、`invalid_idempotency_key`、`idempotency_in_progress`、`invalid_precondition`。
- 单资源配置响应新增强 ETag `"rev-<revision>"`，支持 `If-None-Match` 条件读取与 `If-Match` 条件写入；现有 `revision` 正文并发控制继续兼容。
- 统一游标编解码到 `CursorCodec`，在文档与元数据中固化标准分页信封与响应头；旧列表数组形态保留。
- `check-api-contract.mjs` 增加兼容元数据与变更日志一致性门禁。

### 2026-12-21 — v1 初始基线

- 内部 REST 路由保持 `/api/*`，通过 `X-Scada-Api-Version: 1` 声明版本；所有响应回写当前版本头。
- 统一 RFC 9457 `ProblemDetails` 错误体与稳定错误码目录。
- 统一 `TraceId`/`X-Trace-Id` 请求追踪、写操作 `Idempotency-Key` 与配置 `revision` 并发控制。
