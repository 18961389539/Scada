# SCADA 改进项闭环台账（2026-12-15）

说明：本轮只落地源码、测试与留证；未执行 `git commit` / `git push`，工作区改动保留，提交需用户明确授权。

## 批次总览

| 批次 | 改进项 | 主责 | 门槛 | 证据 | 结果 |
|---|---|---|---|---|---|
| PR-1 | 后端统一提供测点时效阈值 | 后端 | `RealtimeFreshnessTests` 2/2 | EV-FRESH-02 | 已闭环 |
| PR-1 | 实时列表复用统一阈值与 dataTrust | 前端 | `npm run test:unit` + `freshness-ui.spec` | EV-FRESH-04/07 | 已闭环 |
| PR-1 | 运行画面复用统一阈值 | 前端 | `npm run test:unit` + `freshness-ui.spec` | EV-FRESH-05/07 | 已闭环 |
| PR-1 | 连接状态、样本时效、采集质量分开 | 前端 | `dataTrust.test.ts` | EV-FRESH-06 | 已闭环 |
| PR-1 | 过期边界/快照失败/重连/新值四场景 | 测试 | 纯函数测试 + 行为 E2E | EV-FRESH-07 | 已闭环 |
| PR-1 | 不改报警引擎与归档策略 | 后端 | `TagFreshness`/`ArchivePolicy` 无改动，服务端全量回归 | EV-FRESH-09 | 已闭环 |
| PR-2 | 命令反馈四态分类 | 前端 | `commandFeedback.test.ts` 5/5 | EV-CMD-02 | 已闭环 |
| PR-2 | CommandReceipt 复用同一套展示逻辑 | 前端 | `CommandReceipt.test.ts` + `command-receipt.spec` | EV-CMD-03/08 | 已闭环 |
| PR-2 | 画面普通写入明确拒绝/未知区分 | 前端 | `command-receipt.spec` 2/2 | EV-CMD-04/08 | 已闭环 |
| PR-2 | 点动保持原语义，顺控沿用既有反馈 | 前端/测试 | `commandFeedback.test.ts` + `sequenceRunFeedback.test.ts` | EV-CMD-07 | 已闭环 |
| PR-2 | 查询回执不产生第二次提交 | 测试 | `command-receipt.spec` 断言 POST 次数 = 1 | EV-CMD-08 | 已闭环 |
| P1 | 设备详情只读接入检查面板 | 前端 | `commissioning-check.spec` 4/4 | EV-ONB-03/04 | 已闭环 |
| P1 | 四步顺序与第一个未通过步骤 | 前端 | `commissioningCheck.test.ts` 6/6 | EV-ONB-01/02 | 已闭环 |
| P1 | 版本未应用/无有效读数/未绑定三种下一步 | 测试 | `commissioning-check.spec` | EV-ONB-04/06 | 已闭环 |
| P1 | 诊断不可用显示未核实 | 前端/测试 | `commissioning-check.spec` | EV-ONB-05 | 已闭环 |
| NEXT | 测点组件级反向引用 | 后端 | `TagUsageTests` 8/8 | EV-IMPACT-01 | 已闭环 |
| NEXT | 草稿引用与运行中引用分开 | 后端/前端 | `TagUsageTests` + 组件 DOM 测试 | EV-IMPACT-02/03 | 已闭环 |
| NEXT | 一个测点影响多张画面 | 测试 | `TagUsageTests`（2 张已发布 + 1 张草稿） | EV-IMPACT-04 | 已闭环 |
| NEXT | 扩到布局与模板 | 后端/前端 | `TagUsageTests` 布局断言 + `tag-usage-layouts` DOM 测试 | EV-IMPACT-05 | 已闭环 |

## 留证命令

| 证据编号 | 命令/断言 | 本轮结果 |
|---|---|---|
| EV-FRESH-01 | 新增测试在实现前失败（模块缺失/源码仍含本地乘 3） | 已记录红测 |
| EV-FRESH-02 | `dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj --filter FullyQualifiedName~RealtimeFreshnessTests` | 2/2 通过 |
| EV-FRESH-04/05/06/07 | `npm run test:unit`、`npx playwright test tests/freshness-ui.spec.ts --workers=1` | 55 文件/234 测试；E2E 3/3 |
| EV-FRESH-09 | `dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj` | 798/798 通过 |
| EV-CMD-02 | `npx vitest run src/components/commandFeedback.test.ts` | 5/5 通过 |
| EV-CMD-03/08 | `npx playwright test tests/command-receipt.spec.ts --workers=1` | 2/2 通过 |
| EV-CMD-07 | `npx vitest run src/composables/sequenceRunFeedback.test.ts` + 点动模式断言 | 通过 |
| EV-ONB-01/02 | `npx vitest run src/components/commissioningCheck.test.ts` | 6/6 通过 |
| EV-ONB-03/04/05/06 | `npx playwright test tests/commissioning-check.spec.ts --workers=1` | 4/4 通过 |
| EV-IMPACT-01/02/04/05 | `dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj --filter FullyQualifiedName~TagUsageTests` | 8/8 通过 |
| EV-IMPACT-03 | `npx vitest run src/components/tags/TagUsageDialog.test.ts`（真实挂载 + DOM 断言） | 1/1 通过 |
| 门禁 | `npm run build`、`npm run lint -- --quiet`、`npm run i18n:check`、`npm run api:types:check` | 全部通过 |

## 工作区与边界

- 工作区仍包含本轮之前已存在的未提交改动（HMI 图库/行业包等），本轮未回滚、未覆盖。
- 本轮新增或修改的提交范围需用户授权后再 `git commit`；本轮未 push。
- 未在真实 CI、真实 PLC、HA 切主和现场工位执行；外部硬件/网络条件仍属于后续验证项。