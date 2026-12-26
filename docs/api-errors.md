# API 统一错误处理与错误码目录

本文档是 SCADA 服务端 REST/MCP/后台任务错误响应的现场排障依据。所有 `/api` 业务错误统一返回
`application/problem+json`，结构遵循 RFC 9457，并增加稳定错误码、错误大类、可重试标记与追踪号。

## 响应格式

```json
{
  "type": "about:blank",
  "title": "设备当前不满足控制条件",
  "status": 409,
  "detail": "设备当前不满足控制条件",
  "code": "control_interlock_failed",
  "category": "business",
  "message": "设备当前不满足控制条件",
  "traceId": "01J9Z8Y7X6W5V4U3T2S1R0Q9P8",
  "retryable": false,
  "details": {
    "tagId": 12,
    "deviceId": 3,
    "interlock": "permit.condition",
    "requiresReconciliation": false
  }
}
```

### 字段约定

| 字段 | 稳定 | 说明 |
| --- | --- | --- |
| `code` | 是 | 机器可读的稳定错误码，只使用小写字母、数字、下划线和点号。前端逻辑、脚本与自动化必须按 `code` 分支，禁止依赖 `message` 文本。 |
| `category` | 是 | `business`（业务/权限/校验/状态冲突）、`configuration`（配置/协议版本/平台能力）、`communication`（网络、数据库、设备超时、限流）、`data_quality`（数据质量）。 |
| `retryable` | 是 | 该错误是否属于可重试的瞬时故障。为 `false` 时不要自动重试；为 `true` 时仍需遵守 `Retry-After` 与幂等键。控制超时还带 `details.requiresReconciliation=true`，必须现场核对后再决定是否重试。 |
| `traceId` | 是 | 与响应头 `X-Trace-Id`、Serilog 日志属性 `TraceId` 完全一致，用于把此次失败与同一次请求的服务端日志关联起来。 |
| `details` | 是 | 统一为 JSON 对象，承载安全、可操作的结构化上下文（字段名、实体编号、当前版本、超时时间、互锁码等），不包含堆栈、SQL 或内部异常文本。 |
| `message` / `title` / `detail` | 文案 | 面向用户的可读提示，按请求语言返回；文本可能随翻译和润色变化，不能作为程序判断条件。 |
| `issues` | 兼容字段 | 验证失败时保留逐条问题（`code`、`field`、`row`、`message`），前端表单按 `field` 标红、按 `code` 本地化。 |
| 额外顶层字段 | 模块兼容 | 如 `currentVersion`、`currentRevision`、`parameters`、`warnings`、`references` 等旧字段继续保留；新代码优先从 `details` 读取。 |

### 日志关联

- 请求入口（`TraceIdMiddleware`）为每个请求建立 32 位十六进制 W3C TraceId，并回写 `X-Trace-Id`。
- 错误响应体中的 `traceId`、响应头 `X-Trace-Id`、审计 `CorrelationId`（未显式传入时）与 Serilog 的 `TraceId` 使用同一个值。
- 日志模板已包含 `[TraceId]`，可直接用响应里的 `traceId` 在日志文件或日志平台检索同一次请求。

## 处理覆盖范围

统一错误处理覆盖以下失败来源：

- 参数绑定、JSON 解析、校验失败、游标无效、请求过大、不支持的媒体类型；
- 认证失败、权限不足、CSRF 校验失败、许可锁定、许可配额、强制改密；
- 资源不存在、未匹配路由、方法不允许、已归档/已删除资源；
- 状态冲突、配置修订号冲突、版本冲突、数据库并发冲突、幂等键冲突；
- 数据库不可用/超时、请求超时、外部设备超时、网关超时；
- 限流、服务不可用、主备备机只读、未处理异常；
- 控制业务拒绝（互锁、就地控制、挂牌、确认、审批）与控制反馈超时。

历史端点直接返回空 `Results.NotFound()`/`Forbid()`/`Unauthorized()` 时，由状态码兜底中间件补成统一错误体；
直接返回 `Results.NotFound(new { error = ... })` 的旧写法已迁移到 `ApiProblem.NotFound`。

## 设备超时与业务拒绝

