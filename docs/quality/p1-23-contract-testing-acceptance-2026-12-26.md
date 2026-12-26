# P1-23 数据库与协议契约测试验收（2026-12-26）

> 目标：把 SQLite/PostgreSQL 语义、迁移升级、历史聚合、协议映射、时区、幂等、权限、MCP、外部 REST 与前端 OpenAPI 生成契约固化为可重复执行的自动化测试。

## 1. 交付范围

| 要求 | 契约测试 | 说明 |
| --- | --- | --- |
| SQLite 和 PostgreSQL 语义一致性 | `tests/Scada.Engine.Tests/PostgresVsSqliteSemanticsTests.cs`、`HistoryBackendContractTests.cs`、`PostgresHistoryProductionTests.cs`、`PostgresHistoryMigrationTests.cs` | 新增公共能力位与空区间/反向区间/无数据前置语义一致性断言；既有差分用例覆盖原始、5 分钟、小时、聚合源窗口、最后值、幂等批次与归档前后统一 API。 |
| 所有迁移升级测试 | `tests/Scada.Data.Tests/MigrationPrefixUpgradeTests.cs`、`MigrationMatrixTests.cs`、`UpgradeSafetyTests.cs`、`PreMigrationBackupTests.cs`、`tests/Scada.Engine.Tests/DatabaseUpgradeTests.cs`、`DatabaseUpgradeDrillTests.cs` | 新增动态遍历：从 EF `GetMigrations()` 读取 Config/Runtime/History 全部迁移，在每一个历史前缀写入标记数据后升级到最新，验证迁移应用清单、无 pending、`PRAGMA quick_check=ok` 与数据保留。 |
| 历史聚合对账测试 | `tests/Scada.Engine.Tests/HistoryAggregationReconciliationTests.cs`、`AggregationRecoveryTests.cs` | 新增 raw→5 分钟→小时独立期望对账：坏质量、Uncertain、仿真、文本、右开边界、仅仿真占位、纯坏窗口、跨测点独立计数；后台增量聚合与显式 `RebuildAsync` 结果必须一致且不重复计数。 |
| 协议数据类型映射测试 | `tests/Scada.Collector.Tests/ProtocolDataTypeMappingContractTests.cs`、`tests/Scada.Protocols.Tests/RegisterValueCodecTests.cs` | 新增 `WordCodec` 全数值类型高低字序黄金字、OPC UA `Decode` 全类型与错型拒绝、OPC 目录 `MapType` 白名单、IEC 61850 SCL 全部支持 bType 映射及不支持类型丢弃。 |
| 质量码映射测试 | `tests/Scada.Collector.Tests/ProtocolQualityContractTests.cs`、各协议现有测试 | 固定 `TagQuality` 枚举值；覆盖 OPC UA、OPC DA、DNP3、IEC 61850、BACnet 映射；扫描全部协议样本 JSON，确保期望质量标签只会出现 `Good/Bad/CommFailure/Uncertain`。 |
| 字节序测试 | `tests/Scada.Protocols.Tests/RegisterValueEndiannessContractTests.cs`、`RegisterValueCodecTests.cs` | 新增 Int16/UInt16/Int32/UInt32/Float/Double 在 ABCD/BADC/CDAB/DCBA 下的独立 wire 黄金字节、类型/字节数矩阵，以及非法字节序、String 寄存器类型拒绝。 |
| 时区和夏令时测试 | `tests/Scada.Engine.Tests/ZoneTimeDstTests.cs`、`ZoneTimeTests.cs` | 新增自包含 DST 规则：春季 23 小时日、秋季 25 小时日、重复 01:xx 产生两个不同小时桶、无效/歧义本地时刻、普通 24 小时日；不依赖机器 tzdata。 |
| 控制命令幂等测试 | `tests/Scada.Server.Tests/ControlCommandIdempotencyContractTests.cs`、`ControlFinalExecutionGuardTests.cs`、`UnifiedIdempotencyTests.cs`、`LocalCommandLedgerTests.cs`、`CommandTrackingTests.cs` | 新增服务层 12 路并发同幂等键提交：只执行一次、重放返回首次命令号、不同载荷 `control.command.payload_conflict`、账本唯一 Completed 行且释放执行槽。 |
| 权限矩阵测试 | `tests/Scada.Server.Tests/PermissionRoleMatrixContractTests.cs`、`PermissionMatrixTests.cs`、`AccessModelTests.cs`、`AuthorizationTests.cs` | 新增内置角色 × 全资源 × 全动作穷举；区域授权、依赖多区域计算测点、未知对象 fail-closed、禁用/匿名用户、Global 作用域资源必须全局授权。 |
| MCP 工具权限测试 | `tests/Scada.Server.Tests/McpPermissionContractTests.cs`、`McpAuthorizationTests.cs`、`McpTierGovernanceTests.cs`、`McpSecurityRegressionTests.cs` | 新增反射校验所有非只读工具必须有且仅有一个四项独立授权项；REST Write/All 不映射到 MCP 写权限；穷举全局开关与外部 scope 组合；四类单项密钥的 `tools/list` 精确等于“只读工具 + 本类写工具”，直调其他类返回 `forbidden`。 |
| 外部 REST 兼容性测试 | `tests/Scada.Server.Tests/ExternalRestCompatibilityContractTests.cs`、`ExternalRestApiTests.cs`、`ExternalRestSecurityRegressionTests.cs` | 新增专用 OpenAPI 基线：固定 18 条 `/api/v1` 路径及方法、安全方案、10 个 DTO schema 属性集合；运行时核对版本/追踪/关联头、ProblemDetails 错误体、游标分页信封与跨区域 404。 |
| 前端生成 API 和后端 OpenAPI 一致性测试 | `web/scripts/api-contract-generator.test.mjs`、`web/scripts/check-api-contract.mjs`、`web/package.json` | 新增生成器单测：验证拆分文件、确定性、不修改输入 schema、字段变更可被漂移检查识别；新增 `npm run api:contract:test` 并纳入 `npm run test:unit`。继续由 `api:types:check` 对真实服务端 `/openapi/v1.json` 做契约漂移与响应覆盖门禁。 |

