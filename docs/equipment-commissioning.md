# 设备自动调试助手

面向非标自动化设备厂家现场调试：导入 **PLC 变量表、IO 清单、动作清单与设备节拍要求**，自动形成 8 大类调试检查任务；第一版只做 **只读采集 + 人工确认**，自动生成调试报告，并与现有 FAT/SAT 验收模块关联。

- 前端页面：**设备自动调试助手**（`/acceptance/commissioning`，导航位于“验收与案例”之后）。
- 后端接口前缀：`/api/commissioning`（View 权限读取，Configure 权限写入，操作审计 `TargetType = "Commissioning"`）。
- 只读语义：采样只消费实时总线上的测点值，不修改任何测点/设备配置，不产生写 PLC 的请求；人工确认只记录结论，不代替设备动作。

## 使用流程

1. **新建调试会话**（`POST /sessions`），会话状态 `draft → monitoring → stopped`，每次导入/确认/整改均带配置版本号 `configVersion`。
2. **导入清单**（`POST /sessions/{id}/imports/preview` 预览 → `POST /sessions/{id}/imports` 导入）：支持 `.csv/.tsv/.txt/.xlsx`（表头中文，字段别名见 `GET /catalog` 模板）；解析逐行给出接受/拒绝原因与 SHA-256。
3. **生成检查任务**：导入即按清单自动派生检查任务与初始问题（未映射/缺信号等）。
4. **只读监测**：`POST /sessions/{id}/monitor/start` 开始累计采样，`POST /sessions/{id}/monitor/stop` 停止；监测中前端每 3 秒轮询会话详情，也可 `POST /sessions/{id}/evaluate` 手动触发重算。
5. **人工确认**：对任一任务标记 通过 / 失败 / 豁免 / 清除确认（`POST /sessions/{id}/tasks/confirm`，带备注），人工结论优先于自动结论。
6. **问题整改与复验**：`rectify`（整改说明）→ `verify`（默认重置观察窗口返回 `pending`，待新证据后以 `resetObservation=false` 复验）→ `close`（仅 `verified` 可关闭）；整改/复验期间发现再次出现会自动重开 `reopened`。
7. **调试报告**：`POST /sessions/{id}/reports` 生成不可变报告（含内容哈希），`GET /reports/{id}/export?format=xlsx|pdf` 导出。
8. **FAT/SAT 关联**：`POST /sessions/{id}/acceptance` 关联阶段 `fat|sat`（未指定时立即运行现有项目验收并记录关联），会话就绪状态汇总活动问题、错误发现、待验证任务。

## 导入模板

| 模板 | 必填列 | 可选列 | 说明 |
| --- | --- | --- | --- |
| IO 清单 | 点位编号、名称 | 方向(DI/DO/AI/AO)、地址、设备、工站、测点名称/测点ID、单位、预期 | 每行一个 IO 点位，按测点名称或测点ID 绑定已有测点 |
| PLC 变量表 | 变量名 | 地址、数据类型、注释、设备、工站、测点名称、单位 | 自动识别 Bool/String 与模拟量并纳入 IO 检查 |
| 动作清单 | 动作编号、动作名称、类型（气缸/伺服/机器人/真空/通用） | 工站、顺序、开始信号、到位信号、到位信号2、目标位置信号、实际位置信号、忙碌信号、异常信号、真空压力信号、超时(ms)、节拍要求(ms)、允许偏差、目标位置值、压力下限、压力上限、压力波动上限、建立时间上限(ms) | 信号列填已有测点名称或测点ID；顺序 > 0 参与工序检查 |
| 设备节拍要求 | 工站 | 节拍要求(ms)/节拍要求(秒)、最大等待(ms)、备注 | 每个工站一行，与动作清单的工站名对应 |

## 8 类检查任务

任务键规则：`io:{pointKey}`、`cylinder:inposition|duration:{actionKey}`、`cylinder:order:{station}`、`servo:position:{actionKey}`、`robot:handshake:{actionKey}`、`vacuum:establish|stability:{actionKey}`、`sequence:{station}`、`takt:station:{station}`、`takt:bottleneck`、`alarm:rule:{ruleId}`。

| 类别 | 自动分析内容 |
| --- | --- |
| IO 检查 | 有效变化次数、长时间不变化、无采样、信号异常、坏质量占比、重复绑定（多个点位绑定同一测点） |
| 气缸检查 | 到位信号、动作耗时、到位顺序（同工站按顺序编号） |
| 伺服检查 | 目标位置 vs 实际位置、到位偏差（超允许偏差持续判失败） |
| 机器人检查 | 启动、忙碌、完成、异常四信号握手顺序与超时 |
| 真空系统 | 真空建立时间（压力降至达标上限用时）、保压期压力稳定性（波动带宽与上下限） |
| 工序检查 | 同工站动作漏步骤、重复步骤、顺序异常 |
| 节拍检查 | 单动作/工站节拍超时、动作间等待时间、瓶颈工站（各工站实测节拍与要求对比） |
| 报警检查 | 报警触发、恢复、确认与关联测点（活动报警、未确认与未及时恢复） |

