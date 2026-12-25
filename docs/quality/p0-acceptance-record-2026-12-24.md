# P0 阶段实施与验收记录（2026-12-24，进行中）

> 历史验收时点基线：`main@5bca037833d96ef50e0cdaa482f12365d4168c88`。本记录只写已实际执行并有证据的结果；未执行项明确保留，不能据此宣布 P0 全量完成。

## 汇总

| 任务 | 状态 | 已取得证据 | 尚未达成的验收 |
|---|---|---|---|
| P0-06 安全生产配置 | 代码与定向验证完成 | 生产启动门、Secret Provider、生产模板、独立 REST 开关、脱敏诊断接口、密钥扫描与 CI | 正式发布包与现场配置迁移需在发布候选上再跑 |
| P0-03 主备安全与防脑裂 | 核心完成 | 生产强制对等 HTTPS、证书自定义信任/指纹、密钥轮换重加密、权限检查、真实 HTTPS 双节点故障接管 | 真实跨主机共享存储原子性/外部见证只完成评估与接入边界，现场需按部署方式验收 |
| P0-02 Linux Gateway | 代码与脚本完成，现场验收未完成 | Linux 打包脚本、systemd、安装/升级/自动回滚/卸载、验签/权限/status 证明、Release/CI 接线、模拟生命周期演练 | 干净 Ubuntu + 真实中心的连接、mTLS、断网补传/命令恢复需实机留档 |
| P0-05 迁移与升级门禁 | 部分完成 | 三库模型漂移/迁移演练进入发布门禁，兼容矩阵校验接入 | 尚无两个正式发布版本及真实 N-2/N-1 脱敏库，不能宣称正式发布兼容验收通过 |
| P0-01 性能与长稳 | 基线框架通过，正式长稳未执行 | endurance regression 37/37；浏览器延迟作业并入耐力工作流；报告提交号归属修复 | 固定测试机上的正式 small 8h / medium 72h / large 168h 与正式阈值回填未执行 |
| P0-04 历史后端扩展 | 可选原型经真实 PostgreSQL 与微基准验证 | SQLite/PostgreSQL 共用契约、PostgreSQL 后端、迁移工具 preview/migrate/resume/verify/rollback、50k 行微基准 | 生产级归档、打包备份、主备复制与固定环境容量标定未接入；保持 SQLite 默认和试验开关 |

## P0-06 证据

- 新增生产模板 `src/Scada.Server/appsettings.Production.example.json`、`docs/security-configuration.md`。
- `SecurityConfigurationTests`、诊断脱敏等定向用例：10/10 通过。
- 覆盖：环境变量/文件/站点/旧配置优先级；生产空 JWT、短 JWT、普通配置来源拒绝；生产非 HTTPS 阻断与显式风险开关；Secure Cookie 默认开启；`/api/security/diagnostics` 仅系统权限且不返回值；`External:Rest:Enabled=false` 不注册 v1 路由。
- `node tools/security/scan-secrets.mjs` 扫描 2742 个跟踪文件通过；扫描器自测 2/2。CI 新增 `secret-scan` 作业。

## P0-03 证据

- `HaSecurityHardeningTests` 6/6：密钥新旧双钥验收与退役、生产明文对等阻断、受保护来源与见证必需、DataProtection 证书从旧口令重加密后旧口令失效、SHA-256 指纹与有效期、Windows 证书材料导出。
- `HaHttpsClusterTests` 1/1：真实 Kestrel HTTPS 双节点，自签证书指纹校验，选主→杀主机→自动接管→旧主重启回备机。
- 既有 `HaClusterTests`、`HaTakeoverSimulationTests` 在修复自动化桌面登录会话后通过，覆盖分区、见证不可用、旧主回归、单写者与控制不重复。并修复旧主机隔离后仲裁恢复时可能抢跑的竞态：旧主必须观察到新主机或由授权人员显式接管，复跑该组 4/4 通过。
- `docs/high-availability-fencing.md` 记录文件见证限制、外部仲裁/STONITH 比较与上线约束。

## P0-02 证据

