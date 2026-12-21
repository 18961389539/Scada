# 主备高可用

本文说明双机部署时密钥、报警、在途控制和历史数据如何对齐。产品默认（Timescale、AD/OIDC、强制 HTTPS、采集冗余等）不在此变更。

## 密钥环与 PKI

设备口令和通知凭据使用 ASP.NET Data Protection，密钥环在配置库同目录的 `keys/`（含报表签名证书 `keys/report-signing.pfx`）。OPC UA 证书在 `opc-pki`。

- **单机（未启用 `Ha`）**：Windows 仍可用本机 DPAPI 保护密钥环。
- **启用 HA 之后**：两台节点必须能打开同一套密钥环。Windows 双机不再使用本机 DPAPI，否则接管后解密设备口令和通知凭据会失败。改为使用 `keys/ha-dataprotection.pfx`（口令来自 `Ha:SharedKey`）保护新密钥，或把密钥目录放在两台都能访问且受 ACL 限制的位置。若目录里仍有本机 DPAPI 加密的旧密钥，启动时会尝试解包为可在两机读取的主密钥 XML，而不是在线改密产品。
- **日常复制**仍然只快照 `config.db`。密钥环和 OPC PKI 通过已认证的对等通道同步：`GET /api/ha/peer/secrets`，请求头 `X-Scada-Ha-Key`（`Ha:SharedKey`）。该通道只做认证，**不加密 HTTP**；共享密钥一旦泄露，攻击者可以拉取密钥环。生产环境应为对等连接启用 HTTPS，并限制 `keys/` 与 `opc-pki` 的落盘权限。不要在未认证通道上传密钥。不引入外部 KMS。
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

`GET /api/ha/preflight` 给出生产部署预检（生产环境启动时也评估一次并写日志，只提醒不阻断）：`peer_transport_protection`（`Ha:PeerUrl` 为非回环 HTTP 判阻断）、`shared_key`、`keyring_certificate`（能否用 `Ha:SharedKey` 打开 `keys/ha-dataprotection.pfx`）、`keyring_sentinel`（哨兵是否可解密）、`witness_directory`（开启自动切换但未配置或不可写判阻断）、`state_dir`。所有 `blocking` 项通过才 `ready=true`。

每次升主都会在节点私有目录 `StateDir/takeover-log.json` 追加一条接管记录（保留最近 50 条，重启后仍在）：接管原因分类 `reasonKind`（`initial_election`、`restart_recovery`、`handover_timeout`、`primary_shutdown`、`lease_expired`、`manual_switchover`、`manual_promote`、`forced_promote`、`switchover_recovered`）、`reason` 文本、`actor`、最后同步位置（配置/历史/运行库同步时间、落后行数、配置 SHA、各游标 `syncCursors`、接管时运行库变更水位 `runtimeWatermarkAtTakeover`），以及恢复耗时（`recoveryFromTs`/`recoveryMs`，从最近一次看到对端为主机或本机上次降级算起）。可能缺失时间窗口为 `gapFromTs`（接管前最后一次成功同步，历史/运行库取较早者）到 `gapToTs`；新主机升主后首次向运行库写入**业务数据表**（跳过 `OperationLog` 审计写入）时补记 `firstWriteTs`/`firstWriteTable`/`firstWriteWatermark` 并把 `gapToTs` 闭合到该时间，同时写入一条 `first-write` 主备事件。

结果未知的本机控制命令只能由授权人员逐条核对：`POST /api/ha/takeover-review/commands/{id}/verify`，请求体 `{ "result": "not_executed" | "executed" | "unresolved", "note": "..." }`。除全局系统权限外，还需要该命令所属测点区域的控制权限（测点已不存在时要求全局控制权限）。核对只在运行库 `OperationLog` 追加一条记录（`Action=接管核对：确认未知控制命令`），命令状态保持 `Unknown`，不重发、不改变命令号、不续跑；`executed`/`not_executed` 将该命令从未决列表排除并计入 `verifiedCommands`，`unresolved` 只追加核对经过、命令继续留在未决列表；已确认的命令再次提交返回 409。该操作没有批量接口。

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

## 完整备份中的报表归档

完整备份会按保留期打包尚未清理的 `ReportsRoot`（默认 `data/reports`）。库内改存相对路径，还原时按新的归档根重写，并校验 SHA-256；文件缺失或哈希不符会明确失败，不会把记录标成已清理，也不重签旧文件。签名证书仍在 `keys/`。不提供在线一键恢复 HTTP 接口。

工厂日历等厂级运营组态随配置库复制；站点文件中的部署项（JWT、`Ha:SharedKey`、监听地址）不进配置复制。详见 [configuration-planes.md](configuration-planes.md)。