### 有效变化与验证状态

- **有效变化**：仅统计非仿真、质量 Good、非 NaN/Inf、非乱序旧样本，且相对基线发生变化的样本；同时分别累计总采样、坏质量、仿真、异常与乱序样本数。
- **点位验证状态**：`verified`（有效变化次数 ≥ `MinValidChanges`，默认 1）、`unverified`（已映射但未达到）、`manually-confirmed`（人工确认）、`unmapped`（未绑定测点，单列不计入未验证）。
- **任务状态**：`pending | unverified | passed | warning | failed | blocked | waived`；**问题状态**：`open | rectified | verified | reopened | closed`；**报告结论**：`pass | warning | fail | in-progress`。
- **默认阈值**（`CommissioningThresholds`）：`StuckAfterMs 300s`（有采样但长期无有效变化）、`NoDataAfterMs 60s`（完全无采样）、`BadQualityRatio 20%` 且至少 3 条坏质量、`AlarmTimeoutMs 60s`、`DefaultActionTimeoutMs 5s`、`DefaultWaitMs 2s`。

## 主要接口

| 能力 | 接口 |
| --- | --- |
| 模板目录 | `GET /catalog` |
| 会话 | `GET/POST /sessions`、`GET /sessions/{id}`、`GET /sessions/{id}/summary` |
| 导入 | `POST /sessions/{id}/imports/preview`、`POST /sessions/{id}/imports` |
| 监测与评估 | `POST /sessions/{id}/monitor/start`、`POST /sessions/{id}/monitor/stop`、`POST /sessions/{id}/evaluate` |
| 人工确认与测点绑定 | `POST /sessions/{id}/tasks/confirm`、`PUT /sessions/{id}/points/mapping` |
| 问题闭环 | `POST /sessions/{id}/issues/{issueId}/rectify`、`.../verify`、`.../close` |
| 报告 | `POST/GET /sessions/{id}/reports`、`GET /reports`、`GET /reports/{reportId}`、`GET /reports/{reportId}/export?format=xlsx\|pdf` |
| FAT/SAT 关联 | `GET /sessions/{id}/acceptance`、`POST /sessions/{id}/acceptance` |

## 验收目标与验证

| 验收目标 | 结果 |
| --- | --- |
| 导入 1000 个 IO 点位并生成检查清单 | 预览 1000 行接受 1000 行；导入生成 1000 个 IO 检查任务与 1000 条未映射问题 |
| 自动记录每个点位有效变化次数 | 只读采样累计 `validChangeCount` 及上升/下降次数、坏质量/仿真/乱序计数 |
| 自动标记未验证点位 | 概览显示 已验证 0 · 未验证 0 · 人工确认 0 · 未映射 1000；点位页支持“仅未验证/仅未映射”筛选 |
| 生成调试问题清单 | 问题清单按状态/类别/严重度筛选，含复验历史与整改/复验/关闭闭环 |
| 问题整改后重新验证 | 整改→复验记录复验次数与历史（`recheckAttempts`、`verifications`），复验窗口内再次出现自动重开 |

- 后端测试：`tests/Scada.Server.Tests/CommissioningTests.cs` 6/6 通过。
- 前端 E2E：`web/tests/equipment-commissioning.spec.ts` 通过（真实服务端 + 1000 点位导入 + 监测/评估/停止 + 整改复验 + 报告生成/查看 + FAT 验收关联）。
- 前端门禁：`vue-tsc -b --force`、`eslint`、`npm run build`（含 `check:bundle`）、`i18n-check`、`access-check`、`check-api-contract` 均通过。

## 主要文件

- 服务端：`src/Scada.Server/Commissioning/`（`CommissioningModels`、`CommissioningText`、`CommissioningCatalog`、`CommissioningImportParser`、`CommissioningObservation`、`CommissioningEvaluator`、`CommissioningService`、`CommissioningExport`）、`src/Scada.Server/Endpoints/CommissioningEndpoints.cs`
- 前端：`web/src/views/CommissioningView.vue`、`web/src/api/commissioning.ts`（路由 `acceptance/commissioning`，导航 `commissioning`）
- 测试：`tests/Scada.Server.Tests/CommissioningTests.cs`、`web/tests/equipment-commissioning.spec.ts`