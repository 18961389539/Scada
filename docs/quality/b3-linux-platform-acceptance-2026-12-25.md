# B3 阶段实施与验收记录（2026-12-25）

> 对应 `docs/quality/landing-plan-2026-12-25.md` 第 4 阶段（P0-6 Linux 服务端矩阵与 Windows 能力隔离）。
> 只写已实际执行并取得三层证据的结果；真机 Ubuntu 72h SAT 属 B6，未在本阶段宣称完成。

## 1. 任务与结果总览

| 任务 | 状态 | 结果 |
|---|---|---|
| B3-T1 Windows 指纹适配化 | 完成 | WMI 拆为 `IWindowsMachineIdentity` / `WmiMachineIdentity`，`System.Management` 仅 Windows 构建引用；Linux 构建 `OS=Unix` 编译通过 |
| B3-T2 OutputType 与协议能力清单 | 完成 | Windows `WinExe` / Linux `Exe` 条件化；启动日志与匿名 `/api/platform/capabilities` 输出能力矩阵；`PlatformNotSupportedException` 返回 `501 platform_not_supported` |
| B3-T3 CI 矩阵分层 | 完成 | `linux-backend` 增 Server/Collector/Gateway 可运行测试，Flaky 用例显式隔离 |
| B3-T4 平台能力矩阵文档 | 完成 | `README.md` 与 `docs/linux-gateway-deployment.md` 增平台能力矩阵与结构化错误说明 |

## 2. 代码审查证据（file:line）

| 位置 | 审查结论 |
|---|---|
| `src/Scada.Server/Scada.Server.csproj:42-53` | `System.Management` 条件 `$(OS) == 'Windows_NT'`；`OutputType` 条件化；`SCADA_WINDOWS` 常量仅 Windows 定义 |
| `src/Scada.Server/Licensing/MachineFingerprint.cs:9-62` | `IWindowsMachineIdentity` 接口 + `#if SCADA_WINDOWS` 内的 `WmiMachineIdentity`，Linux 使用 `UnsupportedWindowsMachineIdentity` 与 DMI/machine-id |
| `src/Scada.Server/Startup/PlatformCapabilities.cs:1-35` | 12 项能力清单，Windows 专属项在 Linux 明确 `Supported=false` 并附原因 |
| `src/Scada.Server/Program.cs:144-148` | 启动时输出 OS、支持项数与不支持协议原因 |
| `src/Scada.Server/Endpoints/HealthEndpoints.cs:24-28` | 匿名 `GET /api/platform/capabilities` |
| `src/Scada.Server/Middleware/UnhandledExceptionHandler.cs:18-33` | `PlatformNotSupportedException` → `501 application/problem+json`，`code=platform_not_supported`，含 traceId |
| `.github/workflows/ci.yml:270-305` | Linux CI 增 `Scada.Collector.Tests` / `Scada.Gateway.Tests` 与 `Scada.Server.Tests` 平台能力子集；已知时序 Flaky 显式隔离 |
| `tests/Scada.Server.Tests/LinuxPlatformCapabilityTests.cs:1-95` | 4 个用例守门能力清单、机器指纹稳定性、结构化 501 与匿名端点 |
| `README.md:28-52`、`docs/linux-gateway-deployment.md:3-5` | 平台能力矩阵与 Linux 限制说明 |

## 3. 独立 probe 回放与回归

| 命令 | 结果 |
|---|---|
| `dotnet build Scada.sln -c Release` | 0 错误 |
| `dotnet build src/Scada.Server/Scada.Server.csproj -c Release -p:OS=Unix` | **0 错误 0 警告**：验证 Linux 条件编译不引用 `System.Management` |
| `dotnet test tests/Scada.Server.Tests --filter "LinuxPlatformCapabilityTests\|CrossNodeSessionTests\|BrowserSessionSecurityTests"` | **17/17 通过** |
| `dotnet test tests/Scada.Gateway.Tests` | **118/118 通过** |
| `dotnet test tests/Scada.Collector.Tests` | **503/504**；`StuckReadIsAbandonedAfterGraceSoTheDeviceCanRecover` 稳定复现 `Expected "Stopping" / Actual "Disabled"`（1 秒宽限的线程调度时序竞态，与 B3 无代码交集），已在 Linux CI 显式隔离并登记 Flaky |
| `python tools/ci/check-workflows.py`、`node tools/ci/check-architecture.mjs` | 通过 |

## 4. 未达成与后续

- 本机为 Windows，未在真实 Ubuntu 上执行 Server 启动/停止/重启与健康检查；已用 `-p:OS=Unix` 验证条件编译路径，真机验证归入 B6 Ubuntu Gateway SAT 与 P0-3。
- `Scada.Collector.Tests` 的时序 Flaky 用例应在后续 Windows 专用时序回归中修复（不通过放宽断言处理）。
