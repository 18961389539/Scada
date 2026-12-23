# 项目交付自动化验收与客户交付材料

项目交付验收中心（Project Acceptance Center）在设备/项目交付前由工程师一键执行，对当前项目的配置与运行数据做一次**只读**全量体检，并在此基础上按需执行经独立授权、现场条件确认的设备动作测试，产出可定位、可追溯、与软件版本和配置版本绑定的验收报告及七类客户交付材料（FAT/SAT、测点检查清单、报警测试记录、设备通信报告、系统性能报告、未解决问题清单）。

同一配置与数据快照重复检查，结果保持一致；报告保留历史并支持版本对比与失败项重检。

## 功能入口

- Web 界面：侧栏“系统 → 项目交付前自动验收”，路由 `/acceptance`（`web/src/views/ProjectAcceptanceView.vue`）。
- REST API：`/api/project-acceptance`（`src/Scada.Server/Endpoints/ProjectAcceptanceEndpoints.cs`）。
- 部署/交付脚本：`tools/deployment/Invoke-ProjectAcceptance.ps1`。
- 配套验收模板：`packs/delivery-acceptance/`（FAT/SAT 签认清单与七类交付材料说明）。

## 统一验收中心：11 大类 / 36 条只读检查项

规则目录定义在 `src/Scada.Server/Services/ProjectAcceptanceRule.cs`（`ProjectAcceptanceRuleCatalog`），每条检查只基于报告快照评估：

| # | 大类（key） | 检查项（规则 key） | 检查内容 |
|---|---|---|---|
| 1 | 设备通信 `device-communication` | 在线率 `device-online-rate`、超时 `device-comm-timeout`、通信耗时 `device-comm-latency` | 已启用设备在线状态；通信失败/连续失败、超时阈值；在线设备最近采集耗时与轮询周期/超时阈值对比 |
| 2 | 测点 `tags` | 地址 `tag-address`、数据类型 `tag-data-type`、质量 `tag-quality`、有效期 `tag-validity` | 同设备区域/DB 地址重叠；同地址类型冲突、字符串长度、量程与物理/计算测点配置；已启用设备测点实时质量（坏值/可疑/无采样）；实时值是否陈旧或缺失采样 |
| 3 | 报警 `alarms` | 触发 `alarm-trigger`、恢复 `alarm-recovery`、确认 `alarm-ack`、延时 `alarm-delay` | 规则目标、阈值/量程/顺序、表达式、位索引与重复键；恢复死区/恢复延时及高低限交叉；允许响应时间与活动报警超时未确认；触发延时与响应时间配置范围 |
| 4 | 历史 `history` | 存储 `history-storage`、查询 `history-query`、数据缺口 `history-gaps` | 归档目录/库文件/写入器健康、写入失败与暂存积压；只读历史查询探针（验证查询链路与耗时）；历史丢失窗口、损坏行与隔离记录 |
| 5 | HMI `hmi` | 无效绑定 `hmi-invalid-bindings`、页面加载 `hmi-page-load`、控件异常 `hmi-control-anomalies` | 图元绑定的测点/设备/对象是否存在；画面 JSON 解析、发布状态、草稿未发布与结构问题；控件不可写、单位不一致、隐藏动作、区域跳转受限与跳转目标异常 |
| 6 | 控制 `control` | 权限 `control-permission`、联锁 `control-interlock`、反馈 `control-feedback`、审计 `control-audit` | 角色配置、异常权限分配与管理员账号；操作挂牌、就地控制与联锁/许可配置；未完成控制请求/命令/顺控、配方下发与残留点动租约；审计发件箱投递、隔离记录与最近控制审计 |
| 7 | 网关 `gateway` | 离线缓存 `gateway-offline-cache`、断线恢复 `gateway-reconnect` | 已启用网关待传批次、死信、存储水位、暂停区间与健康状态；网关在线、心跳租约、配置确认与版本一致性 |
| 8 | 主备 `ha` | 同步 `ha-sync`、接管 `ha-takeover`、写入隔离 `ha-write-isolation` | 未启用主备时三项均为“不适用”；启用时检查配置/运行库/历史复制延迟与错误、主机资格/仲裁/接管记录、备机只读/控制许可/会话可信 |
| 9 | 数据库 `database` | 容量 `database-capacity`、备份 `database-backup`、恢复 `database-restore` | 配置库/运行库/历史库大小与磁盘剩余；完整备份、最近备份时间与结果；恢复演练开关与最近备份恢复验证 |
| 10 | 性能 `performance` | CPU `perf-cpu`、内存 `perf-memory`、延迟 `perf-latency` | 服务进程 CPU 占用；系统内存占用；设备采集周期延迟与轮询周期/超时阈值对比 |
| 11 | 配置 `config` | 版本 `config-version`、依赖关系 `config-dependencies`、兼容性 `config-compatibility`、业务场景回归 `config-scenarios` | 软件与配置版本完整性、配置版本是否已建立；设备通道/网关、测点、计算依赖、报警、控制点与顺控引用完整性；数据库迁移/文件状态与在线桌面客户端版本兼容性；隔离仿真执行全部启用的业务回归场景（未定义场景为不适用） |

