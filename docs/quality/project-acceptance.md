# 项目交付前自动验收

交付前验收（Project Acceptance）在设备/项目交付前由工程师一键执行，对当前项目的配置与运行数据做一次**只读**全量体检，产出带快照指纹、结果指纹、可定位异常和可导出版本的验收报告。同一配置与数据快照重复检查，结果保持一致；保留历史报告并支持版本对比。

## 功能入口

- Web 界面：侧栏“系统 → 项目交付前自动验收”，路由 `/acceptance`（`web/src/views/ProjectAcceptanceView.vue`）。
- REST API：`/api/project-acceptance`（`src/Scada.Server/Endpoints/ProjectAcceptanceEndpoints.cs`）。
- 部署/交付脚本：`tools/deployment/Invoke-ProjectAcceptance.ps1`。

## 验收范围（11 大类 / 29 条检查项）

| # | 大类（key） | 检查项（规则 key） | 检查内容 |
|---|---|---|---|
| 1 | 设备通信 `device-communication` | 设备在线率 `device-online-rate`、通信超时 `device-comm-timeout`、地址异常 `device-address` | 已启用设备在线状态、通信超时/连续失败、端点/通道/网关归属与协议参数 |
| 2 | 测点配置 `tag-config` | 重复地址 `tag-duplicate-address`、失效引用 `tag-dangling-reference`、类型冲突 `tag-type-conflict` | 同设备区域/DB 地址重叠；测点/计算/报警/控制/顺控引用；同地址类型冲突与字符串长度 |
| 3 | 报警配置 `alarm-config` | 上下限 `alarm-limits`、死区 `alarm-deadband`、无效规则 `alarm-invalid-rules` | 阈值与量程、上下限交叉；恢复死区/延时/位索引；目标测点/表达式/抑制测点/重复键 |
| 4 | 历史数据 `history-data` | 归档状态 `history-archive`、数据缺口 `history-gaps`、积压量 `history-backlog` | 归档目录/库文件/写入器健康；丢失窗口/损坏行/隔离记录；写入待处理与暂存积压 |
| 5 | 组态画面 `screens` | 无效图元 `screen-invalid-elements`、失效绑定 `screen-missing-bindings`、跳转异常 `screen-navigation` | 画面 JSON、图元与图库引用、发布状态；测点绑定；跳转/弹窗目标存在且已发布 |
| 6 | 用户权限 `user-permissions` | 角色配置 `role-config`、异常权限分配 `permission-anomalies` | 角色权限、角色引用、管理员账号可用性；停用账号持权、区域越权、初始口令未改 |
| 7 | 控制功能 `control` | 未完成控制 `control-unfinished`、异常租约 `control-leases` | 待复核/执行中/运行中的控制请求、命令与顺控；点动租约残留/过期、挂牌与就地状态 |
| 8 | 数据备份 `backup` | 最近备份 `backup-recent`、恢复验证记录 `backup-restore-verification` | 是否已有完整备份、最近备份时间与结果；恢复演练开关与最近备份恢复验证 |
| 9 | 网关 `gateway` | 配置版本 `gateway-config-version`、缓存状态 `gateway-cache` | 已启用网关在线、配置确认与版本一致；待传批次、死信、存储水位与健康状态 |
| 10 | 系统资源 `system-resources` | CPU `system-cpu`、内存 `system-memory`、磁盘余量 `system-disk` | 服务进程 CPU、系统内存占用、数据目录所在磁盘剩余空间 |
| 11 | 软件版本 `software-versions` | 服务端 `version-server`、客户端 `version-client`、数据库 `version-database` | 服务端版本完整性；在线桌面客户端版本落后/不合规；配置库/运行库/历史库迁移与文件状态 |

规则目录定义在 `src/Scada.Server/Services/ProjectAcceptanceRule.cs`（`ProjectAcceptanceRuleCatalog`），界面与导出报告按目录顺序展示。

## 报告模型与一致性

