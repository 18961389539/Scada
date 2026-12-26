# 内部 API 兼容策略验收（2026-12-26）

## 实现摘要

| 能力 | 实现 |
| --- | --- |
| 正式兼容周期 | 新增 `ApiLifecycle`：内部 API v1 自 2026-12-21 引入，最低支持至 2027-12-31；弃用至少提前 180 天公告，`DeprecatedOn`/`SunsetOn`/`Successor` 为机读生命周期字段；`Sunset` 到期后请求返回 `410 api_version_sunset` |
| 稳定错误码 | `ApiErrorCodes`/`ApiErrorCatalog` 补齐 `api_version_sunset`、`invalid_idempotency_key`、`idempotency_in_progress`、`invalid_precondition`；统一幂等中间件改用常量；新增反射契约测试保证所有错误码常量均在目录中且命名规范 |
| 统一分页与游标 | 固化 `cursor`+`limit`/`pageSize`、响应信封 `{ items, nextCursor, hasMore }` 与 `X-Scada-Page-Size`、`X-Scada-Has-More`、`X-Scada-Query-Time-Ms`、`X-Scada-More`、`X-Scada-Next`；`EndpointHelpers` 的游标编解码统一委托 `CursorCodec`，消除两套实现；旧数组+响应头形态继续兼容 |
| 统一 Idempotency-Key | 已有 `UnifiedIdempotencyMiddleware` 保持 7 天重放/单飞/跨实例占位语义；统一 ID 常量与错误码；幂等指纹加入 `If-Match`，避免同键换前置条件误重放 |
| 统一 ETag/配置版本并发 | 新增 `ApiCompatibilityFilter`：单资源成功响应自动写强 ETag `"rev-<revision>"`，支持 `If-None-Match`→304；新增 `ApiPreconditionMiddleware`：授权后、模型绑定前将 `If-Match` 转为正文 `revision`，复用现有 `ConfigRevision.TryAccept`；弱/畸形/与正文冲突返回 `400 invalid_precondition`，版本落后返回 `409 config_revision_conflict` |
| 兼容元数据接口 | 新增匿名只读 `GET /api/system/api-compatibility`，返回当前/支持版本生命周期、错误码目录版本、分页/幂等/并发/弃用策略与变更日志位置；许可受限时仍可访问 |
| API 变更日志与门禁 | 新增 `docs/api-changelog.md`；`web/scripts/check-api-contract.mjs` 新增兼容元数据检查：当前版本必须 active、弃用版本必须有 sunsetOn、公告期不少于 180 天、变更日志必须包含当前版本章节 |

## 契约明细

- **版本头**：`X-Scada-Api-Version: 1`；未声明按 1 处理；响应回写当前版本并带 `Vary: X-Scada-Api-Version`。
- **ETag**：`"rev-<revision>"`；强比较用于 `If-Match`，弱比较用于 `If-None-Match`。
- **错误体**：`application/problem+json`，字段 `status/title/detail/code/category/message/traceId/retryable/details`；`issues` 与顶层兼容字段保留。
- **分页**：标准信封 `items/nextCursor/hasMore`；非法游标 `400 invalid_cursor`。
- **幂等**：`Idempotency-Key` 最长 128 字符、保留 7 天、重放头 `Idempotency-Replayed` / `Idempotent-Replayed`。
- **弃用**：`Deprecation`、`Sunset`、`Link: <successor>; rel="successor-version"`；最低公告 180 天；到期 `410 api_version_sunset`。

## 自动化验证

- `ApiCompatibilityContractTests` + `ApiContractTests`：**10/10 通过**。覆盖错误码目录完整性与命名规范、版本生命周期/180 天公告/弃用响应头/Sunset 判定、匿名兼容元数据端点与变更日志一致、ETag 与 `If-None-Match`→304、`If-Match` 注入/版本冲突 `409 config_revision_conflict`/畸形与正文冲突 `400 invalid_precondition`、幂等指纹包含 `If-Match`、统一分页信封/响应头与非法游标 `invalid_cursor`。
- 关联回归：`UnifiedIdempotencyTests`、`QueryGovernanceTests`、`EndpointRegistrationTests`、`EndpointArchitectureTests` 共 **34/35 通过**；唯一失败为并行会话工作区中既有 `QueryGovernanceTests.NoNewUnboundedToListAsyncBeyondGovernanceBaseline` 的基线差异（通知通道/模板图等无关新增 `ToListAsync`），与本次兼容策略改动无关。
- 前端契约：`npm run api:types:update` 更新 59 个契约文件，新增 `/api/system/api-compatibility` 及 `ApiCompatibilityMetadata` 等 schema；`npm run api:types:check` 通过：59 个拆分契约文件一致、响应契约覆盖 **510/920**、334 个同名手写 DTO 均已登记、兼容策略与变更日志一致（内部 API v1）。
- 后端 Release 构建：`Scada.Server` **0 错误**（构建锁冲突清理后重跑 0 警告 0 错误）。
- 本地化：本次新增提示已补入 `messages.en-US.json`（共 4129 条）；按仓库同一抽取规则扫描 `ApiCompatibility.cs`、`ApiVersionMiddleware.cs`、`SystemEndpoints.cs`、`ApiErrorCodes.cs` 无缺失。
