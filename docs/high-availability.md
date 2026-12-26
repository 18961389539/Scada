# 主备高可用

本文说明双机部署时密钥、报警、在途控制和历史数据如何对齐。生产环境主备对等通信强制 HTTPS（本机回环开发实例除外），并校验受保护来源的主备密钥。

## 密钥环与 PKI

设备口令和通知凭据使用 ASP.NET Data Protection，密钥环在配置库同目录的 `keys/`（含报表签名证书 `keys/report-signing.pfx`）。OPC UA 证书在 `opc-pki`。

- **单机（未启用 `Ha`）**：Windows 仍可用本机 DPAPI 保护密钥环。
- **启用 HA 之后**：两台节点必须能打开同一套密钥环。Windows 双机不再使用本机 DPAPI，否则接管后解密设备口令和通知凭据会失败。改为使用 `keys/ha-dataprotection.pfx`（口令来自 `Ha:SharedKey`）保护新密钥，或把密钥目录放在两台都能访问且受 ACL 限制的位置。若目录里仍有本机 DPAPI 加密的旧密钥，启动时会尝试解包为可在两机读取的主密钥 XML，而不是在线改密产品。
- **日常复制**仍然只快照 `config.db`。密钥环和 OPC PKI 通过已认证的对等通道同步：`GET /api/ha/peer/secrets`，请求头 `X-Scada-Ha-Key`。该通道只做认证，**必须运行在 HTTPS 上**；生产环境 `Ha:PeerUrl` 为非回环 HTTP 时启动失败，对等接口本身也拒绝非回环明文请求。`keys/`、`opc-pki` 与主备状态目录按仅服务账号可访问的权限收紧，密钥来源由 Secret Provider 提供。不引入外部 KMS。

### 生产对等 HTTPS 与证书信任

- `Ha:PeerUrl` 使用 `https://`。默认使用操作系统信任链；内部 CA 可配置 `Ha:PeerCaCertificatePath`（PEM 证书或证书包），自签证书可配置 `Ha:PeerCertificateSha256`（64 位 SHA-256 指纹）。两者都不配置时不做任何跳过校验的例外。
- 指纹固定模式要求证书在有效期内且 SHA-256 完全一致；内部 CA 模式执行自定义根信任链构建并检查证书名称匹配。证书文件缺失、格式错误或指纹格式错误均在启动安全门阻断。
- 反向代理终结 TLS 时，对等请求仍需经受信代理转发；伪造的 `X-Forwarded-Proto` 不会被信任。

### 主备密钥轮换

`Ha:SharedKey` 同时用于节点请求认证与 `keys/ha-dataprotection.pfx` 的保护口令。轮换按两阶段执行，期间保持可控过渡：

1. 两台节点都配置 `Ha:SharedKeyPrevious=<旧值>`、`Ha:SharedKey=<新值>`（推荐分别写入 `secrets/ha-shared-key-previous` 与 `secrets/ha-shared-key`），重启两台节点。
2. 启动时旧 PFX 若只能用上一把密钥打开，会用新密钥对同一张证书原子重加密；历史 DataProtection 密钥材料未更换，所以设备凭据、通知凭据仍可解密。对端认证在过渡期接受新旧两把密钥，出站请求只使用新密钥。
3. 验证状态、复制、手动切换与密钥环自检正常后，从两台节点移除 `Ha:SharedKeyPrevious` 并再次重启。此后仅新密钥可通过对端认证，旧密钥打开 PFX 失败，按设计失效。

过渡期间不得只更新一台节点的当前密钥后直接删除上一把密钥。旧密钥曾进入仓库、日志或诊断输出时必须视为已泄露并完成上述轮换。
- 进程会用已有密文或哨兵做一次解密自检，失败时写入健康告警 `ha_keyring_unprotect`。完整备份仍会打进 `keys/` 与 `opc-pki`。

## 报警引擎

节点按设计先以备机启动。备机跳过报警判定和棚期到期写库，只排空总线，避免在运行库尚未追平时插入重复活动报警或改写棚期。提升为主机并完成一次运行库对齐后，会再次恢复活动报警并重载暂挂。若某规则已有未结束事件，Raise 会复用该事件，不再插入一条。判定仍然只在 `AlarmEngine` 做一份；备机不做完整判定。洪水抑制本来就不跨重启保留。

## 在途控制作业

备机启动时，不对从主机复制来的本机控制命令账本、顺控（`ControlSequenceRuns`）或配方下发（`RecipeDownloads`）做崩溃收口。这些写不会回到主机，若过早把仍在执行的作业标成失败或未知，接管后会被当成事实。

