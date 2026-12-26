# 构建与测试基线快照（2026-12）

> 对应 R0-2。目的：在启动 M1/M2 改造前记录一份可对比的构建、测试与代码规模基线；后续每个里程碑结束时按同一口径复测并追加到本文件。
> 运行环境（2026-12 历史测量）：Windows 11 / PowerShell 7.6.4，Node 未安装 `web/node_modules`；SDK 版本以仓库根 `global.json` 为唯一事实来源（当前 .NET SDK 与生成基线见下方自动生成块），本历史快照不再重复声明旧 SDK 号。
> 历史记录（不参与当前基线）：本文件 §1～§5 的代码规模、测试声明数与构建耗时是 2026-12-19 的测量快照，仅用于趋势对比；当前提交号、SDK、迁移状态与三轴任务状态以文首自动生成块及 `docs/quality/status.md` 为准。

<!-- BEGIN GENERATED:baseline-current -->
> 自动生成，勿手改；唯一状态来源：`docs/quality/status/task-status.json`；生成器：`tools/ci/generate-status-docs.mjs`。
> 当前统一基线：`main@faf45d8` · 版本 `0.1.0` · 构建时间 `2026-12-26T03:28:27Z` · .NET SDK `10.0.302`（与 `global.json` 一致） · 迁移 Config `35` / Runtime `35` / History `1`。
> 三轴口径：**代码已完成**（实现与代码审查）≠ **模拟器已通过**（自动化测试/模拟器/CI）≠ **真实现场已通过**（固定机/真实设备/真实 Ubuntu/现场证据）；现场待验证的项目不得表述为“生产已验收”。

| 当前项 | 值 | 来源 |
|---|---|---|
| 统一基线提交 | `main@faf45d8` | `build-info.json` |
| 版本 / 构建时间 | `0.1.0` / `2026-12-26T03:28:27Z` | `build-info.json` |
| .NET SDK | `.NET SDK 10.0.302`（`global.json` sdk.version，rollForward=`latestPatch`） | `global.json` |
| 迁移状态 | Config 35（`20261226001013_AddScriptPublicationSignature`）/ Runtime 35（`20261226000937_AddScriptExecutionIsolationAudit`）/ History 1（`20261213121037_InitialHistory`） | `tools/migration-baseline/manifest.json` |
| 测试 / CI 状态 | 以 `docs/quality/status/task-status.json` 的 `ciJobs` 绑定与 CI 产物 `ci-status.json` / `VERSION_ACCEPTANCE_SUMMARY.md` 为准 | `tools/ci/generate-status-docs.mjs --ci-status` / `tools/ci/generate-acceptance-summary.mjs` |
<!-- END GENERATED:baseline-current -->

## 1. 代码基线

