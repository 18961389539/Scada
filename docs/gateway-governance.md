# 网关版本与缓存治理（P1-19）

本文说明网关在离线缓存、断网补传、证书、数据版本、配置下发、远程升级/回退和远程诊断上的统一治理模型。实现复用了既有 `GatewayAgentStore` 持久队列、`GatewayCenterService` 收件箱/历史幂等链路和部署脚本，并补齐了可观测状态、严格版本协商、配置审计与远程操作编排。

## 1. 统一生命周期状态

`Scada.Core.Models.GatewayLifecycleStates` 定义九种互斥状态，`GatewayLifecycleStateMachine` 按固定优先级判定，避免只用 online/offline 掩盖真实故障：

| 状态 | 含义 | 典型触发 |
|---|---|---|
| `Provisioning` | 尚未取得并确认初始配置 | 首次安装、等待中心下发配置 |
| `Ready` | 在线、配置已确认、采集/上传/下发均正常且无积压或证书风险 | 正常生产 |
| `Degraded` | 在线但部分能力受损 | 上传受阻、存储预警/暂停、采集任务故障、证书临期、有待处理积压 |
| `Offline` | 已有确认配置、仍可按策略本地缓存，但中心暂不可达 | 断网采集、离线冷启动 |
| `Syncing` | 正在按补传预算恢复离线积压 | `GatewayBackfillProgress.State = Recovering` |
| `UpgradePending` | 已排队/已下发远程升级，等待网关执行 | 管理员排队升级、网关下载准备 |
| `Upgrading` | 正在执行远程升级 | `GatewayReleaseReportPhases.Applying` |
| `Rollback` | 正在回退（升级失败自动回退或管理员请求回退） | `RollingBack` |
| `Failed` | 安全/永久失败保护 | 身份被拒、协议/数据版本不兼容、证书已过期、配置被阻止 |

优先级为 `Failed → Rollback → Upgrading → UpgradePending → Provisioning → Offline → Syncing → Ready → Degraded`。

- 网关 `status.json` 继续保留原有细分 `state`（兼容既有脚本与页面），新增 `lifecycleState`、`lifecycle`、`agentVersion`、`certificate`。
- 心跳携带 `GatewayHeartbeat.Lifecycle` 与 `GatewayHeartbeat.Certificate`，中心 `GatewayAdminInfo.Lifecycle` / `Certificate` 对外返回；旧版网关不报时按已确认配置和五态保守推算。
- 管理员已排队但网关尚未领取升级时，中心管理面把该网关覆盖显示为 `UpgradePending`；执行中显示 `Upgrading`/`Rollback`。

## 2. 版本与数据版本协商

- 协议版本：`GatewayProtocol.Version`（当前 `1`），中心支持范围 `[MinimumSupportedVersion, Version]`。
- 数据版本：`GatewayProtocol.DataSchemaVersion`（遥测/问候）与 `ConfigurationSchemaVersion`（配置快照）。
- `hello` 协议版本不在支持范围时中心返回 HTTP `426`，错误码 `gateway.version_incompatible`；数据版本不匹配返回 `gateway.data_version_incompatible`，在创建会话前拒绝。
- 数据包版本不匹配返回 `400 gateway.version_incompatible` / `400 gateway.data_version_incompatible`，不推进 `ReceivedThrough`、不写收件箱；配置快照 schema 不匹配返回 `409 gateway.configuration_version_incompatible`。
- 升级前旧代理/旧配置快照没有版本字段（反序列化为 `0`）时按首个兼容版本处理，保证滚动升级期间旧数据仍可受理；新报文始终写入当前数据/schema 版本。
- 网关收到 `426` 版本拒绝后不会无限高频重试，`status.json` 生命周期为 `Failed` 且记录原因，待现场/远程升级后自动恢复握手。
- 新增能力标识：`lifecycle-v1`、`cache-governance-v1`；仅当网关启用远程升级时声明 `upgrade-v1`。

## 3. 本地缓存、断网续传与去重

本地缓存沿用 `GatewayAgentStore`（SQLite WAL + 原子事务）策略：

