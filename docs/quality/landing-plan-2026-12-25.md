# Scada 改进实施落地步骤（2026-12-25）

> 基线：当前统一基线、SDK、迁移与测试状态由 `tools/ci/generate-status-docs.mjs` 从 `docs/quality/status/task-status.json`、`build-info.json`、`global.json` 与 `tools/migration-baseline/manifest.json` 自动生成（见下方状态块）；本文只保留范围、动作与验收定义，不再手写/重复任务状态。
> 定位：把方案从“问题清单 + 验收标准”转成**可逐批执行、可门禁、可审计证据**的落地合同。本文不声称任何尚未执行项已经完成。

<!-- BEGIN GENERATED:landing-status -->
> 自动生成，勿手改；唯一状态来源：`docs/quality/status/task-status.json`；生成器：`tools/ci/generate-status-docs.mjs`。
> 当前统一基线：`main@faf45d8` · 版本 `0.1.0` · 构建时间 `2026-12-26T03:28:27Z` · .NET SDK `10.0.302`（与 `global.json` 一致） · 迁移 Config `35` / Runtime `35` / History `1`。
> 三轴口径：**代码已完成**（实现与代码审查）≠ **模拟器已通过**（自动化测试/模拟器/CI）≠ **真实现场已通过**（固定机/真实设备/真实 Ubuntu/现场证据）；现场待验证的项目不得表述为“生产已验收”。
> 任务状态汇总：共 72 项；代码已完成 63 项；模拟器已通过 67 项；真实现场已通过 0 项（真实现场通过必须有 `docs/quality/evidence/` 归档证据）。

### 0.1 批次与任务状态（自动生成）

