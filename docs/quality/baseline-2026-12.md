# 构建与测试基线快照（2026-12）

> 对应 R0-2。目的：在启动 M1/M2 改造前记录一份可对比的构建、测试与代码规模基线；后续每个里程碑结束时按同一口径复测并追加到本文件。
> 运行环境：Windows 11 / PowerShell 7.6.4，本机 `.NET SDK 10.0.302 / 10.0.103 / 8.0.425`（仓库 `global.json` 固定 `10.0.401`，本机未安装，见 §2 说明），Node 未安装 `web/node_modules`。

## 1. 代码基线

- Git：`main` @ `a1d8c3c`（浅克隆），基线测量时叠加本次 M0/R1 改动（未提交）。
- 后端源码：`src/` 下 800 个 `.cs/.xaml` 文件，155,378 行（不含 `bin/obj`）。
- 后端测试：`tests/` 下 351 个 `.cs` 文件，49,081 行。
- 前端：`web/src` 372 文件 / 102,693 行；`web/tests` 187 文件 / 28,118 行（Playwright 179 个 spec、Vitest 74 个文件）。

| 项目 | 文件数 | 行数（粗计） |
|---|---:|---:|
| Scada.Core | 166 | 12,188 |
| Scada.Protocols | 7 | 1,113 |
| Scada.Data | 187 | 69,390 |
| Scada.Collector | 55 | 7,585 |
| Scada.Engine | 97 | 19,884 |
| Scada.Server | 223 | 37,801 |
| Scada.Gateway | 4 | 491 |
| Scada.Gateway.Host | 9 | 846 |
| Scada.ScriptWorker | 8 | 720 |
| Scada.Desktop | 44 | 5,360 |

> 行数为 `Get-Content | Measure-Object -Line` 粗计（含空行与注释），仅用于趋势对比，不作 LOC 口径考核。

## 2. 后端测试声明数

| 测试项目 | 文件数 | 行数 | 测试声明（`[Fact]/[Theory]/[Test]/[TestCase]`） |
|---|---:|---:|---:|
| Scada.Core.Tests | 27 | 1,860 | 129 |
| Scada.Protocols.Tests | 4 | 498 | 38 |
| Scada.Data.Tests | 11 | 874 | 35 |
| Scada.Collector.Tests | 50 | 6,862 | 248 |
| Scada.Engine.Tests | 75 | 11,651 | 534 |
| Scada.Gateway.Tests | 10 | 1,257 | 70 |
| Scada.Server.Tests | 149 | 24,013 | 749（含本次新增 `ApiContractTests` 2 个） |
| Scada.Desktop.Tests | 24 | 1,892 | 138 |
| **合计** | 351 | 49,081 | **1,939**（Theory 展开后实际执行数更高） |

## 3. 构建基线

| 项 | 结果 |
|---|---|
| 命令 | `dotnet build Scada.sln -c Release --no-restore -p:SuppressTfmSupportBuildWarnings=true` |
| 结果 | 0 警告 / 0 错误 |
| 全量构建耗时（首次/干净还原后） | 约 85 s（8 核开发机，冷启动） |
| 增量构建耗时 | 约 18 s |
| 已知环境坑 | ① 仓库 `global.json` 固定 `10.0.401`，本机缺失时需在仓库目录外执行 `dotnet`（否则 SDK 解析失败）；② `System.CodeDom 6.0.0` / `System.IO.Packaging 8.0.1` 的 buildTransitive 警告在 net10.0 下会被当错误，必须传 `-p:SuppressTfmSupportBuildWarnings=true` |

本次改动后定向验证（2026-12-19）：

