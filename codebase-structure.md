# Scada Codebase Document

> 本文件由 bug-fix 工作流在 Phase A 生成，用于项目级理解与可执行工作流支撑，不用于通用文档。

## 1. Tech Stack

- **.NET 10**（`global.json` → `sdk.version = 10.0.401`，`rollForward = latestPatch`）
- **C# LangVersion 14.0**（`Directory.Build.props`），`Nullable=enable`、`ImplicitUsings=enable`
- **构建工具**: .NET SDK / `dotnet` CLI，解决方案 `Scada.sln`；集中包管理 `Directory.Packages.props`
- **核心框架**:
  - ASP.NET Core 10（`Microsoft.AspNetCore.*` 10.0.13，含 MVC.Testing / JwtBearer / SignalR.Client / OpenApi）
  - EF Core 10 + SQLite（`Microsoft.EntityFrameworkCore.Sqlite` / `Microsoft.EntityFrameworkCore.Design` / `Microsoft.Data.Sqlite` 10.0.13）
  - Serilog.AspNetCore 10.0.0、OpenTelemetry 1.21.0、MQTTnet / OPC UA / NModbus / S7netplus 等工业协议库
- **前端**: Vue 3 + TypeScript + Element Plus（`web/`，独立 npm 构建）
- **测试**: xUnit 2.9.3 + xunit.runner.visualstudio 3.1.4 + Microsoft.NET.Test.Sdk 17.14.1 + coverlet.collector 6.0.4
- **分析器/门禁**: `EnableNETAnalyzers=true`，`WarningsAsErrors=nullable;CA1305`，`Deterministic=true`

## 2. Project Directory Structure

```
scada/
├── Scada.sln                     # 活跃后端解决方案（17 个项目：src + tests + tools）
├── Directory.Build.props         # 全仓公共构建属性（LangVersion/Nullable/分析器/告警门禁）
├── Directory.Packages.props      # 集中 NuGet 包版本管理（ManagePackageVersionsCentrally）
├── global.json                   # 固定 .NET SDK 10.0.401
├── src/                          # 后端源码
│   ├── Scada.Core/               # 领域核心：实体、接口、协议抽象、许可、安全、脚本
│   ├── Scada.Data/               # EF Core 数据访问：配置/运行/历史三套 DbContext 与迁移
│   ├── Scada.Collector/          # 采集驱动（Modbus/S7/OPC/BACnet/Iec104/Iec61850/Omron/Mitsubishi 等）
│   ├── Scada.Engine/             # 运行引擎：采集/聚合/报警/控制/历史/OEE/报表/SPC/追踪
│   ├── Scada.Server/             # ASP.NET Core 宿主：Endpoints/Hubs/Auth/Licensing/Services/Startup
│   ├── Scada.Protocols/          # 协议实现（Dnp3/Iec104/Modbus/S7）
│   ├── Scada.Gateway/            # 采集网关
│   ├── Scada.Gateway.Host/       # 网关宿主
│   ├── Scada.Desktop/            # WPF 桌面端（WebView2）
│   └── Scada.ScriptWorker/       # C# 高级脚本工作进程
├── tests/                        # 后端测试
│   ├── shared/                   # 跨测试项目共享的测试基础设施
│   ├── fixtures/                 # 测试夹具/样例数据
│   ├── Scada.Core.Tests/         # 核心单元测试
│   ├── Scada.Data.Tests/         # 数据层测试
│   ├── Scada.Collector.Tests/    # 采集驱动测试
│   ├── Scada.Engine.Tests/       # 引擎测试（含 Category=Capacity 容量回归）
│   ├── Scada.Gateway.Tests/      # 网关测试
│   ├── Scada.Protocols.Tests/    # 协议测试
│   ├── Scada.Desktop.Tests/      # 桌面端测试
│   └── Scada.Server.Tests/       # 服务器 API/集成测试（本工作流主要目标）
├── tools/                        # 工具：ModbusSimulator / OpcSimulator / BackupTool / deployment
├── web/                          # Vue 3 前端（npm ci / build / 单元 + Playwright E2E）
└── docs/                         # 设计/交付/运维文档
```

## 3. Dev Commands (Core)

### Build Commands
```bash
# 构建整个解决方案（Source: README.md > Build and validate；已验证 VALID：0 警告 0 错误）
dotnet build Scada.sln -c Release
```

### Test Commands
```bash
# 运行整个解决方案测试（Source: README.md > Build and validate）
dotnet test Scada.sln -c Release --no-build

# 运行单个测试项目（Source: README.md 测试策略的项目级变体；配合 --no-build 复用上一构建）
dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Release --no-build

# 容量回归子集（Source: README.md > Deployment and acceptance）
dotnet test tests/Scada.Engine.Tests -c Release --filter Category=Capacity
```

### Run / Start Commands
```bash
# 前端构建校验（Source: README.md > Build and validate，位于 web/）
npm ci
npm run build
```

## 4. Dev Environment (Brief)

### Prerequisites
- .NET 10 SDK（`global.json` 固定 10.0.401，`allowPrerelease=false`）
- Node.js 22+ 与 npm（仅前端 `web/` 需要）

### Configuration Notes
- 集中包版本：新增依赖只在 `Directory.Packages.props` 加 `PackageVersion`，`csproj` 不写 `Version`。
- `WarningsAsErrors=nullable;CA1305`：可空性与区域设置相关告警在部分项目上升级为错误。
- 测试须使用隔离的临时数据库，不得连接生产站点（README 明示）。
- 测试项目使用 xUnit；`Scada.Server.Tests` 通过 `xunit.runner.json` 控制并行度（`maxParallelThreads` / `parallelizeTestCollections`）。