提升为主机并完成一次运行库追平后，再按「对端已死、结果未知、不自动重发或续跑」收口。健康页的接管核对列表会列出这些未知命令和中断的顺控、配方，便于核对现场后再用新命令号执行。人工切换若对端仍在跑，应先走现有最终同步，再决定是否收口。

## 运行库复制落后

运行库仍按 `HaRuntimeChange` 游标增量拉取，日常预算约 2 秒，强制切换约 20 秒。`LastRuntimeSyncTs` 只在本轮真正追平，或完成整库重置后更新。落后行数达到 1 万或连续 3 轮未能追平时，健康告警 `ha_runtime_behind`，指标 `scada_ha_runtime_rows_behind` 可见。接管时会记录未同步的运行库尾段（行数和涉及表）。落后行数不会阻止对端已死时的接管。这些阈值是实现常数，不是产品配置项。

## 历史暂存与缺口日志

`_spool/` 和 `history-loss.jsonl` 默认只在本机。强制/最终同步可拷贝对端暂存，新主机按现有幂等逻辑回放入库；同时合并对端缺口日志（重叠窗口去重）。若最终同步未能导入暂存，接管会把未回放暂存的时间窗和大约条数写入 `HistoryLossLog`。主机暂存较大而备机看不见时，健康提示 `ha_spool_unreplicated`。暂存不是第二套历史库，不会做持续双写。缺口队列溢出时，没有时间戳的窗口仍可能退回冲洗周期。

## 状态分面、部署预检与接管记录

`GET /api/ha/status`（运维页）把主备状态拆成五个独立分面，避免用一个布尔混合“能不能写、为什么不能写、还差多少数据”：

- `qualification` 主机资格：`qualified`、`state`（`standalone`/`primary`/`standby`/`unqualified`）、租约是否有效与到期时间、仲裁是否可用与错误。
- `control` 控制许可：`allowed` 与原因；同时保留 `runtimeSessionsTrusted`、`runtimeCaughtUp`、`historyCaughtUp`。接管后监视会话未对齐时，即使持有租约也暂停下发。
- `replication` 复制延迟：配置/历史/运行库最近同步时间与年龄、落后行数、连续落后轮数、运行库落后表、对端未复制暂存。
- `pending` 未决命令：结果未知命令（未核对 / 已核对）与中断顺控、配方、批次、未释放点动。
- `historyBacklog` 未回放历史：暂存条数/字节/段数、时间窗与历史缺口窗口数。

`GET /api/ha/preflight` 给出生产部署预检：`peer_transport_protection`（`Ha:PeerUrl` 为非回环 HTTP 判阻断）、`shared_key`、`keyring_certificate`（能否用当前或轮换期上一把密钥打开 `keys/ha-dataprotection.pfx`）、`keyring_sentinel`、`witness_directory`、`state_dir`。生产启动安全门会汇总并阻断以下问题：对等明文、普通配置来源的主备密钥、缺少第三方见证的自动切换、过宽的密钥/状态/仲裁目录权限。详见 [high-availability-fencing.md](high-availability-fencing.md)。

每次升主都会在节点私有目录 `StateDir/takeover-log.json` 追加一条接管记录（保留最近 50 条，重启后仍在）：接管原因分类 `reasonKind`（`initial_election`、`restart_recovery`、`handover_timeout`、`primary_shutdown`、`lease_expired`、`manual_switchover`、`manual_promote`、`forced_promote`、`switchover_recovered`）、`reason` 文本、`actor`、最后同步位置（配置/历史/运行库同步时间、落后行数、配置 SHA、各游标 `syncCursors`、接管时运行库变更水位 `runtimeWatermarkAtTakeover`），以及恢复耗时（`recoveryFromTs`/`recoveryMs`，从最近一次看到对端为主机或本机上次降级算起）。可能缺失时间窗口为 `gapFromTs`（接管前最后一次成功同步，历史/运行库取较早者）到 `gapToTs`；新主机升主后首次向运行库写入**业务数据表**（跳过 `OperationLog` 审计写入）时补记 `firstWriteTs`/`firstWriteTable`/`firstWriteWatermark` 并把 `gapToTs` 闭合到该时间，同时写入一条 `first-write` 主备事件。

