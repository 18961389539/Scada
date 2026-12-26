# OEE、SPC 与追溯业务口径治理

> 目标：同一批原始数据在不同页面、不同导出物中采用同一套版本化业务口径；所有结果可回答“用了哪版规则、哪版工厂日历、哪批输入、算出什么摘要”，规则变更后可生成历史重算差异报告。

## 1. 口径版本模型

配置库新增两张不可变口径表：

| 表 | 作用 |
| --- | --- |
| `BusinessRuleVersion` | 按 `Domain + Scope` 单调递增保存规则快照、定义哈希、状态、生效区间、工厂日历版本、时区、创建人与说明 |
| `FactoryCalendarVersion` | 固化工厂时区、源配置修订号与完整班次清单 JSON，并记录定义哈希 |

业务域与作用范围：

| Domain | Scope | 固化内容 |
| --- | --- | --- |
| `oee` | `global` | OEE 阈值、微停阈值、计划/故障/换型停机原因分类、产线状态映射与节拍/目标、产品节拍、班次清单、时区与工厂日历版本 |
| `spc` | `chart:{chartId}` | 控制图类型、子组大小、采样口径、基线子组数、控制限、规格限、五类判异规则、预警/报警级别与配置版本 |
| `traceability` | `job:{jobId}` | 追溯任务字段、判定映射（Pass/Fail 数值）、任务修订号 |

规则变化时自动固化新版本，旧版本置为 `superseded` 并写入 `effectiveToTs`：

- OEE：产线、产品、班次、停机原因、OEE 阈值、班次时区的保存/删除。
- SPC：控制图创建、修改、重置控制限。
- 追溯：追溯任务创建、修改（在配置库事务内写入）。
- 工厂日历：班次或时区变化时同步固化 `FactoryCalendarVersion`。

## 2. 时区和夏令时口径

- OEE 解析产线所属区域的班次，并以工厂日历固定时区展开 `[from,to)` 班次窗口，而不是使用服务器本地时区。
- 班次按本地墙上时间定义；跨午夜班次把结束时间落到次日。夏令时切换日按真实 UTC 实例展开，因此春季切换日可能为 23 小时、秋季为 25 小时。
- 重算使用规则快照中的 `TimeZoneId` 与 `CalendarVersion` 重新展开历史班次窗口，不随当前时区变化。
- OEE 来源信息中的 `calendarVersion` 指向最新的 `FactoryCalendarVersion.Version`；无工厂日历版本时回退到站点配置修订号。

## 3. 计算结果来源追溯

### 3.1 OEE

`GET /api/oee/analytics` 返回 `provenance`：

```json
{
  "timeZoneId": "Asia/Shanghai",
  "calendarVersion": 3,
  "ruleSetHash": "对全局 OEE 规则快照的 SHA-256",
  "inputDigest": "时间范围、停机事件、排除区间、已批准修正、计数器事件、预聚合桶摘要",
  "resultHash": "本次结果对象摘要",
  "computedAtTs": 1766740000000,
  "downtimeEventCount": 12,
  "excludedIntervalCount": 2,
  "correctionCount": 1,
  "rollupCount": 144
}
```

- `ruleSetHash` 始终基于**全部**已配置产线/产品/原因/班次与当前阈值，按产线筛选不会生成不同规则指纹；同一版规则下应与 `BusinessRuleVersion.DefinitionHash` 一致。
- 只有 `Approved`（或历史空状态）的产量修正进入 OEE 计算；`Pending` 修正不改变 KPI 与预聚合。
- OEE Excel/PDF 导出首张工作表增加“口径来源”区块，写入上述摘要与输入计数。

### 3.2 SPC

- 每次计算样本时写入 `SpcSample.RuleVersion`（与控制图配置版本对应）和 `SpcSample.RuleSetHash`（规则快照 SHA-256）。
- 控制图当前视图返回 `ruleVersion` 与 `ruleSetHash`，样本详情返回计算当时的版本与指纹。

### 3.3 追溯

- 每条自动采集记录写入 `TraceabilityRecord.RuleSnapshotHash`。
- 追溯任务响应返回当前 `ruleSetHash`；记录查询返回 `ruleSnapshotHash`，页面以短指纹 + 完整 tooltip 展示。

## 4. 手工修正原因与审批

### 4.1 OEE 产量修正

- 新增/扩展字段：`reasonCode`、`status`、`requiresApproval`、`approvedBy`、`approvedTs`、`approvalNote`、`ruleVersionId`。
- 支持原因代码：`ManualCount`、`SensorFault`、`CounterReset`、`Rework`、`ScrapReclassification`、`Other`。
- 提交时 `requireApproval=true` 则进入 `Pending`，不进入 OEE 计算、预聚合与损失分析，直到审批通过；未要求审批时自动 `Approved` 并绑定当前生效规则版本。
- 审批接口：`POST /api/oee/corrections/{id}/approve`、`POST /api/oee/corrections/{id}/reject`。
- 审批要求区域 `Configure` 权限，且审批人不得与提交人相同；批准后触发 OEE 预聚合重建，并写 `OperationLog`。

