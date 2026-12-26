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
- Node.js 22（前端与 CI 脚本；构建统一 `NODE_OPTIONS=--max-old-space-size=4096`）
- Windows 或 Ubuntu Linux（服务端与网关跨平台；`Scada.Desktop` 目标为 `net10.0-windows`）

## 平台能力矩阵

运行时可通过匿名 `GET /api/platform/capabilities` 与启动日志查询当前节点的协议能力；Windows 专属能力在 Linux 上返回结构化 `501 platform_not_supported` 错误。

| 能力 | Windows | Ubuntu Linux | 说明 |
|---|---|---|---|
| Server（Kestrel / API / 健康检查） | 支持 | 支持 | Linux 以 `Exe` 运行，systemd 日志行为清晰 |
| Gateway Host / systemd | 支持 | 支持 | 见 `docs/linux-gateway-deployment.md` |
| 浏览器 HMI | 支持 | 支持 | 静态 `dist` 由服务端托管 |
| WPF / WebView2 桌面客户端 | 支持 | 不支持 | Linux 使用浏览器 HMI |
| 机器指纹（许可证绑定） | WMI | DMI / machine-id | WMI 适配器仅 Windows 构建引用 `System.Management` |
| OPC DA（COM 自动化） | 支持 | 不支持 | 依赖 Windows COM |
| Windows COM 串口 | 支持 | 不支持 | Linux 使用 `/dev/tty*` |
| Modbus TCP / RTU / ASCII、OPC UA、S7、DNP3、IEC 104、EtherNet/IP、IEC 61850 | 支持 | 支持 | 跨平台实现 |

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
- `bash tools/check-baseline.sh` / `pwsh ./tools/check-baseline.ps1`：统一构建信息与文档基线提交扫描，过期提交直接失败
- `node tools/security/scan-secrets.mjs`：仓库、日志与诊断包密钥扫描（配套 `node --test tools/security/scan-secrets.test.mjs`）
- `node tools/ci/...` 与 `tools/config-doc/generate.py --check`、`tools/migration-baseline/analyze.py`、依赖漏洞门禁等

前端常用检查：`npm run lint`、`npm run api:types:check`（API 契约漂移）、`npm run test:unit`、`npm run test:e2e`。

## Release 工作流

`.github/workflows/release.yml` 在推送 `v*` 标签或手动触发时统一构建、验签与发布 Server（Windows/Linux）、Gateway（Windows/Linux）、Desktop、行业模板包与 BackupTool，并自动生成统一构建信息、SPDX/CycloneDX SBOM、依赖清单、校验和、版本说明、数据库迁移报告与回滚说明，最后上传到 GitHub Release。

- 发布前需在仓库 Secrets 配置 `SCADA_RELEASE_PRIVATE_KEY`（RSA PEM 私钥）；对应公钥 `release-public.pem` 随 Release 发布，现场验签与安装器强制验签都以它为准。
- 每个 ZIP 固定包含 `build-info.json`、`release-notes.md`、`checksums.txt`、`sbom.spdx.json`、`migration-report.json`，并保留 `release-manifest.json`（版本号、构建提交号、依赖清单、逐文件 SHA-256）、`release-manifest.sig`、`SHA256SUMS.txt`、`dependencies.json` 与 `sbom.cdx.json`。
- 现场可访问匿名 `GET /api/system/build-info`，或打开前端“关于”页，核对版本、提交号、构建时间与 Config / Runtime / History 三库 schema 版本；详见 `docs/quality/build-info.md`。
- 安装/升级时 `-RequireSignature`（Windows）或 `SCADA_REQUIRE_SIGNATURE=1`（Linux）会在改动目录或服务前验签；签名或哈希不符直接拒绝安装，升级健康检查失败自动回滚并恢复配置库快照。
- 离线验签：`node tools/release/verify-release-package.mjs <包>.zip --public-key release-public.pem --product <产品> --version <版本>`；Linux 包亦可用包内 `bash verify-release.sh <解压目录> --require-signature --public-key release-public.pem`。

## 网关双向 TLS

