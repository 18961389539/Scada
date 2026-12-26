# C# 脚本操作系统隔离与审计

`Scada.ScriptWorker` 在编译期策略之外增加了操作系统级隔离。默认策略为：禁止网络、禁止任意文件读写、禁止子进程、默认拒绝全部 API，仅放行 `ScriptContext` 提供的输入/输出、授权写点、串口配置档和纯内存计算。

## 分层边界

1. **编译期策略（`ScriptPolicy`）**：语义分析拒绝 `System.Net`、`System.Diagnostics`、`System.Reflection`、`System.Linq.Expressions`、`Microsoft.CSharp`（`dynamic`）、`System.Runtime.Loader`、`System.Runtime.InteropServices`、`DllImport`/`LibraryImport`/`extern`、`System.Type`/`AppDomain`/`Activator`、`File`/`StreamReader`/`StreamWriter`/`ZipFile`/`Path.GetTempFileName` 等文件和进程 API，以及 `unsafe`/指针。脚本引用集只保留运行时框架程序集与 `Scada.Core`，不向脚本暴露 Roslyn。
2. **Worker 执行看门狗（`ScriptRunner`）**：独立线程监控墙钟时间、CPU 时间与托管堆内存；协作取消后 150 ms 仍未退出时结束 Worker 进程，并将 `timeout`/`cpu_limit`/`memory_limit` 写入终止信号供宿主审计。`OutOfMemoryException` 直接归类为内存超限。
3. **Windows 隔离**：`Install-ScadaScriptIsolation.ps1` 创建独立本地低权限账户，目录 ACL 只授予 `ScriptSandbox\work|cache|log` 和额外显式目录；`CSharpScriptHost` 以该账户启动 apphost，并通过具有 ACL 的双向命名管道通信（不依赖跨账户句柄继承）。Job Object 设置 `KILL_ON_JOB_CLOSE`、进程/作业内存上限、生命周期 CPU 上限、`ActiveProcessLimit=1+MaxChildProcesses`、UI 限制与不可逃逸标志；默认 0 子进程。Windows 防火墙按 `ScriptWorker\Scada.ScriptWorker.exe` 路径阻断入站/出站网络（需要显式 `-AllowNetwork` 才不阻止，但仍受编译期网络策略约束）。
4. **Linux 隔离**：`install.sh` 创建 `scada-script` 系统账户，安装 `scada-script.slice`、`scada-script-worker.socket` 与 `scada-script-worker@.service`。Server 只连接 `/run/scada-script/worker.sock`，systemd `Accept=yes` 为每个连接启动独立沙箱 cgroup 的 Worker；单元启用 `User/Group`、`ProtectSystem=strict`、`ProtectHome`、`PrivateTmp`、`PrivateNetwork`、`IPAddressDeny=any`、`RestrictAddressFamilies=AF_UNIX`、`DevicePolicy=closed`（仅显式 `SCADA_SCRIPT_SERIAL_DEVICES` 注入 `DeviceAllow`）、`ReadWritePaths` 仅 work/cache/log、`InaccessiblePaths` 屏蔽 Server 数据与配置目录，并以 `MemoryMax`、`MemorySwapMax=0`、`CPUQuota`、`TasksMax` 限制资源。
5. **启动自检（`WorkerIsolation`）**：强制模式下 Worker 确认当前账户不是管理员、Windows 已加入 Job Object，或 Linux 位于 `scada-script` cgroup 且 `NoNewPrivs=1`；工作目录必须在 `AllowedDirectories` 中，否则拒绝启动。
6. **签名与审批**：发布脚本时为规范清单计算脚本/库 SHA-256 并做 RSA-SHA256 签名，记录审批人、审批时间与 `ApprovalStatus`。`CalcJobEngine` 在每次执行前复核发布记录存在、审批状态为 `Approved`、当前已发布源码/库/白名单与发布记录一致、签名由受信任公钥验证通过；Worker 在 `RequireSignedExecution` 时再次复核签名、审批状态、脚本哈希和输入/写点白名单。修改数据库中的已发布源码、审批状态或签名都会在执行前以 `PolicyRejected` 拒绝。
7. **审计**：`CalcJobExecutions` 记录脚本哈希、策略版本、执行器版本、输入摘要、输出摘要、终止原因、审批状态与签名校验结果；摘要为规范化 JSON 的 SHA-256（含字节数），不保存输入/输出原文。