## 2. 测试发现并修复的问题

- `AccessContext.Allows(resource, action, areaId)` 在 `AccessScope.Global` 资源同时传入具体 `areaId` 时只检查了该区域的权限位，没有强制全局授权。已修正为任何 `Global` 资源都必须调用 `HasGlobal`，避免区域级授权放大成全局资源权限（`src/Scada.Core/Security/Access.cs`）。
- `ZoneTime` 的春季/秋季 DST 行为经契约测试确认符合约定（23/25 小时日与重复小时分桶），无需修改生产代码。

## 3. 本地执行结果

执行环境：Windows、.NET 10.0.10、Node 22；`SCADA_TEST_POSTGRES` 未设置（本机无 Docker/psql）。以下结果均为本次实际运行：

| 检查 | 命令 | 结果 |
| --- | --- | --- |
| 全解决方案构建 | `dotnet build Scada.sln -c Release --nologo -p:SuppressTfmSupportBuildWarnings=true -p:UseSharedCompilation=false -m:1` | **成功**，0 错误（3 分 30 秒，10 个既有警告）。 |
| 迁移全前缀升级 | `dotnet test tests/Scada.Data.Tests/Scada.Data.Tests.csproj -c Release --filter "FullyQualifiedName~MigrationPrefixUpgradeTests"` | **3/3 通过**（Config/Runtime/History，约 56 s）。动态读取迁移链；本次运行读到 Config 35 条、Runtime 31 条、History 1 条，共覆盖 64 个待升级前缀。 |
| 聚合对账、时区 DST | `dotnet test tests/Scada.Engine.Tests/Scada.Engine.Tests.csproj -c Release --filter "FullyQualifiedName~HistoryAggregationReconciliationTests|FullyQualifiedName~ZoneTimeDstTests|FullyQualifiedName~ZoneTimeTests"` | **5/5 通过**。 |
| 协议字节序/样本 | `dotnet test tests/Scada.Protocols.Tests/Scada.Protocols.Tests.csproj -c Release --filter "FullyQualifiedName~RegisterValueEndiannessContractTests|FullyQualifiedName~RegisterValueCodecTests|FullyQualifiedName~ProtocolSampleTests"` | **45/45 通过**。 |
| 协议类型/质量映射/采集样本 | `dotnet test tests/Scada.Collector.Tests/Scada.Collector.Tests.csproj -c Release --filter "FullyQualifiedName~ProtocolDataTypeMappingContractTests|FullyQualifiedName~ProtocolQualityContractTests|FullyQualifiedName~ProtocolSampleTests|FullyQualifiedName~OpcValueTests|FullyQualifiedName~OpcDaTests|FullyQualifiedName~Iec61850Tests"` | **37/37 通过**。 |
| 权限/MCP/控制幂等/外部 REST 契约 | `dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Release --filter "FullyQualifiedName~PermissionRoleMatrixContractTests|FullyQualifiedName~PermissionMatrixTests|FullyQualifiedName~McpPermissionContractTests|FullyQualifiedName~ControlCommandIdempotencyContractTests|FullyQualifiedName~ExternalRestCompatibilityContractTests"` | **16/16 通过**。 |
| 权限改动回归 | `dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Release --filter "FullyQualifiedName~PermissionRoleMatrixContractTests|FullyQualifiedName~PermissionMatrixTests|FullyQualifiedName~AccessModelTests|FullyQualifiedName~ControlCommandIdempotencyContractTests|FullyQualifiedName~AuthorizationTests"` | **31/31 通过**。 |
| 前端契约生成器单测 | `cd web && npm run api:contract:test` | **2/2 通过**。 |
| 真实 OpenAPI 与生成前端契约 | `cd web && npm run api:types:check` | **通过**：59 个拆分契约文件一致；响应覆盖 510/920；334 个同名手写 DTO 已登记；兼容策略与变更日志一致。 |

> PostgreSQL 说明：本机未配置 `SCADA_TEST_POSTGRES`，`PostgresVsSqliteSemanticsTests` / `PostgresHistory*Tests` 在本地按测试内前置判断提前返回，**不作为 PostgreSQL 实库通过证据**。CI 的 `history-postgres-contract` 任务（`.github/workflows/ci.yml`）已启动 `postgres:16` 服务并注入 `SCADA_TEST_POSTGRES`，运行同一批契约/差分/生产化用例；本次新增的公共能力与空区间语义用例也包含在该过滤器中。交付验收时以该任务日志为准。

## 4. CI 门禁对应

- `history-postgres-contract`：PostgreSQL 服务容器 + `HistoryBackendContractTests`、`PostgresVsSqliteSemanticsTests`、`PostgresHistoryMigrationTests`、`PostgresHistoryProductionTests` 及大表/流式历史测试。
- `api-contract`：构建 `Scada.Server` 后运行 `npm run api:types:check`，比对 59 个生成契约文件、响应契约覆盖棘轮和手写 DTO 漂移登记。
- 前端单测任务：`npm run test:unit` 已纳入 `scripts/api-contract-generator.test.mjs`，无需额外安装依赖。