网关与中心默认仍使用 `Authorization: Gateway <gatewayId>:<token>`（必须 HTTPS，仅显式开启回环 HTTP 时例外）。启用双向 TLS 的分步迁移见 `docs/architecture.md` 5.2 节：

1. 中心配置 `Gateway:ClientCertificateCaPath`（PEM 根 CA）并重启；`Gateway:MtlsMode` 保持 `Transition`，Kestrel HTTPS 端点接受客户端证书。
2. 用管理员权限调用 `POST /api/gateways/{id}/certificate/bind` 绑定证书（PEM 或 Base64 DER），证书 SAN `scada://gateway/{id}` 或 CN `gateway:{id}` 须与编号一致；网关侧配置 `GatewayAgent:ClientCertPath`（PFX 或含私钥 PEM）并运行 `--ValidateConfig` 校验。
3. 提前轮换用 `POST /api/gateways/{id}/certificate/rotate` 登记新证书，替换网关证书文件即可热加载，新证书首次认证成功后自动转正；到期前 30 天进入 `/health` 告警。
4. 紧急吊销提升 `Gateway:RevocationVersion`（或 `Gateway__RevocationVersion`）或调用 `POST /api/gateways/{id}/certificate/revoke`；也可配置 `Gateway:RevocationListPath` 热加载 CRL。
5. 全部网关切换至 `GatewayAgent:CertificateOnly=true` 验证通过后，把中心 `Gateway:MtlsMode` 设为 `Strict` 关闭令牌回退。

## 文档