结果未知的本机控制命令只能由授权人员逐条核对：`POST /api/ha/takeover-review/commands/{id}/verify`，请求体 `{ "result": "not_executed" | "executed" | "unresolved", "note": "..." }`。除全局系统权限外，还需要该命令所属测点区域的控制权限（测点已不存在时要求全局控制权限）。核对只在运行库 `OperationLog` 追加一条记录（`Action=接管核对：确认未知控制命令`），命令状态保持 `Unknown`，不重发、不改变命令号、不续跑；`executed`/`not_executed` 将该命令从未决列表排除并计入 `verifiedCommands`，`unresolved` 只追加核对经过、命令继续留在未决列表；已确认的命令再次提交返回 409。该操作没有批量接口。

## 接管后的完整性核对

评审项 15：每次升主后在置为主机之前记录最后同步位置并采集接管前基线，随后自动运行一次只读完整性核对，按 7 个业务模块产出差异报告、可能丢失的数据窗口，并提供独立的人工核实工作台。核对不修改业务数据，也不续跑或重发任何控制命令。

### 接管前基线与自动检查任务

- `HaCoordinator.PromoteAsync` 在追加接管记录（`StateDir/takeover-log.json`，含 `lastConfigSyncTs`/`lastHistorySyncTs`/`lastRuntimeSyncTs`/`historyRowsBehind`/`runtimeRowsBehind`/`configSha`/`syncCursors`/`gapFromTs`/`gapToTs`）之后、置 `_primary = true` 之前调用 `TakeoverIntegrityService.CreateTaskAsync`，把最后同步位置与 7 个模块的接管前快照固化为 `pending` 任务；单个模块基线采集失败只记入 `baseline.captureErrors`，不阻塞接管。
- 历史基线除游标（`file|table` → 最大 rowid）外，还通过 `SqliteHistoryReplica.Position` 按与历史复制相同的列顺序和文本化规则，对游标 `≤ through` 的最后 200 行计算 SHA-256 尾部摘要（`tailHash`/`tailRows`），用于发现接管前后“同游标位置但内容被改写”的差异；`HistoryValueRewrite` 表按改写后的当前行状态取摘要。
- `TakeoverIntegrityWorker` 每秒检查待执行任务，等待 1.5 秒让接管后写入落稳后调用 `RunPendingAsync`；失败记录 `status=failed` 与 `error`，可手动重试。报告持久化在 `StateDir/takeover-integrity.json`（保留最近 50 条，原子替换写入）。
- 对启用该功能之前的历史接管记录，`ListReports` 用 `not_recorded` 占位报告补齐（仅含接管记录与可能丢失窗口，`modules` 为空、`baseline` 为空）。因此**每个接管事件都有可查询的完整报告条目**。

### 七模块核对内容

| 模块 | 核对内容（接管前基线 vs 接管后观测） |
|---|---|
| 配置 `config` | 配置快照 SHA、`ConfigVersions` 最新版本号/条目数/校验值与接管前变化，版本回退或内容被改写记为差异 |
| 历史 `history` | 各游标 `file\|table` 覆盖是否达到游标（缺失数据库/表/行即报缺口）、尾部行数与 SHA-256 摘要、缺口日志窗口、未回放暂存、接管窗口 `history:gap` |
| 报警 `alarms` | 活动报警数量与逐条 ID、确认状态、活动/已确认数量变化，活动报警丢失、被结束、确认状态回退均列出 |
| 控制 `control` | 未完成与 `Unknown` 状态命令、顺控运行/中断记录、未释放点动租约；`Unknown` 命令仅列出并要求人工核实，绝不自动续跑 |
| 配方 `recipes` | 配方当前版本与发布版本、缺失/回退/发布丢失、配方摘要、下发中 `RecipeDownloads` 变为中断/失败/滞留或补完 |
| 生产批次 `batches` | 批次总数与数量合计（合格/报废/返工/待检）、跟踪中批次（`Starting`/`Running`/`NeedsConfirmation`）状态与数量变化 |
| 网关 `gateways` | 网关数量与缺失、数据流更换/缺失、`ReceivedThrough`/`ProcessedThrough` 回退、收件箱死信增加 |

每个模块输出 `{ module, status(match|diff|review|info|error), summary, facts[] }`，`facts` 每行携带 `key/label/baseline/current/status/detail` 证据；`diffs[]` 只列需要关注的差异项，字段 `{ key, module, title, detail, baseline, current, severity(diff|review), needsReview }`。例：`config:version`、`config:sha`、`history:cursor:{file}|{table}`、`history:gap`、`alarms:missing:{id}`、`alarms:ack:{id}`、`control:unknown:{id}`、`control:unknown-changed:{id}`、`control:unfinished:{id}`、`control:sequence:{id}`、`recipes:version:{id}`、`recipes:download:{id}`、`batches:quantity:{id}`、`batches:status:{id}`、`gateways:stream:{gatewayId}:{streamId}`。

