# 任务状态总表（自动生成）

> 自动生成，勿手改；唯一状态来源：`docs/quality/status/task-status.json`；生成器：`tools/ci/generate-status-docs.mjs`。
> 当前统一基线：`main@faf45d8` · 版本 `0.1.0` · 构建时间 `2026-12-26T03:28:27Z` · .NET SDK `10.0.302`（与 `global.json` 一致） · 迁移 Config `35` / Runtime `35` / History `1`。
> 三轴口径：**代码已完成**（实现与代码审查）≠ **模拟器已通过**（自动化测试/模拟器/CI）≠ **真实现场已通过**（固定机/真实设备/真实 Ubuntu/现场证据）；现场待验证的项目不得表述为“生产已验收”。
> 任务状态汇总：共 72 项；代码已完成 63 项；模拟器已通过 67 项；真实现场已通过 0 项（真实现场通过必须有 `docs/quality/evidence/` 归档证据）。

## 1. 路线图任务（R0-1 ～ R3-7）

| 任务 / 批次 | 名称 | 代码状态 | 模拟器/自动化 | 真实现场 | CI 门禁 | 证据与说明 |
|---|---|---|---|---|---|---|
| `R0-1` | 根 README 与架构说明 | 代码已完成 | 不适用 | 不适用 | `quality-docs` | `README.md`；`docs/architecture.md`（已落地；文档基线由 quality-docs 门禁校验） |
| `R0-2` | 性能/容量基线快照 | 代码部分完成 | 不适用 | 真实现场待验证 | `quality-docs` | `docs/quality/baseline-2026-12.md`；`docs/postgresql-history-operations.md`；`docs/quality/history-backend-benchmark-2026-12-25.md`（历史微基准与容量模型已落地；固定机运行时指标与现场数据待回填） |
| `R0-3` | Core 依赖守护与 UTC 检查 | 代码已完成 | 模拟器已通过 | 不适用 | `code-standards` | `tools/ci/check-architecture.mjs`；`docs/architecture.md`（架构依赖白名单与 UTC 门禁在 CI 执行） |
| `R1-1` | 测点值 / 时间 / 错误模型收口 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-fast` | `docs/quality/interface-semantics.md`（TagValue 元数据、排序与错误分类已由后端测试覆盖） |
| `R1-2` | 内部 API 版本化 + 统一错误体 | 代码已完成 | 模拟器已通过 | 不适用 | `api-contract`, `backend-server` | `docs/api-errors.md`；`docs/api-changelog.md`；`docs/quality/interface-semantics.md`（ApiProblem/版本头/幂等中间件与契约门禁已落地） |
| `R1-3` | 资源级授权收口 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/quality/p0-4-access-model-acceptance-2026-12-25.md`（统一授权模型与越权用例已验收） |
| `R1-4` | 幂等键与审计统一 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/quality/interface-semantics.md`；`docs/quality/data-upgrade-drill.md`（统一 Idempotency-Key、审计与跨库一致性回归通过） |
| `R1-5` | 查询 / 导出 / AI 的配额与并发隔离 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/cost-control.md`（CostControl 分区并发/配额/后台作业已覆盖） |
| `R1-6` | 网关 mTLS、证书与密钥生命周期 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-fast` | `docs/gateway-governance.md`；`docs/security-configuration.md`；`docs/high-availability.md`（自动化 mTLS/证书轮换/吊销验证通过；真实现场证书链与网关部署待演练） |
| `R1-7` | 脚本最小权限运行与审计闭环 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-fast`, `backend-server` | `docs/script-isolation.md`（Worker 隔离自检/Job Object/cgroup 与策略审计通过；现场低权限部署待演练） |
| `R1-8` | 前端令牌与浏览器安全收尾 | 代码已完成 | 模拟器已通过 | 不适用 | `frontend` | `web/src/api/http.storage.test.ts`；`docs/security-configuration.md`（令牌移出持久存储、CSP 与安全存储测试通过） |
| `R1-9` | 采集发布链路背压与诊断补齐 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-fast` | `docs/history-capacity.md`；`docs/quality/fault-injection-acceptance.md`（背压/诊断/隔离自动化通过；真实 PLC 负载与现场时延待现场验证） |
| `R2-1` | 报警 / 控制 / 设备状态机与去重 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-server` | `docs/quality/p1-9-alarm-state-machine-acceptance.md`；`docs/quality/p0-10-control-final-execution-acceptance.md`（状态机/去重/回读自动化通过；真实设备联锁待现场） |
| `R2-2` | 故障恢复 E2E 与安全回归套件 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `acceptance`, `endurance-regression` | `docs/quality/fault-injection-acceptance.md`；`docs/quality/p1-18-ha-fault-drill-acceptance-2026-12-26.md`（故障注入与回归套件通过；现场网络/电力故障演练待现场） |
| `R2-3` | 协议样本库与解析器模糊测试 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-fast` | `docs/quality/protocol-matrix-acceptance-2026-12-26.md`；`docs/quality/protocol-corpus.md`（样本库/fuzz/模拟器矩阵通过；真实协议设备验收待现场） |
| `R2-4` | 长任务后台作业化 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/cost-control.md`（报表/历史/导出/AI 后台作业与取消已覆盖） |
| `R2-5` | 前端大数据量、弱网与状态补齐 | 代码已完成 | 模拟器已通过 | 不适用 | `frontend`, `e2e` | `docs/quality/web-weak-network-acceptance.md`；`docs/quality/web-reconnect-buffer.md`（虚拟滚动/弱网/重连缓冲测试通过） |
| `R2-6` | 实时通道与主备切换体验 | 代码已完成 | 模拟器已通过 | 不适用 | `frontend`, `e2e` | `docs/quality/p1-8-realtime-continuity-acceptance.md`；`docs/high-availability.md`（重连恢复与主备切换提示测试通过） |
| `R2-7` | 配置热更新与脚本发布的预览/回滚 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/configuration-planes.md`（校验/差异预览/版本回滚测试通过） |
| `R2-8` | 备份恢复演练与数据库恢复测试 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-server`, `endurance-regression` | `docs/quality/p1-16-backup-recovery-acceptance-2026-12-26.md`；`docs/backup-recovery.md`（自动化备份恢复/回滚通过；真实站点备份演练待现场） |
| `R2-9` | 网关与桌面诊断闭环 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-fast` | `docs/quality/operator-diagnostics.md`；`docs/quality/desktop-self-healing.md`（诊断包/自愈测试通过；真机桌面长稳待现场） |
| `R2-10` | Linux 后端 CI 矩阵与测试卫生 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `linux-backend` | `docs/quality/b3-linux-platform-acceptance-2026-12-25.md`（Linux CI 矩阵通过；真实 Ubuntu 主机部署待现场） |
| `R3-1` | 发布物签名与升级回滚 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-fast` | `docs/quality/p0-acceptance-record-2026-12-24.md`；`docs/recovery-checklist.md`（签名/升级回滚自动化通过；现场部署升级演练待现场） |
| `R3-2` | 行业包与工具 Schema 化 | 代码已完成 | 模拟器已通过 | 不适用 | `industry-packs`, `backend-server` | `docs/quality/industry-pack-lifecycle.md`（模板校验/兼容/预览回滚通过） |
| `R3-3` | 统一驱动接口与插件注册 | 代码已完成 | 模拟器已通过 | 真实现场待验证 | `backend-fast` | `docs/protocols/driver-plugin-sdk.md`；`docs/quality/driver-plugin-lifecycle-acceptance-2026-12-26.md`（插件生命周期/签名测试通过；第三方现场驱动包待验证） |
| `R3-4` | AI/MCP 四级权限与站点隔离 | 代码已完成 | 模拟器已通过 | 不适用 | `backend-server` | `docs/ai-diagnosis-closed-loop.md`；`docs/security-configuration.md`（AI/MCP 授权与审计测试通过） |
| `R3-5` | 性能基准与容量门槛 | 代码部分完成 | 模拟器已通过 | 真实现场待验证 | `endurance-regression` | `docs/quality/p0-21-stability-acceptance-2026-12-26.md`；`docs/quality/endurance-testing.md`（回归基准/门槛脚本已落地；固定机 8h/72h/168h 正式档未执行） |
| `R3-6` | HMI 组件 SDK 与自定义仪表板 | 代码部分完成 | 模拟器已通过 | 不适用 | `frontend`, `e2e` | `docs/hmi-component-sdk.md`；`docs/quality/item-13-hmi-component-sdk-acceptance-2026-12-26.md`（组件 SDK 已落地；角色化首页/自定义仪表板按需扩展） |
| `R3-7` | OEE/SPC 规则组件化与重算 | 代码部分完成 | 模拟器待补 | 不适用 | `backend-server` | `docs/production-loss-cost.md`（OEE 损失分析与规则已实现；SPC 规则组件化/长期重算待补） |

## 2. 落地计划批次与任务（B0 ～ B8）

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

## 3. 维护方式

- 只修改 `docs/quality/status/task-status.json`；运行 `node tools/ci/generate-status-docs.mjs` 重新生成 `docs/roadmap.md`、`docs/quality/landing-plan-2026-12-25.md`、`docs/quality/baseline-2026-12.md` 与本文。
- 提交前运行 `node tools/ci/generate-status-docs.mjs --check`（CI `quality-docs` 作业执行同一命令）；`--ci-status <ci-status.json>` 会进一步校验“模拟器已通过”的任务对应 CI 作业必须实际成功。
- 现场验收通过必须把证据归档到 `docs/quality/evidence/` 后，才能把 `field` 从 `pending` 改为 `passed`；禁止只改文字状态。
