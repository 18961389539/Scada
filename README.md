# Scada

面向工业现场的 SCADA 平台：设备采集、实时监控、报警、历史趋势、控制命令、OEE / SPC / 质量追溯、HMI 组态、网关转发与 Windows 桌面客户端。

- 后端：.NET 10（ASP.NET Core Minimal API、EF Core + SQLite、SignalR、Roslyn 脚本工作进程）
- 前端：Vue 3 + TypeScript + Element Plus + Pinia + ECharts（`web/`）
- 桌面：WPF/WinForms 启动器 + WebView2（`src/Scada.Desktop`）

## 仓库结构

| 目录 | 内容 |
|---|---|
| `src/Scada.Core` | 领域实体、配置模型、接口、计算与脚本协议、安全与仿真基础（零项目依赖） |
| `src/Scada.Protocols` | Modbus / S7 / DNP3 / IEC 104 等协议编解码 |
| `src/Scada.Collector` | PLC / OPC UA / MQTT / BACnet / 串口等设备驱动与采集调度 |
| `src/Scada.Data` | 配置库、运行库、历史库、审计、迁移与初始化 |
| `src/Scada.Engine` | 实时总线、报警、计算任务、历史写入与聚合、控制、OEE、SPC、报表、追溯 |
| `src/Scada.Server` | REST API、鉴权与授权、HMI、网关中心、主备、外部接口、AI 与 MCP |
| `src/Scada.Gateway` / `Scada.Gateway.Host` | 网关离线暂存、遥测上传与可执行宿主 |
| `src/Scada.ScriptWorker` | C# 脚本独立编译与执行进程 |
| `src/Scada.Desktop` | Windows 桌面启动器、托盘、WebView2、心跳与故障切换 |
| `web/` | 前端应用与 HMI 设计器 |
| `tests/` | 8 个后端测试项目 + 共享夹具 |
| `tools/` | 模拟器、确定性回放工具 `scada-replay`、备份工具、部署脚本、CI 与安全门禁 |
| `packs/` | 行业工程模板与资源包：7 个统一结构模板（`test-bench` 非标测试设备、`vacuum-cleaner-test` 吸尘器性能测试、`assembly-line` 自动装配线、`vision-inspection` 视觉检测设备、`tightening` 拧紧设备、`leak-test` 气密性测试、`burn-in-test` 老化测试设备，均含 `template.json`、`devices/`、`tags/`、`alarms/`、`screens/`、`reports/`、`recipes/`、`simulation/`、`acceptance/` 与 `README.md`，支持参数替换、仿真离线演示与 `.scadapack` 导出导入）、`pump-station` 泵站示例与 `builtin-index.json` 内置目录；详见 `packs/README.md` |
| `docs/` | 架构、配置、主备、容量、质量与路线图文档 |

## 环境要求

- .NET SDK `10.0.302`（见 `global.json`）
- Node.js 22（前端与 CI 脚本）
- Windows（`Scada.Desktop` 目标为 `net10.0-windows`；服务端可跨平台运行）

## 快速开始

```powershell
# 后端还原、构建、测试
dotnet restore Scada.sln
dotnet build Scada.sln -c Release --no-restore
dotnet test tests/Scada.Core.Tests/Scada.Core.Tests.csproj -c Release --no-build

# 前端
cd web
npm ci
npm run dev
```

本地演示环境（含 Modbus 模拟器与示例数据）：`pwsh tools/DemoSetup/Start-Demo.ps1`。

## 质量门禁

CI（`.github/workflows/ci.yml`）包含：后端构建与测试（分片采集覆盖率，带覆盖率棘轮）、前端构建与静态检查、核心流程冒烟、服务端绿色包与桌面包的安装/升级/回滚验证、端到端 Playwright 场景，以及：

- `node tools/ci/check-test-projects.mjs`：测试项目清单与解决方案一致
- `node tools/ci/check-dotnet-version.mjs`：README / CI 声明的 .NET SDK 版本与 `global.json` 一致
- `node tools/ci/check-architecture.mjs`：项目引用白名单 + Core/Data/Engine 不使用本地时间
- `node tools/ci/...` 与 `tools/config-doc/generate.py --check`、`tools/migration-baseline/analyze.py`、依赖漏洞门禁等

前端常用检查：`npm run lint`、`npm run api:types:check`（API 契约漂移）、`npm run test:unit`、`npm run test:e2e`。

## 文档

| 文档 | 内容 |
|---|---|
| [docs/architecture.md](docs/architecture.md) | 模块职责、依赖规则、数据流、部署形态与质量门禁 |
| [docs/roadmap.md](docs/roadmap.md) | 裁剪后的演进路线图（里程碑、任务包、工作量） |
| [docs/configuration.md](docs/configuration.md) | 配置项参考（由 `ScadaSettings.cs` 生成） |
| [docs/configuration-planes.md](docs/configuration-planes.md) | 部署平面 / 厂级组态 / 运行时三层配置 |
| [docs/high-availability.md](docs/high-availability.md) | 主备高可用：密钥、报警、在途控制与历史对齐 |
| [docs/history-capacity.md](docs/history-capacity.md) | 历史库容量规划与保留策略 |
| [docs/production-loss-cost.md](docs/production-loss-cost.md) | 生产损失金额自动分析：成本口径、收益对比、维修恢复与月度改善报告 |
| [docs/cost-control.md](docs/cost-control.md) | AI / 脚本 / 历史查询 / 报表导出的成本限制：并发、优先级、预算、配额、后台作业与错误码 |
| [docs/quality/migration-baseline.md](docs/quality/migration-baseline.md) | 迁移链基线与 squash 操作说明 |
| [docs/quality/operator-diagnostics.md](docs/quality/operator-diagnostics.md) | 运维诊断手册 |
| [docs/quality/deterministic-simulation-replay.md](docs/quality/deterministic-simulation-replay.md) | 固定种子仿真、现场录制脱敏、离线重放与报警/计算对比 |
| [docs/quality/desktop-self-healing.md](docs/quality/desktop-self-healing.md) | 桌面 WebView2/本地服务监督、配置恢复、签名升级与启动诊断页 |
| [docs/quality/delivery-checklist.md](docs/quality/delivery-checklist.md) | 16 项标准交付检查单、纯文本复制、签收门禁与离线校验 |
| [docs/quality/baseline-2026-12.md](docs/quality/baseline-2026-12.md) | 2026-12 构建/测试基线快照 |

## 约定

- `Scada.Core` 不引用任何项目与 NuGet 包；依赖方向与时间规则由 `tools/ci/check-architecture.mjs` 在 CI 中校验。
- 内部时间统一为 UTC Unix 毫秒（`ScadaTime.NowMs()`），本地时间只用于展示与日志。
- 配置分三层：部署平面（站点文件/环境变量/命令行）、厂级运营组态（配置库）、运行时（运行库/历史库），详见 `docs/configuration-planes.md`。
- 内部 API 以请求/响应头 `X-Scada-Api-Version` 声明版本（当前为 `1`），错误统一为 ProblemDetails 结构并保留 `message` / `issues` 兼容字段；外部集成 API 使用路径 `/api/v1`。
