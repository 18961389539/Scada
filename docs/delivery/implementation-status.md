# 交付成熟度落地状态

> 用途：记录现场交付成熟度建议在仓库内的落地状态，区分“已完成并可核对”的模板与链接，以及“必须由现场执行”的外部依赖。本文不是评分证据，也不能替代任何站点验收、恢复演练或交接签字。
>
> 更新日期：2026-12-13

## 1. 仓库内落地清单

| 建议项 | 文件 | 状态 | 核对方式 |
| --- | --- | --- | --- |
| 证据包索引与编号规范 | [README.md](README.md) | 已完成 | 相对链接检查、人工复核 |
| 证据包封面与阶段门禁 | [evidence-index.md](evidence-index.md) | 已完成 | 表格列数检查 |
| 发布基线与回退包登记 | [release-baseline-record.md](release-baseline-record.md) | 已完成 | 模板字段复核 |
| 站点验收记录 | [site-acceptance-record.md](site-acceptance-record.md) | 已完成 | 覆盖 SAT-01 至 SAT-06 |
| 恢复与升级回退演练记录 | [drill-record.md](drill-record.md) | 已完成 | 覆盖 DR-00 至 DR-05 |
| 离线值守卡 | [ops-handover-card.md](ops-handover-card.md) | 已完成 | 模板字段复核 |
| 独立交接与复交付记录 | [handover-record.md](handover-record.md) | 已完成 | 覆盖 OPS-00 至 OPS-03 |
| 缺陷与有条件接受清单 | [defect-log.md](defect-log.md) | 已完成 | 模板字段复核 |
| 现有核对单增加基线与证据字段 | [delivery-checklist.md](../delivery-checklist.md) | 已完成 | 人工复核、链接检查 |
| 发布手册增加演练记录链接与 RTO/RPO 口径 | [publishing.md](../publishing.md) | 已完成 | 链接检查 |
| 升级说明增加回退包校验 | [upgrade-notes-template.md](../upgrade-notes-template.md) | 已完成 | 人工复核 |
| 任务卡记录关联 SAT-04 | [task-cards.md](../training/task-cards.md) | 已完成 | 链接检查 |
| 性能现场清单关联 PERF-01 | [performance-field-baseline-checklist.md](../quality/performance-field-baseline-checklist.md) | 已完成 | 链接检查 |
| 根 README 增加证据包入口 | [README.md](../../README.md) | 已完成 | 链接检查 |

## 2. 外部依赖与未执行项

以下事项无法在仓库内完成，必须由站点现场或具备相应权限的人员执行；当前状态均为“未执行”。

| 阶段 | 需要的人员 / 资源 | 需要的输入 | 应产出的证据 | 当前状态 |
| --- | --- | --- | --- | --- |
| 7→8 首站验收 | 交付工程师、现场代表、站点管理员、至少两名实际操作员 | 目标工控机、代表性真机、正式交付包、约定门槛 | SAT-01 至 SAT-06、PERF-01、缺陷清单、签字页 | 未执行 |
| 8→9 恢复与升级回退 | 交付工程师、站点管理员、独立复核人 | 隔离环境、独立数据目录、加密备份、回退包、约定 RTO/RPO | DR-00 至 DR-05、数据核对结果、演练人与复核人签字 | 未执行 |
| 9→10 独立交接与复交付 | 站点运维负责人、站点管理员、第二位交付人员、第二站点或独立等效环境 | 值守卡、验收与恢复记录、支持边界 | OPS-00 至 OPS-03、交接签字、下一次演练日期 | 未执行 |

## 3. 闭环判定

- 仓库内可执行建议已全部落地：模板、互链、根入口和状态台账均已建立。
- 现场证据尚未产生：不得把本目录中的空白模板、链接检查通过或 CI 结果当作 7→8、8→9、9→10 的得分证据。
- 评审时以站点受控位置的实例化证据包为准；本文件只用于说明仓库内准备状态和外部待办。

## 4. 后续动作

1. 选定试点站点，按 [README.md](README.md) 的阶段 0 开范围会并冻结交付包。
2. 从 [release-baseline-record.md](release-baseline-record.md) 开始填写，按 [site-acceptance-record.md](site-acceptance-record.md) 完成首站验收。
3. 在隔离环境按 [drill-record.md](drill-record.md) 完成恢复与升级回退演练，先约定 RTO/RPO 再实测。
4. 按 [handover-record.md](handover-record.md) 完成管理员独立演示和第二人复交付，登记下一次演练日期。