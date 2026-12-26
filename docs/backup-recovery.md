# 完整备份与恢复闭环（P1-16）

`BackupService` 的完整备份不再只复制三个数据库，而是生成可校验、可预演、可回滚、可自动健康检查的恢复包。恢复入口分为在线只读预演与离线切换两条路径；运行中的服务不会通过 HTTP 直接覆盖现网库。

## 1. 备份包结构

```text
scada-backup/
├── manifest.json
├── config.db
├── runtime.db
├── history/
├── hmi/
│   ├── pages.json
│   └── resources.json
├── recipes/
│   ├── templates.json
│   └── recipes.json
├── scripts/
│   ├── libraries.json
│   └── jobs.json
├── configuration/
│   ├── alarm-rules.json
│   ├── drivers.json
│   ├── protocols.json
│   └── permissions.json
├── templates/
│   └── project-templates.json
├── certificates/
│   └── references.json
├── keys/                 # Data Protection 密钥（既有）
├── opc-pki/              # OPC PKI（配置时）
├── reports/              # 报表归档（有归档时）
├── checksums.sha256
└── restore-plan.json
```

- `config.db` 是配置、报警规则、配方、脚本、项目模板、用户/角色权限的唯一恢复权威；`hmi/`、`recipes/`、`scripts/`、`configuration/`、`templates/` 是同步生成的可读快照，便于审计、跨环境比对和空白机验收。
- `certificates/references.json` 记录 `keys/`、`opc-pki/`、报表签名证书及 OPC 设备安全策略的路径/大小/SHA-256 引用，不在可读清单中输出口令或私钥内容。
- `manifest.json` 携带 `formatVersion`、`productVersion`、`systemVersion`（产品/构建版本、提交号、构建时间、三库 schema 计数）、`databaseVersions`（配置/运行/各历史库的已应用/已知/待应用迁移）、`counts`（设备、测点、报警、HMI、配方、脚本、模板、驱动/协议、权限等数量）、内容索引与证书引用摘要。
- `checksums.sha256` 采用标准 `sha256  relative/path` 行格式，覆盖 `manifest.json`、`restore-plan.json` 和所有载荷文件（不含自身）。`manifest.json` 仍会与文件清单、数据库计数、迁移记录和恢复计划交叉校验。
- `restore-plan.json` 固定描述 12 个恢复步骤、文件映射、兼容性结论、预期数量、健康检查项、回滚策略与仍需补齐的部署配置。

## 2. 版本与数据库兼容策略

`BackupCompatibilityPolicy` 在备份、校验和恢复预演中共用：

| 情况 | 结论 | 处理 |
| --- | --- | --- |
| 包格式高于当前程序、备份产品版本高于当前程序、数据库含当前程序未知迁移 | `incompatible` | 拒绝校验与恢复 |
| 旧包（`formatVersion=0`）或旧版本包，数据库迁移记录是当前已知迁移链的子集 | `migrate-forward` | 允许恢复，启动恢复流程第 8 步自动向前迁移 |
| 版本与迁移记录一致 | `compatible` | 直接恢复 |
| 非核心库（运行库/旧式历史库）无 `__EFMigrationsHistory` | `unversioned` | 不阻断，给出 warning，明确无法自动迁移 |
| 配置库缺少迁移记录 | `incompatible` | 拒绝恢复 |

旧包兼容：旧 `manifest.json` 未带 `formatVersion`、`checksums.sha256`、`restore-plan.json` 和新增目录时仍可按兼容模式校验/恢复；旧式扁平 `history/history-spool.ndjson` 仍会迁移到 `history/_spool/`。

## 3. 恢复闭环（12 步）

