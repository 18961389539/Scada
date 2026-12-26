# 站点恢复清单与空白机验收

完整备份（`config.db` + `runtime.db` + 历史库 + 历史暂存 + 报表归档 + HMI/配方/脚本/配置/模板可读快照 + `certificates/` + `keys/` + OPC PKI + `manifest.json` + `checksums.sha256` + `restore-plan.json`）覆盖厂级组态与运行数据；包结构、兼容策略与回滚闭环见 [`backup-recovery.md`](backup-recovery.md)。
部署平面（站点文件、JWT 密钥、备份口令、驱动插件包、网关本地身份、许可）不在包内，详见 [`configuration-planes.md`](configuration-planes.md)。
**完整备份可用不等于已在新主机验证过全部外部依赖**：每个站点维护一份恢复清单，备份后自动抽查，并在无现场连接的空白测试机上完成一次恢复验收后再决定是否具备切换条件。

## 1. 站点恢复清单（每站点一份）

文件位置：数据目录下的 `recovery-checklist.json`（与 `config.db` 同目录，属于部署平面、不随备份打包）。
离线演练时把同一份文件放在**备份包旁边**，`Scada.BackupTool drill/restore` 会自动读取（`RecoveryChecklistBuilder.DefaultPath`）；也可直接调用 `RecoveryChecklistBuilder.Build(settings, path)` 指定位置。

| 字段 | 必须包含 | 说明 |
| --- | --- | --- |
| `siteName` | 建议 | 站点/产线名称，显示在恢复清单与演练结果中 |
| `siteConfigLocation` | 是 | 站点配置文件位置（通常 `data/appsettings.Site.json`）：监听地址、反向代理、DataRoot、`Jwt:Key`、`Ha` 字段与 HTTPS 证书 |
| `credentialCustodian` | 是 | 凭据保管责任人：JWT 密钥、`Scada:BackupPassword`（及旧口令）、报表签名证书口令、Data Protection 密钥交接人 |
| `driverPackages` | 是 | 驱动插件包位置、版本与 `DriverPluginAllowSha256` 允许列表索引；内置协议写“仅内置协议” |
| `gatewayIdentity` | 是 | 网关编号与 `GatewayAgent` 本地配置（`ServerUrl` / `GatewayId` / `Token` / `DataRoot`）保管位置；中心侧网关登记随配置库恢复 |
| `databases` | 是 | 配置库、运行库、历史库位置及是否随备份恢复 |
| `archiveDirectories` | 是 | 报表归档、备份目录（含异地副本）、OPC PKI 的位置与保管方式 |
| `licenseHandling` | 是 | 许可处理方式：`license.json` 不在备份中且激活码绑定机器码，换机需用新机器码重新签发激活码激活或重新试用 |
| `lastReviewedAt` / `notes` | 否 | 最近复核时间与备注 |

示例（`docs/examples/recovery-checklist.example.json`）：

```json
{
  "siteName": "一厂 1 号线",
  "siteConfigLocation": "D:\\scada\\data\\appsettings.Site.json",
  "credentialCustodian": "自动化科 张三（JWT 密钥 / 备份口令 / 报表签名证书口令）",
  "driverPackages": "仅内置协议；外部驱动插件 D:\\scada\\drivers + DriverPluginAllowSha256 清单在自动化科",
  "gatewayIdentity": "网关 #2；GatewayAgent 本地配置与令牌在网关本机 D:\\scada-gateway\\data",
  "databases": "config.db / runtime.db / history 均随完整备份恢复",
  "archiveDirectories": "reports 随备份；backups 本机目录与异地 NAS 需在目标机重建；opc-pki 随备份",
  "licenseHandling": "换机后取新机器码，由采购联系人重新签发激活码；同机恢复沿用 license.json",
  "lastReviewedAt": "2026-12-20"
}
```

`RecoveryChecklistBuilder.Build` 把清单与当前部署设置合并成固定 7 项（站点配置位置、凭据保管责任人、驱动包、网关身份、数据库、归档目录、许可处理方式），
缺失或未填写的字段进入 `RemainingDeployment`（“仍需补齐的部署配置”），并随以下位置返回：