1. 采集样本批次先落盘 Outbox 再上传；每条有持久化流编号 `StreamId` 与连续 `Sequence`。
2. 队列达到 `MaxPendingBytes`、磁盘可用低于 `DiskReserveBytes` 或达到容量阈值时，按 `CapacityWarnRatio` 预警并暂停采集/存储，旧批次不丢弃；不把存储暂停误报为 PLC 离线。
3. 网络恢复后实时通道按 `TelemetryUploadIntervalMs` 上传，历史积压进入 `Backfill` 通道，按 `BackfillUploadIntervalMs`、`BackfillBytesPerSecond`、`BackfillThresholdMs` 和中心负载回执限速。
4. 只有收到与 `StreamId + Sequence` 精确匹配的确认才推进 `LastAcknowledged` 并删除队首；错误确认、超时、禁用重定向均保留数据。
5. 同一包重发/确认丢失/跨会话重连时，中心按 `(GatewayId, StreamId, Sequence)` 判重：已接收序号直接返回确认，不重复写入 `GatewayInbox`；历史库主键 `(TagId, Ts)` 与归档游标再次保证不会重复入库。

相关既有文档：[gateway-offline-recovery.md](gateway-offline-recovery.md)。

## 4. 证书治理

- 网关侧 `GatewayClientCertificateSource` 支持 PFX/PEM/本机证书存储热加载、网关编号与 EKU 校验、文件损坏保留旧证书，以及 `CertExpiryWarnDays` 到期预警。
- 网关每个心跳上报公开证书状态 `GatewayCertificateReport`（主题、指纹、到期时间、剩余天数、临期/过期、告警文案），不含私钥、口令或证书路径；同时写入 `status.json.certificate`。
- 中心 `GatewayCertificateReportRegistry` 只保留当前会话的短期自报状态，`CertificateExpiryHealth` 将其与 mTLS 信任库中已绑定证书/待轮换证书合并去重后，在 `/health` 产生 `gateway_client_cert_expiring` / `gateway_client_cert_expired` 告警。
- 证书临期时生命周期为 `Degraded`，过期后为 `Failed`；`GET /api/gateways/{id}/diagnostics` 同步给出 `certificate_expiring` / `certificate_expired` 警告。

## 5. 配置下发与审计

配置仍由中心生成不可变修订 `GatewayConfigurationRevision`（SHA-256 摘要），网关通过 `If-None-Match` 拉取并应用，应用成功且被心跳核对后才成为“最后一次确认配置”。

配置治理补齐了生成、下发、应用三段审计，统一写入 `OperationLog`（`TargetType = GatewayConfiguration`、`TargetId = gatewayId`），只记录修订摘要和数量统计：

- **生成**：`BuildConfigurationAsync` 首次记录某修订时写配置库 `AuditOutbox`，Action 为“生成网关 #{id} 配置修订 {摘要前12位}”。
- **下发**：同一会话首次下发某修订时写入运行库审计“下发网关 #{id} 配置修订 …”。
- **应用**：心跳上报的 `AppliedRevision` 变化时写入“网关 #{id} 应用配置修订 …”（含 `agentVersion`）。
- 管理面配置变更（改名/启停/密钥轮换/设备分配）原本已通过配置审计或发件箱记录，此处不重复或削弱原审计。

查询：`GET /api/gateways/{id}/configuration-audit?take=100`，返回：

- `CurrentRevision` / `AppliedRevision`；
- `Revisions[]`：修订、创建时间、设备/启用设备/测点数量、是否当前/已应用；
- `Audit[]`：时间、动作、操作者、结果、修订、脱敏明细、是否仍在审计发件箱（`pendingDelivery`）。

## 6. 远程升级与回退

### 6.1 中心编排

