# P1-18 主备故障演练与报告归档验收（2026-12-26）

## 实现摘要

| 能力 | 实现 |
| --- | --- |
| 故障演练矩阵 | 新增 `src/Scada.Server/Ha/HaFaultDrillArchive.cs`，固化 15 个必测场景与 8 项验收标准；`HaFaultDrillMatrix.Validate` 校验报告一致性、重复场景/验收项与失败项，`CoversFullMatrix`/`MissingForFullMatrix` 判断矩阵覆盖 |
| 演练报告归档 | 每次演练原子写入独立目录 `<StateDir>/fault-drills/ha-fault-drill-<时间>-<Id>/`：`ha-fault-drill.json`、`ha-fault-drill.md`、`checksums.sha256`；保留最近 100 份，支持列表、读取、SHA-256 校验与篡改检测；校验清单必须同时包含 JSON/Markdown 且拒空路径/重复路径/目录越界；报告畸形 null 项返回 400 |
| 归档接口 | `GET /api/ha/fault-drills` 列表、`GET /api/ha/fault-drills/{id}` 读取报告、`POST /api/ha/fault-drills/archive` 归档并写 `OperationLog` 审计；全部要求 `GlobalSystem` 权限，写入接口标记配置写分类并纳入主备写保护/许可检查 |
| 真实双进程演练 | 扩展 `tests/Scada.Server.Tests/HaTakeoverSimulationTests.cs`：真实启动两个 `Scada.Server` 进程，共享文件见证 + 双向 TCP 代理，覆盖分区、见证不可用、进程强杀、双节点失联与恢复、旧主重启、网关握手重定向、控制/报警/历史接管一致性、演练报告 API 归档 |
| 确定性协调器演练 | 新增 `tests/Scada.Server.Tests/HaCoordinatorFaultDrillTests.cs`：可注入墙钟/单调时钟验证“租约过期 + 时钟偏差余量”边界；独占运行库文件模拟接管时数据库断开；双实例在允许时钟偏差内持续监控无双主 |
| 初始选主修复 | `HaCoordinator` 的初始选主等待从 `ExecuteAsync` 真正开始计时，不再把应用启动/迁移耗时计入非首选节点等待，避免慢启动的首选节点在首轮 CAS 中落后 |
| 接管失败重试修复 | 已取得租约但升主失败（如运行库不可写）时，保持备机并在租约有效期内沿用**同一任期**重试升主，不在每次失败时递增任期造成仲裁状态抖动；数据库恢复后完成升主，代次只增加一次 |
| 报告归档测试 | 新增 `tests/Scada.Server.Tests/HaFaultDrillArchiveTests.cs`：JSON/Markdown/校验和生成、列表/读取/校验、篡改拒绝、失败报告可归档、无效/重复报告拒绝 |

## 15 个必测场景与演练结果