| 任务 / 批次 | 名称 | 代码状态 | 模拟器/自动化 | 真实现场 | CI 门禁 | 证据与说明 |
|---|---|---|---|---|---|---|
| `B0` | B0 迁移基线、文档一致性与版本兼容 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `quality-docs` | `docs/quality/b0-migration-baseline-acceptance-2026-12-25.md`（清单/兼容矩阵/文档门禁与合成检查点通过；真实 N-2/N-1 正式检查点待登记） |
| `B0-T1` | 迁移清单生成器 | 代码已完成 | 模拟器已通过 | 不适用 | `quality-docs` | `tools/migration-baseline/manifest.json`；`tools/migration-baseline/manifest.py`（manifest.py --check 纳入 quality-docs） |
| `B0-T2` | 文档基线校准 | 代码已完成 | 模拟器已通过 | 不适用 | `quality-docs` | `docs/quality/b0-migration-baseline-acceptance-2026-12-25.md`；`docs/quality/build-info.md`（文档提交号/SDK 由生成器与基线门禁统一校验） |
| `B0-T3` | 正式检查点登记 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `quality-docs` | `tools/migration-baseline/compatibility.json`；`tools/migration-baseline/check_compatibility.py`（登记机制与门禁已落地；formalReleases 待正式发布登记） |
| `B0-T4` | N-2/N-1 升级与回退矩阵 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-server` | `docs/quality/p1-17-migration-matrix-acceptance-2026-12-26.md`；`docs/quality/data-upgrade-drill.md`（合成检查点/迁移矩阵通过；真实脱敏库待现场） |
| `B0-T5` | squash 决策 | 代码已完成 | 不适用 | 不适用 | `quality-docs` | `docs/quality/migration-baseline.md`（已记录：保留兼容链，不再 squash） |
| `B1` | B1 登录会话持久化与跨节点撤销 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/quality/b1-session-persistence-acceptance-2026-12-25.md`（7 场景/6 用例与跨节点回归通过） |
| `B1-T1` | 会话存储抽象接口 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/quality/b1-session-persistence-acceptance-2026-12-25.md`（接口与内存替身保持） |
| `B1-T2` | 刷新令牌/撤销持久化模型 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/quality/b1-session-persistence-acceptance-2026-12-25.md`（仅哈希存储、轮换与索引通过） |
| `B1-T3` | 跨节点撤销与 SignalR 治理 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/quality/b1-session-persistence-acceptance-2026-12-25.md`（节点事件总线与连接清理通过） |
| `B1-T4` | 场景验收用例 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/quality/b1-session-persistence-acceptance-2026-12-25.md`（7/7 场景通过） |
| `B2` | B2 前端构建内存与包体治理 | 代码部分完成 | 模拟器已通过 | 不适用 | `frontend` | `docs/quality/b2-frontend-build-acceptance-2026-12-25.md`（契约拆分/4GB 堆/预算/发布解耦已验收；2GB 目标与大数据量 E2E 仍待补） |
| `B2-T1` | 契约拆分 | 代码已完成 | 模拟器已通过 | 不适用 | `api-contract`, `frontend` | `docs/quality/b2-frontend-build-acceptance-2026-12-25.md`（按 tag 生成领域文件与漂移门禁通过） |
| `B2-T2` | 内存与构建稳定性 | 代码部分完成 | 模拟器已通过 | 不适用 | `frontend` | `docs/quality/b2-frontend-build-acceptance-2026-12-25.md`（4GB 统一堆 CI 通过；2GB 内目标未达成） |
| `B2-T3` | 路由与重型依赖隔离 | 代码已完成 | 模拟器已通过 | 不适用 | `frontend` | `docs/quality/b2-frontend-build-acceptance-2026-12-25.md`（重型依赖按需加载与 TS references 通过） |
| `B2-T4` | 包体预算扩展 | 代码部分完成 | 模拟器已通过 | 不适用 | `frontend` | `docs/quality/b2-frontend-build-acceptance-2026-12-25.md`（chunk/预缓存预算已接入；响应覆盖棘轮待补） |
| `B2-T5` | 发布解耦 | 代码已完成 | 模拟器已通过 | 不适用 | `frontend`, `acceptance` | `docs/quality/b2-frontend-build-acceptance-2026-12-25.md`（发布只消费已验收前端产物） |
| `B3` | B3 Linux 服务端矩阵与能力隔离 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `linux-backend` | `docs/quality/b3-linux-platform-acceptance-2026-12-25.md`（Linux 条件编译/能力清单/CI 矩阵通过；真实 Ubuntu 主机验收归 B6） |
| `B3-T1` | Windows 指纹适配化 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `linux-backend` | `docs/quality/b3-linux-platform-acceptance-2026-12-25.md`（Linux 指纹源与条件引用通过；真机 Ubuntu 待现场） |
| `B3-T2` | OutputType 与协议能力清单 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `linux-backend` | `docs/quality/b3-linux-platform-acceptance-2026-12-25.md`（Linux 运行与结构化不支持错误通过；真机待现场） |
| `B3-T3` | CI 矩阵分层 | 代码已完成 | 模拟器已通过 | 不适用 | `linux-backend` | `docs/quality/b3-linux-platform-acceptance-2026-12-25.md`（Linux 可运行子集与 Windows 专属隔离通过） |
| `B3-T4` | 平台能力矩阵文档 | 代码已完成 | 模拟器已通过 | 不适用 | `quality-docs` | `docs/architecture.md`；`docs/linux-gateway-deployment.md`（文档矩阵与运行时能力清单一致） |
| `B4` | B4 跨库一致性与后台故障隔离 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `endurance-regression`, `backend-server` | `docs/quality/b4-consistency-isolation-acceptance-2026-12-25.md`（Worker 熔断/readiness/对账与故障注入回归通过；真实现场主备演练待现场） |
| `B4-T1` | WorkerHealthRegistry | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/quality/b4-consistency-isolation-acceptance-2026-12-25.md`（Worker 分级健康与 readiness 降级通过） |
| `B4-T2` | 统一 CorrelationId 与幂等键 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/quality/interface-semantics.md`（跨库链路关联 ID 与写幂等已覆盖） |
| `B4-T3` | 一致性状态表与对账服务 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/quality/b4-consistency-isolation-acceptance-2026-12-25.md`（3 类只读对账与幂等修复授权通过） |
| `B4-T4` | 故障注入演练 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `endurance-regression` | `docs/quality/fault-injection-acceptance.md`（6 类故障注入通过；真实故障演练归 P1-18/现场） |
| `B5` | B5 正式性能与长期稳定性验收 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `endurance-regression` | `docs/quality/b5-endurance-acceptance-2026-12-25.md`；`docs/quality/p0-21-stability-acceptance-2026-12-26.md`（固定机门槛/采样/回归通过；8h/72h/168h 正式档待固定机执行） |
| `B6` | B6 真实 Ubuntu Gateway 现场验收 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `linux-backend` | `docs/quality/evidence/README.md`；`docs/quality/p0-acceptance-record-2026-12-24.md`（打包/systemd/安装升级回退演练通过；真实 Ubuntu SAT 尚未执行） |
| `B6-T1` | 安装与启动 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `linux-backend` | `docs/quality/evidence/README.md`（安装/启动/systemd 脚本与 CI 演练通过；真机 Ubuntu 待现场） |
| `B6-T2` | 离线与恢复 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `linux-backend` | `docs/quality/evidence/README.md`（离线缓存/重传脚本通过；真实断网演练待现场） |
| `B6-T3` | 升级与可观测 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `linux-backend` | `docs/quality/evidence/README.md`（升级回退与状态上报通过；真机待现场） |
| `B6-T4` | 72 小时连续运行 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `linux-backend` | `docs/quality/evidence/README.md`（执行框架就绪；真实中心+真实 mTLS 72h SAT 待现场执行） |
| `B7` | B7 P1 产品化与现场可运维补齐 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-server`, `backend-fast`, `frontend`, `api-contract`, `quality-docs` | `docs/quality/landing-plan-2026-12-25.md`（各项代码/测试与验收记录齐备；现场准入项待现场完成） |
| `B7-T1` | 协议级现场验收 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-fast` | `docs/quality/protocol-matrix-acceptance-2026-12-26.md`；`docs/quality/protocol-acceptance-matrix.md`（模拟器/样本/fuzz 矩阵通过；真实协议设备验收待现场） |
| `B7-T2` | API 版本与错误模型 | 代码已完成 | 模拟器已通过 | 不适用 | `api-contract`, `backend-server` | `docs/quality/api-compatibility-strategy-acceptance-2026-12-26.md`；`docs/api-changelog.md`（稳定错误码/版本头/幂等/ETag/分页契约与门禁通过） |
| `B7-T3` | 监控告警与诊断包 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-server` | `docs/quality/observability.md`（指标/告警/诊断包自动化通过；真实 OTLP/Prometheus 后端待现场） |
| `B7-T4` | 脚本执行沙箱 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-fast`, `backend-server` | `docs/script-isolation.md`（Worker 隔离/资源上限/策略审计通过；现场低权限账户部署待演练） |
| `B7-T5` | PostgreSQL 生产准入 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `history-postgres-contract`, `backend-server` | `docs/quality/postgresql-production-admission-acceptance-2026-12-26.md`；`docs/postgresql-history-operations.md`（代码/逻辑测试与 PostgreSQL 自动化用例已备；6 项生产可选准入现场证据未采集（readiness 0/6）） |
| `B7-T6` | HMI/趋势/大数据量 | 代码部分完成 | 模拟器已通过 | 真实现场待验证 | `frontend`, `e2e` | `docs/quality/web-weak-network-acceptance.md`；`docs/history-capacity.md`（流式趋势/大表格/弱网已落地；固定机 50,000 测点与 100,000 行真实现场实测待执行） |
| `B7-T7` | 包运行时信任链 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-fast`, `backend-server` | `docs/quality/driver-plugin-lifecycle-acceptance-2026-12-26.md`；`docs/recovery-checklist.md`（签名/验签/回滚自动化通过；现场签名包部署演练待现场） |
| `B7-T8` | CI 测试分层 | 代码已完成 | 模拟器已通过 | 不适用 | `quality-docs`, `code-standards`, `endurance-regression` | `docs/quality/endurance-testing.md`；`docs/quality/fault-injection-acceptance.md`（ci/endurance/release 工作流分层与产物归档已落地） |
| `B8` | B8 P2 条件启动 | 未开始 | 不适用 | 不适用 | — | `docs/quality/landing-plan-2026-12-25.md`（P2 条件项，无客户需求不预投入） |
<!-- END GENERATED:landing-status -->

---

## 0. 执行约定（所有批次通用）

| 约定 | 内容 |
|---|---|
| 批次编号 | `B0`～`B7` 为正式实施批次，`B8` 为 P2 条件启动；每批拆 `Bx-Ty` 任务，每个任务必须有唯一责任文件清单与退出条件 |
| 优先级 | P0 = 正式发布阻断项；P1 = 产品化与现场可运维项；P2 = 需求触发后再启动 |
| 交付策略 | 每任务先交**最小可用版本（MVP）**，跑通门禁后再补全；禁止一次性大改后集中验证 |
| 三层证据门槛 | 任何审计/验收结论必须同时具备：① 代码审查（file:line）② 独立 probe 回放（脚本/用例可重跑）③ 回归（定向 + 相关全量） |
| 修复证据门槛 | 任何缺陷修复必须具备：截图 + 日志 + file:line 源码确认；仅有日志或结论不接收 |
| 批次合同 | 每批按「输入 → 动作 → 产出 → 验收 → 证据归档 → 回滚 → 门禁」七段闭环；未达退出条件不得进入下一批 |
| 提交纪律 | 中文 commit message；每批一个或数个原子提交；提交前跑 `dotnet build Scada.sln -c Release` 与对应批次门禁 |
| 禁止事项 | 不删除已发布迁移链；不手工改 `__EFMigrationsHistory`；不在无正式版本检查点时宣称 N-2/N-1 通过；不用模拟器结果替代真机 SAT |