### 可能丢失的数据窗口

报告的 `gap` 字段为 `{ from, to, lastHistorySyncTs, lastRuntimeSyncTs, open, sources[] }`：`from/to` 取接管记录的 `gapFromTs`/`gapToTs`（`gapToTs` 为空且 `open=true` 表示新主机尚未发生首次业务写入、窗口仍在持续）；`sources` 汇总造成窗口的来源（历史/运行库落后、缺口日志 `history-loss.jsonl`、未回放暂存 `_spool/`、历史游标缺失、接管记录窗口）。核对结果同时以 `history:gap` 差异项呈现，工作台顶部与报告均明确展示，不把估算窗口伪装成精确丢失条数。

### API 与独立工作台

| 接口 | 说明 |
|---|---|
| `GET /api/ha/takeover-integrity` | 列出全部接管核对报告（新的在前；历史接管以 `not_recorded` 占位） |
| `GET /api/ha/takeover-integrity/{id}` | 获取单个接管事件的完整报告，不存在返回 404 |
| `POST /api/ha/takeover-integrity/{id}/run` | 仅当前持租约主机可执行（否则 409）；按当前数据重新做一次只读核对并更新报告，无基线返回 409 |
| `POST /api/ha/takeover-integrity/{id}/review` | 仅主机可提交；请求体 `{ "itemKey": "...", "result": "confirmed" \| "issue" \| "ignored", "note": "..." }`，追加人工核实记录 `reviews[]` 并在运行库 `OperationLog` 写入审计（`Action=接管核对：人工核实完整性项`，`TargetType=HaTakeoverIntegrity`，`TargetId={takeoverId}:{itemKey}`）；非主机返回 409 |

以上接口均要求全局系统权限（`global-system`）。前端独立工作台为 `/ops/takeover-integrity`（侧栏「系统 → 接管完整性核对」，运维页工具栏也有入口）：左侧接管事件列表（接管节点/时间/状态/人工核实进度/摘要），右侧选中报告的摘要、可能丢失窗口、七模块折叠明细（基线/当前值/结论/说明）、差异项与人工核实对话框（`confirmed` 已确认、`issue` 存在问题、`ignored` 已忽略，必填备注）；存在 `pending`/`running` 报告时每 5 秒轮询刷新。人工核实结果中 `confirmed`/`ignored` 视为已闭环，`issue` 仍计为待核实。

健康贡献项 `ha_takeover_integrity`：最近一次报告失败、尚未完成（`pending`/`running`），或存在尚未闭环（未经 `confirmed`/`ignored` 核实）的差异项时给出警告，提示到工作台逐项核实。

### 未知控制命令与验收标准对照

未知控制命令的核对接口（`POST /api/ha/takeover-review/commands/{id}/verify`）保持不变；完整性核对只读取 `LocalControlCommands` 并在报告中列出 `control:unknown:{id}` 待核实项，**不改变命令状态、不重发、不续跑、不改变命令号**。同一控制命令不会因切换重复执行。

| 验收标准 | 实现与验证 |
|---|---|
| 连续执行 100 次主备故障切换，无双主写入 | 单写者由租约（含时钟偏差）与见证仲裁保证，写入口统一校验 `ha.IsActive` 与租约持有；`HaTakeoverSimulationTests`/`HaClusterTests` 在每次切换与分区恢复后断言无 `dualPrimary`、备机写请求 503 |
| 主机异常断电后，备机按照租约规则接管 | 租约过期后自动接管（`reasonKind=lease_expired`），双机模拟验收覆盖 |
| 同一控制命令不会因为切换重复执行 | 未完成命令收口为 `Unknown` 不自动重发；完整性核对只读列出未知命令；`TakeoverIntegrityTests` 断言核对前后命令状态不变 |
| 接管后明确列出可能丢失的数据窗口 | 接管记录 `gapFromTs`/`gapToTs` + 报告 `gap` + `history:gap` 差异项；`TakeoverIntegrityTests` 验证窗口与游标缺口被列出 |
| 原主机恢复后能够重新同步 | 原主机重启回到备机并继续复制配置/历史/运行库，双机模拟验收覆盖 |
| 见证不可用时不会出现两个可写主机 | 读不到租约时不自动接管，双方均拒绝写入（503）且均为 `Standby`，双机模拟验收覆盖 |
| 所有接管事件具备可查询的完整报告 | `StateDir/takeover-integrity.json` 持久化、`GET /api/ha/takeover-integrity` 列出（历史接管以 `not_recorded` 占位）、工作台可查 |