## 配置要点

`Scada:CSharpScripts` 关键项：

| 配置 | 默认 | 说明 |
|---|---|---|
| `MaxChildProcesses` | `0` | 允许派生的子进程数；Windows Job Object 与 Linux cgroup 同时限制 |
| `AllowNetwork` | `false` | 仅在显式部署时允许；编译期仍拒绝网络 API |
| `AllowedDirectories` | `[]` | 允许访问的绝对目录；始终自动包含 `WorkingDirectoryRoot` |
| `MemoryLimitMb` | `512` | `DOTNET_GCHeapHardLimit`、看门狗与 OS 内存上限依据 |
| `CpuTimeMs` | `1500` | 单次脚本 CPU 上限 |
| `MaxOutputBytes` | `65536` | 输出/写点/日志/轨迹/串口遥测 JSON 字节上限 |
| `WorkerLifetimeCpuMs` | `600000` | Job Object 的 Worker 生命周期 CPU 硬上限 |
| `RequireRestrictedIdentity` | `false`（安装脚本设为 `true`） | Windows 启用独立账户 + Job Object 自检；Linux 配合 `RequireSystemdSandbox` |
| `RequireScriptSignature` | `false`（安装脚本设为 `true`） | 执行前强制审批状态与签名校验 |
| `ScriptSigningPrivateKeyPath` | 空（安装脚本生成） | PEM PKCS#8 RSA（≥2048 位）私钥，仅服务账户/管理员可读 |
| `ScriptTrustedPublicKeys` | `[]` | 用于轮换验签的受信任 RSA 公钥 PEM 列表 |
| `RequireSystemdSandbox` / `SystemdSocketDirectory` | `false` / `/run/scada-script` | Linux 通过 systemd socket 启动独立沙箱 Worker |

## 部署

- Windows：`Install-ScadaService.ps1` / `Upgrade-ScadaService.ps1` 自动调用 `Install-ScadaScriptIsolation.ps1`（可用 `-SkipScriptIsolation` 跳过）。它创建 `ScadaScript` 账户、`%ProgramData%\Scada\ScriptSandbox`、RSA 签名密钥、`appsettings.Site.json` 隔离配置以及按程序路径的防火墙阻断规则。
- Linux：`install.sh` / `upgrade.sh` 自动创建 `scada-script` 账户、目录和 systemd 单元；串口设备通过 `SCADA_SCRIPT_SERIAL_DEVICES="/dev/ttyUSB0 ..."` 在安装/升级时注入 `DeviceAllow`。

## 验收

- 同步死循环：墙钟/CPU 看门狗在宽限期内 `Environment.Exit`，宿主返回 `Timeout` 或 `CpuLimit`，下一脚本自动拉起新 Worker。
- 内存炸弹：托管堆硬限 + 看门狗 + OS 内存上限自动终止，返回 `MemoryLimit`。
- 越权文件/网络：编译期策略直接拒绝并标记 `PolicyRejected`；反射、`dynamic`、表达式树、`AppDomain`/`Activator`、动态加载、`DllImport`/`LibraryImport`/`extern` 均无法绕过；OS 侧账户 ACL、只读根文件系统、cgroup 设备/网络限制提供第二道边界。
- 进程影响：Worker 独立进程、进程树 Job Object / 独立 cgroup slice，超时或崩溃只回收 Worker；Server 与 Collector 持续运行。
- 审计：`GET /api/calc-jobs/{id}/executions` 返回脚本哈希、策略版本、输入摘要、输出摘要与终止原因；签名/审批不符时执行记录为 `PolicyRejected`。