---

## 1. 现状校准（先对齐事实，再排任务）

方案第 9 节说明“当前分析环境没有可用的 .NET SDK”，**本环境已不具备该限制**：`dotnet --list-sdks` 与 `global.json` 声明的 `.NET SDK 10.0.302`（`rollForward` 策略为 `latestPatch`）一致；因此 B0～B4 的代码改动均可在本机完成编译与定向验证，只有**真机/固定测试机/Ubuntu 实机**类验收需要外部资源。

### 1.1 方案描述与仓库实测对照

| 方案条目 | 实测结论（2026-12-25） | 证据位置 |
|---|---|---|
| P0-1 迁移基线不一致 | **属实**：文档称 Config 3 / Runtime 1 / History 1；源码实为 **31 / 29 / 1**（共 61）。但已有 `analyze.py`、`check_compatibility.py`、`compatibility.json` 与 `docs/quality/data-upgrade-drill.md` 的回滚点/清单基础 | `docs/quality/migration-baseline.md:5-9`、`tools/migration-baseline/analyze.py`（实测 31/29/1）、`tools/migration-baseline/compatibility.json:1-13`、`docs/quality/data-upgrade-drill.md:1-60` |
| P0-1 文档旧 SDK/提交号 | **历史漂移已于 2026-12-26 清理**：当前提交号、SDK 版本、迁移状态与三轴任务状态由 `tools/ci/generate-status-docs.mjs` 自动生成并纳入 `check-baseline.py` / `check-dotnet-version.mjs` / `quality-docs` 门禁；历史验收记录中的旧值仅作历史证据保留并显式标注 | `build-info.json`、`global.json`、`docs/quality/status/task-status.json`、`tools/ci/generate-status-docs.mjs` |
| P0-2 正式长稳未完成 | **属实**：`endurance regression 37/37` 已通过，但固定机小 8h / 中 72h / 大 168h 未执行 | `docs/quality/p0-acceptance-record-2026-12-24.md`（P0-01 行）、`.github/workflows/endurance.yml` |
| P0-3 Ubuntu Gateway 现场 | **属实**：打包/systemd/安装升级回退/模拟演练已具备，Release 云端 Ubuntu 作业已改接真实 Server，但推送后实机证据未留档 | `tools/deployment/gateway/linux/`、`docs/quality/p0-acceptance-record-2026-12-24.md`（P0-02 行）、`.github/workflows/release.yml` |
| P0-4 会话进程内存储 | **属实**：三个类均为 `ConcurrentDictionary` 单例，注册于 `ScadaSecurityServices.cs` | `src/Scada.Server/Auth/RefreshTokenStore.cs:31-34`、`Auth/RevokedSessionStore.cs:10`、`Services/SessionRegistry.cs:12`、`Startup/ScadaSecurityServices.cs:78-79,190` |
| P0-5 前端 2GB OOM 与包体 | **部分属实**：`contract.ts` 实测 1.5 MB；73 个 view / 94 个 component；`bundle-check.mjs` 仅查首屏与路由增量，无总 chunk/预缓存总量上限；CI 未设置 `NODE_OPTIONS` | `web/src/api/contract.ts`、`web/scripts/bundle-check.mjs:22-49`、`web/vite.config.ts:43,70`、`.github/workflows/ci.yml:480-502` |
| P0-6 Linux 服务端矩阵 | **部分属实**：`System.Management` 无条件引用（`:42`）、`OutputType=WinExe`（`:48`）、`PublishFrontend` 强制 `npm run build`（`:54-59`）；Linux CI 仅跑 Core/Data/Engine/Protocols 四组测试，未跑 Server/Collector/Gateway 测试 | `src/Scada.Server/Scada.Server.csproj:42,48,54-59`、`src/Scada.Server/Licensing/MachineFingerprint.cs:1,18-27`、`.github/workflows/ci.yml:240-282` |
| P0-7 跨库一致性 | **部分具备基础**：已有 `AuditOutbox` / `AuditOutboxDrainer` / `GatewayInboxBatch` / `NotificationOutbox`，但缺统一 `CorrelationId`、一致性状态表、只读检查 API、授权修复 API 与后台对账 | `src/Scada.Data/Auditing/AuditOutboxService.cs`、`src/Scada.Data/Configurations/Runtime/GatewayInboxBatchConfiguration.cs`、`docs/quality/data-upgrade-drill.md` |
| P0-8 后台故障隔离 | **部分具备基础**：已有 `HealthSnapshotService`、`WatchdogService`、`RealtimeBusCapacityMonitor`、`AuditOutboxHealthState`；无 `WorkerHealthRegistry`、无按核心/数据/非核心分级的熔断与 readiness 降级 | `src/Scada.Server/Services/HealthSnapshotService.cs`、`src/Scada.Engine/EngineServiceCollectionExtensions.cs:103-131`、`src/Scada.Server/Startup/ScadaServerServices.cs:33-247` |
| P1-2 API 版本与错误模型 | **已有基础而非空白**：`ApiProblem.cs` 提供 RFC 9457 ProblemDetails + 稳定 code（392 处引用）；`/api/v1` 仅用于 External REST，内部 91 个 `MapGroup("/api/...")` 无统一版本前缀 | `src/Scada.Server/Endpoints/ApiProblem.cs:9-29`、`src/Scada.Server/External/Rest/ExternalRestEndpoints.cs:30` |
| P0-06/03/04/05 既有进度 | 安全配置、主备 HTTPS 防脑裂、历史 PostgreSQL 试验后端已有实质证据；正式发布兼容与容量标定均未达成 | `docs/quality/p0-acceptance-record-2026-12-24.md`（汇总表）、`docs/quality/history-backend-benchmark-2026-12-25.md` |

### 1.2 关键判断（影响排期）

