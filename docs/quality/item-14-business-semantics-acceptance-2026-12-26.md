# 评审项 14：固化 OEE、SPC 和追溯业务口径验收（2026-12-26）

> 目标：统一班次/工厂日历、时区/夏令时、停机与微停规则、手工修正原因与审批、结果来源、规则变更历史重算与前后差异报告，避免同一批数据在不同页面得到不同结果。

## 1. 验收结论

**通过（工程实现与定向自动化验证）**。

已建立跨配置库/运行库的统一口径版本库、自动固化链路、OEE/SPC/追溯结果指纹、手工修正与人工补录审批、历史重算引擎、差异报告 REST API 与“业务口径治理”页面；OEE/SPC/追溯主页面均已展示计算时口径版本或来源指纹。

## 2. 建议能力对照

| 建议能力 | 实现 | 主要位置 |
| --- | --- | --- |
| 班次和工厂日历版本 | `FactoryCalendarVersion` 固化时区、源修订号与完整班次清单；OEE 规则版本内嵌 `CalendarVersion`；班次/时区变更自动固化 | `BusinessSemantics.cs`、`BusinessSemanticsService.cs`、`OeeConfigurationCommands.cs` |
| 时区和夏令时处理 | OEE 按工厂固定时区展开班次；跨午夜与 23/25 小时 DST 日由固定时区规则展开，重算使用快照时区/日历 | `OeeService.ExpandShifts`、`BusinessSemanticsTests` |
| 计划停机、故障停机、微停规则版本 | OEE 快照包含停机原因 `IsPlanned/Category`、阈值 `MicroStopMaxSec`、状态映射、理想节拍/目标、产线/产品/班次；所有变更自动递增版本 | `OeeRuleSnapshot`、`OeeConfigurationCommands.cs`、`OeeOperationCommands.cs` |
| 手工修正原因和审批 | OEE 产量修正与追溯人工补录增加 `reasonCode/status/requiresApproval/approvedBy/approvalNote`；待审批不影响指标/历史，禁止自审，批准后写入审计 | `OeeOperationCommands.cs`、`TraceabilityManualRecordCommands.cs`、`OeeConfigView.vue`、`TraceabilityManualRecordsPanel.vue` |
| 计算结果来源追溯 | OEE `provenance`（时区/日历/规则哈希/输入摘要/结果摘要/计数）及导出首表；SPC 样本与控制图规则版本/指纹；追溯记录 `ruleSnapshotHash` 与任务 `ruleSetHash` | `OeeService.cs`、`OeeExport.cs`、`SpcEndpoints.cs`、`TraceabilityMapper.cs` |
| 规则变更后的历史重算 | OEE/SPC/追溯只读重算，按固定快照重放历史数据，写入 `BusinessRecomputeRun` | `BusinessSemanticsMath.cs`、`BusinessSemanticsService.cs` |
| 重算前后差异报告 | 保存前后完整 JSON、SHA-256、逐项差异（数值/文本/差值/相对变化/规则变化说明）；页面提供明细抽屉与原始结果 | `/api/business-semantics/recompute-runs`、`BusinessSemanticsView.vue` |

## 3. 关键行为

### 3.1 自动版本固化

- OEE：产线、产品、班次、停机原因、OEE 阈值、班次时区的保存/删除。
- SPC：控制图创建、修改、重置控制限。
- 追溯：追溯任务创建/更新（配置库事务内）。
- 同一快照重复保存不会无意义递增版本；旧版本置为 `superseded` 并记录 `effectiveToTs`。

### 3.2 来源一致性

- OEE `ruleSetHash` 始终基于全部产线/产品/原因/班次与当前阈值，不因按线筛选变化，且与当前生效 `BusinessRuleVersion.DefinitionHash` 一致（API 测试断言）。
- OEE `calendarVersion` 优先取最新 `FactoryCalendarVersion.Version`，无工厂日历版本时回退站点修订号。
- OEE 已批准产量修正才进入计算、预聚合、损失分析与重算；`Pending` 不计入。
- SPC 样本 `ruleVersion/ruleSetHash` 与控制图版本/定义哈希一致。
- 追溯记录写入采集时规则哈希；未批准人工补录不进入普通历史、产品概览与 AI 诊断。

### 3.3 审批与审计

- OEE 修正、追溯补录：提交人之外、具备目标区域 `Configure` 权限的用户才可批准/驳回；自审返回 409；重复审批返回 409。
- 批准/驳回写入 `OperationLog`；OEE 修正批准后触发预聚合重建并绑定当前 OEE 规则版本。
- 人工补录列表支持 `status=Pending|Approved|Rejected` 过滤；无效状态返回 400。

### 3.4 历史重算与差异

- OEE：对比整体/逐线 A/P/Q/OEE、时间与产量，以及阈值、微停阈值、停机原因计划/分类、班次、状态映射、节拍/目标、产线/产品增删。
- SPC：重放区间结束前样本序列，比较逐样本判异代码、Cp/Cpk 与规则开关/限值/子组参数变化。
- 追溯：按各版本判定映射重算每条记录的 Outcome，记录前后通过/失败计数与变化清单。
- 保存 `beforeHash` / `afterHash`、输入摘要、版本 ID、日历版本、时区、耗时与创建人；修复追溯重算前后摘要复用导致哈希相同的问题。

## 4. 权限与 API