## 业务场景回归

工程师可在“工程业务场景”接口（`/api/project-scenarios`）维护“模拟输入 → 预期结果”场景，例如电流 120 触发过载报警、气压 0.3 触发低压报警、Running=0 开始停机计时、GoodCount 0→1 产量 +1、RejectCount 0→1 不合格 +1、设备通信中断后测点质量为 Bad。场景保存在配置库 `ProjectBusinessScenario` 表（走配置权限与配置审计），每次工程发布前自动在隔离临时库与内存缓存上运行真实报警评估器与 OEE 采集器，不连接现场设备、不写主库。

- 页面入口：验收中心右上角“工程配置业务回归测试”进入 `/acceptance/scenarios`（`web/src/views/ProjectScenariosView.vue`），支持场景增删改、单场景运行、一键运行全部启用场景，并查看每一步动作与每条预期结果的执行明细；测点、设备、报警规则与产线从现有配置中选择。
- 手动运行：`POST /api/project-scenarios/{id}/run`（单场景）、`POST /api/project-scenarios/run`（全部启用场景），运行记录保存在 `scenarios/runs/`。
- 发布门禁：`BlockPublish=true` 且已启用的场景失败时，`ApplyPublished`/`RetryPublish` 返回 `stage=scenarios`，不加载运行时；配置版本本身已保存，修复或删除场景后可重试发布。
- 验收中心：先执行全部启用场景，结果写入验收快照 `scenarios` 并作为 `config-scenarios` 规则判定（失败为不通过、未定义为不适用）；同一快照重检不重新运行场景。

## 状态与结论语义

每项检查与每个验收大类均使用以下稳定状态字符串之一：

| 状态 | 文案 | 排序 | 说明 |
|---|---|---|---|
| `not-applicable` | 不适用 | 0 | 当前项目不具备该检查前提（如未启用主备、没有已启用设备），不构成失败，但不能当作已通过项展示为通过 |
| `pass` | 通过 | 1 | 检查通过 |
| `warning` | 警告 | 2 | 需要关注或整改 |
| `not-executed` | 未执行 | 3 | 缺少执行条件/授权/现场确认等，**不能自动判为通过** |
| `fail` | 不通过 | 4 | 检查失败 |

- 大类与总体状态取最严重状态（`Worst`：不适用 < 通过 < 警告 < 未执行 < 失败）。
- 总体结论文案：`pass` → 通过；`warning` → 有条件通过；`not-executed` → 未完成；`fail` → 不通过。
- 退出码语义：服务端 `ProjectAcceptanceRuleCatalog.ExitCode` 为 `pass` → 0、`warning` → 1、其余（含 `not-executed` / `fail`）→ 2；部署脚本 `Invoke-ProjectAcceptance.ps1` 仅在 `pass`（或带 `-AllowWarnings` 的 `warning`）且设备动作无失败时退出 0，其余验收结论退出 1，脚本/请求异常退出 2，未完成与不通过均不视为通过。
- 未执行项会出现在汇总计数 `summary.notExecuted` 与未解决问题清单中，不会被静默隐藏。

