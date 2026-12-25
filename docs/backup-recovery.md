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
