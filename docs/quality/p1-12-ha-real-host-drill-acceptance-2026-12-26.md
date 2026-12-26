# 评审项 12 真实双机主备演练实施与验收记录（2026-12-26）

## 1. 结论与证据边界

本项完成了两类工作：

1. **本机真实双进程自动化回归增强（已执行并通过）**：在原有 `HaTakeoverSimulationTests` 的双进程、双数据目录、共享文件见证与双向 TCP 代理基础上，补充了真实控制 HTTP 链路、并发双节点控制提交、未决命令 HTTP 核对、备机历史暂存接管后回放与复制、重复命令号幂等重放等验收。
2. **真实双机现场演练工具与手册（已实现并自测通过）**：新增真实双机编排器 `tools/drills/ha-real-drill.mjs`、待决命令注入脚本 `tools/drills/seed-ha-pending-command.py`、配置模板和完整操作手册，可在现场两台真实主机上执行全部 7 个场景，并生成带 SHA-256 的真实证据包。

**尚未完成的环境项**：当前工作环境只有一台 Windows 主机，没有第二台受控主机、第三故障域共享见证存储、真实跨主机防火墙/网络隔离权限和现场 NTP/证书/站点凭据，因此**尚未在两台真实主机上执行正式演练，也没有真实双机的 `PASS` 现场证据包**。不得用本机双进程模拟结果冒充真实双机验收；现场应按 [p1-12-ha-real-host-drill-runbook.md](p1-12-ha-real-host-drill-runbook.md) 执行并归档实机报告。

## 2. 核心安全约束

核心标准：**任何情况下都不能出现两个控制执行者**。

当前保证层次：

- `HaCoordinator` 通过共享见证目录的租约 CAS、单调任期与 `ClockSkewMs` 余量，保证任意时刻至多一个节点持有有效主机资格；
- 备机写请求在 `HaStandbyMiddleware` 被 HTTP 503 拦截并返回 `X-Scada-Ha-Role: standby`，不会进入控制服务或账本；
- 接管后旧主带隔离标记，不能抢先重新接管；原主重启只回到备机；
- 接管时本机 `Running` 控制命令由 `LocalCommandLedgerReconciler` 收口为 `Unknown`，不自动重发；
- 同一命令号在 `LocalCommandLedger` / `ControlCommandStore` 只允许一次设备写入，重放返回首次结果；结果未知继续下发返回 `Unknown`；
- 本机双进程测试全程 100ms 高频采样两节点 `/api/ha/peer/status`，任何一次同时为 `Primary` 即失败；
- 真实双机编排器全程高频采样两节点 `/api/ha/role`，并在接管前后各执行一轮双节点并发控制提交；出现任一 `Primary + Primary` 采样即判失败。

## 3. 场景覆盖对照

| 验收场景 | 本机真实双进程自动化（已执行） | 真实双机编排工具（已自测，待现场执行） |
| --- | --- | --- |
| 主节点进程退出 | `Process.Kill(entireProcessTree)` 杀当前主机，等待另一节点接管、原主机重启回备机 | `primary_process_kill`：执行当前主机 `kill` 动作，等待唯一主机接管，再执行 `start` 并等待回备机与复制追平 |
| 主节点网络隔离 | 双向 TCP 代理切断 A↔B 验证主保租约/备只读；见证不可用导致双方只读；旧主回归 503 | `primary_network_isolation`：对当前主机执行 `isolate`，要求旧主降级、另一节点成为唯一主机、旧主控制 503；`heal` 后复制追平且控制许可恢复 |
| 见证目录不可用 | 独占 `witness/lease.lock`：A 自我隔离、B 不接管，两节点写请求 503；释放后 B 接管 | `witness_unavailable`：执行 `breakWitness`，要求两节点均为 `Standby`；同时向两节点提交不同命令号控制请求均 503；`restoreWitness` 后只产生一个唯一主机，被拒命令号在两节点账本均 404 |
| 原主节点重新上线 | 原主重启后回到备机、不抢主、写请求 503、配置/运行库/历史复制追平 | `network_rejoin`：对见证故障前任一主机执行 `kill`/`start`，要求保持 `Standby`、控制 503 并复制追平 |
| 未决控制命令复核 | 接管前写入 `Running` 命令；接管后变 `Unknown` 且仅一条；真实 HTTP `POST /api/ha/takeover-review/commands/{id}/verify` 记录核对，状态保持 `Unknown`，重复核对 409，`OperationLog` 追加 1 条 | `control_during_takeover`：通过当前主机 `seedPendingCommand` 注入 Running 命令，强杀主机后等待 `Unknown`；读取 `/api/health.takeoverReview`，调用真实 HTTP 核对接口，重复确认 409，并用同命令号重放确认为 `Unknown` |
| 历史积压恢复 | 备机只读期间注入 1 条待回放历史暂存，状态分面显示精确时间窗；接管后自动回放到新主历史库且状态清零；原主重启后复制为 1 条，无重复 | `history_during_takeover`：等待主备 `historyRowsBehind=0`、`runtimeRowsBehind=0`、`historyBacklog.spoolApproxCount=0`、`spoolBytes=0`；可选按固定时间窗调用两节点 Raw 历史接口比对 `series/gaps` |
| 双节点同时尝试写控制命令 | 见证故障期间两节点并发真实控制命令均 503 且无账本记录；接管后两节点用不同命令号并发提交，主机只完成 1 条、备机 503，备机命令号在两节点均无记录；同号重放 `idempotentReplay=true` 且控制写入审计仅 1 条 | `dual_primary_risk`：预检后与全部故障恢复后各做一轮双节点并发控制提交（不同命令号），检查备机 503、主机仅接受一条、同号重放幂等、控制写入反馈 1 条、被拒命令号两节点 404；全程采样无双主 |