- 报告字段：项目名称（`projectName`）、产品版本（`productVersion`）、配置版本（`configVersion`）、检查时间（`checkedTs`）、检查人（`checkedBy`）、耗时、检查结论（`summary.status` / `resultText`）、11 大类及其 29 条检查结果与异常明细。
- 每条异常（Finding）携带 `title`、`detail`、`severity`（`error` / `warning`）、`targetType`、`targetId`、`targetName`、`linkPath`。界面与导出报告的“定位”按钮/链接可直接跳转到对应设备、测点、画面或配置页面。
- 快照：`CaptureSnapshotAsync` 一次性采集配置、运行态、历史、备份、网关、系统资源与版本信息，形成不可变 `ProjectAcceptanceSnapshot`，并计算 `configHash`、`dataHash`、`snapshotHash`；评估器 `ProjectAcceptanceEvaluator` 为纯函数，评估结果计算 `resultHash`。
- 同一配置与数据快照重复评估，序列化结果与 `resultHash` 一致；单元测试覆盖该确定性约束。
- `readOnly = true` 的验收报告不会写入任何控制请求、网关命令或现场设备。

## 重检与版本对比

- 进入历史报告后，可对单条未通过检查项点击“重新检查”，或点击“重新检查失败项”一次重检全部非 `pass` 项。
- 重检复用原报告保存的快照（不重新采样运行数据），只重算指定规则并合并其余结果；新报告 `kind = "recheck"`，记录 `previousReportId` 与 `recheckedRuleKeys`，`snapshotHash`、`configHash`、`dataHash` 及重算后 `resultHash` 保持与快照一致。
- 重检接口校验规则 key 合法性与报告是否存在：通过项或未知规则返回 400，未知报告返回 404。
- 版本对比默认取最近两份报告（也可显式指定 `from` / `to`），返回是否同一快照（`sameSnapshot`）、同一配置（`sameConfig`）、结果一致（`sameResults`）、逐项状态变化（`unchanged` / `improved` / `regressed` / `changed` / `added` / `removed`）、新增/消除异常明细以及可用于判断回退/改善的结论摘要。

## 独立设备写入测试

实际设备写入测试**不属于**默认只读验收，独立入口与独立确认流程：

- 接口：`POST /api/project-acceptance/write-tests`，要求 `Control` 权限、有效控制会话（`RequireControlSession`）以及对目标测点的区域控制权限，并写入审计日志。
- 请求体 `{ tagId, value, confirm }`：`confirm` 必须为 `true`；仅允许物理可写且非字符串类型的测点；写入失败（如未完成授权、双人复核拒绝、控制被拒）也会记录失败结果。
- 界面位于验收页底部“独立设备写入测试”区域，仅具备控制权限的用户可见，展示风险警示、确认勾选、最近写入测试记录；默认只读验收与部署脚本默认流程均不会触发写入。
- 写入测试记录归档于 `{ConfigDb 所在目录}/acceptance/write-tests/`，保留最近 50 条，`source` 字段明确标注为独立写入测试。

## 导出

- `GET /api/project-acceptance/reports/{id}/export?format=xlsx|pdf`。
- Excel（ClosedXML）：两张工作表“验收报告”（项目名称、版本、快照/结果指纹、统计、11 大类 29 项检查表、异常定位链接，按状态着色并带工作表保护）与“异常明细”。
- PDF（SkiaSharp）：使用 `ReportPdf.ResolveTypeface` 解析中文字体，绘制概览检查表与异常明细，自动分页、换行与页脚。
- 不支持的 `format` 返回 400；未知报告返回 404。

## 归档与保留

- 报告保存在 `{ConfigDb 所在目录}/acceptance/`，最近保留 50 份；写入测试记录保存在 `acceptance/write-tests/`，保留最近 50 条。
- `GET /api/project-acceptance/reports?limit=` 返回按时间倒序的历史摘要列表；`GET /api/project-acceptance/reports/{id}` 返回完整报告。
- 运行、重检、导出、写入测试均写入操作日志（`TargetType = "ProjectAcceptance"`，记录失败不影响主流程）。

## 权限与审计

- 查询、执行验收、重检、对比、导出接口要求登录并具备 `View` 权限（`AccessPolicies.View`）。
- 写入测试接口要求 `Control` 权限 + 有效控制会话 + 目标测点控制权限校验，并记录操作日志。
- 所有 `/api/project-acceptance` 路由挂接 `AuditFailuresFilter`，失败请求同样进入审计。