- 查询版本/日历：`View`。
- 固化日历/OEE：`GlobalConfigure`；固化 SPC/追溯：目标区域 `Configure`。
- 重算：OEE 单区域或单线需该区域 `Configure`，跨区域需全局 `Configure`；SPC/追溯需对应区域 `Configure`。
- 重算报告列表/详情：`GlobalConfigure`。
- 新增/修改写端点均标记配置写请求并带失败审计过滤器。

完整 API 表与数据模型见 [docs/business-semantics.md](../business-semantics.md)。

## 5. 前端

- 新增路由 `/config/business-semantics`（全局配置），导航“业务口径治理”，懒加载且从 PWA 预缓存排除。
- 版本页：筛选/查看规则定义 JSON、固化当前 OEE 口径；工厂日历页：查看/固化时区与班次版本。
- 重算页：动态选择 OEE 区域/产线、SPC 控制图或追溯任务，选择基线与候选版本，执行重算，查看差异表和前后完整结果。
- OEE 页面展示 `provenance`；SPC 页面展示当前/样本规则版本与指纹；追溯表格展示记录口径指纹；OEE 修正历史与追溯人工补录面板支持状态/原因/审批操作。

## 6. 测试与验证结果

执行环境：Windows、.NET 10.0.302、Node v25.2.0；前端单测使用工作区 Node v24 执行，完整生产构建使用系统 npm。

| 检查 | 命令 | 结果 |
| --- | --- | --- |
| Engine 业务口径单测 | `dotnet test tests\Scada.Engine.Tests\Scada.Engine.Tests.csproj -c Release --filter "FullyQualifiedName~BusinessSemanticsTests"` | **5/5 通过**（OEE 停机分类重算、SPC 规则重算、追溯映射重算、DST 23/25 小时日、哈希确定性） |
| Server 业务口径 API | `dotnet test tests\Scada.Server.Tests\Scada.Server.Tests.csproj -c Release --filter "FullyQualifiedName~BusinessSemanticsApiTests"` | **5/5 通过**（来源哈希、规则版本、产线/产品变更固化、待审批修正、SPC/追溯重算、补录审批与状态过滤） |
| Server OEE/SPC/追溯回归 | 与 `BusinessSemanticsApiTests`、`OeeApiTests`、`SpcQualityApiTests`、`TraceabilityApiTests` 合并执行 | **37/37 通过** |
| Data 迁移回归 | `dotnet test tests\Scada.Data.Tests\Scada.Data.Tests.csproj -c Release --filter "FullyQualifiedName~Migration"` | **19/19 通过** |
| 前端定向单测 | Node 24 `vitest run src/views/SpcView.test.ts src/nav/catalog.test.ts` | **9/9 通过** |
| 前端 i18n 门禁 | `cd web && npm run i18n:check` | **通过**：8916 键、581 文件 |
| OpenAPI 契约 | `cd web && npm run api:types:update && npm run api:types:check` | **通过**：60 个拆分契约一致；响应覆盖 540/949；344 个同名 DTO 已登记；兼容策略/变更日志一致 |
| 前端类型检查 | `cd web && npx vue-tsc -b` | **通过**（0 错误） |
| 前端生产构建 | `cd web && npm run build` 各步骤（`vue-tsc`、`vite build`、`check:bundle`） | **通过**；治理页面为懒加载块 23.36 kB，预缓存 398 项 6411659 字节，`bundle-budget.json` 已更新基线并说明原因 |

### 6.1 共享脏工作树中的无关失败

本轮工作区同时包含其他评审项改动，以下失败与本项无关：

- `EndpointWriteClassificationTests.EveryNonGetEndpointDeclaresWhetherItChangesTheField`：仅因并行新增 `POST /api/alarms/{id}/suppress|unsuppress|escalate` 未登记现场写清单；本项新端点未出现在失败列表。
- `TraceabilityTests.RepeatedReplyRetryRecordsAttemptAndRetryReasons`：在临时移除本项 `RuleSnapshotHash` 写入后仍以相同断言失败，确认由并行控制幂等改动与旧测试交互导致，与本项无关。
- `LocalizationTests.EveryUserFacingBackendMessageHasAnEnglishTranslation`：共享工作树存在大量其他项的未翻译中文提示；本项新增的 OEE/SPC/追溯重算、审批、来源导出中文提示均已补充英文对照到 `messages.en-US.json`，并清除了 3 条已翻译的旧基线项（基线 607→604）。
- 前端全量单测：`102/104` 文件、`498/504` 用例通过；失败为并行改动导致的 `useAlarmsView.test.ts`（queryPage 新增 AbortSignal 参数）与 `useAlarmSession.test.ts`（hub mock 缺 `hubState`），本项涉及的 Spc/导航/契约/构建/多语言检查均通过。

## 7. 边界与未覆盖项

- 停机事件维持现有“确认原因 + 控制权限 + 审计日志”模式；未新增停机事件的独立双人审批状态机。
- 规则变更后重算由用户/管理员按时间范围触发，不自动批量改写历史生产记录或对外重发结果。
- SPC 重算按采样代次读取区间结束前最多 10,000 条样本；采样口径变化进入新代次后不跨代混算。
- OEE 多线整体性能率按运行时间加权汇总行性能率，逐线结果仍按各线独立口径。
- 全量 Playwright 浏览器端到端未在本轮执行；本项由 REST 集成测试、前端类型/构建/定向单测及多语言/契约门禁覆盖。