1. **不是从零开发**：方案中的 P0-06/P0-03/P0-04 已在仓库内部分落地，落地步骤以“补齐缺口 + 固化证据”为主，避免重复造轮子。
2. **硬依赖顺序**：`B0 迁移基线` → `B1 会话持久化` → `B2/B3 构建与平台` → `B4 一致性与故障隔离` → `B5 长稳` / `B6 Ubuntu SAT`（二者可并行准备、串行出正式报告）→ `B7 P1 补齐`。
3. **可并行准备项**：固定测试机采购/规格冻结、Ubuntu 裸机、N-2/N-1 脱敏库收集、协议真实设备清单，在 `B0` 启动时即并行启动，避免卡住关键路径。

---

## 2. 批次总览与依赖图

```text
B0 基线/迁移/版本链 ─┬─→ B1 会话持久化与跨节点 ─┐
  (并行: 固定机/Ubuntu/脱敏库准备)              ├─→ B4 跨库一致性+故障隔离 ─┬─→ B5 正式长稳与容量
B2 前端构建与包体 ───┤                          │                          └─→ B6 Ubuntu Gateway SAT
B3 Linux 矩阵/隔离 ─┘──────────────────────────┘
                                                            └────────────→ B7 协议/API/监控/沙箱/包信任 → B8 P2 条件启动
```

| 批次 | 对应方案 | 优先级 | 前置 | 入口门禁 | 退出条件（可证明） |
|---|---|---|---|---|---|
| B0 | P0-1 | P0 | 无 | 当前迁移链体检通过 | 清单工具进 CI、文档与源码一致、正式检查点登记机制可用 |
| B1 | P0-4 | P0 | B0 | RuntimeDb 可用、现有会话测试全绿 | 重启/双节点/登出/改密/重放/SignalR 撤销 7 场景全通过 |
| B2 | P0-5 | P0 | 无（可与 B0 并行） | `npm ci` 成功 | 2GB 堆完整构建成功、chunk 与预缓存预算入 CI、契约拆分落地 |
| B3 | P0-6 | P0 | 无（可与 B0 并行） | Linux `dotnet build` 成功 | Ubuntu 启动/停止/健康检查/结构化不支持错误、CI 矩阵补齐 |
| B4 | P0-7、P0-8 | P0 | B1、B2、B3 | B1～B3 门禁全绿 | 故障注入六类场景零重复/零孤立、Worker 状态可查、readiness 降级 |
| B5 | P0-2 | P0 | B4（脚本可与 B0 并行准备） | 固定机规格冻结、B4 通过 | 小 8h / 中 72h / 大 168h 三档正式报告归档 |
| B6 | P0-3 | P0 | B3、B4（裸机可与 B0 并行准备） | 真实中心 + mTLS 证书就绪 | 干净 Ubuntu 14 场景 + 72h 连续运行 SAT 证据 |
| B7 | P1-1～P1-8 | P1 | B5、B6 核心项通过 | P0 门禁通过 | 协议矩阵、v1 兼容层、监控诊断包、脚本沙箱、包信任链通过 |
| B8 | P2-1～P2-4 | P2 | 客户需求触发 | 产品立项 | 按各专题单独评审启动，不预投入 |

---

## 3. 逐批落地步骤

### B0｜迁移基线、文档一致性与版本兼容（P0-1）


**输入**：`src/Scada.Data/Migrations/{Config,Runtime,History}`（31/29/1）、`tools/migration-baseline/*`、`docs/quality/migration-baseline.md`、`docs/quality/baseline-2026-12.md`、`docs/roadmap.md`、`docs/quality/data-upgrade-drill.md`。

| 任务 | 动作（最小可用 → 补全） | 责任文件 | 验收与证据 |
|---|---|---|---|
| **B0-T1 迁移清单生成器**（MVP，本次已交付） | 生成每库有序迁移 ID、文件 SHA-256、ModelSnapshot SHA-256；`--check` 对比清单与文档声明实现 CI 阻断 | `tools/migration-baseline/manifest.py`、`tools/migration-baseline/manifest.json`、`.github/workflows/ci.yml` | `python tools/migration-baseline/manifest.py --check` 退出码 0；改动任一迁移文件后必须失败（独立 probe 回放） |
| **B0-T2 文档基线校准** | 修正 `migration-baseline.md` 的条数表与“单一事实源”指向 `manifest.json`；刷新 `baseline-2026-12.md:4,50` 的 SDK 版本与环境坑；刷新 `roadmap.md:4` 基线提交号与进度表 | 同上三份文档 | `manifest.py --check` 与 `config-doc/generate.py --check` 同时通过；文档无 40 位旧提交号与旧 SDK 声明 |
| **B0-T3 正式检查点登记** | 每次正式发布登记 `version / commit / 三库最新迁移 ID / 脱敏库 fixtureSha256` 到 `compatibility.json.formalReleases`；CI 用 `--require-formal 2` 门禁（发布候选起启用） | `tools/migration-baseline/compatibility.json`、`check_compatibility.py`、`.github/workflows/release.yml` | 至少 2 个正式版本后有完整 `formalReleases`；此前 `check_compatibility.py` 仍明确提示“N-2/N-1 未达成” |
| **B0-T4 N-2/N-1 升级与回退矩阵** | 以真实发布版本脱敏库替换当前 `syntheticCheckpoints`；在 `DatabaseUpgradeDrillTests` / `UpgradeSafetyTests` / `PreMigrationBackupTests` 上执行升级 + 备份恢复演练 | `tests/Scada.Engine.Tests/DatabaseUpgradeDrillTests.cs`、`docs/quality/data-upgrade-drill.md` | 新库初始化、N-1、N-2 升级 100%；表/索引/触发器/默认值/记录数/关键字段校验零差异；失败自动停止并从 `pre-migrate-*` 恢复（RPO=0，自动回滚 ≤5 分钟） |
| **B0-T5 squash 决策（条件项）** | 仅当现场库不存在时才允许 squash；若已有现场库，**禁止删旧迁移链**，保留兼容路径；squash 必须复跑 `migration-baseline.md:3` 的默认值（66 列）与 History 两触发器等价性检查 | `src/Scada.Data/Migrations/*`、`docs/quality/migration-baseline.md` | 出具书面决策记录；等价性差异数为 0 |

**回滚**：B0-T1/T2 为只增工具与文档，回滚即还原提交；B0-T4 全程在脱敏库副本执行，原库不被修改；禁止在生产库上直接试验。
**门禁**：`quality-docs` 作业新增 `manifest.py --check`（非 `continue-on-error`），与 `analyze.py --warn 80`、`check_compatibility.py`、`has-pending-model-changes` 共同构成迁移四道关。

---

### B1｜登录会话持久化与跨节点撤销（P0-4）