### 4.2 追溯人工补录

- 人工补录支持 `requireApproval`，审批字段与 OEE 修正一致；`Pending` 记录不出现在普通追溯历史、产品概览、AI 诊断及重算基线中。
- 审批接口：`POST /api/traceability/manual-records/{id}/approve|reject`，同样执行区域配置权限、禁止自审和审计留痕。
- 人工补录列表支持 `status=Pending|Approved|Rejected` 过滤。

### 4.3 停机事件

停机事件继续使用现有确认原因、控制权限与 `OperationLog` 留痕；本轮未引入停机事件的独立双人审批状态机。

## 5. 历史重算与差异报告

重算只读取原始记录/预聚合与规则快照，不直接改写生产记录、控制命令或报警。

重算任务保存到运行库 `BusinessRecomputeRun`：

- 域、范围、时间区间、区域；
- 基线/候选版本 ID 与版本号；
- 日历版本、时区；
- 输入摘要、重算前/后完整结果 JSON 与 SHA-256；
- 逐项差异（`scope`、`metric`、`key`、前后数值/文本、差值、相对百分比、说明）；
- 中文摘要、创建人、创建时间、耗时、完成状态。

差异类型：

- OEE：整体与逐线 A/P/Q/OEE、计划/运行/停机/计划停机/排除时长、产量、故障次数，以及时区、日历、阈值、微停阈值、停机原因计划/分类、班次、状态映射、节拍/目标、产线/产品增删变化。
- SPC：逐样本判异代码、Cp/Cpk 变化，以及规则开关、控制限、规格限、子组、基线等规则差异。
- 追溯：逐记录 Outcome 变化（Passed/Failed/Unknown/NotEvaluated）与判定映射差异。

## 6. REST API

前缀：`/api/business-semantics`

| 方法 | 路径 | 说明 | 权限 |
| --- | --- | --- | --- |
| GET | `/versions?domain=&scope=&take=` | 查询规则版本 | View |
| GET | `/versions/{id}` | 查询单个规则版本与定义 JSON | View |
| GET | `/calendar/versions` | 查询工厂日历版本 | View |
| POST | `/calendar/publish` | 固化当前时区与班次 | GlobalConfigure |
| POST | `/oee/rules/publish` | 固化当前 OEE 口径 | GlobalConfigure |
| POST | `/spc/charts/{chartId}/publish` | 固化 SPC 控制图口径 | 区域 Configure |
| POST | `/traceability/jobs/{jobId}/publish` | 固化追溯任务口径 | 区域 Configure |
| POST | `/oee/recompute` | OEE 历史重算 | 区域/跨区域 Configure |
| POST | `/spc/recompute` | SPC 历史重算 | 区域 Configure |
| POST | `/traceability/recompute` | 追溯历史重算 | 区域 Configure |
| GET | `/recompute-runs?domain=&take=` | 查询重算报告列表 | GlobalConfigure |
| GET | `/recompute-runs/{id}` | 查询重算报告详情 | GlobalConfigure |

写操作均标记为配置写请求并经过失败审计过滤器。

## 7. 前端入口

新增“业务口径治理”页面（`/config/business-semantics`，全局配置权限）：

- 规则版本：按业务域筛选、查看定义 JSON、固化当前 OEE 口径；
- 工厂日历：查看/固化时区与班次清单版本；
- 历史重算与差异：选择 OEE 区域/产线、SPC 控制图或追溯任务与时间范围，执行重算、查看差异明细及前后完整结果。

既有页面来源展示：

- OEE 页面展示时区、日历版本、规则指纹、输入/结果摘要与输入计数；
- SPC 页面展示控制图当前规则版本/指纹及样本计算时版本；
- 追溯记录表展示记录的口径指纹；
- 产量修正历史与追溯人工补录面板支持原因代码、审批状态、审批人/说明及待审批操作。

## 8. 边界与说明

- 重算报告保留运行库清理策略；查询默认最多取 200 条。
- SPC 历史重算按控制图采样代次（`Revision`）读取样本，最多读取区间结束前的 10,000 条样本；采样口径变化形成新代次时不混算旧样本。
- OEE 多产线重算的整体性能率按运行时间加权汇总行性能率，适用于规则变化影响分析；逐线结果保持每线独立口径。
- 规则版本存储完整定义快照；`definitionHash` 为 SHA-256 十六进制字符串。
- 自动固化是“规则变更的同事务/紧随保存后的快照”，不替代配置实体的业务审计日志；两者共同构成配置变更审计链。