## 报告模型与版本绑定

- 报告字段：报告编号、项目名称、验收阶段 `phase`（`fat` / `sat` / `precheck`，默认 `fat`）、软件版本（`productVersion` / `binding.softwareVersion`）、配置版本（`configVersion` / `binding.configVersion`）、配置内容指纹（`configContentHash` / `binding.configContentHash`）、配置指纹（`configHash`）、快照指纹（`snapshotHash`）、数据指纹（`dataHash`）、结果指纹（`resultHash`）、检查时间、检查人、耗时、总体结论 `summary`、11 大类 36 项检查结果与异常明细、设备动作列表 `deviceActions`。
- `binding` 结构固定包含 `softwareVersion`、`configVersion`、`configContentHash`、`configHash`、`snapshotHash`、`dataHash`、`resultHash`，确保验收报告、交付材料与软件版本、配置版本一一绑定。
- 每条异常（Finding）携带 `title`、`detail`、`severity`（`error` / `warning`）、`targetType`、`targetId`、`targetName`、`linkPath`。界面与报告中的“定位”可直接跳转到对应设备、测点、画面、备份等配置/运维对象。
- 配置内容指纹基于最新已发布配置版本的内容摘要；数据指纹/快照指纹覆盖配置版本、实时测点样本、报警事件与计数、HA 状态、数据库容量、审计发件箱/控制日志计数、历史查询探针等；评估器 `ProjectAcceptanceEvaluator` 为纯函数，评估结果计算 `resultHash`（纳入 `categories` 与 `deviceActions`）。
- 同一配置与数据快照重复评估，序列化结果与 `resultHash` 一致；单元测试覆盖确定性约束。
- `readOnly = true` 的验收报告不会写入任何控制请求、网关命令或现场设备。

## 只读检查与设备动作测试

### 只读一键检查

`POST /api/project-acceptance/runs?phase=fat|sat|precheck`：一次性采集快照并评估全部 36 条规则，无需任何设备授权；`phase=precheck` 为只读预检，不生成设备动作项；`phase=fat` / `sat` 会在报告中列出需执行的设备动作测试计划项，未执行项状态为 `not-executed`。`phase` 非法返回 400。

### 设备动作独立授权与现场条件确认

涉及设备动作的测试（当前为已启用设备上的可写、非字符串物理测点写入测试）**不属于**只读检查：

1. 具备 `Control` 权限的用户调用 `POST /api/project-acceptance/device-action-authorizations` 为指定测点签发一次性授权：
   `{ kind: "write-test", tagId, authorizedBy, reason, validMinutes }`，`validMinutes` 范围 1–1440，`authorizedBy`（独立授权人）与 `reason` 必填；目标测点必须存在、已启用设备、可写物理测点且当前用户具备该区域控制权限。签发记录归档于 `acceptance/device-action-authorizations/` 并写入审计。
2. 执行写入测试 `POST /api/project-acceptance/write-tests`（要求 `Control` 权限 + 有效控制会话 + 独立授权 + 现场条件确认）：
   ```json
   {
     "tagId": 12,
     "value": 1.0,
     "confirm": true,
     "authorizationId": "DA-...",
     "siteConditions": {
       "fieldPersonnelPresent": true,
       "equipmentInSafeState": true,
       "siteConditionsChecked": true,
       "confirmedBy": "现场工程师",
       "note": "现场人员与安全状态已核对"
     }
   }
   ```
   - 缺少 `authorizationId`、`siteConditions` 或三项现场条件任一未确认、`confirmedBy` 为空均返回 400。
   - 授权必须存在、未过期、未使用、类型与目标测点匹配；过期、已消费、目标不匹配均拒绝且不消费授权；失败/被拒绝的写入测试也会记录为已执行（授权被消费、`success=false`）。
   - 成功执行后授权状态变为 `consumed` 并绑定 `consumedBy` / `consumedByRecordId`，不可重放。
   - 写入测试记录包含 `configVersion`、`configContentHash`、`authorizationId`、`authorizedBy`、`siteConditionsConfirmed`、`siteConfirmedBy`、`siteConditionNote`，`source` 明确标注为独立写入测试。