**输入**：`RefreshTokenStore.cs:24-119`、`RevokedSessionStore.cs:7-25`、`SessionRegistry.cs:7-44`、`Startup/ScadaSecurityServices.cs:78-79,190`。

**最小可用版本（MVP）**：先把刷新令牌哈希与撤销表落 RuntimeDb，支持单节点重启；再扩展双节点事件总线与 SignalR 主动断开。

| 任务 | 动作 | 责任文件 | 验收与证据 |
|---|---|---|---|
| **B1-T1 抽象接口** | 抽取 `IRefreshTokenStore`、`IRevokedSessionStore`、`ISessionEventBus`；保留现有内存类改名/标记为 `InMemory*` 作为单测替身 | `src/Scada.Server/Auth/*`、`Startup/ScadaSecurityServices.cs` | 现有认证单测全绿，无行为回归 |
| **B1-T2 持久化模型** | 新增刷新令牌哈希（**只存 SHA-256，不存明文**）、`FamilyId`、轮换状态、过期时间、`CredentialsVersion`、撤销表、SignalR 连接表（含 `NodeId`、最后心跳）；对 tokenHash 建唯一索引，旧令牌失效与新令牌创建同事务 | `src/Scada.Data/Migrations/Runtime/`、`src/Scada.Data/Configurations/Runtime/`、`Auth/PersistentRefreshTokenStore.cs` | 新增迁移通过模型漂移检查；数据库全表检查无明文 refresh token |
| **B1-T3 跨节点撤销与 SignalR 治理** | 节点间撤销事件经 `ISessionEventBus`（首版可用 RuntimeDb 轮询/通知表，后续接 Redis 或主备通道）；目标节点按 `NodeId` 主动 abort 连接；连接登记带节点标识与心跳 | `Services/SessionRegistry.cs`、`Startup/ScadaSecurityServices.cs`、`Ha/` | 5 秒内断开目标 SignalR 连接；过期心跳连接被清理 |
| **B1-T4 场景验收用例** | 覆盖方案 P0-4 的 7 个验收场景，含刷新令牌重放吊销整个 Family、双节点并发轮换竞争 | `tests/Scada.Server.Tests/`（新增 `CrossNodeSessionTests.cs`） | 下表 7/7 通过；提供日志时间点、CorrelationId 与回放脚本 |

| 场景 | 预期结果 | 验证方式 |
|---|---|---|
| 重启 Server | 正常会话按策略继续，已撤销会话不能恢复 | 停/启进程后复测令牌 |
| 两节点并发刷新 | 仅一个请求成功轮换，另一个按重放处理 | 并发双节点定向用例 |
| A 节点登出 | B 节点旧会话立即失效（≤5s） | 双节点集成用例 + 时间戳日志 |
| 改密 / 禁用用户 | 用户全部会话失效 | 凭据版本比对用例 |
| 重放旧令牌 | 整个令牌族（`FamilyId`）吊销 | 独立 probe 回放 |
| SignalR 撤销 | 5 秒内断开目标连接 | 真实 Hub 连接计数 |
| 数据库检查 | 不存在明文 refresh token | SQL/表内容扫描脚本 |

**回滚**：持久化实现通过 DI 开关可切回 `InMemory*`（仅用于应急回滚并标注审计风险），迁移本身按 `data-upgrade-drill.md` 的 `pre-migrate-runtime-*` 回退。
**门禁**：`backend-server` 作业运行 `CrossNodeSessionTests`；认证相关既有用例零回归。

---

### B2｜前端构建内存与包体治理（P0-5）


**输入**：`web/src/api/contract.ts`（1.5 MB）、`web/scripts/generate-api-types.mjs`、`web/scripts/bundle-check.mjs:22-49`、`web/vite.config.ts:43,70`、`web/package.json:7`、`src/Scada.Server/Scada.Server.csproj:54-59`、`.github/workflows/ci.yml:480-502`。

| 任务 | 动作（MVP → 补全） | 责任文件 | 验收与证据 |
|---|---|---|---|
| **B2-T1 契约拆分（MVP）** | `generate-api-types.mjs` 按 OpenAPI tag 输出 `web/src/api/generated/*.ts` + `index.ts` barrel，删除单文件 1.5 MB 聚合；保持 `api:types:check` 与 OpenAPI 单一事实源 | `web/scripts/generate-api-types.mjs`、`web/scripts/check-api-contract.mjs`、`web/src/api/` | 生成的领域文件数 > 1，单文件显著下降；`npm run api:types:check` 通过；TS 类型检查通过 |
| **B2-T2 内存与构建稳定性（MVP）** | CI 与 `package.json` 统一 `NODE_OPTIONS=--max-old-space-size=4096`（先保证不随机 OOM）；再定位 `vue-tsc -b` 与 Vite 各自峰值，收敛到 2GB 内 | `.github/workflows/ci.yml:480-502`、`web/package.json:7` | `npm ci && npm run build` 在 CI 连续 3 次零 OOM；记录实际堆峰值 |
| **B2-T3 路由与重型依赖隔离** | Monaco / ECharts / 报表编辑器 / 画面设计器保持懒加载；`TraceabilityView.vue`(121 KB)、`QualityView.vue`(120 KB)、`CalcJobsView.vue`(94 KB) 等按页面状态、请求、表格、弹窗、图表拆分；增加 TS project references | `web/src/views/*`、`web/tsconfig*.json`、`web/vite.config.ts:74-80` | 拆分后路由增量不高于现预算 640 KB；首屏预算 Login 372 KB / Overview 512 KB 不回归 |
| **B2-T4 包体预算扩展** | 在 `bundle-check.mjs` 增加：单个 JS chunk 上限 1.5 MB、PWA 预缓存总量不超过当前基线（当前 `maximumFileSizeToCacheInBytes: 4MB` 是单文件上限，不是总量） | `web/scripts/bundle-check.mjs`、`web/vite.config.ts:22-43` | 超限注入测试必须失败；100,000 行表格虚拟滚动与弱网断线恢复 E2E 通过 |
| **B2-T5 发布解耦** | `Scada.Server.csproj:54-59` 的 `PublishFrontend` 调整为只消费已验收的 `web/dist`（可由独立 CI 作业产出并上传 artifact），发布阶段不再现场 `npm ci + npm run build` | `src/Scada.Server/Scada.Server.csproj`、`.github/workflows/release.yml` | 无 `web/dist` 的发布作业明确失败并提示来源；有验收产物时发布成功且哈希一致 |