## 4. 本轮代码与工具交付

| 文件 | 变更/用途 |
| --- | --- |
| `tests/Scada.Server.Tests/HaTakeoverSimulationTests.cs` | 创建仿真可写设备/测点；实际并发控制提交与幂等重放；见证故障期间并发控制拦截及账本零记录；接管后 HTTP 未决命令核对（状态保持 `Unknown`、重复 409、审计 1 条）；备机历史暂存注入/接管回放/主备复制唯一；更新 15 场景报告与验收证据 |
| `tools/drills/ha-real-drill.mjs` | 真实双机演练编排器与 `verify` 离线校验器；通过预检、动作配置完整性检查、高频角色监控、7 场景编排、健康/状态/命令/历史接口交叉核对、JSON/Markdown/transcript/actions/`checksums.sha256` 证据包生成；支持 `--archive` 调用 `/api/ha/fault-drills/archive` |
| `tools/drills/seed-ha-pending-command.py` | 仅演练用：向当前主机 `runtime.db` 写入与登录用户匹配的 `Running` 本机控制命令，写完不触发设备动作 |
| `tools/drills/test-ha-real-drill.mjs` | 两台本地 HTTP 假节点自测：完整通过并生成可校验证据；篡改后校验阻断；缺失真实故障动作时失败不伪通过；注入双主采样必须判失败 |
| `docs/quality/ha-real-drill.config.example.json` | 现场演练配置模板（默认 `manual` 动作，明确 `exec` / `manual-attested` 区分） |
| `docs/quality/p1-12-ha-real-host-drill-runbook.md` | 真实双机拓扑、前置条件、故障动作示例（进程、隔离、见证）、7 场景判定、待决命令注入、证据归档、异常处置与退出检查 |
| `.github/workflows/ci.yml` | 在前端构建任务中执行 `node ../tools/drills/test-ha-real-drill.mjs`，防止编排器与证据校验回归 |

## 5. 验证结果

### 5.1 已执行

- `dotnet test tests\Scada.Server.Tests\Scada.Server.Tests.csproj -c Release --filter "FullyQualifiedName~HaTakeoverSimulationTests"`：**通过 1/1**。
  - 覆盖真实双进程、独立数据目录、共享见证、TCP 分区代理、`Process.Kill`、重启回归、并发控制写入、历史暂存恢复、未决命令 HTTP 核对、报告归档。
- `dotnet test tests\Scada.Server.Tests\Scada.Server.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~HaCoordinatorFaultDrillTests|FullyQualifiedName~HaFaultDrillArchiveTests"`：**通过 5/5**。
  - 覆盖确定性时钟偏移/租约边界、接管时数据库断开、报告归档与篡改检测。
- `node tools\drills\test-ha-real-drill.mjs`：**通过 4/4**。
  - 完整真实双机编排逻辑通过并产出可校验证据包；
  - 证据文件篡改被 `verify` 拒绝；
  - 缺少真实故障动作时报告失败且不伪通过（同时证据包结构完整可校验）；
  - 角色采样出现双主时 `dual_primary_zero=false` 并整体判失败。
- `node --check tools\drills\ha-real-drill.mjs`、`node --check tools\drills\test-ha-real-drill.mjs`：语法检查通过。
- `py -m py_compile tools\drills\seed-ha-pending-command.py`：语法检查通过；另用临时 SQLite 表实跑注入并核对 `Id/State=Running/Attempt=1/UserId/UserName/PayloadType=Number` 正确落库。
- `docs/quality/ha-real-drill.config.example.json`：JSON 解析通过。

### 5.2 尚未执行（需现场完成）

- 两台真实主机（不同故障域）执行 `node tools/drills/ha-real-drill.mjs run --config <现场配置>`，输出 `ha-fault-drill.json` 中 `ok=true` 且 `verify` 返回 PASS；
- 现场见证人对 `checksums.sha256`、报告与故障动作记录的签认；
- 可选：通过 `--archive` 将报告归档至当前主机，并转存到站点长期归档位置。

现场执行完成后，应把真实证据目录路径、报告编号、JSON SHA-256、执行人/见证人与归档位置补记到本文件，方可视为评审项 12 的现场验收闭环。

## 6. 测试环境说明

- 测试机：Windows 11，.NET 10.0.10，Node 22；只有单台主机，无第二台受控主机、WSL/Docker/Hyper-V，未配置 `SCADA_TEST_POSTGRES`。
- 并行工作区存在其他会话未提交改动。定向测试曾在本机高并发负载下观察到一次接管回归等待超时和一次归档接口瞬态 500；加宽回归等待并复跑后通过。真实双机现场仍以编排器与 `verify` 的现场输出为准，不能用本机回归替代。
