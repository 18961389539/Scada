# 构建与测试基线快照（2026-12）

> 对应 R0-2。目的：在启动 M1/M2 改造前记录一份可对比的构建、测试与代码规模基线；后续每个里程碑结束时按同一口径复测并追加到本文件。
> 运行环境：Windows 11 / PowerShell 7.6.4，本机 `.NET SDK 10.0.302 / 10.0.103 / 8.0.425`（仓库 `global.json` 固定 `10.0.401`，本机未安装，见 §2 说明），Node 未安装 `web/node_modules`。

## 1. 代码基线

- Git：`main` @ `a1d8c3c`（浅克隆），基线测量时叠加本次 M0/R1 改动（未提交）。
- 后端源码：`src/` 下 800 个 `.cs/.xaml` 文件，155,378 行（不含 `bin/obj`）。
- 后端测试：`tests/` 下 351 个 `.cs` 文件，49,081 行。
- 前端：`web/src` 372 文件 / 102,693 行；`web/tests` 187 文件 / 28,118 行（Playwright 179 个 spec、Vitest 74 个文件）。

| 项目 | 文件数 | 行数（粗计） |
|---|---:|---:|
| Scada.Core | 166 | 12,188 |
| Scada.Protocols | 7 | 1,113 |
| Scada.Data | 187 | 69,390 |
| Scada.Collector | 55 | 7,585 |
| Scada.Engine | 97 | 19,884 |
| Scada.Server | 223 | 37,801 |
| Scada.Gateway | 4 | 491 |
| Scada.Gateway.Host | 9 | 846 |
| Scada.ScriptWorker | 8 | 720 |
| Scada.Desktop | 44 | 5,360 |

> 行数为 `Get-Content | Measure-Object -Line` 粗计（含空行与注释），仅用于趋势对比，不作 LOC 口径考核。

## 2. 后端测试声明数

| 测试项目 | 文件数 | 行数 | 测试声明（`[Fact]/[Theory]/[Test]/[TestCase]`） |
|---|---:|---:|---:|
| Scada.Core.Tests | 27 | 1,860 | 129 |
| Scada.Protocols.Tests | 4 | 498 | 38 |
| Scada.Data.Tests | 11 | 874 | 35 |
| Scada.Collector.Tests | 50 | 6,862 | 248 |
| Scada.Engine.Tests | 75 | 11,651 | 534 |
| Scada.Gateway.Tests | 10 | 1,257 | 70 |
| Scada.Server.Tests | 149 | 24,013 | 749（含本次新增 `ApiContractTests` 2 个） |
| Scada.Desktop.Tests | 24 | 1,892 | 138 |
| **合计** | 351 | 49,081 | **1,939**（Theory 展开后实际执行数更高） |

## 3. 构建基线

| 项 | 结果 |
|---|---|
| 命令 | `dotnet build Scada.sln -c Release --no-restore -p:SuppressTfmSupportBuildWarnings=true` |
| 结果 | 0 警告 / 0 错误 |
| 全量构建耗时（首次/干净还原后） | 约 85 s（8 核开发机，冷启动） |
| 增量构建耗时 | 约 18 s |
| 已知环境坑 | ① 仓库 `global.json` 固定 `10.0.401`，本机缺失时需在仓库目录外执行 `dotnet`（否则 SDK 解析失败）；② `System.CodeDom 6.0.0` / `System.IO.Packaging 8.0.1` 的 buildTransitive 警告在 net10.0 下会被当错误，必须传 `-p:SuppressTfmSupportBuildWarnings=true` |

本次改动后定向验证（2026-12-19）：

| 范围 | 结果 |
|---|---|
| `Scada.Core.Tests` 全量 | 206 通过 / 0 跳过 / 0 失败，603 ms |
| `Scada.Collector.Tests`（`CollectorErrorClassifierTests` + 新增测点值元数据用例） | 17 通过 / 0 失败，588 ms |
| `Scada.Server.Tests` `ApiContractTests` | 2 通过 / 0 失败，134 ms |
| `Scada.Engine.Tests`（`CalcJob*` + `DeviceAcquisitionPath*`） | 31 通过 / 0 失败，约 9 s |
| `Scada.Server.Tests`（`LocalizationTests` + `HardeningTests` + `AuthorizationTests` + `Validation*`） | 49 通过 / 0 失败，3 m 50 s |
| `Scada.Server.Tests` 全量（错误体统一迁移后） | 872 通过 / 1 失败（既有 `EndpointWriteClassificationTests` 元数据缺口，已修复）/ 0 跳过，873 总计，30 m 38 s |
| 迁移后定向回归（`EndpointWriteClassificationTests` + `TraceabilityApiTests` + `KioskPlaylistTests` + `ApiContractTests`） | 22 通过 / 0 失败，15 s |
| `node tools/ci/check-architecture.mjs` | 通过（10 个 src 项目引用白名单 + 3 个项目 UTC 检查） |
| `node tools/ci/check-test-projects.mjs` | 通过 |
| i18n 对照表 | 补齐 54 条后端提示英文翻译（含本次新增的 API 版本提示，其余 53 条为对照表门禁暴露的历史欠账），`EveryUserFacingBackendMessageHasAnEnglishTranslation` 通过，`i18n-baseline.json` 维持 632 条上限不变 |

> 未在本机执行：全量 8 个后端测试项目（CI 的 `backend-fast` / `backend-server` 会跑）、`web` 的 `npm ci` / `vue-tsc` / `vitest` / Playwright（本机缺 `node_modules`）。

## 4. 运行时与容量基线

> 状态：**待补**（需要真实站点数据或 R3-5 的长稳/压测环境）。下列字段为后续统一采集口径，补齐后回填：

| 指标 | 口径 | 目标/现状 |
|---|---|---|
| 采集吞吐 | 每设备点数 × 周期，100 台 × 200 点 × 1 s 下的 CPU/内存 | 待测 |
| 历史写入 | 写入行/秒、Spool 积压与回放耗时 | 待测 |
| 历史查询 P95 | 24 h 单点趋势、7 天聚合曲线 | 待测 |
| 报警风暴 | 1,000 事件/秒下的端到端延迟与丢弃率 | 待测 |
| 启动耗时 | 空库初始化 / 含 100 万历史行的启动 | 待测 |
| 备份/恢复 | 完整备份体积、verify 与 restore 耗时 | 待测（可用 `tools/Scada.BackupTool` 演练） |

已有容量规划依据见 `docs/history-capacity.md`。

## 5. 复现步骤

```powershell
# 在仓库目录外执行（绕开 global.json 对 10.0.401 的固定要求）
dotnet build D:\code\scada\Scada.sln -c Release --no-restore --nologo -p:SuppressTfmSupportBuildWarnings=true
dotnet test  D:\code\scada\tests\Scada.Core.Tests\Scada.Core.Tests.csproj -c Release --no-build --nologo

# 架构与清单门禁
node D:\code\scada\tools\ci\check-test-projects.mjs
node D:\code\scada\tools\ci\check-architecture.mjs
```

```powershell
# 前端（需网络执行 npm ci）
cd D:\code\scada\web
npm ci
npm run build
npm run test:unit
npm run api:types:check
```

## 6. 更新记录

| 日期 | 变更 |
|---|---|
| 2026-12-19 | 首次建立基线（M0 / R1-1 / R1-2 改动后测量） |