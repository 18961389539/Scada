# P1-16b 定期备份完整性校验、月度隔离恢复与恢复演练闭环验收记录（2026-12-26）

> 对应议题 16：把备份恢复演练变成定期任务。实现位置：`src/Scada.Engine/Maintenance/BackupDrillScheduler.cs`、`BackupDrillModels.cs`、`BackupOfflineArchive.cs`、`BackupKeyRecovery.cs`、`BackupScheduler.cs`、`BackupSpotChecks.cs`、`ScadaSettings`、`tools/Scada.BackupTool/Program.cs`、`docs/backup-recovery.md`、`docs/recovery-checklist.md`。

## 1. 实施内容

| 需求 | 实现 |
|---|---|
| 每周备份完整性校验 | `BackupDrillScheduler`（默认 `BackupVerifyIntervalDays=7`）独立于全量备份周期到期触发：校验最新本地备份（清单/checksums/数据库兼容/quick_check）、加密口令可用性（`BackupKeyRecovery.CheckAsync`）与最新离线副本（哈希旁路 + 完整包 Verify + 口令检查）；每次写 `backup-drill-runs.json` 与 `backup-drill-reports/<id>.json`，融入健康告警/问题单 |
| 每月隔离环境恢复 | `BackupDrillScheduler`（默认 `BackupIsolatedRestoreIntervalDays=30`）到期调用 `BackupService.DrillAsync` 在临时隔离目录完整还原（完整恢复闭环/迁移/健康检查/抽查）并记录报告；可手工 `RunIsolatedRestoreAsync` 或用离线副本在空白机 `Scada.BackupTool drill/restore` 复核 |
| 备份包离线保存 | `BackupOfflineRoot` 配置离线归档根目录；备份流水线在演练通过后 `BackupOfflineArchive.StoreAsync` 保存加密包到 `{root}/sealed/` + `.sha256` 旁路 + `offline-index.json`（拒绝明文，索引含文件/SHA-256/大小/复制时间/最近校验时间）；周校验复核最新离线副本 |
| 备份加密密钥恢复流程 | `BackupKeyRecovery.CheckAsync` + `Scada.BackupTool keycheck` 识别当前口令/旧口令哪个能解开加密包；轮换仍使用 `reencrypt`（回读比对）+ `BackupPasswordPrevious` 过渡；文档 `docs/backup-recovery.md` §6.4 给出轮换、口令丢失取回、离线保管、复测与问题单恢复路径，口令不随包保存 |
| 恢复后抽查：趋势/报警/报表/权限/追溯 | `BackupSpotChecks` 原有 History/Report/Traceability/Recovery 之外新增 `AlarmSpotCheck`（配置规则可读；最新 `AlarmEvent` 校验规则引用仍存在、起止时间合法、消息非空），失败进入 `BackupDrill.Problems` 阻断演练；更新 `docs/recovery-checklist.md` 抽查表 |
| RPO、RTO 自动统计 | 隔离恢复记录 `RpoSeconds = Drill.Ts - BackupSummary.CreatedAt`（备份年龄/最坏数据丢失窗口）与 `RtoSeconds = DurationMs/1000`；`BackupDrillScheduler.RpoRtoSummary()/Status()` 输出样本数、最近/最小/最大/平均值与目标判定（`BackupRpoTargetMinutes` / `BackupRtoTargetMinutes` 默认 10080/120） |
| 失败恢复后自动生成问题单 | `BackupIssueTicketStore` 持久化 `backup-issue-tickets.json`（Id/Kind/Status/BackupFile/Problems/RecoveryPath/ReportPath/Rpo/Rto/确认人）；`BackupScheduler` 流水线失败（备份/演练/异地/离线）与 `BackupDrillScheduler` 校验/隔离恢复失败（`BackupIssueTicketEnabled=true`）自动建单，`AcknowledgeTicket` 关闭，未关闭时健康告警 `backup_issue_tickets_open` |
| 调度与健康 | 新增 `BackupDrillSchedulerService` 后台服务（默认每分钟探一次，主节点才执行，首次部署无备份不误报）；`BackupDrillScheduler` 作为 `IHealthContributor` 暴露 `backup_verify_overdue/failed`、`backup_restore_drill_overdue/failed`、`backup_offline_missing/verify_failed`、`backup_issue_tickets_open` |

## 2. 实际执行验证

环境：Windows、.NET 10.0.302；执行方式：独立 artifacts 输出目录（避免并行会话文件锁）。

| 检查 | 结果 |
|---|---|
| `dotnet build tools/Scada.BackupTool/Scada.BackupTool.csproj -c Release` | **0 错误**（仅既有 Engine 告警） |
| `dotnet test tests/Scada.Server.Tests ... --filter "FullyQualifiedName~BackupDrillSchedulerTests\|FullyQualifiedName~BackupSpotCheckTests\|FullyQualifiedName~BackupServiceTests\|FullyQualifiedName~BackupPipelineTests\|FullyQualifiedName~BackupSecurityTests\|FullyQualifiedName~EngineRegistersBackupSchedulerAsHostedSingleton\|FullyQualifiedName~ScheduledService"` | **43/43 通过，0 失败**（日志 [`evidence/2026-12-26-p1-16b/backup-drill-tests.txt`](evidence/2026-12-26-p1-16b/backup-drill-tests.txt)） |
| 新增 `BackupDrillSchedulerTests`（4 例） | 通过：周校验本地+加密口令+离线副本并 7 天后再次到期/篡改离线副本失败并建单/确认关闭；月度隔离恢复首次到期→30 天后再次到期、RPO/RTO 统计与报告文件；错误口令检票→旧口令恢复验证通过；备份流水线离线副本成功+目标失败自动建单与告警 |
| `BackupSpotCheckTests` 扩展 | 通过：恢复演练抽查含 `Alarm` 规则/事件一致性；报警事件引用不存在规则 #999 时演练失败且 `Problems` 写明“报警抽查失败” |
| `python tools/config-doc/generate.py --check` | 通过（`docs/configuration.md` 已由源码重新生成，包含新增备份调度配置项） |
| 优化后定向复跑（避免正常轮换窗口外双倍解密后） | `BackupDrillSchedulerTests` + `BackupSpotCheckTests` **8/8 通过**（46 s，独立 artifacts 目录） |

## 3. 边界与部署说明

- 周校验/月度隔离恢复在服务进程内运行：月度恢复在系统临时目录的隔离环境执行并自动清理，不等同于独立物理测试机；离线副本（`BackupOfflineRoot`）用于把副本复制到空白机后执行 `Scada.BackupTool drill/restore --report` 做实机恢复验收（按 `docs/recovery-checklist.md` §3）。
- 离线副本要求加密包（未设置 `BackupPassword` 时离线保存失败并生成问题单，符合异地/离线安全门禁）；离线目录建议位于独立磁盘/NAS/离线介质，备份口令与旧口令由凭据保管人离线保管，不随包流转。
- 问题单目前落盘到 `{BackupRoot}/backup-issue-tickets.json`（含健康告警与恢复路径），未接入外部 ITSM/邮件系统；需要外部工单可在 `BackupIssueTicketStore`/健康告警上对接。
- 自动统计的 RPO 以“演练时刻相对所用备份创建时间的备份年龄”计量，同时保留 `DataThroughTs` 绝对数据时间点；RTO 以 `BackupService.DrillAsync` 实测耗时计量，含临时隔离还原/校验/健康检查/抽查，不含现场停机窗口与人工部署补齐时间。