| # | 场景 ID | 故障注入 | 预期与验证 |
| ---: | --- | --- | --- |
| 1 | `primary_power_loss` | 两节点同时 `Process.Kill(entireProcessTree)`，无正常停机/租约释放，仅恢复 B | 租约到期后 B 成为唯一主机，A 恢复为备机；角色高频监控无 `dualPrimary` |
| 2 | `primary_process_kill` | 当前主机 B 进程被强杀 | A 在租约到期后自动接管，B 重启回备机，`takeover` 状态可查 |
| 3 | `primary_network_isolation` | TCP 代理切断 A↔B，双方仍可访问见证 | A 凭有效租约继续作为唯一写入方；B 写入返回 503 |
| 4 | `standby_network_isolation` | 同一网络分区期间检查备机写/控制/网关 | 备机保持只读，写请求返回 503 与 `X-Scada-Ha-Role: standby` |
| 5 | `both_nodes_unreachable` | 同时终止 A/B 后先启动 B，再启动 A | B 在租约过期后接管；A 回归备机并拒绝写入 |
| 6 | `witness_unavailable` | 独占 `witness/lease.lock` 使双方无法仲裁 | A 无法续租后自我隔离；B 不自动接管；双方写请求均 503；释放后 B 按租约过期接管 |
| 7 | `clock_skew` | 预置旧主租约，先推进到租约过期但未越过 `ClockSkewMs`，再越过余量 | 未越过余量时保持备机；越过“租约 + 时钟偏差”后以新任期接管 |
| 8 | `lease_timeout` | 主机租约未释放直至过期并叠加时钟偏差余量 | B 以 `lease_expired` 接管，A 被 fence 为备机，接管记录含最后同步位置/恢复耗时/缺口窗口 |
| 9 | `database_disconnect` | 接管瞬间 `FileShare.None` 独占运行库文件，使 `EnsureRuntimeChangeFeed` 失败，随后释放 | 故障期间保持 `Standby`、`Generation=0`、任期不变；恢复后继续升主，`Generation=1`，额外观察不抖动 |
| 10 | `gateway_disconnect` | 接管后旧主/新主分别执行网关 hello | 旧主返回 503 且 `X-Scada-Primary` 指向新主；新主接受握手并返回新会话 ID |
| 11 | `network_rejoin` | 旧主重启并等待新主租约确认 | 旧主作为备机重新加入并追平配置/运行库/历史；不抢主，写请求 503 |
| 12 | `dual_primary_risk` | 全程 100ms 高频角色采样 + 并发分区/失联/重启 + 进程内双实例时钟偏移 | 任意采样时刻至多一个 Primary，`dualPrimary=0` |
| 13 | `control_during_takeover` | 接管前 A 写入 `Running` 本机控制命令，B 接管后核对 | 命令收口为 `Unknown` 且只保留一条，不自动续跑或重发 |
| 14 | `alarm_during_takeover` | 接管前写入活动报警并复制到 B，接管后核对 | 活动报警保持单条，接管期间不重复产生 |
| 15 | `history_during_takeover` | 接管前 3 条历史（分区恢复后追平），接管后新主写入第 4 条 | A/B 历史均为 4 条且主键唯一，无重复无丢失 |

## 8 项验收标准对照

| 验收项 | 结果 | 证据 |
| --- | --- | --- |
| 任意时刻只有一个节点获得写入资格 | 通过 | 真实双进程 100ms 高频角色监控 `dualPrimary=null`；分区/失联/恢复/双实例时钟偏移均验证单写者 |
| 接管过程有明确状态 | 通过 | `GET /api/ha/status` 返回 `role`、`qualification`、`control`、`replication`、`pending`、`historyBacklog`、`takeovers`；接管记录 `reasonKind=lease_expired` |
| 接管失败后不会反复抖动 | 通过 | 数据库断开演练：故障期间保持备机、任期不变；恢复后 `Generation` 仅 +1，不反复升降 |
| 网络恢复后旧主不能直接继续写入 | 通过 | 旧主在线回归与重启回归后写请求均 503；主节点进程被杀恢复后同样回备机 |
| 接管期间控制命令不会重复执行 | 通过 | `LocalControlCommand` 只有 1 条且状态 `Unknown`，不重发不续跑 |
| 接管期间报警不会重复产生 | 通过 | `AlarmEvent` 规则 9501 接管前后均 1 条 |
| 接管结果可通过日志和接口确认 | 通过 | `takeover-log.json`、`takeover-integrity.json`、`ha-events.ndjson` 与 `/api/ha/status`、`/api/ha/takeover-integrity` |
| 故障演练报告可归档 | 通过 | `POST /api/ha/fault-drills/archive` 归档完整 15 场景报告；列表/读取接口可查；磁盘 JSON/Markdown/`checksums.sha256` 校验通过 |

## 演练报告归档

归档目录布局：

```text
<StateDir>/fault-drills/
└── ha-fault-drill-<yyyyMMdd-HHmmss>-<reportId>/
    ├── ha-fault-drill.json
    ├── ha-fault-drill.md
    └── checksums.sha256
```

- `ha-fault-drill.json`：完整结构化报告（15 场景、检查项、8 项验收、环境/拓扑/耗时/证据文件）。
- `ha-fault-drill.md`：可直接附到交付/运维记录的 Markdown 报告。
- `checksums.sha256`：JSON 与 Markdown 的 SHA-256；读取时校验，文件篡改/缺失、校验清单被清空/截断、重复路径或缺少任一必需条目均判失败。
- 报告目录先写临时目录并自检，再原子改名；最多保留 100 份；路径校验拒绝目录越界。
- 归档接口返回 `HaFaultDrillArchiveEntry`（`id`、目录名/文件名、两个摘要、字节数、场景数、耗时、`ok`、`coversFullMatrix`）。