控制类接口保留历史上的 `HTTP 200 + success=false` 结构，同时在响应中增加统一错误对象 `error`（字段与
`ApiProblem` 核心字段一致）以及顶层 `category`、`retryable`、`traceId`、`details`。前端和脚本按以下字段区分：

| 场景 | `code` 示例 | `category` | `retryable` | `details` 关键字段 | 现场处理 |
| --- | --- | --- | --- | --- | --- |
| 设备/外部通信超时 | `device_timeout`、`external_device_timeout`、`control.feedback_timeout` | `communication` | `true` | `deviceTimeout: true`、`requiresReconciliation: true`、`outcome: "Unknown"` | 先核对设备实际状态，确认未生效后才可按同一幂等键重试；禁止自动重发。 |
| 控制结果未知 | `control.command.result_unknown`、`control.feedback_unknown` | `communication` | `true`/`false` | `requiresReconciliation: true` | 查命令回执/现场状态，必要时人工核对。 |
| 联锁/许可条件拒绝 | `control_interlock_failed` | `business` | `false` | `interlock`（原始互锁码，如 `permit.condition`）、`deviceId` | 检查互锁条件、许可表达式和现场状态，不满足前不要重试。 |
| 就地/挂牌/审批拒绝 | `control.device_local`、`control.lockout_no_operate`、`control.lockout_maintenance`、`control.confirm_required` | `business` | `false` | `deviceId`、`tagId` | 切回远程、摘牌或完成确认/复核后重新下发。 |
| 参数/状态类拒绝 | `validation_failed`、`state_conflict`、`version_conflict`、`config_revision_conflict` | `business` | `false` | `field`、`currentVersion`、`currentRevision` | 按 `details` 修正参数或刷新后重试。 |

统一的分类规则位于 `Scada.Engine.Control.ControlErrorClassifier`，REST、MCP、脚本与后台任务复用同一分类，
不依赖 HTTP 或中文提示文本。

## 错误码目录

### 参数与协议

| `code` | HTTP | `category` | `retryable` | 含义与 `details` |
| --- | --- | --- | --- | --- |
| `bad_request` | 400 | business | false | 请求参数无效；兼容旧接口的通用参数错误。 |
| `invalid_argument` | 400 | configuration | false | 参数名或值格式非法，`details.field` 可定位字段。 |
| `validation_failed` | 400 | business | false | 字段校验失败；顶层 `issues` 给出逐条 `code/field/message`。 |
| `invalid_cursor` | 400 | business | false | 分页游标无效、被篡改或与筛选条件不匹配。 |
| `invalid_trace_id` | 400 | business | false | 审计回放追踪号为空或过长。 |
| `unsupported_api_version` | 400 | configuration | false | `X-Scada-Api-Version` 不受支持；查看 `X-Scada-Api-Version` 响应头当前版本。 |
| `api_version_sunset` | 410 | configuration | false | API 版本已过 `Sunset` 日期；`details.sunsetOn`/`successor` 指向升级目标。 |
| `invalid_idempotency_key` | 400 | business | false | `Idempotency-Key` 为空或超过 128 个字符。 |
| `invalid_precondition` | 400 | business | false | `If-Match` 不是强 ETag、与请求体 `revision` 冲突或用于不支持的请求形态；`details.header=If-Match`。 |
| `payload_too_large` | 413 | business | false | 请求体超过上限，`details.maxRequestBytes`/`maxBodyBytes`。 |
| `request_too_large` | 413 | business | false | 兼容码，含义同上。 |
| `unsupported_media_type` | 415 | business | false | 请求 `Content-Type` 不受支持。 |

### 认证、权限与许可

| `code` | HTTP | `category` | `retryable` | 含义与 `details` |
| --- | --- | --- | --- | --- |
| `unauthorized` | 401 | business | false | 未登录、凭据缺失或令牌失效。 |
| `invalid_credentials` | 401 | business | false | 登录用户名或密码错误。 |
| `forbidden` | 403 | business | false | 已认证但无权限；`details.permission`/`global` 或 `action/targetType/targetId`。 |
| `csrf_invalid` | 403 | business | false | 浏览器会话写请求 CSRF 校验失败，刷新页面后重试。 |
| `license_blocked` | 403 | business | false | 授权已过期/无效/受限；`details.status`、`capability`、`disposition`（顶层 `licenseStatus`/`capability`/`disposition` 兼容旧客户端）。 |
| `license_quota_exceeded` | 400 | business | false | 设备数或测点数超过授权配额。 |
| `must_change_password` | 428 | business | false | 首装或重置密码后必须先改密；`details.mustChangePassword=true`。 |

