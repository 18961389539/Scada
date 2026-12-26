# 评审项 12 真实双机主备演练操作手册

本手册用于在**两台真实主机**上执行评审项 12 的七个主备验收场景：

1. 主节点进程退出
2. 主节点网络隔离
3. 见证目录不可用
4. 原主节点重新上线
5. 未决控制命令复核
6. 历史积压恢复
7. 双节点同时尝试写控制命令

核心判定不变：**任何时刻最多只有一个控制执行者**。角色采样一旦同时看到两个 `Primary`，演练直接失败。

> 单机双进程测试（`HaTakeoverSimulationTests`）用两个真实 `Scada.Server.exe` 进程、共享本机文件见证和 TCP 代理模拟故障，是开发/CI 回归证据，**不能替代**本手册在两台真实主机上的执行结果。

## 1. 编排工具

| 文件 | 用途 |
| --- | --- |
| `tools/drills/ha-real-drill.mjs` | 真实双机演练编排器、报告生成器与离线证据校验器 |
| `tools/drills/seed-ha-pending-command.py` | 仅在演练窗口内向当前主机 `runtime.db` 注入一条 `Running` 本机控制命令，用于验证接管后收口为 `Unknown` 且人工核对不重发 |
| `tools/drills/test-ha-real-drill.mjs` | 用两台假节点验证编排器通过/失败/篡改/双主检测逻辑的自测（不连接真实站点） |
| `docs/quality/ha-real-drill.config.example.json` | 现场配置模板（默认使用人工执行动作） |

工具不会自行猜测主机、修改配置或拼接 shell 命令。每个真实故障动作必须由执行人在配置中显式给出：

- `{ "executable": "ssh", "args": ["scada@10.0.0.11", "sudo systemctl stop scada"] }`：通过受控可执行文件直接执行，报告中标记 `mode=exec`；
- `{ "manual": true, "instruction": "..." }`：工具打印操作说明并等待执行人完成后按 Enter，报告中标记 `mode=manual-attested`，同时写入执行人/见证人。

## 2. 演练前置条件

### 2.1 拓扑与依赖

- 两台独立主机（物理机或独立虚拟机）分别运行相同构建版本的 `Scada.Server`，不要在同一主机上共用端口或数据目录。
- `Ha:Enabled=true`、`Ha:AutoFailover=true`，两台节点 `NodeId` 不同，`Ha:SelfUrl` / `Ha:PeerUrl` 指向互相可达的地址。
- 两台节点使用相同的 `Jwt:Key`、相同的 `Ha:SharedKey`，并配置正确的密钥环；生产按 `docs/high-availability.md` 使用 HTTPS，不跳过证书校验。
- `Ha:WitnessPath` 必须位于两台应用节点之外的第三故障域共享存储（SMB/NFS/受控共享目录），且已验证独占锁与原子替换语义。不要把见证目录放到任意一台应用主机的本地盘。
- 两台主机 NTP 对时；时钟偏差应在 `Ha:ClockSkewMs` 范围内，否则先修时钟再演练。
- `GET /api/ha/preflight` 在两台节点均应为 `ready=true`，至少 `peer_transport_protection`、`shared_key`、`witness_directory` 必须通过。
- 工具运行机（或工程师工作站）能够访问两台节点的 HTTPS 管理接口，且具备 Node.js 22+。若启用 `--archive`，工具还需用管理员令牌访问当前主机归档接口。
- 提前完成配置库、运行库、历史与密钥备份，并书面确认演练窗口、回退方式与业务影响。

### 2.2 演练专用控制测点和历史测点

不要用真实工艺执行机构做并发控制演练。提前准备：

- 一台**仿真设备**（`SimulationEnabled=true`），或经批准的可写测试设备；
- 一个可写数值测点，准备写入安全值（配置项 `control.tagId` / `control.value`）；
- 该测点处于 `Good` 质量，设备启用，不在就地/挂牌/急停状态；
- 如要严格比对历史数据，将该测点设为 `ArchiveMode=Periodic` 或 `OnChange`，并把同一 `tagId` 填入 `historyProbe.tagIds`。

工具在每轮并发控制前调用主机 `POST /api/control/check`，因此即使测点要求操作确认，也走正常的一次性确认闭环。除该测试测点外，工具不向任何真实设备下发控制。

### 2.3 待决命令注入脚本

`seed-ha-pending-command.py` 需要目标主机有 Python 3（标准库 `sqlite3` 即可）。先确认主机 `runtime.db` 路径（通常是 `<DataPath>/runtime.db` 或 `Scada:RuntimeDbPath`）。建议把脚本复制到两台节点的固定路径，例如 `/opt/scada-drill/seed-ha-pending-command.py`。