## 测试与验证结果

- `HaFaultDrillArchiveTests` + `HaCoordinatorFaultDrillTests`：**5/5 通过**。
  - 归档 JSON/Markdown/校验和、列表/读取/校验、篡改拒绝、失败报告可归档、无效/重复报告拒绝。
  - 时钟偏移与租约边界、接管时数据库断开重试不抖动/任期不变、双实例时钟偏差内无双主。
- `HaTakeoverSimulationTests`：**1/1 通过**（约 1 分 17 秒，真实双进程 + TCP 代理 + 进程强杀 + 共享见证 + 确定性进程内故障），并在演练末尾通过 API 归档、列表、读取并校验磁盘归档；报告覆盖完整 15 场景与 8 项验收。
- Server HA 定向回归：**53/53 通过**（`HaClockSkewTests`、`HaClusterTests`、`HaHttpsClusterTests`、`HaCoordinatorFaultDrillTests`、`HaFaultDrillArchiveTests`、`HaHistoryLagTests`、`HaPreflightTests`、`HaRuntimeSyncTests`、`HaSecurityHardeningTests`、`HaTakeoverJournalTests`、`HaPeerTransportTests`、`HandoverApiTests`、`TakeoverIntegrityTests`、`TakeoverReviewHistoryTests`、`LocalCommandLedgerTests`）。
- Engine HA 回归：**3/3 通过**（`AlarmEngineHaTests` 2 + `HistorySpoolHaTests` 1）。
- 契约检查：`npm run api:types:check` 通过（59 个拆分契约文件一致，响应契约覆盖 509/919，334 个同名手写 DTO 已登记漂移检查）；新增 `/api/ha/fault-drills*` 类型已写入 `web/src/api/generated/domains/ha.ts` 与 `components.ts`。
- 后端 Release 构建：`Scada.Server` 0 错误（仅既有告警）。
- 本地化：P1-18 新增/相关后端提示 34 条已补入 `messages.en-US.json`（共 4116 条）；按仓库同一抽取规则对 `HaFaultDrillArchive.cs`、`HaCoordinator.cs`、`HaEndpoints.cs` 扫描无缺失。全量 `LocalizationTests` 仍可能受并行会话其他未翻译新增提示影响。
- 附带修复：HA 回归发现 Windows 证书存储密钥提供程序把 64 位 SHA-256 指纹传给仅比较 SHA-1 的 `X509FindType.FindByThumbprint`，导致配置了 SHA-256 指纹时证书永远找不到；已改为按证书 DER 的 SHA-256 摘要逐张匹配，并让测试证书以可导出私钥持久化，`HaSecurityHardeningTests` 7/7 通过。
- 并行工作区说明：定向测试构建时 `PermissionRoleMatrixContractTests` 存在并行会话引入的可空性告警（被仓库 `WarningsAsErrors=nullable` 视为错误），验证时仅以 `-p:WarningsAsErrors=CA1305` 绕过 nullable 升级，其余构建与 P1-18 改动无该告警；端点架构/注册/API 契约回归 21/22，唯一失败为并行会话 `POST /api/alarms/{id}/suppress|unsuppress|escalate` 未列入现场写分类清单，与 P1-18 新端点无关。

## 边界与说明

- 双进程演练在同一测试机使用两个真实服务进程、独立数据目录、共享文件见证与 TCP 代理，不是两台物理主机断电/断网的替代；生产上线前仍应按 [high-availability.md](../high-availability.md) 与 [high-availability-fencing.md](../high-availability-fencing.md) 在真实双机执行一次预检、切换与恢复演练，并导出报告外置归档。
- 演练报告默认保存在节点私有 `StateDir/fault-drills/`，不随配置/运行库复制；需要长期留存或灾备时，应通过归档 API 拉取或随完整备份/运维归档流程转存到站点归档位置。
- 本项未修改现有租约/仲裁协议或切主权限边界；`PreferPrimary` 仍只是初始选主偏好，不构成运行时强制主节点身份，单写者仍由见证租约 CAS、任期与时钟偏差余量保证。