1. 管理员上传网关发布 ZIP：`POST /api/gateways/releases`（`GlobalConfigure` 权限），请求体为二进制 ZIP，请求头 `X-Scada-Release-Version`、`X-Scada-Release-Sha256`。中心限制大小（`Gateway:MaxReleasePackageBytes`，默认 512 MiB），重新计算 SHA-256，校验 ZIP 无路径穿越、解压总量 ≤ 8 GiB、包含 `Scada.Gateway.Host.dll` 与 runtimeconfig，然后原子保存元数据与包文件。
2. 查看发布包：`GET /api/gateways/releases`。
3. 排队升级：`POST /api/gateways/{id}/upgrade`，请求 `{ "releaseId": "...", "rollbackOnFailure": true }`；同一网关同时只允许一个未结束的升级/回退操作。
4. 排队回退：`POST /api/gateways/{id}/rollback`，请求 `{ "reason": "..." }`；网关执行受控回退执行器。
5. 查看操作：`GET /api/gateways/{id}/release-operations`（状态：`Pending/Offered/Downloading/Applying/RollingBack/Succeeded/Failed/RolledBack/Expired/Cancelled`）。
6. 发布包与操作队列保存在 `Gateway:ReleaseStorePath`（默认配置库同目录 `gateway-releases`），原子替换落盘；超时由 `Gateway:ReleaseOperationTimeoutSeconds` 控制。

### 6.2 网关执行与自动回退

网关默认关闭远程升级（`GatewayAgent:RemoteUpgradeEnabled=false`）。启用时：

- 配置绝对路径的 `UpgradeCommandPath` 与 `RollbackCommandPath`（例如带最小权限的本地部署 helper/脚本），并声明 `upgrade-v1`。
- 网关独立轮询 `/api/gateway-agent/release-operation`，按中心提供的相对下载路径下载发布包到 `DataRoot/releases/downloads/{operationId}.zip`，限制下载超时 10 分钟与大小 `MaxRemoteReleaseBytes`。
- `GatewayReleaseManager` 校验文件大小与 SHA-256，安全解压到 `DataRoot/releases/staging/{operationId}`（拒绝绝对路径、`..`、符号链接、超限文件数与解压总量），必须找到网关程序与 runtimeconfig 后才调用升级执行器。
- 外部执行器调用约定：
  - 升级：`UpgradeCommandPath <stagedDir> <targetVersion> <fromVersion> <dataRoot> <serviceName>`
  - 回退：`RollbackCommandPath <targetVersion> <fromVersion> <dataRoot> <serviceName>`
  - `.ps1` 通过 `pwsh -NoProfile -NonInteractive -File` 启动，`.sh` 通过 `/bin/bash` 启动，其余直接执行；参数用 `ArgumentList` 传递，不拼接 shell 字符串。
  - 同时设置环境变量 `SCADA_GATEWAY_KIND`、`SCADA_GATEWAY_DATA_ROOT`、`SCADA_GATEWAY_SERVICE_NAME`、`SCADA_GATEWAY_TARGET_VERSION`、`SCADA_GATEWAY_FROM_VERSION`。
  - 生产环境建议把既有 `Upgrade-GatewayService.ps1` / `upgrade.sh`（已实现升级前兼容性校验、服务租约等待、状态新鲜度验证、失败自动回退）封装为受控 helper；网关只以服务账号调用该 helper，不直接改动 SCM/systemd。
- 每次阶段先落盘 `release-state.json` 再执行：`Accepted → Staging → Applying`；执行器失败且 `rollbackOnFailure=true` 时自动执行回退并上报 `RolledBack`；回退执行器也失败则上报 `Failed`（`rollback_failed`）。若升级/回退期间进程重启，新进程发现未完成记录会按策略执行回退或标记 `Failed`，不会重复应用同一操作。
- 最终结果上报 `/api/gateway-agent/release-results`，中心幂等收敛到终态；网络中断时网关保留本地终态，重连后只重报结果、不重新执行升级。
- 若新版本已被替换并重启但旧进程未及上报终态：新进程以目标版本握手/心跳时，中心把 `Applying` 幂等收敛为 `Succeeded`；网关侧发现当前版本已等于目标版本时也只补报成功，不重复下载/解压/执行，也不误触发回退。

> 安全边界：远程发布包上传需要全局配置权限；网关默认不监听远程升级且必须显式安装本机升级/回退执行器。未配置执行器时升级操作不会执行，并回报 `upgrade_disabled`。