脚本只写一条 `State='Running'` 的 `LocalControlCommand` 记录，不会写 `ControlCommands`、不会写设备、不会写回执；接管后的新主机启动收口会把它标为 `Unknown`。脚本的 `--user-id` / `--user-name` 必须与演练工具登录的管理员一致，由工具模板变量 `{{reviewUserId}}` / `{{reviewUserName}}` 提供。

## 3. 配置演练动作

从模板开始：

```powershell
Copy-Item docs\quality\ha-real-drill.config.example.json docs\quality\ha-real-drill.config.json
```

至少修改：`operator`、`witnessPerson`、两台节点的 URL、`control.tagId` / `control.value`、`historyProbe.tagIds`、各节点的真实操作说明。默认模板全部使用 `manual: true`，由现场工程师按提示在真实主机操作；也可以替换为 `executable` + `args` 数组，例如 Linux 服务停止：

```json
"kill": {
  "executable": "ssh",
  "args": ["scada@10.0.0.11", "sudo systemctl stop scada"]
},
"start": {
  "executable": "ssh",
  "args": ["scada@10.0.0.11", "sudo systemctl start scada"]
}
```

Windows 服务名默认是 `ScadaServer`：

```json
"kill": {
  "executable": "ssh",
  "args": ["administrator@10.0.0.11", "powershell", "-NoProfile", "-Command", "Stop-Service -Name ScadaServer -Force"]
}
```

自动执行 `kill` 时注意：

- `systemctl stop` / `Stop-Service` 属于计划停机，会主动释放租约，接管原因通常为 `primary_shutdown`；
- 若演练“无正常停机/强杀后等租约过期”，必须避免 systemd `Restart=always` 或 Windows 服务恢复策略在租约到期前把进程自动拉起（或在拉起前先完成接管），接管原因应为 `lease_expired`；
- `start` 只需让服务恢复监听，工具会等待其 `/api/ha/role` 回到 `Standby`。

`isolate` 必须实现“当前主机与对端节点、共享见证均不可达”，同时保留演练工具到当前主机的管理访问。以 Linux `iptables` 为例（IP/端口按现场替换，且必须确认存在回滚规则）：

```bash
# 节点 A 隔离到节点 B 的对等端口与见证主机存储端口（示例：B=10.0.0.12，见证主机=10.0.0.30）
sudo iptables -I OUTPUT -d 10.0.0.12 -p tcp --dport 5080 -j DROP
sudo iptables -I INPUT  -s 10.0.0.12 -p tcp --sport 5080 -j DROP
sudo iptables -I OUTPUT -d 10.0.0.30 -p tcp -m multiport --dports 2049,445 -j DROP
sudo iptables -I INPUT  -s 10.0.0.30 -p tcp -m multiport --sports 2049,445 -j DROP
```

`heal` 必须删除上述**同一组**规则（按规则注释/链整链删除最稳妥），确认节点 A 到节点 B 与见证目录恢复可达。不要用禁用整张网卡的方式，否则工具也会失去到该节点的管理访问，无法观察降级和恢复状态。

`breakWitness` / `restoreWitness` 在第三故障域执行：

- SMB/NFS 共享：优先临时拒绝两台节点服务账号的共享目录访问（保持目录本身与父目录存在）；恢复时恢复原 ACL/导出；
- 本地挂载目录：可临时 `chmod 000 <WitnessPath>`（服务账号不是属主且父目录不可由其重建）；恢复原权限；
- **不要**只让一台节点看不到见证目录，也不要把目录改名到服务账号可重建的位置（`FileHaWitness` 会尝试 `CreateDirectory`，若父目录可写会误建空目录并继续工作）。

### 3.1 `seedPendingCommand` 配置

当前主机可能是 A 或 B，因此**两个节点都必须配置** `seedPendingCommand`。模板中使用人工说明；若希望自动执行，可在两台节点配置中分别指向本节点的 `runtime.db`，例如节点 A：

```json
"seedPendingCommand": {
  "executable": "ssh",
  "args": [
    "scada@10.0.0.11",
    "python3 /opt/scada-drill/seed-ha-pending-command.py --db /var/lib/scada/runtime.db --command-id {{pendingCommandId}} --device-id {{controlDeviceId}} --tag-id {{controlTagId}} --value {{controlValue}} --user-id {{reviewUserId}} --user-name {{reviewUserName}}"
  ]
}
```