- `tools/deployment/gateway/linux/`：五目录隔离、专用系统账号、systemd 沙箱、安装前校验、验签先于变更、升级前 `ValidateUpgrade`、数据快照、失败自动回滚、status.json 新鲜度证明。
- Release 工作流新增 `scada-gateway-linux-x64-<版本>.zip`（manifest/SHA-256/SBOM/签名）与干净 Ubuntu 的验签、systemd 启动步骤；CI 发布脚本与模拟升级回滚演练。
- Git Bash 下 `bash -n` 全部脚本通过，`test-install-rollback.sh` 模拟安装/升级/失败自动回滚/数据恢复通过。
- Release 的干净 Ubuntu 作业已改为在真实 Server 上完成首登改密、登记网关、签发真实身份后安装，并验证 `Running → OfflineCollecting → Running` 握手/离线/自动重连；该云端作业仍需推送后执行留档。

## P0-04 证据

- 在临时 PostgreSQL 16.9 实跑：`HistoryBackendContractTests` 的 SQLite 与 PostgreSQL 两套契约均通过；`PostgresHistoryMigrationTests` 通过。
- 真实 PostgreSQL 验证内容：原始/聚合写入、闭区间、质量优先级、仿真隔离、文本、批次幂等、触发器待聚合、迁移预览、游标断点恢复、迁移后行数与内容摘要校验、未完成运行回滚、已完成运行禁止自动清除。
- `HistoryBackendContractTests` SQLite 用例常驻；CI 增加 `postgres:16` 服务的真实契约与迁移作业。
- `tools/Scada.HistoryBenchmark` 在同一机器完成 SQLite / PostgreSQL 50,000 行原始写入、2,500 行聚合、范围查询和最后值回看微基准，原始 JSON 与对比见 [history-backend-benchmark-2026-12-25.md](history-backend-benchmark-2026-12-25.md)；这是阶段基线，不替代固定测试机容量标定。

## P0-01 证据

- `pwsh tools/ci/run-endurance.ps1 -Scale regression -Configuration Release`：37/37 通过（非正式验收）。
- 修复报告存储上下文提交号被进程环境覆盖的问题：显式运行上下文优先，避免自检与场景报告串提交号。
- `endurance.yml` 新增同提交的真实浏览器端到端延迟作业与 90 天 artifact 归档；正式阈值与机器仍待固定测试机。

## P0-05 证据

- CI 既有三库 `has-pending-model-changes` 与升级/恢复演练；Release `prepare` 新增迁移链体检、模型漂移检查及 `DatabaseUpgradeDrillTests` / `UpgradeSafetyTests` / `PreMigrationBackupTests`。
- 新增 `tools/migration-baseline/compatibility.json` 与只读校验脚本；当前明确输出“正式发布检查点不足 2 个，N-2/N-1 发布验收仍未达成”。

## 下一步硬门槛

1. 冻结发布版本链并登记至少两个正式旧版本脱敏库，替换合成检查点，执行 N-2/N-1 正式矩阵。
2. 在固定测试机执行正式长稳小/中/大三档并回填报告；固定机未到位前不宣告性能达标。
3. 在干净 Ubuntu 与真实中心完成 Gateway 的 mTLS、断网暂存、恢复补传、命令恢复和升级回滚现场证据。
4. P0-04 先保持试验开关；生产级归档、备份、主备复制与容量报告补齐后再评审是否可成为正式可选项。

## 本轮构建与测试说明

- `dotnet build Scada.sln -c Release`：成功，0 错误（2 个既有测试分析器警告：`MomentaryReleaseSafetyTests`、`AiFieldDiagnosisTests`，不在本轮修改范围）。
- P0 相关定向测试：安全配置/主备/Windows 证书存储组 13/13、主备集群/HTTPS/写入分类组 4/4、历史契约与迁移 PostgreSQL 实跑 3/3、既有历史/聚合/容量 200/200、endurance regression 37/37。
- 顺带修复本轮全量 Server 运行中暴露的仓库既有问题：内置模板复制污染清单分区、网关证书端点漏登记、设备状态历史缺区域校验、行业模板参数错误码漂移、回放录制导出缺写入分类、耐力报告提交号归属。
- 网关中心责任文件行数棘轮失败已通过按职责拆分解决（新增 `GatewayCenterService.Authorization.cs`、`GatewayCenterCommands.Status.cs`），`GatewayCenterTests` 90/90 通过；同时修复 `TempCleanup` 对复用 PID 访问被拒导致整个测试程序集初始化失败的测试基础设施问题。
- Server 项目共发现 1356 个测试用例；全量串行运行超过 30 分钟仍未结束，因耗时未取得最终总计，不宣称 Server 全量测试全绿。已完成的 90 个网关中心用例与所有 P0 定向组均通过。
