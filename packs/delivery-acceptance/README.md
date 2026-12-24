# 项目交付验收材料模板（delivery-acceptance）

本目录不是可安装的行业模板（无 `template.json`），而是项目交付验收中心配套的客户验收清单与报告模板说明，供 FAT / SAT 现场交付、行业模板验收和客户签认时复用。

## 统一验收中心检查范围

服务端项目验收中心（「项目交付验收」页面 / `ProjectAcceptanceService`）内置 11 类 35 项检查。只读检查可一键执行，不产生设备写入：

| 验收类别 | 检查内容 |
| --- | --- |
| 设备通信 | 在线率、通信超时、通信耗时 |
| 测点 | 地址合法性、数据类型、实时质量、有效期 |
| 报警 | 触发、恢复、确认、延时 |
| 历史 | 存储、查询、数据缺口 |
| HMI | 无效绑定、页面加载、控件异常 |
| 控制 | 权限、联锁、反馈、审计 |
| 网关 | 离线缓存、断线恢复 |
| 主备 | 同步、接管、写入隔离 |
| 数据库 | 容量、备份、恢复 |
| 性能 | CPU、内存、延迟 |
| 配置 | 版本、依赖关系、兼容性 |

## 七类客户交付材料

通过报告详情或 `GET /api/project-acceptance/reports/{id}/delivery?format=xlsx|pdf&doc=...` 导出，`doc=all` 输出全部 7 类；`format` 支持 `xlsx`、`pdf`：

| `doc` | 材料 |
| --- | --- |
| `fat` | FAT 工厂验收报告 |
| `sat` | SAT 现场验收报告 |
| `points` | 测点检查清单 |
| `alarms` | 报警测试记录 |
| `communication` | 设备通信报告 |
| `performance` | 系统性能报告 |
| `issues` | 未解决问题清单 |
| `all` | 全部交付材料（Excel 7 个工作表 / PDF 含封面与 7 个章节） |

## 验收规则

- 只读检查一键执行：`POST /api/project-acceptance/runs?phase=fat|sat|precheck`。
- 设备动作（写入测试）必须由具备控制权限的用户签发一次性独立授权（`POST /api/project-acceptance/device-action-authorizations`），并在执行时提交现场条件确认（现场人员在场、设备处于安全状态、现场条件已核对、现场确认人）。未授权或条件不全的测点保持「未执行」。
- 每项检查状态为「通过 / 警告 / 失败 / 未执行 / 不适用」之一；未执行不能自动判为通过，总体结论为「未完成」（退出码 2）。
- 失败项与异常记录均带对象类型、对象编号、名称与定位链接，可直接跳转到对应配置对象。
- 验收报告与软件版本、配置版本、配置内容指纹、配置指纹、快照指纹、数据指纹、结果指纹绑定；变更版本或配置后需重新验收。

## 配套现场模板

- `fat-checklist.json`：工厂验收（FAT）客户签认清单。
- `sat-checklist.json`：现场验收（SAT）客户签认清单（含设备动作授权与现场条件确认核对项）。
- `delivery-reports.md`：报告材料内容说明与命令行导出示例。

## 16 项标准交付检查单

页面入口 `/acceptance/checklist`（`DeliveryChecklistService`）将数据库备份、配置/网关/驱动版本、证书、许可证、设备连接、测点质量、报警/控制测试、历史写入、报表导出、主备切换、断网/断电恢复和 FAT/SAT 证据收口为 16 项标准清单。每项以纯文本自动换行展示并支持复制本项/整单/命令，通过项必须有证据、操作者、时间与实际结果；锁定后导出 `delivery-checklist-*.zip`，可由 `tools/drills/delivery-archive.mjs` 脱网复核。详见 `docs/quality/delivery-checklist.md`。

## 命令行导出

```powershell
# 只读 FAT 验收并导出全部交付材料（Excel）
./tools/deployment/Invoke-ProjectAcceptance.ps1 -Phase fat -DeliveryExport xlsx -DeliveryDoc all -OutputDir .\delivery
# 基于既有报告导出 SAT 报告 PDF
./tools/deployment/Invoke-ProjectAcceptance.ps1 -ReportId <报告编号> -DeliveryExport pdf -DeliveryDoc sat -OutputDir .\delivery
```
