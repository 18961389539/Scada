# 九模块提升落地记录（2026-12）

> 用途：记录本轮按《SCADA 九个模块提升建议》落地的仓库内改动、验证结果和外部依赖。本文不是现场验收记录，不把仓库测试或 CI 结果当作生产站点结论。

## 1. 范围与基线

本轮先核对现有实现，再按“减少误判 → 缩短现场路径 → 试点验证”推进。仓库内已完成以下改动；涉及真实设备、真实班次数据、现场签字和 HA 双机的项目仍为外部依赖。

## 2. 已落地改动

| 模块 | 改动 | 主要文件 | 验证方式 |
| --- | --- | --- | --- |
| 运行监控 | 新增统一数据可信度徽标，区分等待首个值、部分未就绪、过期、质量不良、连接中断和实时；接入实时页与画面运行/大屏 | `web/src/components/DataTrustBadge.vue`、`dataTrust.ts`、`RealtimeView.vue`、`ScreenRuntime.vue` | `dataTrust.test.ts` 5 项通过；相关 E2E 回归 |
| 报警管理 | 确认成功但列表刷新失败时给出“刷新核对、不要重复确认”提示；确认弹窗打开期间收到推送时显示状态可能变化提示；报警行增加交接入口 | `useAlarmsView.ts`、`AlarmAckDialog.vue`、`AlarmsView.vue` | `alarm-action-errors`、`alarm-workflow-usability` E2E |
| 历史与报表 | 趋势查询失败增加原地重试，未归档空态提供归档状态入口；报表签署前展示数据完整性并阻断不完整/不可加载/无批准权限的签署；服务端独立校验数据快照完整性、归档文件、版本和权限 | `TrendsView.vue`、`ReportCenterView.vue`、`ReportSigningEndpoints.cs` | `trends-usability`、`report-signing` E2E；服务端测试 |
| 操作与交接 | 顺控启动前先做 `check-start`，就地显示拒绝原因；命令回执增加五态标签 | `ControlView.vue`、`CommandReceipt.vue`、`commandUx` 文案 | `control-usability`、`control-failure` E2E |
| 生产与追溯 | 追溯记录查询增加“只看重复 SN”筛选，服务端按当前过滤范围分组识别重复；冲突、时间线和历史配方版本仍需服务端字段和真实批次样本，列为外部依赖 | `TraceabilityView.vue`、`traceability.ts`、`TraceabilityEndpoints.cs` | 类型检查、服务端编译、追溯 E2E 回归 |
| 效率、质量与资产 | OEE 增加分母口径说明和计划停机排除提示；SPC 增加样本不足不能判定过程受控的提示 | `OeeView.vue`、`SpcView.vue` | `oee-hierarchy`、`oee.spec` 与类型检查 |
| 设备接入 | 设置向导增加连续采样窗口和超量程提示；诊断引导区分离线、配置未应用、采样陈旧和无有效采样 | `SetupGuide.vue`、`ConnectionGuidance.vue`、`CollectorDiagnosticsDialog.vue` | `configuration-workflow` E2E |
| 工程组态 | 画面发布影响对话框补充被引用对象和对象实例；阻断/警告继续分离 | `useScreenDesigner.ts`、发布影响文案 | `screen-ux-improvements` 等 E2E |
| 系统管理与运维 | 运维首页增加影响归类摘要；备份调度增加备份超期健康告警；保留备份成功与恢复演练分开展示 | `OpsView.vue`、`BackupScheduler.cs` | `ops.spec`、服务端编译 |
| 交接 | 值班摘要增加超过 30 分钟的活动报警区块；新增 `handover.spec.ts` 覆盖分区失败隔离与长时间报警 | `HandoverView.vue`、`web/tests/handover.spec.ts` | `handover.spec.ts` |

## 3. 验证记录

- `npx vue-tsc -b --pretty false`：通过。
- `npm run i18n:check`：通过（当前 4683 keys，306 files）。
- `npx vitest run src/components/dataTrust.test.ts --coverage=false`：5/5 通过。
- `npm run test:unit`：50 个测试文件、213 个测试通过；`check-mock-contract` 核对 544 处 mock 路由均存在于 353 条契约路由。
- 2026-12-13 用户选择方案 A：生产保留完整性阻断，仅更新测试夹具/数据与选择器，不放宽原有断言。
- 控制、OEE、追溯完整 E2E：32/32 通过（控制 8/8、OEE 17/17、追溯 7/7）。
- 配置向导 15/15、交接 1/1 通过。
- 服务端：`ReportSigningTests` 的签署流程样本改为不依赖历史覆盖率的报警数列，并新增“不完整覆盖率阻断签署”用例；`ReportSigningTests` 5/5、`BackupPipelineTests` 12/12，合计 17/17 通过。
- 服务端构建：`dotnet build src/Scada.Server/Scada.Server.csproj -c Release` 通过。

## 4. 未落地 / 外部依赖

| 项目 | 原因 | 后续动作 |
| --- | --- | --- |
| 报警事件级质量快照 | `AlarmEvent` 当前没有质量字段，新增需要运行时库迁移和历史数据兼容 | 单独立项评估迁移与回填 |
| SN/批次时间线、数据冲突、历史配方版本 | 需要真实批次/SN/配方历史样本和新的追溯契约；重复 SN 筛选已先落地 | 在试点产线取得脱敏样本后实施 |
| OEE 来源、数据缺口字段 | 需要服务端 OEE 汇总契约扩展 | 与 OEE 数据源负责人确认口径 |
| 交接班待跟进持久化 | 需要跨班共享状态和后端存储，不能只存在浏览器本地 | 与站点管理员确认交接流程后实施 |
| 真实断线、真机 PLC、HA 双机、现场签字 | 仓库内无法产生 | 按 `docs/delivery/` 证据包和 `docs/quality/performance-field-baseline-checklist.md` 执行 |

## 5. 已知测试风险

- 追溯扫码/串口模拟在整包运行中偶发时序波动；最终完整复跑 32/32 通过，若再次出现应先单独复跑并检查模拟器端口/超时，不要直接归因产品回归。
- 多个后端测试项目并行时可能因 `TempCleanup` 共享临时目录互相删除而产生假失败，收口时应串行复跑。
- E2E 构建、服务端构建与运行中的测试服务会争用 `bin/Release` 文件锁；应先停止测试服务再构建。