1. 读取 `manifest.json`。
2. 校验包格式、产品版本和当前程序版本。
3. 校验配置库/运行库/历史库迁移版本兼容性。
4. 校验 `checksums.sha256`、清单大小/哈希、数据库 `quick_check`、实体计数和报表归档。
5. 预演恢复计划：生成文件映射、待执行迁移、健康检查项与回滚策略。
6. 目标非空时先把当前环境打包到回滚点 `rollback/pre-restore_*.zip`；空白机恢复标记跳过。
7. 解包到同卷暂存目录，按映射生成新环境（`config.db → scada.db`、运行库、历史、密钥、HMI/配方/脚本/证书引用等）。
8. 对配置库、运行库和已版本化历史库执行 EF 向前迁移；迁移后再次检查无待应用/未知迁移。
9. 校验实体数量、`PRAGMA foreign_key_check`、报警规则/配方/画面/图库/设备路径/权限孤引，以及历史库完整性。
10. 调用可选部署启动钩子；离线 `BackupTool` 明确标记由服务管理器启动。
11. 自动执行健康检查：数据库完整性、迁移完成度、内容数量、关键关系、HMI、报警、配方、权限。
12. 生成 `restore-report.json`（成功写入目标目录；失败写入 `backupRoot/restore-logs/`），包含步骤耗时、日志、兼容性、迁移数量、健康检查、回滚状态与回滚包路径。

任一步失败：

- 切换前失败：删除暂存目录，原目标完全不变；
- 切换后失败（含启动钩子/健康检查失败、报告写入失败或取消）：移走新环境并恢复旧环境；若旧目录不可用则从第 6 步回滚包恢复；
- 目标原为空：删除新环境，恢复为空环境；
- 回滚本身失败时保留失败目录与回滚包并在报告中记录，需人工介入。

## 4. 使用方式

在线只读预演（`GlobalSystem` 权限，不修改现网）：

```http
POST /api/maintenance/backups/{fileName}/restore-plan
```

离线工具：

```powershell
# 查看格式/版本/数据库兼容与完整性问题
Scada.BackupTool verify --backup full_*.zip [--password <口令>]

# 输出 12 步恢复计划、文件映射和待执行迁移
Scada.BackupTool plan --backup full_*.zip [--target <目录>] [--report plan.json]

# 空白机恢复（目标必须为空）
Scada.BackupTool restore --backup full_*.zip --target <空目录> --report restore.json

# 停机窗口替换非空环境：先备份当前环境，失败自动回滚
Scada.BackupTool restore --backup full_*.zip --target <现网数据目录> --replace --report restore.json
```

服务层对应入口：

- `BackupService.PlanRestoreAsync(...)`：只读预演，返回兼容性、问题、`BackupRestorePlan`。
- `BackupService.RestoreAsync(...)`：保持既有空目录恢复签名，内部执行同一恢复闭环并在失败时抛异常。
- `BackupService.RestoreWithRecoveryAsync(...)`：允许显式非空目标、进度回调、可选服务启动/外部健康检查钩子，失败返回 `RestoreReport { ok=false, rolledBack=... }`。

## 5. 验收与测试

`tests/Scada.Engine.Tests/BackupRecoveryTests.cs` 覆盖：

- 新包目录/清单/校验和/恢复计划完整；
- 空环境恢复后 HMI、报警、配方、脚本、模板、用户/角色权限一致；
- 篡改载荷、校验和或少 `restore-plan.json` 被拒绝且目标不变；
- 版本策略（更新版本/未知迁移拒绝、旧版本/旧包向前迁移）；
- 真实旧迁移检查点备份恢复时自动执行迁移；
- 切换后注入失败自动回滚并生成失败报告；
- 非空环境替换成功后保留回滚点并执行启动钩子与自动健康检查。

既有 `BackupServiceTests`、`BackupPipelineTests`、`BackupSecurityTests` 继续覆盖加密包、口令错误、明文旧包、报表路径重写、历史暂存恢复、异地复制与演练。

## 6. 定期校验、月度隔离恢复、离线保存与问题单（2026-12-26）

### 6.1 调度与配置

`BackupDrillScheduler`（后台服务 `BackupDrillSchedulerService`，默认每分钟探一次，主节点/独立节点才执行）独立于全量备份周期，按天周期触发：