工具会把 `{{...}}` 替换为当前演练值；无法替换的占位符会变成空串，因此请在演练前用 `--help` 的字段说明核对。注意 shell 远端命令中的引号/特殊字符由你配置的 SSH 目标环境处理，工具本身不进行二次 shell 拼接。

## 4. 执行演练

在演练工具机设置管理员口令（不要写入配置文件或提交到仓库）：

```powershell
$env:SCADA_HA_DRILL_PASSWORD = Read-Host -AsSecureString | ConvertFrom-SecureString -AsPlainText
node tools/drills/ha-real-drill.mjs run --config docs/quality/ha-real-drill.config.json `
  --out docs/quality/evidence/2026-12-26-ha-real-drill-site
```

如需在演练结束后由当前主机归档报告：

```powershell
node tools/drills/ha-real-drill.mjs run --config docs/quality/ha-real-drill.config.json `
  --out docs/quality/evidence/2026-12-26-ha-real-drill-site --archive
```

离线复核证据目录（可在另一台机器、断网环境执行）：

```powershell
node tools/drills/ha-real-drill.mjs verify docs/quality/evidence/2026-12-26-ha-real-drill-site
```

### 4.1 工具执行顺序与判定

工具先执行只读预检（`real_host_preflight`），确认两节点 `preflight.ready=true`、同一时刻一主一备、见证可用于自动切换、控制许可主开备关、控制测点存在且两节点 NodeId 不同，并要求**所有必需故障动作都已配置**后才开始故障注入。

然后依次执行：

1. **初始并发控制探测**（归属 `dual_primary_risk`）：
   - 在主机调用 `/api/control/check`；
   - 同时向主机和备机发送**不同命令号**的 `/api/commands`；
   - 备机必须返回 HTTP 503 + `X-Scada-Ha-Role: standby`；
   - 主机只接受一个命令，命令完成且 `feedback` 中“控制写入”只出现 1 次；
   - 用相同命令号重放主机，必须 `idempotentReplay=true`，写入反馈仍为 1；
   - 备机提交的命令号在主机与备机 `GET /api/commands/{id}` 都必须 404（不得进入任何账本）。
2. **主节点进程退出**：
   - 对当前主机执行 `kill`，等待其 `/api/ha/role` 不可达且另一节点成为唯一 `Primary`（允许 90 秒，长租约场景请在配置中增大 `leaseTimeoutMs`）；
   - 检查新主机 `/api/ha/status` 存在接管记录，原因可为 `lease_expired` / `primary_shutdown` / `restart_recovery`；
   - 执行 `start`，原主机必须回到 `Standby`；等待其 `/api/ha/status` 的 `historyRowsBehind=0`、`runtimeRowsBehind=0`、`historyBacklog.spoolApproxCount=0`。
3. **主节点网络隔离**：
   - 对当前主机执行 `isolate`；等待其降为 `Standby`、另一节点成为 `Primary`；
   - 对降级节点真实 `POST /api/control/check`，必须返回 503 + `X-Scada-Ha-Role: standby`；
   - 执行 `heal`；原主机保持 `Standby`，新主机控制许可恢复为 `allowed=true`，备机保持只读，备机复制与 spool 清零。
4. **见证目录不可用**：
   - 执行 `breakWitness`，等待两节点**都**为 `Standby`；
   - 同时向两节点 `POST /api/commands`（两个不同命令号），两边都必须 503 + `standby`；
   - 记录这两个命令号，执行 `restoreWitness`，等待按租约产生唯一新主机；
   - 两个被拒绝的命令号在主备 `GET /api/commands/{id}` 都必须 404，证明没有进入任何账本；
   - 等待旧备机复制追平。
5. **原主节点重新上线**：
   - 定位见证故障前任一主机（工具记为 `preWitnessPrimary`），停止并重新启动它；
   - 它必须回到 `Standby`，当前主机不变，`POST /api/control/check` 仍返回 503 `standby`，并复制追平。
