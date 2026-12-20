# 架构说明

> 适用基线：`main` @ `a1d8c3c`（2026-12）；随代码演进更新。本文只描述当前事实，不写未来设想（路线图见 `docs/roadmap.md`）。

## 1. 定位与运行形态

Scada 是一套单站点优先的工业监控平台，由以下进程/组件构成：

- **服务端进程**（`Scada.Server`）：承载 REST API、SignalR 实时推送、HMI、报警/计算/历史引擎、网关中心、主备协调与 MCP/AI 接口，默认监听 HTTP（`Kestrel`，常见端口 5080，生产需 TLS 或反向代理）。
- **网关进程**（`Scada.Gateway.Host`）：部署在现场边缘，采集本地设备并把数据暂存上传到服务端；支持 Windows Service 与 Linux systemd 部署脚本。
- **脚本工作进程**（`Scada.ScriptWorker`）：由服务端按需拉起的独立进程，通过匿名管道执行 C# 脚本的编译与运行。
- **桌面客户端**（`Scada.Desktop`）：Windows 启动器/托盘 + WebView2 壳，加载 Web 前端，负责心跳、单实例、版本门禁与主备切换提示。
- **Web 前端**（`web/`）：Vue 3 SPA 与 HMI 设计器，通过 `/api/*` 与 `/hubs/realtime` 与服务端交互。

## 2. 模块与职责

| 项目 | 职责 | 允许依赖 | 关键入口 |
|---|---|---|---|
| `Scada.Core` | 领域实体、枚举、模型、接口、配置校验、计算与脚本协议、安全/许可基础 | 无 | `Entities/`、`Models/`、`Interfaces/`、`Options/` |
| `Scada.Protocols` | 协议帧编解码与寄存器值转换 | Core | `Modbus/`、`S7/`、`Dnp3/`、`Iec104/` |
| `Scada.Data` | EF Core 上下文、迁移、审计、演示/初始化数据 | Core | `Configurations/`、`Migrations/`、`Auditing/` |
| `Scada.Collector` | 设备驱动（Modbus/S7/OPC UA/MQTT/BACnet/串口/厂商协议）、`DeviceWorker` 调度、写入校验、驱动插件 | Core、Protocols | `CollectorEngine.cs`、`DeviceWorker.cs` |
| `Scada.Engine` | 实时缓存与总线、报警、计算任务、历史写入与聚合、控制命令、OEE/SPC/报表/追溯、维护与诊断 | Core、Data | `Realtime/`、`Alarms/`、`Calculations/`、`History/`、`Control/` |
| `Scada.Server` | API 端点、授权、Hubs、HMI 画面、网关中心、主备、外部 REST、MCP、AI | Core、Protocols、Data、Collector、Engine | `Endpoints/`、`Auth/`、`Hubs/`、`Mcp/`、`Ha/` |
| `Scada.Gateway` | 网关本地 Outbox 暂存、遥测上传、命令日志 | Core | `GatewayAgentStore.cs`、`GatewayTelemetryUploader.cs` |
| `Scada.Gateway.Host` | 网关可执行宿主、配置校验、采集运行时 | Gateway、Collector | `Program.cs`、`GatewayAgentService.cs` |
| `Scada.ScriptWorker` | Roslyn 编译缓存、脚本策略与执行 | Core | `Program.cs`、`ScriptPolicy.cs` |
| `Scada.Desktop` | 桌面启动器、托盘、WebView2 宿主、心跳与故障切换 | Core | `Program.cs`、`App/`、`Runtime/` |

## 3. 依赖规则

- 依赖方向自上而下：`Server → Engine/Collector → Data/Protocols → Core`，`Core` 不引用任何项目或 NuGet 包（`Scada.Core.Tests.ArchitectureTests` 亦在守护）。
- `Gateway.Host → Gateway + Collector`；`ScriptWorker`、`Desktop` 只依赖 `Core`。
- 项目引用白名单由 `tools/ci/check-architecture.mjs` 在 CI 中强制；新增依赖必须同步修改脚本中的白名单并说明理由。
- **时间规则**：`Scada.Core`、`Scada.Data`、`Scada.Engine` 禁止 `DateTime.Now/Today`，统一使用 `ScadaTime.NowMs()`（UTC Unix 毫秒）或 `DateTime.UtcNow`；本地时间只出现在展示、日志、文件名等展示层。同一脚本在 CI 中校验该规则。

## 4. 数据流