| 配置 | 默认 | 说明 |
|---|---:|---|
| `BackupVerifyIntervalDays` | `7` | 每周备份完整性校验周期（0=关闭）。到期时校验最新本地备份（`VerifyAsync`：清单/校验和/数据库/兼容性）+ 加密口令可用性 + 最新离线副本完整性；即使期间没有新备份也会执行。 |
| `BackupIsolatedRestoreIntervalDays` | `30` | 每月隔离环境恢复演练周期（0=关闭）。到期时调用 `BackupService.DrillAsync` 在临时隔离目录完整还原、执行数据库完整性/迁移/数量关系校验与恢复后抽查。 |
| `BackupOfflineRoot` | `""` | 离线归档根目录（独立磁盘/NAS/离线介质；空=不启用）。启用后备份流水线在演练通过后另存一份**加密**备份到 `{root}/sealed/`，写同名 `.sha256` 与 `{root}/offline-index.json`，不随在线保留策略自动删除。 |
| `BackupRpoTargetMinutes` / `BackupRtoTargetMinutes` | `10080` / `120` | RPO/RTO 统计目标（分钟，仅展示判定，不阻断备份；0=不设目标）。 |
| `BackupIssueTicketEnabled` | `true` | 备份流水线、定期校验或隔离恢复失败时自动生成问题单并进入健康告警。 |

记录与证据文件：

- `{BackupRoot}/backup-drill-runs.json`：最近 200 次校验/隔离恢复记录（`BackupDrillRun`：Kind、Trigger、FileName、Ok、Problems、DurationMs、DataThroughTs、RpoSeconds、RtoSeconds、Drill/Verification/OfflineVerification/KeyCheck、TicketId、ReportPath）。
- `{BackupRoot}/backup-drill-reports/<runId>.json`：每次运行的独立报告，可供归档与审计追溯。
- `{BackupRoot}/backup-issue-tickets.json`：失败自动问题单（`BackupIssueTicket`：Id、Kind、Status=Open/Acknowledged、BackupFile、Problems、RecoveryPath、ReportPath、Rpo/Rto、确认人/时间）；`BackupDrillScheduler.AcknowledgeTicket(id, by)` 或 `BackupScheduler.AcknowledgeTicket` 确认关闭。

健康告警（`BackupDrillScheduler` 作为 `IHealthContributor` 进入 `/health`）：

| Code | 触发 |
|---|---|
| `backup_verify_overdue` / `backup_verify_failed` | 超过 `BackupVerifyIntervalDays` 未校验，或最近一次周校验失败 |
| `backup_restore_drill_overdue` / `backup_restore_drill_failed` | 超过 `BackupIsolatedRestoreIntervalDays` 未演练，或最近一次隔离恢复失败 |
| `backup_offline_missing` / `backup_offline_verify_failed` | 配置了 `BackupOfflineRoot` 但无离线副本，或最新离线副本哈希/完整包校验失败 |
| `backup_issue_tickets_open` | 存在未确认关闭的备份问题单 |

首次部署尚无任何完整备份时，定期演练不会误报问题单（由 `BackupScheduler` 先创建首个备份）；手工调用 `RunVerifyAsync`/`RunIsolatedRestoreAsync` 无备份时才会生成失败记录与问题单。

### 6.2 RPO / RTO 自动统计

每次月度隔离恢复（以及手工 `RunIsolatedRestoreAsync`）自动记录：

- **RTO** = `BackupDrill.DurationMs / 1000`（从校验到隔离还原、健康检查与抽查完成的实测秒数）。
- **RPO** = `Drill.Ts - BackupSummary.CreatedAt` 的秒数（演练时刻相对所用备份创建时间的备份年龄，代表按此备份恢复时最坏数据丢失窗口）；同时记录 `DataThroughTs`（恢复包内最新业务数据时间点）供精确核对。
- `BackupDrillScheduler.RpoRtoSummary()` / `Status()` 输出最近、最小、最大、平均 RPO/RTO 样本数与是否满足配置目标；`backup-drill-runs.json` 保留逐次原始值。

### 6.3 恢复后抽查（趋势、报警、报表、权限、追溯）

`BackupSpotCheckRunner` 在隔离恢复后自动抽查并写入 `BackupDrill.SpotChecks`：