- `BackupService.RestoreAsync` → `RestoreReport.DeploymentRemaining`（以及 `DurationMs`、`DataThroughTs`）；
- `BackupService.DrillAsync` → `BackupDrill.DeploymentRemaining`（以及 `SpotChecks`、`DataThroughTs`）；
- `Scada.BackupTool drill/restore --report <结果.json>` 的 JSON 输出与控制台提示。

## 2. 备份后抽查（恢复演练自动执行）

`BackupService.DrillAsync` 在整包校验、还原到临时空目录、库完整性/数量/迁移版本检查之后，由 `BackupSpotCheckRunner` 对还原数据做抽样核验（结果在 `BackupDrill.SpotChecks`）：

| 抽查项 | 选样 | 核验内容 | 失败示例 |
| --- | --- | --- | --- |
| 一张历史趋势 `History` | 最新 `raw_*.db` 中最新的 `HistoryValue` 采样点 | 以该点为终点回看 1 小时，窗口内至少 1 个点且数值有限 | 趋势窗口不可读、数值非有限 |
| 报警 `Alarm` | 配置库 `AlarmRule` 与运行库最新 `AlarmEvent`（有事件样本时） | 规则表可读；最新事件的 `RuleId` 仍存在于配置库、`StartTs>0`、`EndTs≥StartTs`、消息非空 | 报警引用不存在的规则、时间非法、消息为空 |
| 一份签批报告 `Report` | 优先最近一份已批准（`approve`）的 `ReportRun`，否则最近一份带归档签名或审批记录的报表 | xlsx/pdf 归档文件存在、SHA-256 一致、CMS 分离签名有效；每条 `ReportApproval` 重算签名清单一致且签名有效（与在线 `ReportSigner` 共用 `ReportSignatureVerifier` / `ReportApprovalManifest`） | 归档缺失/哈希不符、签名无效、清单与报表记录不符 |
| 一条完整 SN 链路 `Traceability` | 最近一条已确认的正式 `TraceabilityRecord`（无则取最近一条有 SN 的记录） | 记录已确认且值快照为非空 JSON 数组；同 `CycleId` 的 `TraceabilityAttempt` SN 一致、`Reply=2`、已确认已关闭、失败类型 None；`TraceabilityJob` 仍在还原配置库；扫码来源（WebScan/Tcp/Serial）存在 `Triggered` 扫码流水（PLC 读 SN 不要求） | 缺少触发扫码流水、尝试未确认、任务配置丢失 |
| 画面与权限 `Recovery` | 还原配置库计数 | 存在画面/运行布局时必须至少有一个已发布版本；用户数 > 0；角色分配不引用不存在的用户或角色 | 无任何用户、只有草稿画面、孤儿角色分配 |

没有样本（新站或功能未启用）时对应项为 `null`，不算失败；有样本但核验不过时写入 `BackupDrill.Problems`，`Ok=false`，并阻断异地复制（`BackupScheduler` 原有失败隔离）。

### 2.1 定期演练、离线副本与问题单

- `BackupDrillScheduler` 按 `BackupVerifyIntervalDays`（默认 7 天）自动校验最新本地备份、加密口令与最新离线副本；按 `BackupIsolatedRestoreIntervalDays`（默认 30 天）自动在临时隔离目录完整恢复并执行上表抽查（含报警）。运行记录写入 `{BackupRoot}/backup-drill-runs.json`，逐次报告写入 `{BackupRoot}/backup-drill-reports/`。
- `BackupOfflineRoot` 指向独立介质/离线归档目录时，备份流水线在演练通过后保存加密副本与 `.sha256` 旁路/`offline-index.json`；月度隔离恢复可把离线副本复制到空白测试机用 `Scada.BackupTool drill/restore --report` 复核。详见 `docs/backup-recovery.md` §6。
- 每次隔离恢复自动记录 RTO（实测耗时）与 RPO（演练时刻 - 所用备份创建时间），汇总见 `BackupDrillScheduler.RpoRtoSummary()`/`Status()`。
- 校验/隔离恢复/备份流水线失败自动生成问题单 `{BackupRoot}/backup-issue-tickets.json`（含恢复路径与报告路径），未确认时健康告警 `backup_issue_tickets_open`。
- 加密口令恢复：凭据保管人处取回 `BackupPassword`/`BackupPasswordPrevious` → `Scada.BackupTool keycheck` 确认 → `reencrypt` 轮换并 `verify`/`drill` 复测；口令不得与备份包同介质保存（完整流程见 `docs/backup-recovery.md` §6.4）。