### 资源与路由

| `code` | HTTP | `category` | `retryable` | 含义与 `details` |
| --- | --- | --- | --- | --- |
| `not_found` | 404 | business | false | 目标资源不存在或对当前账号不可见。 |
| `route_not_found` | 404 | business | false | 未匹配任何 `/api` 路由；`details.path` 为请求路径。 |
| `method_not_allowed` | 405 | business | false | HTTP 方法不被该路由允许；`details.method`。 |
| `gone` | 410 | business | false | 资源已按保留期删除或不再可用。 |

### 状态、版本与并发冲突

| `code` | HTTP | `category` | `retryable` | 含义与 `details` |
| --- | --- | --- | --- | --- |
| `conflict` | 409 | business | false | 通用状态冲突，操作与当前资源状态不兼容。 |
| `state_conflict` | 409 | business | false | 明确的状态机/业务状态冲突。 |
| `config_revision_conflict` | 409 | business | false | 配置修订号已变化；`issues` 保留旧码 `config.revision.conflict`，`details.field=revision`。 |
| `version_conflict` | 409 | business | false | 记录版本号冲突；`details.currentVersion` 或 `currentRevision`。 |
| `concurrency_conflict` | 409 | business | false | 数据库并发写入冲突（`DbUpdateConcurrencyException`）；刷新后重试。 |
| `database_conflict` | 409 | business | false | 数据库约束/唯一键冲突。 |
| `idempotency_key_conflict` | 409 | business | false | 相同 `Idempotency-Key` 对应了不同请求内容。 |
| `idempotency_in_progress` | 409 | communication | true | 相同 `Idempotency-Key` 的首个请求仍在处理中；按 `Retry-After` 等待后重试，或查询首次结果。 |

### 数据库与基础设施

| `code` | HTTP | `category` | `retryable` | 含义与 `details` |
| --- | --- | --- | --- | --- |
| `database_unavailable` | 503 | communication | true | 数据库暂不可用或写入失败；检查磁盘、锁竞争与数据库健康。 |
| `database_timeout` | 504 | communication | true | 数据库操作超时；检查磁盘负载与连接状态后重试。 |
| `internal_error` | 500 | communication | true | 未处理异常兜底，响应不包含内部异常/堆栈；按 `traceId` 查日志。 |
| `service_unavailable` | 503 | communication | true | 服务暂不可用或正在恢复。 |
| `bad_gateway` | 502 | communication | true | 上游/网关返回不可用结果。 |
| `gateway_timeout` | 504 | communication | true | 网关等待上游超时。 |
| `request_timeout` | 504 | communication | true | 请求处理超过服务端时限。 |
| `rate_limited` | 429 | communication | true | 触发限流；按 `Retry-After` 与 `details.retryAfterSeconds` 退避。 |
| `standby_read_only` | 503 | communication | true | 当前为 HA 备机只读节点；`details.primaryUrl` 指向主机。 |
| `platform_not_supported` | 501 | configuration | false | 当前操作系统不支持该协议/能力（例如 Linux 上 OPC DA）。 |
| `not_implemented` | 501 | configuration | false | 通用未实现能力；优先使用更具体的 `platform_not_supported`。 |
| `unprocessable_entity` | 422 | business | false | 请求格式正确但无法处理。 |

### 设备通信与控制业务拒绝

