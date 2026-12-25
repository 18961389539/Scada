# P0-3 全面治理无分页查询

## 统一标准

- 请求契约：`PageRequest(int PageSize = 50, string? Cursor = null, string? Keyword = null)`。
- 响应契约：`PageResult<T>(IReadOnlyList<T> Items, string? NextCursor, bool HasMore)`。
- 角色页大小上限：普通用户 `100`，拥有全部区域全部权限的管理员 `500`；请求值超限静默收敛并回写响应头。
- 所有列表读取必须走 `PagedQuery.ReadAsync` / `ExecuteAsync`，SQL 侧强制 `.Take(size + 1)`，最多多读一条判断 `HasMore`。
- 时间序列统一 `(Ts, Id)` 稳定键集游标（`CursorCodec` / `PagedQuery.AfterDescending`），游标为 Base64Url 不透明串。
- 统一响应头：
  - `X-Scada-Page-Size`：本次生效页大小；
  - `X-Scada-Has-More`：`1` / `0`；
  - `X-Scada-Query-Time-Ms`：查询耗时（毫秒，保留原先的 `X-Scada-More` / `X-Scada-Next` 兼容头）。

## 基础设施

| 目录 | 职责 |
| --- | --- |
| `src/Scada.Server/Infrastructure/Paging/` | `PageRequest` / `PageResult` / `PageLimits` / `CursorCodec` / `PagedQuery` / `PageGovernance` |
| `src/Scada.Server/Infrastructure/Query/` | `QueryGovernanceMiddleware`（响应头、响应体大小与耗时监控）、`QueryGovernanceMonitor`（OTel + `/metrics`）、`ExportJobService`（后台导出）、`ExportEndpoints` |
| `src/Scada.Server/Infrastructure/Authorization/` | `AreaVisibility` / `TagVisibility`：把区域与测点权限下推为 SQL `WHERE` 谓词 |

响应体监控阈值可通过 `Scada:QueryGovernance:ResponseSizeLimitBytes`（默认 2 MiB）与
`Scada:QueryGovernance:SlowQueryThresholdMs`（默认 2000 ms）配置；超限写 Serilog 告警并上报
`scada.query.oversized_responses_total`、`scada.query.max_response_bytes` 等 Prometheus / OTel 指标。

## 导出治理

- `ExportJobService.DispatchAsync`：小导出沿用同步文件响应（保持既有契约），超过
  `Scada:QueryGovernance:SyncExportMaxRows`（默认 5000）或显式 `?background=true` 时返回 `202 Accepted`
  与 `/api/exports/{jobId}` 状态地址，任务在后台循环按 `ExportChunkSize` 分片执行，使用 `QueryBudgetLane.Export`
  独立并发预算，不与实时/普通查询争抢槽位。
- 后台导出结果保存在诊断目录 `exports/` 下，有效期 `ExportRetentionMinutes`（默认 30 分钟），
  仅任务创建者（或全局系统权限用户）可查询、下载或删除。
- 硬上限 `MaxExportRows`（默认 100000）：10 万条导出走后台分片，不会一次性把全表拉进内存。

## 静态门禁

`tests/Scada.Server.Tests/QueryGovernanceTests.NoNewUnboundedToListAsyncBeyondGovernanceBaseline`
扫描 `src/Scada.Server` 中的 `.ToListAsync(`，对比 `tools/query-governance/unbounded-baseline.txt` 基线，
任何新增的无 `.Take(...)` 读取都会让 CI 变红；基线随存量查询逐批迁移持续清零。