1. **采集**：`CollectorEngine` 为每台设备创建独立 `DeviceWorker`（独立采集循环与有界命令/读取/探针通道）；驱动返回 `RawTagValue`，经工程量换算后统一产出 `TagValue`（含质量码、时间戳、数据类型、单位、来源 `device:{id}` 与每测点单调递增序号），写入 `IRealtimeCache`、发布到 `IRealtimeBus`，必要时写入 `ICollectorJournal`（网关离线暂存）。
2. **计算与报警**：`Engine` 订阅总线与缓存——计算测点/脚本计算任务（`CalculationGraph` 在加载时检测循环与缺失依赖）产出 `TagValue`（来源 `calc:{jobId}`）；`AlarmEngine` 按报警规则判定并写运行库；`HistoryWriterService` + `HistorySpool` 将实时值写入历史库（SQLite，按测点编号分文件/表结构由 `SqliteHistoryBackend` 实现），聚合任务由触发器与 `AggregationService` 推进。
3. **控制**：`ControlCommandService` / `ControlWorkflowService` 负责审批（含双人确认）、超时、回执与状态流转（`ControlRequestStatus`）；命令经 `ICollectorControl` 下发到本机 `DeviceWorker` 或经网关中心转发，写入后由 `DeviceWriteVerifier` 回读校验。
4. **网关**：`Gateway.Host` 在本地运行采集与 `GatewayAgentStore`（Outbox 有序号、容量上限、SHA-256 校验；命令日志支持中断恢复），通过 `Gateway {id}:{token}` 认证头与服务端 `GatewayCenterService` 会话/配置/命令/遥测接口交互。
5. **脚本**：`Scada.Server` 通过匿名管道拉起 `Scada.ScriptWorker` 进程，先握手再发送编译/执行请求；`ScriptPolicy` 在编译期禁止文件、网络、反射、DllImport 等 API，运行时限制超时、内存与子进程。
6. **接口与前端**：`Scada.Server` 暴露 `/api/*`（内部 UI，请求/响应头 `X-Scada-Api-Version: 1`，错误为 ProblemDetails + `message`/`issues` 兼容字段）、`/api/v1/*`（外部集成，API Key 认证）与 SignalR `RealtimeHub`（前端单一共享连接 `web/src/realtime/hub.ts`，引用计数订阅与断线重连）。OpenAPI（`/openapi/v1.json`）生成 `web/src/api/contract.ts`，由 `npm run api:types:check` 校验漂移。

## 5. 存储与配置平面

- 三个 SQLite 库：配置库（`config.db`）、运行库、历史库；迁移分别由独立的 EF Core 上下文管理，迁移链基线与 squash 规则见 `docs/quality/migration-baseline.md`，CI 有 EF 模型漂移与迁移条数体检。
- 配置分三层（详见 `docs/configuration-planes.md`）：
  1. 部署平面：站点配置文件 `data/appsettings.Site.json`、环境变量、命令行（数据目录、JWT 密钥、监听地址、HA、备份口令等本机项，不进备份）。
  2. 厂级运营组态：配置库（测点/设备、报警规则、画面、计算任务、权限、工厂日历）。
  3. 运行时：运行库与历史库（报警事件、回执、审计、历史数据）。
- 备份：`BackupService` 打包含清单的完整备份；`tools/Scada.BackupTool` 提供 `verify` / `restore` / `reencrypt`；主备复制与密钥环说明见 `docs/high-availability.md`。

## 6. 部署形态

| 形态 | 说明 |
|---|---|
| 服务端绿色包 | `dotnet publish` 自包含包 + `wwwroot` + `BackupTool`，CI 的 `package` 作业负责发布、运行、备份恢复与重启验证 |
| 网关 | `tools/deployment` 下脚本：`Build-GatewayPackage.ps1`、`Install-GatewayService.ps1`、`Upgrade-GatewayService.ps1`、`Rollback-GatewayService.ps1`、`Uninstall-GatewayService.ps1`；支持 Windows Service 与 `server/scada.service`（systemd） |
| 桌面客户端 | `tools/deployment/desktop` 安装/升级/回滚/卸载脚本，CI 的 `desktop-package` 作业验证 |
| Linux 服务端 | `tools/deployment/server/*.sh`（install/upgrade/rollback/restore）与 systemd 单元样例 |

## 7. 质量门禁（CI 摘要）

`.github/workflows/ci.yml` 包含：`backend-fast`（Core/Collector/Gateway/Data/Desktop/Protocols 测试 + 覆盖率棘轮 + 架构检查 + 配置文档 + 迁移体检 + 依赖漏洞 + 网关部署预演）、`backend-server`（Server/Engine 测试）、`coverage`（汇总比对）、`frontend`（类型检查/构建/ESLint/i18n 与权限一致性）、`smoke`、`package`、`desktop-package`、`e2e`（Playwright 阻断）。

本地等价检查：

```powershell
node tools/ci/check-test-projects.mjs
node tools/ci/check-architecture.mjs
python tools/config-doc/generate.py --check
python tools/migration-baseline/analyze.py --warn 80
```

## 8. 文档索引

- `docs/roadmap.md`：演进路线图（M0–M3 任务包与工作量）
- `docs/configuration.md`：配置项参考（自动生成，勿手改）
- `docs/configuration-planes.md`：配置平面与备份清单
- `docs/high-availability.md`：主备高可用
- `docs/history-capacity.md`：历史容量规划
- `docs/quality/migration-baseline.md`：迁移基线
- `docs/quality/operator-diagnostics.md`：运维诊断
- `docs/quality/baseline-2026-12.md`：构建/测试基线快照