**回滚**：保留原 `contract.ts` 生成参数 `--legacy-single-file` 与 `PublishFrontend` 旧行为开关各一个发布周期。
**门禁**：`frontend` 作业含 `npm run build` + `test:unit` + 扩展预算；`api-contract` 作业契约一致；E2E 弱网用例通过。

---

### B3｜Linux 服务端矩阵与 Windows 能力隔离（P0-6）


**输入**：`Scada.Server.csproj:42,48`、`Licensing/MachineFingerprint.cs:1,18-27`、`src/Scada.Collector/OpcDa`、`src/Scada.Desktop`、`.github/workflows/ci.yml:240-282,314-423`。

| 任务 | 动作 | 责任文件 | 验收与证据 |
|---|---|---|---|
| **B3-T1 Windows 指纹适配化** | 将 WMI 查询从 `MachineFingerprint.cs` 拆为 `IWindowsMachineIdentity` 可选适配器；Linux 固定读取 `/sys/class/dmi/id/product_uuid` + `/etc/machine-id` + `board_serial`；`System.Management` 改为 Windows 条件引用 | `src/Scada.Server/Licensing/*`、`Scada.Server.csproj:42` | Ubuntu 下 `MachineFingerprint.Compute()` 两次运行一致且无 `PlatformNotSupportedException` |
| **B3-T2 OutputType 与协议能力清单** | `OutputType` 按平台条件化（Windows `WinExe` / Linux `Exe`，保证 systemd 日志行为）；Server 启动与 `/health` 返回协议能力清单，Windows 专属协议（OPC DA COM、串口）在 Linux 标为不支持并返回结构化错误码 | `Scada.Server.csproj:48`、`Program.cs`、`docs/architecture.md`、`README.md` | Linux 访问健康检查与核心 API 成功；调用 OPC DA 返回结构化错误而非异常堆栈 |
| **B3-T3 CI 矩阵分层** | `linux-backend` 增加 `Scada.Server.Tests`、`Scada.Collector.Tests`、`Scada.Gateway.Tests` 的可运行子集（排除 Windows 专属用例）；`backend-fast`/`acceptance` 专跑 OPC DA、串口与桌面测试 | `.github/workflows/ci.yml:240-282,314-423` | Linux 作业零 `PlatformNotSupportedException`；Windows 专属测试不因 Linux 分支被静默跳过 |
| **B3-T4 平台能力矩阵文档** | 在 `README.md` 与 `docs/linux-gateway-deployment.md` 列出 Windows / Ubuntu 的服务端、网关、协议、桌面端能力矩阵 | `README.md`、`docs/architecture.md` | 文档矩阵与 B3-T2 运行时清单一致 |

**回滚**：取消条件化引用恢复 `System.Management` 无条件引用即可；不影响数据库与数据文件。
**门禁**：`linux-backend` + `backend-fast` 双绿。

---

### B4｜跨库一致性与后台服务故障隔离（P0-7、P0-8）


**输入**：`ScadaServerServices.cs:33-247`、`EngineServiceCollectionExtensions.cs:103-131`、`HealthSnapshotService.cs`、`AuditOutbox*`、`GatewayInboxBatch`。

| 任务 | 动作（MVP → 补全） | 责任文件 | 验收与证据 |
|---|---|---|---|
| **B4-T1 WorkerHealthRegistry（MVP）** | 为每个 `AddHostedService` 建立健康登记：独立队列容量、失败计数、重试上限、熔断状态、最后成功时间、资源占用、只读健康状态与安全停止策略；按「核心安全路径（采集/控制/报警/主备）/ 核心数据路径（历史/实时总线/审计）/ 非核心（AI/报表/导出/归档）」分级 | `src/Scada.Server/Services/WorkerHealthRegistry.cs`、`ScadaServerServices.cs`、`EngineServiceCollectionExtensions.cs`、`docs/quality/observability.md` | 诊断页可查询每个 Worker 状态；核心 Worker 故障时 readiness 降级；AI/报表卡死不影响采集与控制 |
| **B4-T2 统一 CorrelationId 与幂等键** | 跨 Config/Runtime/History/网关操作贯通 `CorrelationId`；写接口补幂等键（复用现有 `ApiProblem` 与审计过滤器） | `src/Scada.Server/Middleware/`、`src/Scada.Engine/`、`src/Scada.Data/` | 结构化日志含设备、项目、用户、节点、CorrelationId；`grep` 抽检全链路一致 |
| **B4-T3 一致性状态表与对账服务** | 扩展 Outbox/Inbox 到全部跨库操作，增加一致性状态表与后台对账；只读检查 API + 有权限修复 API；修复动作写审计且可重复执行不产生重复数据 | `src/Scada.Data/`、`src/Scada.Server/Endpoints/`、`docs/architecture.md` | 六类约束可查：配置版本 vs 运行时生效版本、网关 Outbox 序号连续、历史写入 vs 聚合状态、命令/反馈/审计、报警/通知/恢复、发布失败保持旧配置 |
| **B4-T4 故障注入演练** | 注入 DB 提交失败、Server 中途重启、网关重复上报、历史写入任务重复执行、Outbox 重放、网络恢复后重复确认；覆盖历史写入队列满与控制服务异常 | `tools/drills/`、`tests/Scada.Endurance.Tests/`、`docs/quality/fault-injection-acceptance.md` | 零重复控制命令、零孤立记录、对账结果可查、修复有审计；控制异常不自动重发；主备切换不出现双控制执行者 |

**回滚**：`WorkerHealthRegistry` 与对账服务以特性开关启停，异常时关闭新对账修复 API（保留只读检查）。
**门禁**：故障注入用例集全绿 + 三层证据（代码审查、独立 probe 回放、回归）。

---

### B5｜正式性能与长期稳定性验收（P0-2）


**输入**：`tools/ci/run-endurance.ps1`、`verify-endurance-report.ps1`、`.github/workflows/endurance.yml`、`tests/Scada.Endurance.Tests`、`docs/quality/endurance-testing.md`。

**准备项（B0 期间并行启动）**：冻结固定测试机（CPU/内存/磁盘/OS/网络）、固定配置与固定数据集、固定脚本版本；禁止用开发机临时结果充当正式报告。

| 场景 | 设备数 | 测点数 | 客户端数 | 运行时间 | 退出条件 |
|---|---:|---:|---:|---:|---|
| 小型 | 10 | 1,000 | 3 | 8 小时 | 进程零异常退出、关键采集丢失率 0 |
| 中型 | 50 | 10,000 | 10 | 72 小时 | 历史无无法解释时间断点、无重复命令 |
| 大型 | 200 | 50,000 | 30 | 168 小时 | 采集 P95 ≤ 基线 110%、内存无持续无限增长 |