3. 报告中设备动作项（`deviceActions`）对每个可写测点生成 `write-test:tag:{id}`。仅当写入记录同时满足：同软件版本、同配置版本、有授权人、有现场确认人，才计入通过/失败；否则保持 `not-executed`。设备动作项计入总体结论（`summary.deviceActions` / `deviceActionsPassed` / `deviceActionsFailed` / `deviceActionsNotExecuted` / `deviceActionsNotApplicable`）。`precheck` 阶段不计设备动作。
4. 授权列表：`GET /api/project-acceptance/device-action-authorizations?limit=` 返回状态（`active` / `consumed` 等）、有效期待信息。写入测试历史：`GET /api/project-acceptance/write-tests?limit=`。

## 重检与版本对比

- 进入历史报告后，可对单条失败/警告/未执行检查项点击“重新检查”，或点击“重新检查失败项”一次重检全部可重检项；通过项与不适用项不能单独重检。
- 重检复用原报告保存的快照（不重新采样运行数据），只重算指定规则并合并其余结果；新报告 `kind = "recheck"`，记录 `previousReportId` 与 `recheckedRuleKeys`，`phase`、`deviceActions`、`snapshotHash`、`configHash`、`dataHash` 及重算后 `resultHash` 与快照保持一致。旧版规则生成的报告重检返回 400，提示重新执行验收。
- 重检接口校验规则 key 合法性与报告是否存在：未知规则/不可重检项返回 400，未知报告返回 404。
- 版本对比默认取最近两份报告（也可显式指定 `from` / `to`），返回 `sameSnapshot`、`sameConfig`、`sameResults`、逐项状态变化（`unchanged` / `improved` / `regressed` / `changed` / `added` / `removed`）、新增/消除异常明细与结论摘要。

## 客户交付材料导出

### 七类材料与交付接口

`GET /api/project-acceptance/reports/{id}/delivery?format=xlsx|pdf&doc=all|fat|sat|points|alarms|communication|performance|issues`

| `doc` | 材料 | 内容 |
|---|---|---|
| `fat` | FAT 工厂验收报告 | 报告编号、阶段、软件/配置版本与全部指纹、总体结论与统计、11 类 35 项检查结果、设备动作测试、未解决问题清单、签认栏 |
| `sat` | SAT 现场验收报告 | 同 FAT，并增加现场条件确认记录（授权编号、授权人、三项现场条件确认、现场确认人、备注） |
| `points` | 测点检查清单 | 全部测点编号、名称、类型、设备、区域、地址/表达式、数据类型、读写、归档、实时质量、采样时间、有效期、检查结论与备注 |
| `alarms` | 报警测试记录 | 报警规则检查（条件、等级、触发/恢复延时、死区、允许响应、状态、结论、说明）与最近 200 条报警事件（触发、恢复、确认、确认人、状态、持续、响应、来源） |
| `communication` | 设备通信报告 | 设备总数/已启用/在线/离线/未上报统计，逐设备协议、端点、启用/在线状态、最近轮询、最近耗时、轮询周期、超时阈值、通信失败次数、检查结论、最近错误与说明 |
| `performance` | 系统性能报告 | CPU/内存/磁盘容量与采集延迟统计、逐设备延迟明细、性能相关检查项 |
| `issues` | 未解决问题清单 | 全部异常、警告、未执行检查项及未通过/未执行的设备动作测试，含类别、级别、详情、对象类型/编号/名称与定位链接 |
| `all` | 全部交付材料 | Excel：包含上述 7 个工作表的单个工作簿；PDF：包含封面、材料目录与 7 个章节的完整交付包 |