| `code` | HTTP/结果 | `category` | `retryable` | 含义与 `details` |
| --- | --- | --- | --- | --- |
| `device_timeout` | 504 | communication | true | 设备/外部通信超时，`details.deviceTimeout=true`。 |
| `external_device_timeout` | 504 | communication | true | 外部设备响应超时；与业务拒绝区分的超时码。 |
| `control.feedback_timeout` | 控制结果（历史上 200） | communication | true | 写入及回读成功但独立反馈超时，`outcome=Unknown`、`details.requiresReconciliation=true`、`deviceTimeout=true`。 |
| `control.command.result_unknown` | 控制结果/504 | communication | true | 控制命令结果未知，必须先核对现场/命令回执。 |
| `business_rule_failed` | 422 | business | false | 通用业务规则拒绝。 |
| `control_interlock_failed` | 控制结果/409 | business | false | 许可/互锁条件不满足；`details.interlock` 保留原始互锁码（如 `permit.condition`）。 |
| `control.device_local` | 控制结果/409 | business | false | 设备处于就地控制，中心不能下发。 |
| `control.lockout_no_operate` | 控制结果/409 | business | false | 测点/设备挂禁止操作牌。 |
| `control.lockout_maintenance` | 控制结果/409 | business | false | 设备处于检修挂牌，仅挂牌人可操作。 |
| `control.confirm_required` | 控制结果/409 | business | false | 测点要求先确认再下发。 |
| `control.tag_not_found` | 控制结果/404 | business | false | 控制目标测点不存在。 |
| `control.outputs_disabled` | 503 | business | false | 输出下发被许可或安全策略禁止。 |
| `control.standby` | 控制结果/409 | business | false | 当前节点是备机，不能执行控制。 |

### 查询、历史与导出

| `code` | HTTP | `category` | `retryable` | 含义 |
| --- | --- | --- | --- | --- |
| `query_budget_exhausted` | 503 | communication | true | 查询并发预算耗尽，按 `Retry-After` 退避。 |
| `history_query_busy` | 503 | communication | true | 历史查询繁忙。 |
| `history_query_timeout` | 504 | communication | true | 历史查询超时，应缩小时间范围或测点数。 |
| `history_query_read_limit` | 422 | business | false | 历史查询超过安全读取上限。 |
| `export_row_limit_exceeded` | 422 | business | false | 导出行数超过配额。 |
| `output_limit_exceeded` | 413 | business | false | 响应/导出结果超过输出大小上限。 |

> 业务模块还可定义自己的稳定错误码（例如 `recipe.simulated`、`warnings_require_confirmation`、
> `diagnosis_job_conflict`、`audit_dead_letter_not_found` 等）。它们保持既有拼写不变；未在核心目录登记的码
> 仍按 HTTP 状态码给出默认 `category` 与 `retryable`，并可在对应模块文档或 OpenAPI 契约中查到。

## ETag 与条件请求

内部单资源配置响应（返回值含 `revision` 或 `version`）统一附加**强 ETag** `"rev-<revision>"`。

- `GET/HEAD` 携带 `If-None-Match: "rev-<revision>"` 且版本未变时返回 `304 Not Modified`，保留 ETag 头。
- 配置写请求携带 `If-Match: "rev-<revision>"` 时，服务端将其转换为现有 `ConfigRevision`/实体 `revision` 校验：版本已变化返回 `409 config_revision_conflict`（`issues` 保留 `config.revision.conflict` 兼容旧前端）；弱 ETag（`W/"..."`）、多值、格式非法或与正文 `revision` 不一致返回 `400 invalid_precondition`。
- 省略 `If-Match` 时旧客户端仍可按原方式使用正文 `revision`（或省略 revision 的兼容模式）。
- 统一幂等指纹包含 `If-Match` 值：同一 `Idempotency-Key` 换用不同前置条件不会错误重放旧结果。
- 正式版本周期与弃用策略见 [api-changelog.md](api-changelog.md)；`GET /api/system/api-compatibility` 返回机读契约。

## 排障流程

1. 记录响应体中的 `code`、`traceId`、`details` 与 `X-Trace-Id`。
2. 用 `traceId` 在 Serilog 日志（模板 `[TraceId]`）中检索同一次请求；不要用中文 `message` 做程序判断。
3. 按 `code` 查本目录定位类别与现场动作；`category=communication` 且 `retryable=true` 先检查网络/设备/数据库负载。
4. 控制命令出现 `control.feedback_timeout` / `control.command.result_unknown` / `details.requiresReconciliation=true`
   时，先核对设备实际状态与命令回执，禁止直接重复下发。
5. `category=business` 且 `retryable=false` 时按 `details` 修正参数、权限或状态，不要盲目重试。
6. 未匹配路由返回 `route_not_found`，检查 API 版本头与路径；配置修订号冲突返回 `config_revision_conflict`，刷新后合并再保存。