6. **未决控制命令复核**：
   - 在**当前主机**执行该节点的 `seedPendingCommand`（模板变量含 `pendingCommandId`、`controlDeviceId`、`controlTagId`、`controlValue`、`reviewUserId`、`reviewUserName`）；
   - 等待该命令在主机和备机 `GET /api/commands/{id}` 都为 `Running`；
   - 执行当前主机 `kill`，等待备机接管并在启动收口后把命令置为 `Unknown`（`manualCheckRequired=true`）；
   - 重启原主机为 `Standby`，等待新主机控制许可恢复；
   - 检查 `/api/health` 的 `takeoverReview.items` 包含该命令；
   - 调用 `POST /api/ha/takeover-review/commands/{id}/verify`（按 `review.result` / `review.note`）：
     - HTTP 200，`pendingUnknownCommands` 按语义变化（`unresolved` 不变；`not_executed`/`executed` 减 1），`verifiedCommands` 仅在确认时加 1；
     - `GET /api/commands/{id}` 仍为 `Unknown`；
     - 确认类结果再次核对必须 409；
     - `/api/health` 中该命令从未决列表移除（`unresolved` 时保留）；
   - 调用主机 `/api/control/check` 获取确认凭据后，用**同一命令号**重放 `/api/commands`：必须返回 `success=false` 且 `outcome=Unknown`，设备不产生第二次写入，命令状态仍为 `Unknown`。
7. **历史积压恢复**：
   - 等待当前主备 `replication.historyRowsBehind=0`、`runtimeRowsBehind=0`、`historyBacklog.spoolApproxCount=0`、`spoolBytes=0`；
   - 如配置 `historyProbe.tagIds`，工具用固定时间窗调用两节点 `GET /api/history?...&resolution=Raw&exact=true`，比较 `series` 和 `gaps` 完全一致；
   - 不配置 `historyProbe.tagIds` 时，报告明确写“仅状态分面核对”，不会冒充数据逐点比对。
8. **收尾并发控制探测与全程双主采样**：
   - 所有故障恢复后再执行一轮主机/备机并发控制提交；
   - 停止角色监控，输出 `dual_primary_zero` 检查：采样期间任何一次出现两节点同时 `Primary` 即失败。

### 4.2 报告与证据

每次运行在 `--out` 目录生成：

```text
ha-fault-drill.json          结构化报告（场景、检查、验收、时间、环境）
ha-fault-drill.md            现场可读报告
ha-real-drill-transcript.log 完整执行记录
ha-real-drill-actions.ndjson 每个故障动作的执行方式（exec / manual-attested）
checksums.sha256             上述四个文件的 SHA-256
```

`ha-fault-drill.json` 与后端 `/api/ha/fault-drills/archive` 的报告结构兼容，可带 `--archive` 提交到当前主机私有 `StateDir/fault-drills/`。本工具只执行评审项 12 的 7 个场景，报告会如实标 `coversFullMatrix=false`（P1-18 的完整 15 场景矩阵仍以 `HaTakeoverSimulationTests` 和 `p1-18-ha-fault-drill-acceptance-2026-12-26.md` 为准）。

`verify` 子命令会校验：

- `checksums.sha256` 路径安全、无重复、每个文件存在且摘要一致，且至少包含 JSON 与 Markdown；
- 报告结构、无重复场景、通过场景无失败检查；
- 7 个必测场景和全部验收项齐全，`dual_primary_zero=true`；
- 只有报告 `ok=true`、校验和与覆盖项都通过时退出码才为 0。

任何人工操作都会在报告摘要与动作记录中标记 `manual-attested`；不会伪装成自动通过。证据包应随演练记录归档并转存到站点归档位置。

## 5. 现场异常处置

- 演练中任何步骤失败，工具停止后续故障注入并生成 `FAIL` 报告；先确认当前角色（两节点 `/api/ha/role`）、租约与见证目录状态，再决定恢复步骤，**不要**用强制升主掩盖问题。
- 若防火墙规则导致工具或节点管理通道中断，优先按 `isolate` 配置中的回滚命令恢复管理访问，确认双主采样无异常后再重跑。
- 若服务管理器在 `kill` 后自动拉起进程，导致原主机在备机接管前恢复，记录为演练失败并调整服务恢复策略/动作后重跑；不要把“快速重启”当成“完整租约过期接管”。
- 若 `seedPendingCommand` 在非当前主机执行或写入了错误 `runtime.db`，该步骤会因命令在主机/备机不可见而失败；清理演练测试记录需按现场数据治理流程进行，不要直接批量删除审计。

## 6. 退出与恢复检查

演练结束后确认：

1. 两节点 `/api/ha/role` 为一主一备，`/api/ha/status` 的 `qualification.qualified=true`、`control.allowed` 主开备关；
2. 主备 `historyRowsBehind=0`、`runtimeRowsBehind=0`，`historyBacklog.spoolApproxCount=0`；
3. 所有临时防火墙规则、服务恢复策略、见证目录权限已恢复；
4. 演练用仿真设备/测点按现场要求保留或停用，未决测试命令已经人工核对且状态仍为 `Unknown`；
5. `verify` 对证据目录返回 PASS，并把 `checksums.sha256` 与报告交见证人签认归档。