- Excel 使用 ClosedXML，按状态着色（通过/警告/未执行/不适用/不通过）并带工作表保护；PDF 使用 SkiaSharp 与 `ReportPdf.ResolveTypeface` 中文字体，自动换行、跨页续页与页脚标识。
- 不支持的 `format` 或 `doc` 返回 400；未知报告返回 404。
- 兼容的单报告导出 `GET /api/project-acceptance/reports/{id}/export?format=xlsx|pdf` 保留，内容包含阶段、版本绑定、设备动作测试与未执行/不适用状态。

## 归档与保留

- 报告保存在 `{ConfigDb 所在目录}/acceptance/`，最近保留 50 份；写入测试记录保存在 `acceptance/write-tests/`，最近保留 50 条；设备动作授权保存在 `acceptance/device-action-authorizations/`。
- `GET /api/project-acceptance/reports?limit=` 返回按时间倒序的历史摘要列表；`GET /api/project-acceptance/reports/{id}` 返回完整报告。
- 运行、重检、导出、授权签发、写入测试均写入操作日志（`TargetType = "ProjectAcceptance"`，记录失败不影响主流程）。

## 权限与审计

- 查询、执行验收、重检、对比、导出接口要求登录并具备 `View` 权限（`AccessPolicies.View`）。
- 设备动作授权签发与写入测试接口要求 `Control` 权限 + 有效控制会话 + 目标测点区域控制权限，并记录操作日志。
- 所有 `/api/project-acceptance` 路由挂接 `AuditFailuresFilter`，失败请求同样进入审计。

## API 摘要

| 方法与路径 | 说明 |
|---|---|
| `POST /api/project-acceptance/runs?phase=fat\|sat\|precheck` | 一键执行全部 35 项只读检查并生成报告（默认 `fat`） |
| `POST /api/project-acceptance/reports/{id}/recheck` | 按原报告快照重检指定规则（`ruleKeys` 为空表示全部可重检项） |
| `GET /api/project-acceptance/reports?limit=` | 历史报告摘要列表 |
| `GET /api/project-acceptance/reports/{id}` | 获取单份完整报告 |
| `GET /api/project-acceptance/compare?from=&to=` | 报告版本对比（默认最近两份） |
| `GET /api/project-acceptance/reports/{id}/export?format=xlsx\|pdf` | 旧版单报告导出（兼容） |
| `GET /api/project-acceptance/reports/{id}/delivery?format=xlsx\|pdf&doc=all\|fat\|sat\|points\|alarms\|communication\|performance\|issues` | 导出七类客户交付材料 |
| `GET /api/project-acceptance/device-action-authorizations?limit=` | 设备动作授权列表 |
| `POST /api/project-acceptance/device-action-authorizations` | 签发一次性设备动作独立授权（需控制权限与控制会话） |
| `GET /api/project-acceptance/write-tests?limit=` | 写入测试记录 |
| `POST /api/project-acceptance/write-tests` | 独立设备写入测试（需 `confirm=true`、`authorizationId`、完整 `siteConditions`、控制权限与控制会话） |

## 部署/交付脚本用法