| 范围 | 结果 |
|---|---|
| `Scada.Core.Tests` 全量 | 206 通过 / 0 跳过 / 0 失败，603 ms |
| `Scada.Collector.Tests`（`CollectorErrorClassifierTests` + 新增测点值元数据用例） | 17 通过 / 0 失败，588 ms |
| `Scada.Server.Tests` `ApiContractTests` | 2 通过 / 0 失败，134 ms |
| `Scada.Engine.Tests`（`CalcJob*` + `DeviceAcquisitionPath*`） | 31 通过 / 0 失败，约 9 s |
| `Scada.Server.Tests`（`LocalizationTests` + `HardeningTests` + `AuthorizationTests` + `Validation*`） | 49 通过 / 0 失败，3 m 50 s |
| `Scada.Server.Tests` 全量（错误体统一迁移后） | 872 通过 / 1 失败（既有 `EndpointWriteClassificationTests` 元数据缺口，已修复）/ 0 跳过，873 总计，30 m 38 s |
| 迁移后定向回归（`EndpointWriteClassificationTests` + `TraceabilityApiTests` + `KioskPlaylistTests` + `ApiContractTests`） | 22 通过 / 0 失败，15 s |
| `node tools/ci/check-architecture.mjs` | 通过（10 个 src 项目引用白名单 + 3 个项目 UTC 检查） |
| `node tools/ci/check-test-projects.mjs` | 通过 |
| i18n 对照表 | 补齐 54 条后端提示英文翻译（含本次新增的 API 版本提示，其余 53 条为对照表门禁暴露的历史欠账），`EveryUserFacingBackendMessageHasAnEnglishTranslation` 通过，`i18n-baseline.json` 维持 632 条上限不变 |

> 未在本机执行：全量 8 个后端测试项目（CI 的 `backend-fast` / `backend-server` 会跑）、`web` 的 `npm ci` / `vue-tsc` / `vitest` / Playwright（本机缺 `node_modules`）。

## 4. 运行时与容量基线

> 状态：**待补**（需要真实站点数据或 R3-5 的长稳/压测环境）。下列字段为后续统一采集口径，补齐后回填：

| 指标 | 口径 | 目标/现状 |
|---|---|---|
| 采集吞吐 | 每设备点数 × 周期，100 台 × 200 点 × 1 s 下的 CPU/内存 | 待测 |
| 历史写入 | 写入行/秒、Spool 积压与回放耗时 | 待测 |
| 历史查询 P95 | 24 h 单点趋势、7 天聚合曲线 | 待测 |
| 报警风暴 | 1,000 事件/秒下的端到端延迟与丢弃率 | 待测 |
| 启动耗时 | 空库初始化 / 含 100 万历史行的启动 | 待测 |
| 备份/恢复 | 完整备份体积、verify 与 restore 耗时 | 待测（可用 `tools/Scada.BackupTool` 演练） |

已有容量规划依据见 `docs/history-capacity.md`。

## 5. 复现步骤

```powershell
# 在仓库目录外执行（绕开 global.json 对 10.0.401 的固定要求）
dotnet build D:\code\scada\Scada.sln -c Release --no-restore --nologo -p:SuppressTfmSupportBuildWarnings=true
dotnet test  D:\code\scada\tests\Scada.Core.Tests\Scada.Core.Tests.csproj -c Release --no-build --nologo

# 架构与清单门禁
node D:\code\scada\tools\ci\check-test-projects.mjs
node D:\code\scada\tools\ci\check-architecture.mjs
```

```powershell
# 前端（需网络执行 npm ci）
cd D:\code\scada\web
npm ci
npm run build
npm run test:unit
npm run api:types:check
```

## 6. 更新记录

