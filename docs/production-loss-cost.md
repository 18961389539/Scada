# 生产损失金额自动分析

把 OEE 的停机、速度与质量损失统一折算为 **损失时间、损失产量与估算损失金额**，并用同一套损失成本口径支撑今日/本月洞察、改善与改造项目收益对比、维修后产能恢复和每月设备改善报告。

对应前端页面：**生产损失分析**（`/oee/loss-cost`）；后端接口前缀：`/api/oee/loss-cost`。

## 计算口径

- 损失类别：`Fault` 设备故障、`Starved` 等待上料、`Blocked` 堵料阻塞、`Changeover` 换型、`Waiting` 等待待机、`MicroStop` 微停、`SpeedLoss` 节拍劣化、`Quality` 质量不良、`Other` 其他。
- 停机与速度损失直接复用 OEE 设备损失分析（`OeeLossMath.Analyze`）：重叠停机先归一化只计一次；计划停机不计损失；微停只在 `MicroStop` 计一次；速度损失与停机时间互斥，不重复计时。
- 停机类损失产量 = 损失时长 ÷ 标准节拍（`IdealCycleSec`）；速度损失产量由实际运行时与标准产量差值给出；质量损失产量 = 不良（Reject）+ 报废（Scrap）。
- 估算金额：
  - 停机 / 速度损失：`损失产量 × 单位贡献利润`
  - 质量损失：`不良件数 × 不良损失单价 + 报废件数 × 报废成本`
  - 未配置单位贡献利润时不臆造金额：金额为 `null`，计入 `uncostedUnits`，并在 `gaps` 中返回缺口（前端展示“未配置单价”）。

示例（节拍 15s、单位贡献利润 20 元/件）：设备故障 32 分钟 → 128 件 → 2560 元；等待上料 25 分钟 → 100 件 → 2000 元；节拍劣化 18 分钟 → 72 件 → 1440 元；换型 15 分钟 → 60 件 → 1200 元；质量不良 35 件 → 700 元；合计 90 分钟 / 395 件 / 7900 元。

## 成本配置

`GET/PUT /api/oee/loss-cost/config`（写入需全局 `Configure` 权限，带 `revision` 乐观锁，冲突返回 409）：

- 默认单价：`defaultUnitContributionMargin`、`defaultUnitScrapCost`、`defaultUnitRejectCost`、`currency`（默认 `CNY`）。
- 按产线 / 产品单价规则 `rates`：匹配顺序 **产线+产品 → 产线 → 产品 → 默认**，字段级回退；报废/不良单价留空时回退到单位贡献利润并在 `gaps` 标注。
- 损失归属规则 `attributionRules`：按 `reasonCode` 精确匹配或 `reasonKeyword` 包含匹配（先匹配者生效），把原因归到指定损失类别；未命中按停机状态和原因名称自动分类。规则只改变类别归属，不改变损失总量。
- 配置保存在 `{配置库目录}/oee-loss-cost.json`（原子写、热加载、最多各 200 条规则）。

## 分析、洞察与项目评估

| 能力 | 接口 | 说明 |
| --- | --- | --- |
| 损失分析 | `GET /analysis` | 参数 `from/to/areaId/lineId/productId/shiftId/compareFrom/compareTo`；返回 `summary`、`rows`（类别、时长、产量、金额、占比、来源）、`reasons`、`devices`、`lines`、`gaps`、`comparison` |
| 经营洞察 | `GET /insights` | 今日最大损失原因、今日/本月估算损失、本月主要停机设备 Top 5、最有价值改善项目 |
| 改善项目 CRUD | `GET/POST /projects`、`PUT/DELETE /projects/{id}` | 配置基准期 `baselineFrom..To` 与改善后 `afterFrom..To` 两个区间及投资额；项目写需对应产线所在区域的 `Configure` 权限 |
| 收益评估 | `GET /projects`、`GET /projects/{id}/evaluation` | 日均节省 = 基准日均损失 − 改善后日均损失；年化 = 日均 × 365；回收期 = 投资 ÷ 月化节省；ROI = 年化净收益 ÷ 投资；结论 `saving/worse/no-change/insufficient-data` |
| 维修后产能恢复 | `GET /repair-recovery?days&lineId&threshold` | 以已结束的 `Fault` 停机为锚点，对比故障前完整小时桶基准产能与修复后逐小时产量，给出首小时/平均恢复率、达到并保持阈值的恢复用时与状态 |

评估口径为“实际损失成本差值（估算）”：基准期或改善后缺失单价导致金额不可用时，结论为 `insufficient-data` 并列出 `dataGaps`，不给出虚假收益。

## 月度设备改善报告

- 后台任务 `OeeImprovementReportWorker` 在非备机状态启动 45 秒后、此后每小时检查一次，自动补生成上一个自然月的报告（该月无任何损失数据时不写空报告）。
- `POST /reports/generate?month=YYYY-MM` 手动补生成（默认上月；需全局 `Configure`）；`GET /reports` 列出已生成报告；`GET /reports/{month}` 读取 JSON 与 Markdown。
- 报告保存为 `{配置库目录}/oee-improvement-reports/{month}.json` 与 `{month}.md`；Markdown 含损失概览表、主要损失原因 Top 10、主要停机设备 Top 5、最有价值改善项目、项目收益对比、维修后产能恢复、改善建议、数据口径与缺口。

## 主要文件

- 引擎：`src/Scada.Engine/OeeCost/`（`OeeLossCostModels/Math/Store/Service`、`OeeRepairRecoveryMath`、`OeeImprovementReportWriter`、`OeeImprovementReportWorker`）
- 服务端：`src/Scada.Server/Endpoints/OeeLossCostEndpoints.cs`
- 前端：`web/src/views/OeeLossCostView.vue`、`web/src/api/oeeLossCost.ts`
- 测试：`tests/Scada.Engine.Tests/OeeLossCostTests.cs`、`tests/Scada.Server.Tests/OeeLossCostApiTests.cs`