| 文档 | 内容 |
|---|---|
| [docs/architecture.md](docs/architecture.md) | 模块职责、依赖规则、数据流、部署形态与质量门禁 |
| [docs/roadmap.md](docs/roadmap.md) | 裁剪后的演进路线图（里程碑、任务包、工作量） |
| [docs/configuration.md](docs/configuration.md) | 配置项参考（由 `ScadaSettings.cs` 生成） |
| [docs/security-configuration.md](docs/security-configuration.md) | 生产安全启动门、Secret Provider、密钥迁移与脱敏诊断 |
| [docs/external-rest-api.md](docs/external-rest-api.md) | 外部 REST API v1（版本、OpenAPI、游标、幂等、Webhook、异步导出、限速头、追踪、密钥轮换）与 MCP/REST 安全回归矩阵 |
| [docs/backup-recovery.md](docs/backup-recovery.md) | 完整备份包结构、版本/迁移兼容策略、12 步恢复闭环、自动健康检查与失败回滚 |
| [docs/configuration-planes.md](docs/configuration-planes.md) | 部署平面 / 厂级组态 / 运行时三层配置 |
| [docs/high-availability.md](docs/high-availability.md) | 主备高可用：密钥、报警、在途控制与历史对齐 |
| [docs/high-availability-fencing.md](docs/high-availability-fencing.md) | 主备仲裁与外部 fencing 评估、自动切换前置约束 |
| [docs/linux-gateway-deployment.md](docs/linux-gateway-deployment.md) | Linux x64 Gateway 发布、systemd 安装、升级回滚与 ARM64 评估 |
| [docs/gateway-governance.md](docs/gateway-governance.md) | 网关九态生命周期、版本/数据版本协商、缓存补传、证书告警、配置审计、远程升级/回退与诊断 |
| [docs/quality/observability.md](docs/quality/observability.md) | OpenTelemetry Trace/指标矩阵、可控阈值告警与现场诊断包导出 |
| [docs/history-capacity.md](docs/history-capacity.md) | 历史库容量规划与保留策略 |
| [docs/history-backends.md](docs/history-backends.md) | 历史后端能力声明（SQLite 默认 / PostgreSQL 显式可选，支持级别由生产准入证据决定）与迁移/准入工具 |
| [docs/postgresql-history-operations.md](docs/postgresql-history-operations.md) | PostgreSQL 历史后端运维与生产可选准入手册：门禁证据、72h 长稳、迁移/双写、主从切换、PITR、容量推荐表与保留门禁 |
| [docs/quality/history-backend-benchmark-2026-12-25.md](docs/quality/history-backend-benchmark-2026-12-25.md) | SQLite / PostgreSQL 历史后端容量与性能微基准 |
| [docs/quality/p1-5-postgresql-history-acceptance-2026-12-25.md](docs/quality/p1-5-postgresql-history-acceptance-2026-12-25.md) | P1-5 PostgreSQL 生产级定位实施与验收记录（含 1000 万行实库证据） |
| [docs/quality/p1-6-history-streaming-query-acceptance-2026-12-25.md](docs/quality/p1-6-history-streaming-query-acceptance-2026-12-25.md) | P1-6 历史查询流式化改造（QueryRawAsync、IAsyncEnumerable 默认、取消/上限/并发/显式分辨率/像素降采样）验收记录 |
| [docs/production-loss-cost.md](docs/production-loss-cost.md) | 生产损失金额自动分析：成本口径、收益对比、维修恢复与月度改善报告 |
| [docs/cost-control.md](docs/cost-control.md) | AI / 脚本 / 历史查询 / 报表导出的成本限制：并发、优先级、预算、配额、后台作业与错误码 |
| [docs/api-errors.md](docs/api-errors.md) | 统一 API 错误体、稳定错误码目录、traceId 关联与设备超时/业务拒绝排障 |
| [docs/protocols/driver-plugin-sdk.md](docs/protocols/driver-plugin-sdk.md) | 第三方驱动插件 SDK v1：插件接口、版本/签名/SHA256、超时/重连/并发/批量、字节序/质量码映射与统一一致性测试 |
| [docs/hmi-component-sdk.md](docs/hmi-component-sdk.md) | HMI 组件 SDK v1：声明式组件包、RSA 签名、参数/绑定/权限、国际化/主题、版本固定/升级/回滚与管理界面 |
| [docs/business-semantics.md](docs/business-semantics.md) | OEE/SPC/追溯业务口径版本、工厂日历与时区/夏令时、来源指纹、修正审批、历史重算与差异报告 |
| [docs/quality/migration-baseline.md](docs/quality/migration-baseline.md) | 迁移链基线与 squash 操作说明 |
| [docs/quality/build-info.md](docs/quality/build-info.md) | 统一构建信息、发布包元数据与现场版本/数据库 schema 核对 |
| [docs/quality/operator-diagnostics.md](docs/quality/operator-diagnostics.md) | 运维诊断手册 |
| [docs/quality/deterministic-simulation-replay.md](docs/quality/deterministic-simulation-replay.md) | 固定种子仿真、现场录制脱敏、离线重放与报警/计算对比 |
| [docs/quality/desktop-self-healing.md](docs/quality/desktop-self-healing.md) | 桌面 WebView2/本地服务监督、配置恢复、签名升级与启动诊断页 |
| [docs/quality/delivery-checklist.md](docs/quality/delivery-checklist.md) | 16 项标准交付检查单、纯文本复制、签收门禁与离线校验 |
| [docs/quality/baseline-2026-12.md](docs/quality/baseline-2026-12.md) | 2026-12 构建/测试基线快照 |
| [docs/quality/p0-acceptance-record-2026-12-24.md](docs/quality/p0-acceptance-record-2026-12-24.md) | P0 阶段实施与验收证据、剩余硬门槛 |

## 约定

- `Scada.Core` 不引用任何项目与 NuGet 包；依赖方向与时间规则由 `tools/ci/check-architecture.mjs` 在 CI 中校验。
- 内部时间统一为 UTC Unix 毫秒（`ScadaTime.NowMs()`），本地时间只用于展示与日志。
- 配置分三层：部署平面（站点文件/环境变量/命令行）、厂级运营组态（配置库）、运行时（运行库/历史库），详见 `docs/configuration-planes.md`。
- 内部 API 以请求/响应头 `X-Scada-Api-Version` 声明版本（当前为 `1`），错误统一为 ProblemDetails 结构，带稳定 `code`/`category`/`retryable`/`traceId`/`details` 并保留 `message` / `issues` 兼容字段；错误码目录与排障流程见 [docs/api-errors.md](docs/api-errors.md)。外部集成 API 使用路径 `/api/v1`。