### 双机模拟验收

`HaTakeoverSimulationTests` 与 `HaClusterTests` 用两个独立进程 + 共享仲裁目录覆盖：

| 场景 | 断言 |
|---|---|
| 主机进程退出 | 备机在租约过期后自动接管，接管记录 `reasonKind=lease_expired`，含最后同步位置、恢复耗时与可能缺失窗口 |
| 两节点间网络分区 | 主机凭有效租约继续作为唯一写入方，备机只读并拒绝写；分区恢复后配置/历史追平，无新增接管记录、无双主 |
| 见证不可用 | 主机无法续租后自我隔离；备机读不到租约时绝不接管（此时无写入方，两边写请求均 503）；见证恢复后按租约过期自动接管 |
| 原主机重新上线 | 作为备机回到集群并继续复制，不抢主，无双主 |
| 新主机首次写入 | 首次业务表写入后接管记录补上 `firstWriteTs`，`gapToTs` 闭合到该时间 |
| 部署预检 | `/api/ha/preflight` 返回各检查项与 `ready` |
| 不续跑未知操作 | 未知命令核对只追加 `OperationLog`，命令状态保持 `Unknown` |
| 接管后完整性核对 | 自动生成报告：`status=completed`、7 个模块齐全、`gap.from > 0`，`history:gap` 可人工核实且结果持久化到 `reviews[]` |

## P1-18 故障演练与报告归档

在上述模拟验收基础上，P1-18 固化了 **15 个必测故障场景**与 **8 项验收标准**，并通过 `HaFaultDrillArchive` 归档可追溯的演练报告。完整验收记录见 [p1-18-ha-fault-drill-acceptance-2026-12-26.md](quality/p1-18-ha-fault-drill-acceptance-2026-12-26.md)。

- **场景矩阵**：主节点突然断电、主节点进程被杀、主节点网络隔离、备节点网络隔离、两节点同时失联、见证节点不可用、时钟偏移、租约超时、数据库连接断开、网关连接断开、网络恢复后重新加入、双主风险、接管期间控制请求、接管期间报警事件、接管期间历史写入。真实双进程演练见 `HaTakeoverSimulationTests`；时钟边界与接管时数据库断开由 `HaCoordinatorFaultDrillTests` 确定性注入。
- **验收标准**：任意时刻只有一个写入方；接管过程有明确状态；接管失败不抖动；网络恢复后旧主不能直接写入；接管期间控制不重复执行；报警不重复产生；结果可通过日志与接口确认；演练报告可归档校验。
- **初始选主与重试修正**：初始选主等待从协调循环真正开始计时，避免慢启动的首选节点被非首选节点抢占；已取得租约但升主失败时，在租约有效期内沿用同一任期重试，不在失败期间递增任期，数据库恢复后只完成一次升主。
- **归档格式**：`<StateDir>/fault-drills/ha-fault-drill-<时间>-<Id>/` 下写入 `ha-fault-drill.json`、`ha-fault-drill.md`、`checksums.sha256`；临时目录自检后原子改名，保留最近 100 份，校验路径越界与摘要篡改。
- **归档接口**（均要求 `global-system` 权限，写入接口标记配置写分类并写 `OperationLog` 审计）：
  - `GET /api/ha/fault-drills`：列出历史归档条目（含 `ok`、场景数、耗时、`coversFullMatrix`、JSON/Markdown SHA-256）。
  - `GET /api/ha/fault-drills/{id}`：读取指定演练报告。
  - `POST /api/ha/fault-drills/archive`：校验并归档一份完整报告；报告无效或重复场景/验收项返回 400。
- **外部留存**：归档位于节点私有状态目录，不随配置/运行库复制；需长期留存或灾备时，通过接口拉取或随完整备份/运维归档流程转存。

## 完整备份中的报表归档

完整备份会按保留期打包尚未清理的 `ReportsRoot`（默认 `data/reports`）。库内改存相对路径，还原时按新的归档根重写，并校验 SHA-256；文件缺失或哈希不符会明确失败，不会把记录标成已清理，也不重签旧文件。签名证书仍在 `keys/`。不提供在线一键恢复 HTTP 接口。

工厂日历等厂级运营组态随配置库复制；站点文件中的部署项（JWT、`Ha:SharedKey`、监听地址）不进配置复制。详见 [configuration-planes.md](configuration-planes.md)。