**每次必须记录**：CPU、内存曲线、GC 次数、线程数、数据库文件大小、历史写入速率、查询 P95/P99、实时值延迟、报警触发延迟、采集超时数、网关离线缓存量、进程重启次数、数据缺失/重复数。
**失败处理**：任何失败附日志、时间点、关联 ID 与复现脚本，归档至 `docs/quality/endurance/` 对应批次目录。
**门禁**：三档报告 + 固定机环境信息 + 脚本哈希归档；未固定机器前不宣告 P0-2 达标。

---

### B6｜真实 Ubuntu Gateway 现场验收（P0-3）

**输入**：`src/Scada.Gateway.Host`、`src/Scada.Gateway`、`tools/deployment/gateway/linux/`、`docs/quality/protocol-acceptance-matrix.md`、`docs/quality/p0-acceptance-record-2026-12-24.md`。

**准备项（B0 期间并行启动）**：干净 Ubuntu 裸机/虚机、真实中心端、真实 mTLS 证书链与吊销配置、可控断网手段。

| 任务 | 14 个必测场景（逐条留档） | 验收门槛 |
|---|---|---|
| **B6-T1 安装与启动** | ① Ubuntu 全新安装 ② systemd 启动/停止 ③ 配置文件错误拒绝启动 ④ 中心端证书校验 ⑤ 网关证书过期 ⑥ 证书吊销 ⑦ 中心端断网 ⑧ 网关断网 | 失效证书必须拒绝连接；错误配置拒绝启动 |
| **B6-T2 离线与恢复** | ⑨ 离线数据写本地 Outbox ⑩ 恢复后按顺序重传 ⑪ 重传中进程重启 ⑫ 控制命令中断后恢复 | 至少 3 次断网/恢复；离线缓存顺序正确；历史不重复写入；命令不重复执行 |
| **B6-T3 升级与可观测** | ⑬ 升级失败自动回退 ⑭ 升级后配置与证书保持有效 | 证书轮换不改程序；升级失败回退上一版本；中心端可见状态、缓存量、重传量、最后心跳 |
| **B6-T4 72 小时连续运行** | 真实中心 + 真实 mTLS 连续运行 | 72 小时零异常退出；完成 B6-T1～T3 全部证据归档 |

**证据**：每台机器一份 SAT 记录（OS 版本、内核、安装包 SHA-256、证书指纹、systemd journal、中心端状态截图、断网时间点、重传序号表）。
**门禁**：不得用模拟器 / CI 演练结果替代本批。

---

### B7｜P1 产品化与现场可运维补齐


| 任务 | 对应方案 | MVP（先可交付） | 补全与验收 |
|---|---|---|---|
| **B7-T1 协议级现场验收** | P1-1 | 补齐 EtherNet/IP 最小 CIP/PCCC 模拟器、Modbus RTU/ASCII 虚拟串口（com0com） | 真实 OPC DA COM Server、OPC UA 服务端重启重连、S7/DNP3/IEC104 断线恢复；每协议覆盖冷启动/连接/读写/超时/断线/质量码/时间戳/大批量点位/现场日志样本，回填 `protocol-acceptance-matrix.md` |
| **B7-T2 API 版本与错误模型** | P1-2 | 复用 `ApiProblem.cs`（392 处引用），补齐内部 API 的 `/api/v1` 兼容前缀与统一幂等键、CorrelationId、分页结构；前端禁止按 message 文本判断 | 外部 `/api/v1` 与内部 API 分层；所有写接口幂等、所有错误稳定码；OpenAPI ↔ `contract.ts` ↔ 端点测试三向一致 |
| **B7-T3 监控告警与诊断包** | P1-3 | 以 `observability.md` 现有 OTLP/`/metrics` 为底座，补齐设备在线率、采集超时、总线积压、历史延迟、确认延迟、命令耗时、网关缓存、主备角色、磁盘、备份、证书剩余天数指标 | 每个 P0 故障有对应告警与结构化日志；一键诊断包导出日志/指标/配置版本/运行状态；现场工程师可独立定位 |
| **B7-T4 脚本执行沙箱** | P1-4 | 保留独立 `Scada.ScriptWorker` 进程 + 超时/策略，补独立系统用户、CPU 时间/内存/子进程上限 | Linux cgroup、Windows Job Object、文件系统白名单、网络默认拒绝、脚本签名与执行前审批、结果审计与依赖清单；注入无限循环/内存超限/越权目录/越权网络逐项验证 |
| **B7-T5 PostgreSQL 生产准入** | P1-5 | 保持 SQLite 默认、PostgreSQL 试验开关；复用 `tools/Scada.HistoryBenchmark` 与 `tools/Scada.HistoryMigrate` | 补齐归档、分区、备份恢复、主备复制、断点续写、保留策略、SQLite→PG 迁移工具与现场容量基准后再评审准入 |
| **B7-T6 HMI/趋势/大数据量** | P1-6 | 大表格虚拟滚动、趋势降采样、查询取消、分页与服务端筛选 | 弱网缓存、状态色/质量码统一、控制二次确认、过期数据提示、断线禁危险操作、重连自动恢复订阅；50,000 测点页与 100,000 行表格实测不卡死 |
| **B7-T7 包运行时信任链** | P1-7 | 复用发布物签名/校验流程，补行业包/桌面包/脚本包运行时验签、签发者 ID、有效期、最低运行时版本、SHA-256、来源审计 | 安装前预览、安装后回滚、禁止降级开关；改一文件/错证书/过期包均安装失败并自动恢复上一版本 |
| **B7-T8 CI 测试分层** | P1-8 | 按“提交 / PR / 主分支 / 每晚 / 每周 / 发布候选”拆作业（已有 `ci.yml`、`endurance.yml`、`release.yml` 基础） | 失败日志与测试环境归档、Flaky 隔离清单、关键测试失败阻断发布、Windows 真协议专用机与 Linux 发布包矩阵 |

### B8｜P2 条件启动（不预投入）

| 触发条件 | 对应方案 | 启动前必须确认 |
|---|---|---|
| 管理多工厂、网关 > 几十台或跨区统一运维 | P2-1 多站点/WAN | 中心-边缘拓扑、配置审批与统一升级策略 |
| 协议/行业包/客户定制显著增加 | P2-2 插件 SDK | 版本、权限、签名、隔离、生命周期与回滚规范 |
| 多客户共享平台 | P2-3 多租户/SaaS | 租户与数据隔离、配额、许可计量、跨租户运维权限 |
| 明确要求 Linux 桌面端 | P2-4 Linux 桌面 | 评估 Avalonia 或纯浏览器部署成本 |

