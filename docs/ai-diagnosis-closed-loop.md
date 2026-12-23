# AI 诊断闭环：案例索引、评测隔离与维修效果验证

本文说明「进一步改进 AI 诊断模块」的落地方式。原有闭环能力（预测快照、人工回填、相似案例、准确率评估）保持不变，
新增能力全部是只读诊断之上的存储、检索与统计增强，不会产生任何控制请求或网关命令。

## 1. 存储与全文检索（SQLite + FTS5）

- 原始存档仍是 `{数据目录}/ai-diagnosis/` 下不可变的 JSON 快照：`cases/{id}.json`、`outcomes/{id}.json`、
  `verifications/{id}.json`；新增 `index.db` 作为**可重建**的查询索引，首次访问时若缺失或与 JSON 文件数量不一致会整体重建。
- `cases` 表保存结构化特征列（`kind`、`engine_version`、`device_type`、`device_models`、`fault_codes`、`action_features`）
  与完整快照；`outcomes` 表保存 `split`、规范化根因码、命中标记；`verifications` 表保存验证状态与观察窗口。
- `case_fts` 是 FTS5 虚表（`tokenize='trigram'`，中文子串可直接 `MATCH`），内容覆盖问题、摘要、发现、证据、可能原因、
  检查步骤及回填的原因/方案；SQLite 构建不支持 trigram 时自动回退到 `LIKE` 扫描。
- 列表、详情、相似案例、评测与复发统计全部走索引查询，不再逐文件反序列化遍历。
- 新增 `GET /api/diagnosis-cases/search?q=关键词&limit=&kind=` 全文检索接口（受既有查看权限与设备/区域可见性约束）。

## 2. 相似案例检索：结构化特征加权

在原有文本二元组（bigram）重合度基础上增加三类可解释特征（命中项通过 `matchedFeatures` 返回，`similarityScore` 为总分）：

| 特征 | 提取来源 | 加分 |
|---|---|---|
| 故障码 | 诊断引擎原因编码（报警规则 `Key`、停机原因 `Code`）与人工回填的 `actualRootCauseCode` | +40 |
| 设备型号 | 设备关联资产台账 `Asset.Model`（关联设备 `DeviceId`；也可在创建案例/回填时用 `deviceModel` 显式指定） | +25 |
| 动作特征 | 诊断建议检查步骤的动作文本与回填的解决方案文本（二元组重合 ≥2 或包含即视为匹配） | +15 |

案例创建时会把设备类型/型号、故障码、动作特征快照到 `case.features`，后续即使台账变更也不影响历史快照。
相似候选只来自 `split=training` 的已确认回填；有查询文本时先经 FTS5 缩小候选，零命中时回退同类型经验集全量打分。

## 3. 独立评测集隔离

- `evaluation` 分集的回填不进入相似案例候选，也不参与任何复发次数统计：
  - 回填时 `training` 的 `recurrenceCount` = 既有 training 同码数 + 1；`evaluation` 只反映 training 当前计数，不含自身；
  - `ListOutcomes` 与相似案例的 `recurrenceCount` 均只按 training 记录累计；
  - 评测结果返回 `evaluationLeakCount` 审计计数（评测记录出现在 training 检索索引/统计中的数量，结构上恒为 0）。
- `GET /api/diagnosis-cases/evaluation` 不传 `split` 时**默认 `evaluation`（独立评测集）**；`training` 仅看经验集，
  只有显式 `split=all` 才汇总全部回填；非法 split 返回 400。

## 4. 分维度准确率

`AiDiagnosisEvaluation` 在 `byKind` 之外新增：

- `byDeviceType`：按案例主设备类型分组（资产 `Category`，无台账时回退设备协议名，无设备为 `unknown`）；
- `byEngineVersion`：按案例快照中的算法版本分组（`ProductVersion+diag-v1`）。

每个分组都给出 `cases / top1Hits / top3Hits / top1Rate / top3Rate`。`split` 字段回传本次统计使用的分集。

## 5. 维修后自动效果验证

- 人工回填成功即登记 `scheduled` 验证记录，观察窗口默认 `[回填时刻, 回填时刻 + 30 分钟]`
  （`Scada:Ai:RepairVerifyWindowMinutes`，轮询间隔 `Scada:Ai:RepairVerifyPollSeconds`，默认 15 秒）。
- 后台任务 `AiRepairEffectVerificationWorker` 轮询到期的 `scheduled` 记录，以回填时刻为起点、
  沿用原诊断类型与范围，只读重跑维修后窗口（`AiFaultDiagnosis.RunAsync`，仅 `View` 权限的系统访问上下文）：
  - 重跑 `answered` 且无 critical/warning 发现 → `effective`（true）；
  - 仍有 critical/warning 发现 → `not-effective`（false），并列出 `persistedSymptomCodes`；
  - 重跑为 `no_alarms`（维修后无报警）→ `effective`（摘要提示规则/采集缺失可能造成假阴性）；
  - 其他数据不足/无法判定 → `inconclusive`；重跑异常 → `failed`。
- 接口：`GET /api/diagnosis-cases/{id}/verification` 查询状态；`POST /api/diagnosis-cases/{id}/verification/run`
  立即执行一次（同样只读诊断 + 写验证记录，审计 `OperationLog`）。案例详情 `GET /api/diagnosis-cases/{id}` 同时内嵌 `verification`。

## 6. 验收指标与现状

| 指标 | 目标 | 当前状态 |
|---|---|---|
| 独立评测案例 | ≥100 条 | 自动化测试用 100 条合成案例验证门禁计算；真实现场案例数尚未验证 |
| Top1 根因命中率 | ≥65% | 合成评测集 70%；真实现场案例尚未验证 |
| Top3 根因命中率 | ≥85% | 合成评测集 100%；真实现场案例尚未验证 |
| 诊断证据可追溯率 | 100% | 由引用校验（`citationCheck`）逐例统计 |
| 独立评测数据进入检索统计 | 0 | 结构隔离，评测响应 `evaluationLeakCount` 审计 |
| 未经授权的自动控制操作 | 0 | 诊断与维修验证全程只读，测试断言无控制请求/网关命令/采集器写入 |

> 提醒：合成评测集只验证统计口径与门禁，不能替代真实现场案例验收。正式验收前需回填 ≥100 条
> `split=evaluation` 的真实现场案例，并以缺省（独立评测集）的 `/api/diagnosis-cases/evaluation` 结果为准。