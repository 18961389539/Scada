# P1-16 完整备份恢复闭环验收记录（2026-12-26）

## 实施范围

| 能力 | 实现 |
| --- | --- |
| 完整备份内容 | `config.db`、`runtime.db`、`history/`、`hmi/pages.json`、`hmi/resources.json`、`recipes/`、`scripts/`、`configuration/alarm-rules.json`、`configuration/drivers.json`、`configuration/protocols.json`、`configuration/permissions.json`、`templates/project-templates.json`、`certificates/references.json`、`keys/`、`opc-pki/`、`reports/` |
| 元数据与完整性 | `manifest.json` 记录包格式、产品/构建版本、三库迁移版本、内容计数、内容索引、证书引用；`checksums.sha256` 覆盖 manifest、restore-plan 与全部载荷；`restore-plan.json` 固定 12 步计划、文件映射、兼容策略、预期数量与健康检查项 |
| 版本与迁移兼容 | `BackupCompatibilityPolicy`：更高版本/未知迁移 `incompatible`；旧版本/旧包/已知待迁移 `migrate-forward`；一致 `compatible`；旧包缺失新字段与非核心未版本化库按兼容策略降级处理 |
| 恢复闭环 | `BackupService.PlanRestoreAsync` / `RestoreAsync` / `RestoreWithRecoveryAsync`：读取 manifest → 版本 → 数据库兼容 → 完整性 → 预演计划 → 当前环境回滚点 → 暂存恢复 → 向前迁移 → 数量/关键关系校验 → 服务启动钩子 → 自动健康检查 → 恢复报告 |
| 回滚 | 非空目标替换前生成 `rollback/pre-restore_*.zip`；先恢复暂存环境并验证，再切换；切换后任一步失败自动移走新环境并恢复旧环境，失败报告写入 `backupRoot/restore-logs/`；目标原为空时保持为空 |
| 进度和日志 | `RestoreProgress` 逐步骤回调、12 步 `RestoreStep` 状态/耗时、`ILogger` 日志、成功报告 `restore-report.json` 与失败恢复报告 |
| 健康检查 | 三库 `PRAGMA quick_check`、迁移完成度、实体数量、`PRAGMA foreign_key_check`、报警规则/配方/画面/图库/采集路径/权限孤引、HMI 画面布局、用户角色分配、历史/PG 历史备份校验 |
| 运维入口 | `POST /api/maintenance/backups/{fileName}/restore-plan`（`GlobalSystem`、只读预演）；`Scada.BackupTool` 新增 `plan`，`restore` 增加 `--replace` 与逐步进度/自动健康检查/回滚点输出 |
| 文档 | `docs/backup-recovery.md`、`docs/recovery-checklist.md`、`docs/architecture.md`、`README.md` |
| 前端契约 | 由当前 OpenAPI 重新生成维护域与组件契约；新增 `restore-plan` 端点及恢复计划 DTO，响应契约覆盖 506/916 |

## 验证结果

以下命令均在主工作区执行（使用独立输出目录避免并行会话文件锁）：

- `dotnet test tests/Scada.Engine.Tests/Scada.Engine.Tests.csproj --filter "FullyQualifiedName~BackupRecoveryTests"`：**7/7 通过**（空环境完整恢复及 HMI/报警/配方/脚本/权限一致性、新包结构与校验和/恢复计划、篡改/缺计划拒绝、版本兼容策略、旧迁移检查点自动向前迁移、切换后失败自动回滚、非空环境替换保留回滚点并执行启动钩子/健康检查）。
- `dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj --filter "FullyQualifiedName~BackupServiceTests|FullyQualifiedName~BackupPipelineTests|FullyQualifiedName~BackupSecurityTests|FullyQualifiedName~BackupSpotCheckTests"`：**38/38 通过**（兼容旧包/旧测试：加密、口令错误、报表路径重写、历史暂存恢复、流水线、安全告警、恢复演练抽查）。
- `dotnet test tests/Scada.Engine.Tests/Scada.Engine.Tests.csproj --filter "FullyQualifiedName~DatabaseUpgradeDrillTests"`：**3/3 通过**（earliest/older/previous 检查点升级 + 完整备份校验/演练/空目录恢复）。
- `dotnet build tools/Scada.BackupTool/Scada.BackupTool.csproj -c Debug`：**通过，0 错误**。
- `dotnet build src/Scada.Server/Scada.Server.csproj -c Debug`：**通过，0 错误**。
- API 契约更新：`operations=916`、`withResponse=506`，334 个同名手写 DTO 均登记漂移检查。

## 边界与部署提示

- 运行中的 HTTP 服务只暴露只读恢复预演，不提供在线覆盖现网库的恢复端点；真正切换必须停机后通过 `Scada.BackupTool restore --replace` 或服务层在维护窗口执行。
- 离线工具不会替运维启动 Windows 服务/systemd 单元；恢复报告中 `start-services` 明确标记为 `skipped` 并交给服务管理器，部署宿主可通过 `RestoreExecutionOptions.StartServices` 注入启动动作，也可注入 `ExternalHealthCheck` 合并在线健康检查。
- 站点文件、JWT 密钥、备份口令、外部驱动插件、网关本地身份、许可仍属于部署平面，继续由 `RecoveryChecklistBuilder` 输出到 `DeploymentRemaining`。
- PostgreSQL 历史后端继续以 `.pgbak + .sha256` 纳入备份包，恢复阶段离线复核整包/载荷/行数；恢复到全新 PostgreSQL 实例仍由 `PostgresHistoryBackupService` / 运维手册执行。