## 3. 空白测试机恢复验收（无现场连接）

目标：在一台**不连 PLC、不连现场网络、没有原站点文件**的空白测试机上，仅凭离线备份包恢复并记录结果。

1. 只复制离线产物到测试机：`full_*.zip`（或 `full_*.zip.enc`）、`Scada.BackupTool`、以及备份包旁的 `recovery-checklist.json` 和 `--password`（加密包）。
2. 校验整包：`Scada.BackupTool verify --backup <包> [--password <口令>]`。
3. 离线演练并留档：`Scada.BackupTool drill --backup <包> [--password <口令>] --report drill.json`。记录：
   - 耗时 `DurationMs`、恢复到的数据时间点 `DataThroughTs`（UTC 毫秒；取还原库中最新历史采样/追溯记录/报警/审计/报表生成时间的最大值）；
   - 抽查结果 `SpotChecks`（历史趋势、签批报告、完整 SN 链路、画面/权限）；
   - 仍需补齐的部署配置 `DeploymentRemaining`。
4. 还原到空目录并留档：`Scada.BackupTool restore --backup <包> --target <空目录> [--password <口令>] --report restore.json`。
5. 按 `DeploymentRemaining` 与站点恢复清单在目标机补齐部署配置（站点文件、JWT 密钥、备份口令、驱动插件包、网关身份、许可），不要覆盖目标机现有站点文件。
6. 启动目标机服务后核对归档签名（报表归档读取/验签接口）、画面（发布版本可打开）、历史（趋势查询）、权限（用户/角色可登录且权限正确），再给出切换结论。

**切换条件**：空白机 `drill.Ok == true`（归档签名、画面、历史、权限全部通过），且 `DeploymentRemaining` / 恢复清单中的部署项已在目标机补齐。任一未满足不得切换。

## 4. 验收记录模板

| 项 | 填写内容 |
| --- | --- |
| 站点 / 备份文件 / 备份生成时间 | 例：一厂 1 号线 / `full_20261220_020000_xxx.zip.enc` / 2026-12-20 02:00 UTC |
| 空白测试机（主机名、是否连接现场） | 例：SCADA-TEST-01，无现场连接 |
| 恢复耗时（`DurationMs`）与数据时间点（`DataThroughTs`） | 例：`restore.json` 的 `durationMs` / `dataThroughTs`（换算为 UTC 与本地时间） |
| 抽查结果 | 历史趋势测点与点数 / 签批报告报表编号与审批条数 / SN 链路 SN 与扫码流水数 / 画面与权限计数 |
| 归档签名、画面、历史、权限 | 逐项通过/失败与证据（`drill.json` 路径） |
| 仍需补齐的部署配置 | `DeploymentRemaining` 原样记录及补齐人/时间 |
| 是否具备切换条件 | 是/否；否时列出阻断项与复测时间 |
| 执行人 / 复核人 / 日期 | |

## 5. 代码位置

- 恢复清单与部署缺口：`src/Scada.Engine/Maintenance/RecoveryChecklist.cs`
- 备份后抽查与数据时间点：`src/Scada.Engine/Maintenance/BackupSpotChecks.cs`
- 签名验证与审批清单共用实现：`src/Scada.Engine/Maintenance/ReportSignatureVerifier.cs`、`src/Scada.Core/Security/ReportApprovalManifest.cs`
- 恢复演练/还原报告：`src/Scada.Engine/Maintenance/BackupService.cs`
- 离线工具：`tools/Scada.BackupTool/Program.cs`（`verify` / `plan` / `drill` / `restore`（`--replace` 原地替换并回滚）/ `reencrypt`）
- 容量预测临时空间：`docs/history-capacity.md` 的“容量与告警”一节与 `SystemWatch.MeasureHistory` / `HistorySizingPlan.Warnings`