| 日期 | 变更 |
|---|---|
| 2026-12-19 | 首次建立基线（M0 / R1-1 / R1-2 改动后测量） |
| 2026-12-20 | 评审项 38 网关宿主、会话、配置缓存与升级：新增 `GatewayHostHealth`/`GatewayFacet` 五态（进程活着、配置可用、采集有效、上传畅通、允许下发分别判定并带原因），网关随心跳与 `status.json` 上报、中心按当前会话记入 `GatewayAdminInfo.Health` 并在断连/会话释放后保守推算，前端列表与详情分别展示五态；网关每次确认配置写脱敏 `last-confirmed.json`，`--ValidateUpgrade=true` 目标机预检与运行时共用驱动/配置校验并在部署脚本停服前执行（失败不停服、不留快照），`Wait-GatewayLeaseReleased` 等旧进程释放 `gateway.db.lock` 才切换、`Wait-GatewayStatus` 校验状态新鲜度与 `processAlive`；配置应用失败保留最后一次确认的配置、未上传队列与命令记录（升级后驱动加载失败只暂停采集并上报原因，回退旧程序离线恢复）；令牌轮换双阶段（第一阶段登记待生效密钥、宽限期默认 86400 秒不清会话，新密钥首次认证转正并作废旧密钥，支持取消，迁移 `AddGatewayKeyRotation`），管理面暴露 `KeyRotation` 阶段；新增 `GatewayHostResilienceTests` 5 例、更新/新增 `GatewayCenterTests` 轮换与五态用例、扩充 `Test-GatewayUpgrade.ps1`；验证结果：`Scada.Gateway.Tests` 100/100 通过、`Test-GatewayUpgrade.ps1` 通过、`GatewayCenterTests`+`GatewayManagementTests` 82/83（1 例并行会话离线缓存用例在负载下超时，单跑 1/1 通过）、后端提示英文对照增补（`i18n-baseline.json` 清理已翻译条目）、前端 `i18n-check`/`vue-tsc` 通过；E2E 未在并发环境运行 |
| 2026-12-20 | 评审项 06 新增协议脱敏样本库（`tests/fixtures/protocol-samples/`，12 文件 119 条）、`tests/shared/ProtocolSamples.cs`、两份 `ProtocolSampleTests` 与 `ProtocolCapabilityTests`；四路径覆盖与缺口见 `docs/quality/protocol-acceptance-matrix.md`；验证结果：`Scada.Protocols.Tests` 68 通过、`Scada.Collector.Tests` 458 通过、`protocols.test.ts` 7 通过；`ProtocolCapabilityEndpointTests` 被并发改动的 Config 迁移阻断，全量 `vue-tsc`/`i18n-check` 被并发改动报错阻断 |
| 2026-12-20 | 评审项 27 完成发布检查分类（`ScreenIssueCategories`）、发布前提示（单位不一致/隐藏控件动作/受权限限制跳转）、版本比较控制动作突出、运行端过期/坏质量/仿真角标与失效操作拦截；验证结果：`ScreenPublicationTests` 10/10 通过（含新增 2 个用例）、画面/控制/权限筛选集 111/112 通过（1 例 SignalR 快照用例在并发会话重建 `Scada.Data.dll` 时失败）、前端 `vitest` 76 文件 355 用例通过、改动文件 `eslint` 通过；全量 `vue-tsc`/`i18n-check` 被并发会话在途改动阻断 |
| 2026-12-20 | 评审项 42 完成备份恢复抽查、站点恢复清单与容量临时空间预留：新增 `docs/recovery-checklist.md` 与示例清单 `docs/examples/recovery-checklist.example.json`；`RecoveryChecklistBuilder`（`RecoveryChecklist.cs`）合并站点清单与部署设置输出 7 项清单（站点配置位置/凭据保管责任人/驱动包/网关身份/数据库/归档目录/许可处理方式）与 `RemainingDeployment`；`BackupSpotCheckRunner`（`BackupSpotChecks.cs`）在恢复演练后抽查历史趋势（最新 raw 采样点回看 1 小时）、签批报告（优先已批准；xlsx/pdf 哈希、CMS 分离签名、审批清单重算与签名，与在线 `ReportSigner`/`ReportSigningEndpoints` 共用 `ReportSignatureVerifier`/`ReportApprovalManifest`）、完整 SN 链路（已确认记录与值快照、同 CycleId 尝试成功/已确认/已关闭/无失败、配置库 `TraceabilityJob` 存在、扫码来源须有 Triggered 扫码流水）、画面/权限（有画面须有发布版本、用户数 > 0、无孤儿角色分配），无样本跳过不算失败；`FindLatestDataTs` 给出恢复到的数据时间点；`BackupDrill`/`RestoreReport` 追加 `DurationMs`/`DataThroughTs`/`DeploymentRemaining`；`HistoryCapacity`/`HistorySizingPlan` 计入备份暂存与恢复临时空间（`DataFootprintBytes`/`BackupStagingBytes`/`RestoreTempBytes`/`TempSpaceBytes`/`TempSpaceOnHistoryDiskBytes`，仅同盘部分扣减），新增 `history_temp_space_low` 告警与 `scada_history_data_footprint_bytes`/`scada_history_temp_space_bytes`/`scada_history_temp_space_on_history_disk_bytes` 指标；`Scada.BackupTool` 新增 `drill` 命令并为 `drill`/`restore` 增加 `--report` JSON 验收记录；验证结果：`Scada.Engine.Tests`（`RecoveryChecklistTests`/`SystemWatchTests`/`HistorySizingPlanTests`）18 通过 / 0 失败，`Scada.Server.Tests`（`BackupSpotCheckTests`/`BackupServiceTests`/`BackupPipelineTests`）29 通过 / 0 失败，`Scada.BackupTool` Release 构建通过；空白测试机实操验收需在真实站点备份上按 `docs/recovery-checklist.md` 执行并留档 |
| 2026-12-20 | 评审项 41 三库迁移前备份统一为 SQLite 在线备份（`pre-migrate-config-*` / `pre-migrate-runtime-*` / `pre-migrate-history-<文件>-*`，按前缀各保留 5 份，备份失败中止迁移）；CI 模型漂移检查补 `HistoryDbContext` 并区分“迁移数量体检”与“模型差异检测”两种检查；`AuditOutboxHealthSnapshot` 新增 `PendingCount`/`OldestPendingTs`，健康告警带积压条数与最老写入分钟数，`/metrics` 新增 `scada_audit_outbox_pending`、`scada_audit_outbox_oldest_pending_timestamp_seconds`、`scada_audit_outbox_oldest_pending_age_seconds`；新增 `DatabaseUpgradeDrillTests`（两套旧版本检查点：升级→核对设备/测点/用户区域/报警规则/画面版本/未完命令/指定历史片段→回滚点核对→完整备份/校验/恢复演练/还原后再核对）、`PreMigrationBackupTests`、`AuditOutboxTests.BusinessCommitSurvivesUnwritableAuditThenRecoveryWritesExactlyOneAudit` 与 `AuditOutboxHealthTests.WarningCarriesOldestPendingBacklogAgeAndCount`；跨库约定与演练说明见 `docs/quality/data-upgrade-drill.md`；验证结果：`Scada.Data.Tests` 筛选集 12/12 通过（含新增 2 用例），`Scada.Engine.Tests` 的 `DatabaseUpgradeDrillTests` 2/2 通过（earliest 与 previous 两个检查点），`Scada.Server.Tests` 的 `AuditOutboxHealthTests` 4/4 通过 |
| 2026-12-20 | 评审项 31 完成桌面诊断清单（`DesktopRuntimeStatusStore` + `DesktopDiagnostics`：客户端/WebView2/站点/角色/最近心跳/失败原因与处理建议，托盘「导出诊断清单…」与 `--export-diagnostics [--output]`，不含密码密文/令牌）、WebView2 探测区分未安装/损坏并给出标准用户处理建议、断网启动重试覆盖层增加处理建议、主备切换/重登恢复原页面（`FailoverNavigation`）并由前端 `failoverRecovery` 只读重查待处理控制、更新包安装/升级/回滚前核对发布者（`Scada.Desktop`）/版本/文件 SHA-256 与清单外文件且失败保留 current 可启动版本；验证结果：`Scada.Desktop.Tests` 195/195 通过（新增 19 个诊断/切换/离线/心跳/注入用例）、`failoverRecovery.test.ts` 5/5 通过、`pendingApprovals.test.ts` 4/4 通过、`Test-DesktopDeployment.ps1`（发布者/版本/篡改/清单外/回滚目标损坏均被拒绝且 current 不变）通过、改动文件 `eslint` 与定向 `vue-tsc` 无报错；全量 `vue-tsc`/`i18n-check` 与 `Scada.Core` 构建被并发会话在途改动阻断（本项以 `-p:WarningsAsErrors=nullable` 绕过仅用于验证 Desktop 构建） |
| 2026-12-20 | 评审项 30 完成前端大数据量、弱网与页面状态：测点表可视区渲染（`useVirtualRows`，200 行/页最多渲染 21 行）、报警历史页 `hpage/hsize` 写回地址栏、趋势按容器像素宽度降采样（`pixelSampling`/`trendChart.pixelWidth`）、画面订阅分帧合并（`frameBatcher`）、统一 `pagePresence` 状态（新增 `disconnected`/`refreshing` 与 `window.__scadaHubDiagnostics`）、测点表未提交输入 `sessionStorage` 草稿与断网重连自动补拉、`SystemView` 拆为 `el-tabs` 异步面板（`SystemUsersPanel`/`SystemLogsPanel`/`SystemHealthPanel`/`AccessManagement`）；新增验收用例 `web/tests/web-weak-network.spec.ts`（5,000 测点 / 8,000 报警 / 8,000 历史点 / 20 轮切页与断网重连，内存 API 替身 + 模拟 SignalR）与说明 `docs/quality/web-weak-network-acceptance.md`；验证结果：验收两用例在 msedge 通过（首屏均值 报警 4,861 ms、趋势 2,431 ms、画面 1,156 ms、测点表 930 ms，断网恢复 1,983 ms，测点搜索 1,215 ms，报警未确认筛选 4,424 ms，JS 堆 50–267.3 MB，订阅 20/20 轮回收），`vitest` 82 文件 394 用例、`vue-tsc -b`、`i18n-check`、`npm run build`（含 `bundle-check`）、改动文件 `eslint` 通过；依赖隔离 `dotnet` 服务的既有 E2E 因本机并发负载启动超时未运行 |
| 2026-12-20 | 评审项 40 高可用、见证租约与接管核对：`/api/ha/status` 追加 `qualification`/`control`/`replication`/`pending`/`historyBacklog` 五个独立分面与 `takeovers`；新增 `HaPreflightService` 与 `GET /api/ha/preflight`（对等连接保护、共享密钥长度、密钥环证书与哨兵、见证目录、状态目录，生产启动时评估并写告警日志）；新增 `HaTakeoverJournal`（`StateDir/takeover-log.json`，50 条原子写入）按原因分类记录最后同步位置、恢复耗时、可能缺失窗口 `gapFromTs→gapToTs` 与首次业务写入 `firstWriteTs/firstWriteTable/firstWriteWatermark`；`PromoteAsync` 先安装变更触发器并写接管记录再置主机，失败则保持备机下一拍重试；`TakeoverReviewService` 新增 `POST /api/ha/takeover-review/commands/{id}/verify` 由授权人员逐条核对结果未知控制命令（仅追加 `OperationLog`，不改命令状态、不重发、不续跑，`unresolved` 保留未决，已确认再次提交 409）；运维页展示五个分面、接管记录与部署预检，系统页接管核对区新增逐条核对按钮与已核对计数；`docs/high-availability.md` 补充说明；验证结果：`HaPreflightTests` + `HaTakeoverJournalTests` 7/7 通过、`TakeoverReviewHistoryTests` 通过、`HaTakeoverSimulationTests` 1/1 通过（真实双进程 + TCP 代理，覆盖网络分区、见证不可用、主机进程退出后自动接管与原主机重新上线，验证单一写入方、恢复时间、缺失窗口、首次写入闭合与部署预检）、`HaClusterTests` 含新增分面与接管记录断言通过；前端 `i18n-check`、改动文件 `eslint`、`vue-tsc --noEmit -p tsconfig.app.json` 通过，`contract.ts` 重新生成且覆盖 205/205；`LocalizationTests` 与真实仓库全量构建被并发会话在途的 `ConfigDbContext` 待迁移模型改动阻断（`PendingModelChangesWarning`），后端新增 8 条中文提示已手工核对并补入 `messages.en-US.json`；双机模拟为单机多进程共享仲裁目录，非真实双机网络与磁盘故障 || 2026-12-21 | 评审项 09 追加限制 SignalR 重连期间内存增长：`web/src/realtime/hub.ts` 对齐缓存由 `TagValue[]` 改为按测点合并的 `Map<number, TagValue>`（每测点仅保留最新有效值，沿用来源/代次/序号/时间戳比较，丢弃旧连接迟到/回退值）；快照对齐总时限 15 秒，超时记录 `lastError`/`snapshotTimeoutCount` 并进入 `disconnected` 错误状态后 5 秒自动重连恢复；缓存上限 `max(100000, 活跃测点×50)` 条与测点数兜底上限，超限清空缓存、推进纪元丢弃旧快照响应并重新拉取 `Snapshot`；`hubDiagnostics()` 增加 `bufferedValues`/`bufferedUpdates`/`bufferedMerged`/`lastRecoveryDurationMs`/`lastRecoveryMergedCount`/`lastRecoverySnapshotRequests`/`lastRecoveryResyncCount`/`snapshotTimeoutCount`/`bufferLimitResyncCount`/`lastError` 并输出恢复日志；`onreconnecting`/`onreconnected`/`onclose`/`retire`/`releaseTags` 清理定时器、Map 与水位；报警/画面发布事件不入缓存仍独立分发；新增 `web/tests/hub-reconnect-buffer.spec.ts` 6 例与说明 `docs/quality/web-reconnect-buffer.md`；验证结果：`hub-reconnect-buffer.spec.ts` 6/6 通过、`hub-recovery.spec.ts` 18/18 通过、`vue-tsc --noEmit -p tsconfig.app.json` 通过、改动文件 `eslint` 0 error/0 warning、`i18n-check` 通过（6029 keys/388 files） |
| 2026-12-21 | 评审项 A-04 防止损坏的审计记录被直接删除：配置库新增 `AuditDeadLetter` 隔离表（迁移 `AddAuditDeadLetters`）；`AuditOutboxDrainer` 将损坏行移入隔离区与删除原发件箱行放在同一事务提交（隔离写入失败整体回滚、原行保留），全损坏批次按成功收口不阻塞后续；新增 `AuditDeadLetterService` 修复重放（沿用原发件箱行号作幂等键，重复重放/写后崩溃不产生第二条日志）；`AuditOutboxHealthSnapshot` 增加 `DeadLetterCount/OldestDeadLetterTs`，`audit_outbox_dead_letters` 告警在存在未处理损坏记录时持续显示；新增仅系统管理权限可访问的 `GET /api/audit-dead-letters` 与 `POST /api/audit-dead-letters/{id}/replay`，`contract.ts`/`contract-coverage.json` 重生成（244/612），补充 3 条英文翻译；验证结果：隔离工作树 `AuditOutboxTests` 18/18、`AuditOutboxHealthTests` 6/6、`AuditDeadLetterApiTests`/端点注册/写分类 9/9 通过，`ConfigDbContext` 无待迁移差异；`ModelConfigurationTests` 配置计数为并行会话既有失败（111 vs 113） |
| 2026-12-21 | 评审项 15（第二轮）强化点动租约持久化异常处理：`MomentaryControlService` 新增持久化状态与异常快照（`Persisted`/`PendingSync`/`SyncFailed`/`ReleasePending`/`ReleasedRowCleanupPending`），`MomentaryResult.PersistenceOk` 区分设备结果与持久化结果；租约创建失败不发送按下；激活条件更新失败保留内存租约、上报 `momentary_lease_persistence_failed` 并后台对账（恢复后补建/纠正行）；删除失败登记 `_cleanupPending` 保留异常并重试清理，不影响设备释放但阻止同测点新点动；重启识别 `Starting` 未完成租约并补写释放；恢复/孤儿对账后台单飞不阻塞释放投递；修复新建租约与后台对账竞态及快照发布竞态；接口/画面/值班交接展示持久化异常状态并补齐中英文文案与英文对照；新增 `MomentaryPersistenceTests` 8 例；`MomentaryPersistenceTests` 8/8、`FullyQualifiedName~Momentary` 38/38、前端 `i18n:check`/`eslint`/`vue-tsc` 通过；`LocalizationTests` 被并行会话既有基线过期项阻断 |
| 2026-12-21 | 评审项 16 新增长时间运行与故障注入测试项目 `tests/Scada.Endurance.Tests`（7 个指定用例：长时采集/网络中断/数据库故障/历史恢复/报警洪水/网关恢复/控制生命周期 + 共享档位与监视基座）：定义小型 10 设备/1000 测点/2 Web/500 归档/8h、中型 50/10000/10/5000/72h、大型 200/50000/30/20000/168h 三档规模与进程异常退出/数据丢失/重复控制/死锁/数据库恢复/网络重连/内存增长/CPU/页面延迟 P95/异常可追踪验收门，另设提交检查用 regression 冒烟档；`Scada.sln` 加入新项目、`Scada.Engine` 开放 `InternalsVisibleTo`；`ci.yml` 新增 `endurance-regression` 作业，新增夜间/发布前工作流 `.github/workflows/endurance.yml` 与 `tools/ci/run-endurance.ps1`（固定自托管 runner 标签）；`tools/ci/check-test-projects.mjs` 扩展校验长时项目登记与定时工作流；新增方案文档 `docs/quality/endurance-testing.md`；验证结果：regression 冒烟档 10/10 通过（连续 3 次，构建 0 警告 0 错误），`check-test-projects.mjs` 通过；正式 8h/72h/168h 档需在固定测试机标定后回填正式标准 |