| 项 | 抽查内容 |
|---|---|
| 历史趋势 `History` | 最新原始采样点回看 1 小时有点且数值有限 |
| **报警 `Alarm`**（新增） | 配置库 `AlarmRule` 可读；运行库有 `AlarmEvent` 样本时取最新事件，核对规则引用仍存在、`StartTs>0`、`EndTs≥StartTs`、消息非空 |
| 签批报告 `Report` | 优先已批准报告：xlsx/pdf 归档哈希、CMS 签名、审批清单重算与签名 |
| 画面与权限 `Recovery` | 有画面/布局须已发布、用户数>0、无孤儿角色分配 |
| 追溯 `Traceability` | 最近已确认 SN 的循环/尝试/确认/扫码流水/任务配置完整链路 |

任一项有样本但核验失败 → `Drill.Ok=false`、写入 `Problems`，定期隔离恢复据此自动生成问题单；无样本项为 `null` 跳过不算失败。

### 6.4 备份加密密钥恢复流程

加密包（`.zip.enc`，PBKDF2-SHA256/310000 + AES-256-CBC + HMAC-SHA256）不包含口令本身。口令轮换与恢复流程：

1. **日常轮换**：在离线维护窗口执行 `Scada.BackupTool reencrypt --backup full_*.zip.enc --target <新包> --password <旧口令> --new-password <新口令>`（或 `--prompt-password`/`--prompt-new-password` 隐藏输入）。工具先解密、再用新口令加密、再用新口令回读逐字节比对，成功才保留新包；旧包保持原样。确认新包 `verify`/`drill` 通过后再淘汰旧包。
2. **配置旧口令过渡**：`Scada:BackupPassword` 切到新口令时，把旧口令暂存 `Scada:BackupPasswordPrevious`（仅用于打开旧加密包，不作新备份）；`BackupService` 校验/演练/恢复会按当前口令→旧口令顺序尝试。确认旧包已轮换或过期后再清除旧口令。
3. **口令丢失/交接时核验**：`Scada.BackupTool keycheck --backup <包> [--password <当前口令>] [--previous-password <旧口令>] [--report keycheck.json]`（也支持环境变量 `SCADA_BACKUP_PASSWORD` / `SCADA_BACKUP_PASSWORD_PREVIOUS`）只读验证哪个口令能解开，不写出明文、不输出/记录口令；退出码 0=可恢复，1=不可恢复。每周完整性校验同时运行同样的 `BackupKeyRecovery.CheckAsync`，若当前/旧口令均不能打开或未提供口令，写入问题单并在 `RecoveryPath` 提示按本流程从凭据保管处取回正确口令（**不要反复猜测**）。
4. **离线保管**：`RecoveryChecklistBuilder` 的“凭据保管责任人”条目必须登记 `Scada:BackupPassword` / `BackupPasswordPrevious` 的保管人、离线保管位置与交接方式；备份包、离线副本与口令分处不同介质，口令不得随备份包一起流转。凭据丢失只能回到有权限的离线保管副本，无法从加密包本身恢复。
5. **恢复验证**：取回口令后执行 `Scada.BackupTool keycheck` → `verify` → `drill`（或服务内 `BackupDrillScheduler.RunVerifyAsync`/`RunIsolatedRestoreAsync`）；失败时按生成的问题单 `RecoveryPath` 处置并确认。

### 6.5 失败自动问题单

- `BackupScheduler` 流水线失败（备份创建、演练、异地目标、离线归档任一失败）自动生成 `backup-pipeline` 问题单；`BackupDrillScheduler` 周校验/月度隔离恢复失败生成 `verify`/`isolated-restore` 问题单。
- 问题单内容包括失败类型、备份文件、全部问题、报告路径、RPO/RTO（若为恢复演练）与可执行恢复路径；写入 `backup-issue-tickets.json`（最多 500 条，Open/Acknowledged）。
- 未关闭问题单通过 `backup_issue_tickets_open` 健康告警持续提示，确认关闭后告警消失；问题单不影响后续定时演练继续执行与重试。
