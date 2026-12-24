# 16 项标准交付检查单

交付检查单在现有验收运行/证据/签认表之上增加标准层，不以 `CHK-` 前缀混入原有 8+8 FAT/SAT 用例列表。

## 1. 标准检查项

模板版本：`delivery-checklist-2026.12-v1`。

| 键 | 检查项 | 类型 | 主要来源/绑定 |
|---|---|---|---|
| DC-01 | 数据库备份 | 现场实测 | BackupTool verify / 恢复演练报告 |
| DC-02 | 配置版本 | 自动采集 | 检查单创建时固定软件/配置版本与摘要 |
| DC-03 | 网关版本 | 自动采集 | 启用网关上报道 `AgentVersion/AppliedRevision` |
| DC-04 | 驱动版本 | 自动采集 | 已启用设备协议 + 驱动工厂/可用性 |
| DC-05 | 证书状态 | 自动采集 | 报表签名、对外 TCP TLS 证书到期时间 |
| DC-06 | 许可证状态 | 自动采集 | `LicenseService.Current`，过期/无效/篡改阻断 |
| DC-07 | 设备连接 | 自动采集 | 关联验收报告 `device-online-rate` |
| DC-08 | 测点质量 | 自动采集 | 关联验收报告 `tag-quality, tag-validity` |
| DC-09 | 报警测试 | 现场实测 | 报警触发/确认/恢复/通知证据 |
| DC-10 | 控制测试 | 现场实测 | 授权写入回读、联锁、反馈、审计证据 |
| DC-11 | 历史写入 | 自动采集 | 关联验收报告 `history-storage` |
| DC-12 | 报表导出 | 现场实测 | 实际导出报表或摘要 |
| DC-13 | 主备切换 | 现场实测 | 接管日志/演练报告；未部署时写明不适用原因 |
| DC-14 | 断网恢复 | 现场实测 | 断网恢复演练日志/验收报告 |
| DC-15 | 断电恢复 | 现场实测 | 断电重启报告/日志/见证记录 |
| DC-16 | FAT/SAT 证据 | 归档核对 | 报告、问题闭环、双签认、扫描件、归档校验 |

自动项只能由系统刷新更新，禁止人工直接改为通过；现场/归档项记录“通过”前必须已有证据并填写实际结果。SAT 现场阶段拒绝模拟标记证据。

## 2. 每项字段与纯文本展示

每项固定生成并展示：

- 检查项、检查方法、预期结果、实际结果；
- 证据文件（文件名、类型、大小、SHA-256、记录人/时间）；
- 操作者（服务端当前登录身份或 `system:automatic`）、服务端时间；
- 是否通过：`pass / fail / not-executed / not-applicable`；
- 备注/不适用原因；有命令模板时提供“复制命令”。

页面 `web/src/views/DeliveryChecklistView.vue`：

- `<pre>` 纯文本块，`white-space: pre-wrap; overflow-wrap: anywhere` 视觉自动换行；
- 复制只读取原始字段文本，视觉换行不写入剪贴板；
- “复制本项”“复制整张清单”“复制命令”三个入口；命令模板只含占位符，不含口令。

## 3. 签收门禁

以下任一情况阻止锁定：

- 软件或配置版本已变化；
- 有 `fail` 或 `not-executed` 项；
- 通过项缺实际结果、操作者、时间或证据；
- SAT 通过项含模拟证据；
- 不适用项未填写原因；
- 缺少交付方/客户方任一签认，或两人身份相同；
- 缺少纸质签认扫描件。

锁定后所有记录、证据、签认、扫描件修改返回 409。签名摘要覆盖运行、模板、16 项、全部证据索引、签认与计划摘要。

## 4. 归档与离线复核

`GET /api/delivery-checklist/runs/{id}/archive` 导出 ZIP：

- `delivery-checklist.txt`：与页面一致的纯文本原文；
- `delivery-checklist.json`：模板版本、运行、计数与 16 项完整数据；
- `support/items.json`、`support/evidence-index.json`、`support/signoffs.json`、`support/run.json`；
- 关联自动验收报告 `support/acceptance-report.json`（存在时）；
- `support/evidence/files/*`、`support/scan/*`；
- `manifest.json`、`manifest.sha256`、`SHA256SUMS.txt`，响应头提供归档与清单 SHA-256。

离线校验仍使用统一入口，脚本按 `manifest.archiveType = delivery-checklist` 自动分流：

```powershell
node tools/drills/delivery-archive.mjs delivery-checklist-CHK-FAT-xxx.zip `
  --expected-run-id CHK-FAT-xxx --expected-phase fat --expected-sha256 <SHA-256> --report checklist-verification.json
```

C04–C12 检查原文/结构齐全、摘要覆盖、锁定字段、manifest 文件一致性、16 项与计数、逐项证据/操作者/时间约束、证据文件与 SAT 无模拟证据、双签认独立、扫描件、原文逐项匹配。原有七类归档 A01–A17 行为保持不变。

## 5. API 摘要

| 方法 | 路径 | 权限 |
|---|---|---|
| GET | `/api/delivery-checklist/catalog?phase=fat` | View |
| GET/POST | `/api/delivery-checklist/runs` | View / Configure |
| GET | `/api/delivery-checklist/runs/{id}` | View |
| POST | `/api/delivery-checklist/runs/{id}/refresh` | Configure |
| POST | `/api/delivery-checklist/runs/{id}/items/{key}/record` | Configure |
| POST | `/api/delivery-checklist/runs/{id}/items/{key}/evidence` | Configure |
| POST | `/api/delivery-checklist/runs/{id}/signoffs` | Configure |
| POST | `/api/delivery-checklist/runs/{id}/scan` | Configure |
| POST | `/api/delivery-checklist/runs/{id}/lock` | Configure |
| GET | `/api/delivery-checklist/runs/{id}/archive` | View |

## 6. 验收证据

- `tests/Scada.Server.Tests/DeliveryChecklistTests.cs`：16 项目录、阶段环境、列表隔离、自动采集、自动项防手工篡改、先证据后通过、逐项补齐、双签认独立、扫描件、只读锁定、归档内容与 SHA-256。
- `tools/drills/test-delivery-checklist.mjs`：7 个离线校验用例（合法 FAT/SAT、缺项、缺证据、SAT 模拟证据、封存后篡改、期望值不符）。
- `tools/drills/test-delivery-archive.mjs`：原七类归档 21 个回归用例保持通过。