## API 摘要

| 方法与路径 | 说明 |
|---|---|
| `POST /api/project-acceptance/runs` | 一键执行全部只读检查并生成报告 |
| `POST /api/project-acceptance/reports/{id}/recheck` | 按原报告快照重检指定规则（`ruleKeys` 可为空表示全部非通过项） |
| `GET /api/project-acceptance/reports?limit=` | 历史报告摘要列表 |
| `GET /api/project-acceptance/reports/{id}` | 获取单份完整报告 |
| `GET /api/project-acceptance/compare?from=&to=` | 报告版本对比（默认最近两份） |
| `GET /api/project-acceptance/reports/{id}/export?format=xlsx\|pdf` | 导出 PDF / Excel |
| `GET /api/project-acceptance/write-tests?limit=` | 写入测试记录 |
| `POST /api/project-acceptance/write-tests` | 独立设备写入测试（`confirm=true`，需控制权限与控制会话） |

## 部署/交付脚本用法

```powershell
# 默认只读验收；结论为 fail 时退出码为 1（脚本错误为 2）
./tools/deployment/Invoke-ProjectAcceptance.ps1 -ServerUrl http://127.0.0.1:5080 -UserName admin -Password $env:SCADA_PASSWORD

# 查看既有报告并重检失败项，导出 PDF 到交付目录
./tools/deployment/Invoke-ProjectAcceptance.ps1 -ReportId <report-id> -RecheckFailed -Export pdf -OutputDir .\delivery

# 对比最近两份报告（或通过 -FromReportId / -ToReportId 指定）
./tools/deployment/Invoke-ProjectAcceptance.ps1 -Compare

# 独立写入测试（必须显式确认；不在默认验收流程内）
./tools/deployment/Invoke-ProjectAcceptance.ps1 -RunWriteTest -WriteTagId 12 -WriteValue 1 -ConfirmWriteTest
```

脚本默认在结论为 `pass` 时退出码 0；`warning`（有条件通过）默认要求人工确认，可传 `-AllowWarnings` 放行；`fail` 或写入测试失败时退出码 1。密码也可通过环境变量 `SCADA_ACCEPTANCE_PASSWORD` 提供。

## 验证与测试

- 后端单元/集成测试：`tests/Scada.Server.Tests/ProjectAcceptanceTests.cs`（7 个测试），覆盖：
  - 11 类 29 项只读验收、项目元信息、归档失败项可定位（`targetType` / `targetId` / `linkPath`）且不产生控制请求/网关命令；
  - 重检复用存储快照且保持 `snapshotHash` / `resultHash`，参数校验与 404；
  - 默认/显式版本对比与同 id、未知报告校验；
  - Excel 双工作表与 PDF 导出、格式错误 400、缺失报告 404；
  - 重复地址异常定位与重复评估一致性；
  - 写入测试独立于只读验收，校验确认、控制权限、跨区权限与只读测点拒绝；
  - 端点未认证返回 401。
- 前端：`web/src/views/ProjectAcceptanceView.vue`、`web/src/api/projectAcceptance.ts`、路由 `/acceptance`、侧栏导航与中英文 i18n（`projectAcceptance.*`）；契约类型来自自动生成的 `web/src/api/contract.ts`。
- 测试命令（仓库根目录外执行以避免 `global.json` SDK 锁定影响）：

```powershell
dotnet test "D:\code\scada\tests\Scada.Server.Tests\Scada.Server.Tests.csproj" -c Debug --no-restore `
  -p:SuppressTfmSupportBuildWarnings=true -p:UseSharedCompilation=false -m:1 `
  --filter "FullyQualifiedName~ProjectAcceptanceTests"
```

## 已知边界

- 系统资源、备份、网关、客户端版本等规则依赖真实运行环境状态（如无备份时 `backup-recent` 会失败，系统 CPU/内存/磁盘阈值随探针采样变化），因此不同环境或不同时刻的验收结论可能不同；同一快照下重检结果一致。
- 产品版本/配置版本缺失时以占位文案呈现（如未建立版本时显示 `未建立`），不会阻断验收执行。