```powershell
# 只读 FAT 验收（默认 phase=fat；sat / precheck 通过 -Phase 指定）
./tools/deployment/Invoke-ProjectAcceptance.ps1 -ServerUrl http://127.0.0.1:5080 -UserName admin -Password $env:SCADA_PASSWORD -Phase fat

# 查看既有报告并重检非通过项，导出 PDF 到交付目录
./tools/deployment/Invoke-ProjectAcceptance.ps1 -ReportId <report-id> -RecheckFailed -Export pdf -OutputDir .\delivery

# 导出全部客户交付材料（Excel 7 工作表 / PDF 完整交付包）
./tools/deployment/Invoke-ProjectAcceptance.ps1 -ReportId <report-id> -DeliveryExport xlsx -DeliveryDoc all -OutputDir .\delivery
./tools/deployment/Invoke-ProjectAcceptance.ps1 -ReportId <report-id> -DeliveryExport pdf -DeliveryDoc sat -OutputDir .\delivery

# 对比最近两份报告（或通过 -FromReportId / -ToReportId 指定）
./tools/deployment/Invoke-ProjectAcceptance.ps1 -Compare

# 独立设备写入测试：签发一次性授权 + 现场条件确认（不在默认验收流程内）
./tools/deployment/Invoke-ProjectAcceptance.ps1 -RunWriteTest -IssueAuthorization `
  -AuthorizeBy "验收负责人" -AuthorizationReason "SAT 写入联调" `
  -WriteTagId 12 -WriteValue 1 -ConfirmWriteTest `
  -FieldPersonnelPresent -EquipmentInSafeState -SiteConditionsChecked -SiteConfirmedBy "现场工程师"
```

脚本退出码：`pass` 为 0；`warning` 默认不通过，传 `-AllowWarnings` 放行；`fail`、`not-executed` 或写入测试失败为 1；脚本执行错误为 2。密码也可通过环境变量 `SCADA_ACCEPTANCE_PASSWORD` 提供。

## 验证与测试

- 后端集成测试：`tests/Scada.Server.Tests/ProjectAcceptanceTests.cs`，覆盖：
  - 11 类 35 项只读验收、状态计数守恒、主备禁用时检查为不适用、元信息与 `binding` 版本/指纹绑定、只读验收不产生控制请求或网关命令、失败项可定位；
  - 阶段 `fat` / `sat` / `precheck` 与非法阶段 400；
  - 未执行/不适用语义与 `Worst` 归并、未执行不判通过；
  - 重检复用存储快照且保持 `snapshotHash` / `configHash` / `dataHash` / `resultHash` 与设备动作，不可重检项/未知规则 400、未知报告 404；
  - 默认/显式版本对比与校验；
  - 旧版 Excel/PDF 导出与错误格式/缺失报告；
  - 七类交付材料：`doc=all` Excel 7 个工作表、单文档 Excel、`doc=all` 与逐个文档 PDF、非法 doc/format 400、缺失报告 404；
  - 重复地址异常定位与重复评估一致性；
  - 设备动作授权与现场条件确认：未启用设备/只读测点/跨区/无控制权限/非法参数拒绝；缺授权/条件不全/确认人为空/目标不匹配/重放/过期拒绝；成功记录绑定配置版本与授权信息并消费授权；报告设备动作项由未执行变为失败；预检不计设备动作；
  - 端点未认证返回 401。
- 前端：`web/src/views/ProjectAcceptanceView.vue`、`web/src/api/projectAcceptance.ts`、路由 `/acceptance`、侧栏导航与中英文 i18n（`projectAcceptance.*`）；契约类型来自自动生成的 `web/src/api/contract.ts`。
- 测试命令（仓库根目录外执行以避免 `global.json` SDK 锁定影响）：

```powershell
dotnet test "D:\code\scada\tests\Scada.Server.Tests\Scada.Server.Tests.csproj" -c Debug --no-restore `
  -p:SuppressTfmSupportBuildWarnings=true -p:UseSharedCompilation=false -m:1 `
  --filter "FullyQualifiedName~ProjectAcceptanceTests"
```

## 已知边界

- 系统资源、备份、网关、主备、客户端版本等规则依赖真实运行环境状态（如无备份时 `database-backup` 会失败，未启用主备时 `ha-*` 为不适用），因此不同环境或不同时刻的验收结论可能不同；同一快照下重检结果一致。
- 产品版本/配置版本缺失时以占位文案呈现（如未建立版本时显示 `未建立`），不会阻断验收执行；验收结果与软件版本、配置版本绑定，版本或配置变更后需重新验收。
- 设备动作测试需要现场控制权限、有效控制会话、独立授权和现场条件确认，离线设备上的写入测试会记录为失败而不是重试或静默忽略。