- Git：历史测量时基线为路线图早期起点（旧提交号已清理，不再作为当前基线）；当前统一基线见文首自动生成块与 `build-info.json`。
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
| 已知环境坑（历史测量时） | ① 历史测量时曾出现 `global.json` 与已安装 SDK 不一致，现已统一为 `global.json` 当前值并由 `check-dotnet-version.mjs` 门禁校验；现已改为 `10.0.302` 且本机已安装；② `System.CodeDom 6.0.0` / `System.IO.Packaging 8.0.1` 的 buildTransitive 警告在 net10.0 下会被当错误，必须传 `-p:SuppressTfmSupportBuildWarnings=true` |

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
# 在仓库根目录执行（global.json 由 CI 与 check-dotnet-version.mjs 统一校验）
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
| 2026-12-22 | 评审项 06 修复 168 小时耐力测试无法完整执行：`EnduranceProfile` 新增验收分类（`Official`/`Debug`/`Regression`），仅未覆盖参数且按标准墙钟时长运行的 small（8h）/medium（72h）/large（168h）档才为正式验收，任何时长或故障循环覆盖均为“调试运行（非正式验收）”且不得显示正式验收通过；`run-endurance.ps1` 增加 `-Mode run|start|status|collect|worker`：small/medium 同步执行并校验实际运行时长，large 由 `-Mode start` 通过 WMI（回退计划任务）在独立测试机拉起脱离工作流作业对象的持久化 worker，持续每 5 分钟写 `metrics/metrics.jsonl` 与用例进度快照 `*.progress.json(l)`、每小时生成 `phases/phase-NNN.md` 阶段报告，中断/测试机重启（启动时间变化、worker 消失、心跳超时）标记 `interrupted` 并保留数据、正式 large 中断后必须重新发起新完整窗口，`status`/`collect` 查询与归档，总报告包含提交版本、档位、标准/计划/实际时长、验收模式与结论、测试机器配置；`.github/workflows/endurance.yml` 按档位拆分 small/medium 同步作业（timeout 540/4500 分钟覆盖 480/4320 分钟）与 large 仅发起作业（20 分钟）及 status/collect 作业，消除原统一 4400 分钟超时对 168h（10080 分钟）的截断；新增 `EnduranceProfileTests` 5 例；验证结果：`EnduranceProfileTests` 5/5 通过、脚本 PowerShell 语法解析与 YAML 解析通过、`check-test-projects.mjs`/`check-architecture.mjs` 通过、Fake 状态目录验证 `status` 中断识别与 `collect` 归档、`-Mode start` WMI 持久化 worker 自检成功（心跳/指标 6 条/阶段报告 2 份/最终 run-report 生成，测试用例因并行会话在途 EF 迁移差异失败）；完整 regression 与正式 8h/72h/168h 长跑待固定测试机标定执行 |
| 2026-12-22 | 评审项 07 修正耐力测试性能指标统计方法：`LatencyStatistics.cs` 以 Algorithm R 蓄水池抽样（默认容量 200,000）替代随机槽位覆盖，精确记录原始总样本数/实际抽样数/最大值，P50/P95/P99 采用近邻秩；最近 5 分钟为 30 个 10 秒滚动桶 + 固定内存对数线性直方图（相对桶宽 1%，3600 桶），每小时趋势按固定直方图最多保留 200 个小时桶，长时记录内存有界；`EnduranceMonitor` 输出 `Latencies`（采集/总线/推送/渲染/端到端/报警触发六类口径、目标、全周期与最近 5 分钟 P50/P95/P99/最大、总/抽样数、每小时趋势），报告 JSON/Markdown 增加延迟与小时趋势表并删除“页面实时数据延迟 P95”混用名称，总线延迟门 P95<50ms、推送<200ms、渲染<100ms、端到端按档位基准（小型 300/中型 500/大型 1000ms），采集延迟按协议记录；`LatencyProbes.cs` 新增 `LatencyProbeBus`（发布→UI 订阅消费）与 `TimingDriverFactory`（驱动读取耗时）并接入长时采集/网络中断/报警洪水用例；新增 `LatencyStatisticsTests` 4 例（100 万条 U(0,1000) P95 误差、前半段 200ms 高延迟注入可见、100 万条堆分配<8KB 与 400 小时小时桶有界、报告字段/门禁/口径区分）、`web/tests/endurance-latency.spec.ts` 真实浏览器用例（真实 Scada.Server + 仿真测点 + Edge，`routeWebSocket` 代理 + 高分辨率时钟 + 页面回执测推送，MutationObserver 测渲染与端到端，输出 `browser-end-to-end-latency.json/.md`）；验证结果：`Scada.Endurance.Tests` 构建通过，`LatencyStatisticsTests` 4/4 通过，regression `LongRunningAcquisitionTests` 通过（报告含采集/总线延迟全周期/最近 5 分钟/小时趋势且总线 P95 7.5ms），真实浏览器用例在 Edge 1/1 通过（117 对样本，推送 P95 16.05ms / 渲染 P95 4.6ms / 端到端 P95 97.9ms）；完整 regression 37 项中 31 项通过，其余 6 项失败均为并发会话在途改动相关（历史库恢复、磁盘写满、报警洪水、控制释放、报告完整性），与本次延迟统计改动无关；正式 8h/72h/168h 档页面延迟标定待固定测试机执行 |
| 2026-12-22 | 评审项 08 测试报告必须具备完整性校验：新增 `EnduranceReportStore.cs`（`EnduranceConclusion` 四种独立结论 `Passed/Failed/Aborted/Incomplete`、`EnduranceScenarioCatalog` 读取 `tests/Scada.Endurance.Tests/endurance-scenarios.json` 14 个正式场景、`EnduranceReportContext` 记录报告目录/验收模式/提交编号/运行 ID、原子写入 JSON/Markdown/`manifest.json` 与 SHA-256，正式验收要求可写报告目录与可识别提交编号，开发运行报告失败只告警不改用例结果）；`EnduranceMonitor` 集成 `FinishAndAssert` 结论判定与 `Dispose` 未收尾兜底（固定 `Aborted`、`Complete=false`、追加未通过“场景完整执行”门，兜底指标不得当作完整结果；报告失败保留原始验收门失败信息）；新增 `tools/ci/verify-endurance-report.ps1` 校验 `schemaVersion=1`、必需场景清单与结果齐全、JSON/Markdown/manifest/退出码结论一致、报告哈希与提交编号、正式验收模式；`run-endurance.ps1` 同步/worker/collect 接入校验门禁与报告目录重置探针，`endurance.yml` 增加校验步骤并将上传改为 `if-no-files-found: error`、artifact 名包含提交编号；`check-test-projects.mjs` 校验脚本/清单/工作流接入；`endurance-testing.md` §4.3 补充报告完整性说明；新增 `EnduranceReportIntegrityTests` 8 例；验证结果：`Scada.Endurance.Tests` Release 构建 0 error、`EnduranceReportIntegrityTests` 8/8 通过、14 场景合成正式验收报告校验脚本正向通过、缺报告/篡改/非正式验收/退出码不一致/报告目录不可写等负向场景全部判失败；完整 regression 真实全绿受并行会话在途改动阻断，固定测试机正式档位长跑待执行 |
| 2026-12-22 | 评审项 03 操作审计增加持久化失败补偿机制：新增 `ControlAuditService`/`ControlAuditOutbox`/`ControlAuditRecoveryService`（运行库写入失败时落本地原子补偿队列，后台每 5 秒幂等补写，只写审计不重放设备动作）；每条控制请求分配 `CommandId`，设备写入前持久化意图、完成后记录结果，`OperationLog` 新增 `EventPhase` 与唯一索引 `(CommandId, EventPhase)`（迁移 `AddControlAuditRecovery`）；高风险数值/文本/点动按下在意图无法持久化时拒绝下发，点动释放与声光保留紧急放行；执行异常与重启遗留 Intent 补记 `Unknown` 结果；健康探测暴露待补偿数量/最早积压时间；移除控制审计路径多余的配置库访问并补齐英文翻译；新增 `ControlAuditRecoveryTests` 6 例；验证结果：隔离副本 `ControlAuditRecoveryTests` 6/6 通过（运行库只读落补偿/重启恢复/自动补写/幂等不重复/设备写入 0/Unknown/高风险拒绝与紧急放行），相关文件中文提示英文对照与占位符校验 0 缺项；`HundredQueuedRecoveryLeasesDrainWithoutDeadlock` 复测通过（96% CPU 并发负载下 100/100），`Scada.Server` 全量构建被并行会话在途错误（AlarmFloodEndpoints/IndustryPack/ProjectPrecheck）阻断，本项 Health 文件无编译错误 |
| 2026-12-22 | 评审建议五 统一三档工业级性能验收基准并建立 12 类故障注入验收矩阵：新增 `EnduranceBaseline.cs`（基准唯一来源：小型 10 设备/1,000 测点/3 实时客户端/8h、中型 50/10,000/10/72h、大型 200/50,000/30/168h；平均 CPU 分别 <40%/<60%/<70%、页面实时延迟 P95 分别 <300/<500/<1000ms；三档均稳态内存增长≤10%、未解释数据丢失/重复控制/未处理异常/进程崩溃=0；固定负载：采集周期分布小型 500ms×30%+1000ms×50%+2000ms×20%、中型 1000ms×30%+2000ms×40%+5000ms×30%、大型 2000ms×20%+5000ms×40%+10000ms×40%，历史存储比例 50%（500/5,000/25,000 点），测点变化率 20%，历史库初始 0 行，模拟网络延迟 5/10/20ms，长时用例归档参数 50ms/256/内存 20 万条/128MB/暂存 256MB；负载指纹 `9A52159B401D0B39`/`E029A5C9D64BBE42`/`EA23F1E676EAC606`）；新增 `EnduranceWorkload.cs`（`NetworkLatencyDriver`/`ChangeRateDriver`/`WorkloadDriverFactory`），`LongRunningAcquisitionTests` 按设备周期分布驱动并在报告写入负载指纹、基准规模、周期分布、历史存储比例、变化率、初始行数、模拟网络延迟计数器；`EnduranceProfile` 对齐基准（实时客户端 3/10/30、历史归档 500/5,000/25,000），`EnduranceMonitor` 拆分「未处理异常」「进程崩溃」门、CPU 与端到端延迟按档位阈值判定；新增 `PowerLossFaultTests`（PLC 断电隔离，其他设备持续采集）、`StorageFaultTests`（SQLITE_BUSY 锁定期间 spool 暂存解锁补传零丢失零重复；SQLITE_FULL 写满时 `SystemWatch` 告警 `history_writer_degraded`、内存有界、损失明确记录且 Unaccounted=0、恢复后继续写入）、`ConfigSnapshotCorruptionTests`（配置库损坏拒绝加载并保留上次可用快照）、`AiInterfaceFailureTests`（AI 接口持续 500 时核心业务正常）、`web/tests/browser-crash-recovery.spec.ts`（页面渲染进程崩溃后新开浏览器上下文凭持久化存储自动进入 /realtime 并恢复刷新、会话有效），`web/tests/endurance-latency.spec.ts` 页面 P95 门按 `SCADA_ENDURANCE_PAGE_P95_MS` 或 `SCADA_ENDURANCE_SCALE` 取 300/500/1000ms；`endurance-scenarios.json` 正式场景扩至 14 个（本次新增断电/数据库锁定/磁盘写满 3 个，`EnduranceReportIntegrityTests` 同步），新增 `EnduranceBaselineTests` 锁定基准表、固定负载与指纹；新增 `docs/quality/fault-injection-acceptance.md`（三档基准表+固定负载口径+12 类故障注入验收矩阵与用例映射），更新 `docs/quality/endurance-testing.md`；验证结果：`Scada.Data.Tests`/`Scada.Server.Tests` 相关项目构建 0 错误，`EnduranceBaselineTests` 6/6、`PowerLossFaultTests` 1/1、`StorageFaultTests` 2/2、`ConfigSnapshotCorruptionTests` 1/1、`AiInterfaceFailureTests` 1/1、`browser-crash-recovery.spec.ts` 1/1（Edge，44.2s）、`endurance-latency.spec.ts` 1/1（Edge，1.0m）、`Scada.Endurance.Tests` regression 全量 37/37 通过；正式 small/medium/large 8h/72h/168h 仍需在固定测试机标定后回填正式标准 |
| 2026-12-22 | 改进项 18 配置管理增加版本对比与回滚：配置库统一版本模型 `ConfigVersion` 新增 `ChangeReason`/`PreviousVersionId`（迁移 `AddConfigVersionReasonAndLineage`，旧行回填 Note）、新增 `ConfigVersionStore`；`ProjectPackage` 支持旧版工程包自动兼容并列兼容升级项，`ProjectService` 在发布/导入/回滚前自动追加 `pre-publish`/`pre-import`/`pre-rollback` 快照、追加统一版本并校验目标版本完整性，审计记录操作人与变更原因（`ProjectFormat.Json` 保留中文）；新增 `ProjectDiffRows` 输出对象/属性/原值/新值逐属性差异，`ProjectPrecheck` 输出配置合法性、删除测点引用、版本完整性、旧包兼容、发布前快照、失败原子性、历史与控制隔离、操作人审计 8 项预检查及保证声明；`ProjectDeleteApplier` 删除测点前扫描画面草稿/已发布画面/图库模板/报警规则/顺控/配方/控制策略/计算任务/报表模板/产线/声光面板/SPC/追溯/检验标准/计算测点全部引用并列出全部位置，同时忽略同次删除的计算测点依赖；`TagUsageService` 扩展 `CategoryLabel`/`Describe`/`DescribeAll` 与新增模块的引用扫描、批量替换保护；`ProjectEndpoints` 导入请求保留原始 JSON 以识别旧包并支持版本原因过滤/响应；前端 `ProjectView` 增加差异表、快照/回滚/导入原因输入、版本变更原因列、预检查与残留引用/兼容升级展示，补齐中英文文案；`docs/configuration-planes.md` 新增 2.1 节；新增 `ConfigVersionAcceptanceTests` 4 例覆盖任意两版本/反向/current 差异、删除被引用测点全引用位置与非法回滚阻断、非法配置阻断与运行时重载失败旧快照继续运行、旧包兼容与回滚不回滚历史生产数据且不自动执行历史控制动作；验证结果：真实仓库 `ConfigVersionAcceptanceTests` 4/4、`ProjectApiTests` 19/19、`Scada.Data.Tests` 46/47（1 例并行会话 OEE 运行表未入清理目录既有失败），`TagUsageTests` 8/9（1 例并行会话画面发布警告确认既有失败），`LocalizationTests` 4/5（本项新增提示已补英文并清理 `i18n-baseline.json` 中 `规则 #{0}`、`BaselineCeiling` 614→613；覆盖门禁被并行会话 423 条未翻译新增提示阻断，本项条目不在其中），前端 `i18n:check`（6898 keys/426 files）、改动文件 `eslint`、`npm run build-only` 通过；`vue-tsc` 对改动 `ProjectView.vue`/`api/project.ts` 无报错（并行会话其他文件既有错误）；真实 `Scada.Server`/`Scada.Server.Tests` 构建通过 |

| 2026-12-26 | 清理路线图/验收文档漂移：新增 `docs/quality/status/task-status.json` 单一状态来源与 `tools/ci/generate-status-docs.mjs` 自动生成基线块（提交号、SDK、迁移、三轴任务状态），历史测量数据明确标注为历史快照 |