## 7. 远程诊断

`GET /api/gateways/{id}/diagnostics` 返回脱敏聚合快照 `GatewayDiagnosticReport`：

- `Gateway`：连接、版本、配置确认、五态、九态、缓存报告、证书报告；
- `Recovery`：既有离线恢复/补传/剩余容量报告；
- `Configuration`：修订历史与配置审计；
- `Releases`：最近升级/回退操作；
- `Warnings`：结构化告警（证书临期/过期、缓存预警/满载/暂停、网关 `Degraded/Failed`、上报错误、中心待处理/死信、最近升级失败或回退、配置待确认等）。

设备级远程诊断（诊断分页、导出、重连、探针、OPC UA 浏览等）继续使用既有 `GatewayEngineeringOperation` 通道，由 `gateway` 权限和配置修订绑定保护。

## 8. 验收对照

| 验收标准 | 实现与测试 |
|---|---|
| 网关断网期间能够按照策略缓存数据 | `GatewayAgentStore` 持久 Outbox + 暂停/容量策略；`GatewaySpoolHealthTests`、`GatewayRecoveryEnhancementTests`、`GatewayHostResilienceTests` |
| 网络恢复后可以补传 | `GatewayTelemetryUploader` 双通道补传/预算；`GatewayRecoveryEnhancementTests`、`GatewayCenterTests.OfflineCache` |
| 网关版本不兼容时拒绝连接 | `GatewayCenterTests.IncompatibleGatewayProtocolAndDataVersionsAreRejectedBeforeStartingASession`（426 + 稳定错误码 + 数据包 400 且不推进序号） |
| 升级失败后自动回退 | `GatewayReleaseManager` 自动调用回退执行器；`GatewayGovernanceTests.UpgradeFailureAutomaticallyRunsRollbackPersistsResultAndNeverReplaysCompletedOperation`；部署脚本失败回退演练 |
| 证书过期前产生告警 | `GatewayClientCertificateSource.Report` + 心跳上报 + `GatewayCertificateReportRegistry` + `CertificateExpiryHealth`；`GatewayCenterTests.ExpiringGatewayCertificateReportProducesCenterHealthAlertAndDiagnosticWarning` |
| 网关配置变更可审计 | 生成/下发/应用三段 `GatewayConfiguration` 审计与查询接口；`GatewayCenterTests.GatewayConfigurationGenerateDeliverAndApplyEventsRemainAuditableWithoutSecrets` |
| 同一数据不会重复入库 | 中心序号判重 + 历史主键/归档游标；`GatewayCenterTests.RedeliveryAfterReconnectIsAcknowledgedButNeverWritesHistoryTwice`、`AcceptedPacketSurvivesServiceRecreationBeforeConsumerRuns`、`FailureAfterHistoryCommitKeepsInboxAndRetryDoesNotDuplicateHistory` |

## 9. 配置项速查

| 位置 | 配置 | 默认 | 说明 |
|---|---|---|---|
| 中心 | `Gateway:ReleaseStorePath` | 空（配置库同目录 `gateway-releases`） | 发布包与操作队列目录 |
| 中心 | `Gateway:MaxReleasePackageBytes` | 536870912 | 单包上限（1 MiB～2 GiB） |
| 中心 | `Gateway:ReleaseOperationTimeoutSeconds` | 86400 | 操作排队等待上限（60～604800 秒） |
| 网关 | `GatewayAgent:RemoteUpgradeEnabled` | false | 显式启用远程升级/回退 |
| 网关 | `GatewayAgent:RemoteReleaseRoot` | `{DataRoot}/releases` | 发布包暂存与解压根 |
| 网关 | `GatewayAgent:UpgradeCommandPath` | 空 | 升级执行器绝对路径 |
| 网关 | `GatewayAgent:RollbackCommandPath` | 空 | 回退执行器绝对路径 |
| 网关 | `GatewayAgent:MaxRemoteReleaseBytes` | 536870912 | 下载包大小上限（1 MiB～2 GiB） |