---

## 4. 门禁与 CI 接线清单

| 门禁 | 触发时机 | 责任文件 | 失败行为 |
|---|---|---|---|
| 迁移清单一致性（B0-T1） | 每次提交 | `tools/migration-baseline/manifest.py --check` → `.github/workflows/ci.yml:15-41` | 阻断构建（非 `continue-on-error`） |
| 迁移数量体检 / 模型漂移 / 兼容矩阵 | 每次提交 + 发布候选 | `analyze.py --warn 80`、`has-pending-model-changes`、`check_compatibility.py`（发布候选加 `--require-formal 2`） | 阻断；正式检查点 <2 时明确提示 |
| 会话跨节点用例（B1-T4） | PR / 主分支 | `.github/workflows/ci.yml:384-423` | 阻断 |
| 前端完整构建 + 包体预算（B2-T2/T4） | 每次提交 | `.github/workflows/ci.yml:480-502`、`web/scripts/bundle-check.mjs` | 阻断（统一 `NODE_OPTIONS`） |
| Linux Server/Collector/Gateway 子集（B3-T3） | 每次提交 | `.github/workflows/ci.yml:240-282` | 阻断；禁止静默跳过 Windows 专属测试 |
| 故障注入与一致性对账（B4-T4） | 每晚 / 发布候选 | `.github/workflows/endurance.yml`、`tools/drills/` | 阻断发布候选 |
| 固定机长稳三档（B5） | 发布候选 | 报告 + 环境清单归档 | 缺报告阻断正式发布 |
| Ubuntu Gateway SAT（B6） | 发布候选 | 真机 SAT 文档 + 状态截图 + journal | 缺证据阻断正式发布 |

---

## 5. 证据归档规范

```text
docs/quality/evidence/<YYYY-MM-DD>-<batch>/
├── 01-code-review.md          # file:line 代码审查结论
├── 02-probe-replay/           # 独立 probe 脚本 + 输入 + 输出（可重跑）
├── 03-regression/             # dotnet test / npm run test:unit / E2E 原始输出
├── 04-logs/                   # 结构化日志、journal、时间点、CorrelationId
├── 05-screenshots/            # 现场/页面截图
└── 06-environment.json        # 机器规格、OS/SDK/Node 版本、提交号、脚本 SHA-256
```

结论只允许在上述三类证据齐备后写入 `docs/quality/p0-acceptance-record-*.md` 或最终交付报告；未执行项保持“未完成”，不得推测性勾选。

---

## 6. 最终发布验收清单（与方案第 7 节一一映射）

| # | 方案验收项 | 产出批次 |
|---:|---|---|
| 1 | 新库初始化成功 | B0-T4 |
| 2 | N-1 数据库升级成功 | B0-T4 |
| 3 | N-2 数据库升级成功 | B0-T4 |
| 4 | 升级失败可以回退 | B0-T4 |
| 5 | 小型 8 小时稳定性通过 | B5 |
| 6 | 中型 72 小时稳定性通过 | B5 |
| 7 | 大型 168 小时稳定性通过 | B5 |
| 8 | Ubuntu Gateway 真实部署通过 | B6-T1/T4 |
| 9 | mTLS、离线缓存、断线重传通过 | B6-T1/T2 |
| 10 | 主备切换和写入隔离通过 | B4-T4（复用既有 HA 演练） |
| 11 | 重启后登录会话规则正确 | B1-T4 |
| 12 | 双节点刷新令牌不会重复成功 | B1-T4 |
| 13 | Linux Server 和 Gateway 运行通过 | B3 + B6 |
| 14 | Windows 专属协议在 Windows 环境通过 | B3-T3 + B7-T1 |
| 15 | 前端完整构建不再随机 OOM | B2-T2 |
| 16 | 前端包体预算通过 | B2-T3/T4 |
| 17 | 关键页面大数据量测试通过 | B2-T4 + B7-T6 |
| 18 | 数据库一致性故障注入通过 | B4-T3/T4 |
| 19 | 备份、恢复、校验通过 | B0-T4 |
| 20 | 所有发布包签名和校验通过 | B7-T7（复用既有发布签名） |
| 21 | 所有关键操作都有审计 | B4-T2/T3 |
| 22 | 交付报告、测试日志和环境信息归档 | 全批次 §5 规范 |

> 进度注记（2026-12-25，历史叙述）：最终发布验收项是否通过以文首自动生成状态表与 `docs/quality/status.md` 为准；固定机三档正式长稳与真实 Ubuntu Gateway SAT 尚未执行，对应“真实现场待验证”。

---

## 7. 待拍板决策与风险登记

| # | 决策点 | 影响 | 建议 |
|---:|---|---|---|
| D1 | 是否再次 squash 迁移链 | 影响 N-2/N-1 现场升级路径 | **已有现场库则禁止 squash**；无现场库才考虑，且必须过 66 列默认值 + 2 触发器等价性检查 |
| D2 | 固定长稳测试机资源与档期 | 决定 B5 能否启动 | B0 期间冻结规格并预留 168h 连续窗口（大型档） |
| D3 | 干净 Ubuntu 真机与真实中心 | 决定 B6 能否启动 | B0 期间准备裸机/虚机、真实 mTLS 证书与吊销环境 |
| D4 | 首个正式发布版本号与 N-2/N-1 脱敏库 | 决定 `compatibility.json.formalReleases` 登记 | 发布候选时登记版本、提交号、三库末迁移 ID 与脱敏库 SHA-256 |
| D5 | PostgreSQL 历史后端是否进入生产可选 | 决定 B7-T5 范围 | 维持 SQLite 默认 + PostgreSQL 显式开关；生产可选不再静态宣告，改由六项准入证据门禁（72h 长稳/主从切换/PITR/迁移/双写对比/容量标定）决定，运行时按证据自动在 `experimental` 与 `production-optional` 间切换；当前仓库无现场证据，现场按运维手册完成演练并落盘证据后准入 |
| D6 | Server 发布与前端构建解耦时点 | 影响 `PublishFrontend` 与 release.yml | 与 B2-T2 同步落地，保留一个发布周期旧开关 |

**主要风险**：① 长稳与 Ubuntu SAT 依赖外部资源，未在 B0 并行准备将直接拖慢关键路径；② B1 会话持久化需与现有主备 HTTPS/复制通道协同，避免双写冲突；③ B4 后台服务分级若没收紧故障边界，会在长稳中放大为级联故障。三项均已纳入对应批次的回滚与门禁设计。
