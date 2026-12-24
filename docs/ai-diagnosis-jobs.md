# AI 故障诊断后台任务

长耗时诊断查询（跨多天历史、参数相关性、全厂日报等）可能超过 HTTP 读请求超时（默认 30 秒）而返回 504。
本功能把 AI 故障诊断改为后台任务执行：提交请求只落任务记录并立即返回 `jobId`，诊断在后台队列中运行，
调用方通过状态接口轮询并获取结果。原有同步接口 `GET /api/ai/diagnose` 与 `GET /api/ai/diagnose/{kind}`
保持不变，继续兼容旧调用方；本次不通过增加接口超时解决问题。

## 接口

所有接口位于 `/api/diagnosis/jobs`，接受登录 JWT（需要查看权限）或带只读范围的外部 API 密钥。

### 提交任务

`POST /api/diagnosis/jobs`

请求体字段与同步诊断接口的查询参数一一对应（也支持无请求体时用同名查询参数）：

| 字段 | 说明 |
| --- | --- |
| `kind` | 诊断类型：`downtime` / `output` / `alarm` / `device` / `parameter` / `maintenance` / `daily-report`；与 `question` 二选一 |
| `question` | 自然语言故障问题（路由到对应诊断类型），最多 300 字 |
| `lineId` / `areaId` / `line` | 产线/区域筛选 |
| `from` / `to` / `date` / `shift` / `compareShift` / `shiftId` / `compareShiftId` / `compareFrom` / `compareTo` | 时间、班次与对比窗口 |
| `deviceId` / `tagIds` / `top` / `bucketMinutes` | 设备、测点（数组或逗号分隔字符串）、数量与分桶 |
| `format` | 结果偏好：`json`（默认）或 `text` |

- 成功返回 `202 Accepted` + `Location: /api/diagnosis/jobs/{id}`，响应体包含 `jobId`、`status`、`state`、`traceId` 等。
- `Idempotency-Key` 请求头（最长 200 字符）：按调用者隔离，同一键 + 同一请求返回原任务（`Idempotent-Replayed: true`）；
  同一键但请求参数不同返回 `409`（`code=idempotency_key_conflict`，附带原 `jobId`）。
- 缺少 `kind` 与 `question`、非法 JSON 等结构错误立即返回 `400`；未知诊断类型、非法时间等业务错误的任务会在后台进入 `failed` 并保存失败原因。

### 查询任务状态

`GET /api/diagnosis/jobs/{id}`

```
{
  "jobId": "DG-...",
  "id": "DG-...",
  "status": "queued | running | completed | failed | cancelled",
  "state": "queued | running | completed | failed | cancelled",
  "kind": "downtime",
  "question": null,
  "idempotencyKey": null,
  "createdAt": 1766550000000,
  "startedAt": 1766550000100,
  "completedAt": 1766550002500,
  "cancelledAt": null,
  "attempts": 1,
  "failureReason": null,
  "error": null,
  "failureStatus": null,
  "traceId": "fa32f3acf1e1df11d47fd29a53f3f87a",
  "resultAvailable": true,
  "resultUrl": "/api/diagnosis/jobs/DG-.../result"
}
```

- 失败时 `failureReason` 与 `error` 保存失败原因（异常消息或诊断引擎返回的错误），`failureStatus` 保留引擎状态码，
  `traceId` 与日志作用域的 `TraceId` 一致，便于按链路排查。
- 任务归属提交者；有全局系统权限的账号可查看所有任务。

### 取消任务

`POST /api/diagnosis/jobs/{id}/cancel`

- `queued` / `running` 任务会原子地置为 `cancelled` 并触发 `CancellationToken`；响应 `200` 返回取消后的任务视图。
- 已取消任务重复取消幂等返回 `200`；已完成或已失败任务返回 `409`。
- 取消与完成写入互斥：任务被取消后，即使诊断引擎随后返回结果也会被丢弃，不会继续保存结果，`/result` 返回 `409`。

### 获取结果

`GET /api/diagnosis/jobs/{id}/result`

- 任务 `completed`：`200` 返回与同步诊断接口一致的 `AiFaultDiagnosisReport` JSON（`format=text` 返回 Markdown 文本），
  响应头附带 `X-Diagnosis-Job-Id`、`X-Diagnosis-Trace-Id`。
- 任务 `queued` / `running`：`202 Accepted`，响应体为任务视图，`Retry-After: 1`。
- 任务 `failed`：`409` ProblemDetails，含 `code=diagnosis_job_failed`、`failureReason`、`traceId`、`jobId`、`status`。
- 任务 `cancelled`：`409` ProblemDetails，含 `code=diagnosis_job_cancelled`、`traceId`、`jobId`、`status`。
- 任务不存在或无权访问：`404`。

## 实现要点

- `AiDiagnosisJobService` 为后台 hosted service，两个并发 worker 消费无界任务队列；任务记录持久化到
  `{数据目录}/ai-diagnosis/jobs/{jobId}.json`（临时文件 + 原子替换，含结果与失败信息），不进入配置库。
- 执行使用独立的 `CancellationTokenSource` 与宿主停止令牌联动，不依赖提交请求的 `RequestAborted`，因此提交请求结束后诊断继续执行；
  诊断引擎内部所有异步查询均透传 `CancellationToken`。
- 服务重启时：遗留的 `running` 任务标记为 `failed`（原因“服务重启，任务中断”，保留 `traceId`）；`queued` 任务自动重新入队；
  幂等键索引从持久化任务重建。
- 任务幂等键与归属校验在进程内串行锁下完成，状态转换（`queued → running → completed/failed/cancelled`）原子生效。