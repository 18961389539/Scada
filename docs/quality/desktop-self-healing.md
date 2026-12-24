# 桌面客户端自修复

## 1. WebView2 检查与修复指引

`WebViewRuntimeCheck.Classify` 将环境分为：

- `Healthy`：版本可解析且不低于最低支持基线 `109.0.1518.78`；
- `Missing`：可确认未安装（如 `0x80070002`/找不到文件）；
- `Broken`：已安装但加载失败、版本格式无效或受控初始化失败；
- `UnsupportedVersion`：已安装但低于最低支持基线。

`RepairActions` 输出可执行动作：每用户安装、修复 Runtime、重装、备份后重置用户数据目录、导出诊断。启动失败诊断页展示对应建议与离线修复包/官方下载地址；不再把版本过低误报成未安装。

## 2. 本地服务端监督

桌面配置新增 `localServer`：

```json
{
  "localServer": {
    "enabled": true,
    "managed": true,
    "executablePath": "C:\\Scada\\server\\Scada.Server.exe",
    "arguments": "--urls http://127.0.0.1:5080",
    "workingDirectory": "C:\\Scada\\server",
    "port": 5080,
    "healthUrl": "http://127.0.0.1:5080/health/live",
    "startupGraceMs": 15000
  }
}
```

- 默认关闭；远程服务站只监测提示，不自动启动/结束服务端。
- `managed=true` 时客户端只启动并监督自己拉起的 `Scada.Server.exe`；异常退出按 2/5/15/30/60 秒退避重启，稳定运行 10 分钟清零，连续 5 次暂停并提示人工处理。
- 启动宽限期后才判健康；连续 3 次探针失败结束自有进程并进入退避。
- 端口占用通过 `netstat -ano` 查 PID、进程名与可执行路径：
  - 自有 PID：正常监督；
  - 路径等于配置服务端但非本客户端启动：外部托管，只监测，不结束；
  - 外部/无法识别进程：进入 `port-conflict`，记录 PID/身份并提示，**绝不自动 Kill**。
- 运行状态文件新增 `managedServerState/pid/port/error/portOwnerPid/portOwner`，随故障诊断包导出。

## 3. 配置版本备份与恢复

- 每次覆盖保存旧配置前，`SettingsStore` 自动把旧文件复制到 `config-backups/settings-<UTC时间>-<序号>.json`，保留最近 10 份，并写 `.meta.json` 记录时间与原因。
- 原 `.bak` 保留作最近一次兜底。
- 恢复前重新反序列化并执行 `SettingsValidator`；无效备份拒绝。恢复前再生成 `before-restore` 快照，写入采用临时文件 + 原子替换。
- DPAPI 密文不跨用户/机器迁移，恢复后如无法解密须在设置中重新输入密码。
- 命令行：

```powershell
Scada.Desktop.exe --list-config-backups
Scada.Desktop.exe --restore-config-snapshot C:\Users\...\config-backups\settings-20261224-010203456-000.json
Scada.Desktop.exe --restore-latest-config
```

## 4. 离线升级包校验与失败回滚

- 原 SHA-256 清单校验继续执行，拒绝缺文件、清单外文件、链接、路径越界和摘要不一致。
- 可选发布者签名：
  - 发布端 `Sign-ReleaseManifest.ps1 -PackagePath <目录> -PrivateKeyPath <RSA私钥PEM>` 生成 `release-manifest.sig`（RSA-SHA256 PKCS#1 v1.5，签名字节为 `release-manifest.json` 原文件字节）；
  - `Build-DesktopPackage.ps1 -SigningKeyPath <PEM>` 可在构建后自动签名；
  - 安装/升级/回滚传 `-RequireSignature -PublicKeyPath <公钥PEM>` 时强制验证，签名缺失/异常/不匹配均拒绝，旧 `current` 不变；
  - `release-manifest.sig` 不列入 `manifest.files`，客户端只分发公钥。
- 升级先校验新包，再停止旧客户端；安装到独立版本目录并切换 `current`。
- 自动启动后 `Test-DesktopReleaseRunning` 按新版本目录/current 可执行文件路径核对进程驻留，而不只是“存在同名进程”；超时未驻留则切回旧 `current` 并重新启动。
- 安装/复制阶段异常仍立即切回上一版本。

## 5. 启动诊断页与一键导出

新增 `StartupDiagnosticsForm`：WebView2 不可用、配置无效、启动异常等致命失败时显示纯文本诊断页，包含诊断摘要、失败代码、处理建议和可执行步骤。按钮：

- 导出故障诊断包（沿用 `DesktopFaultPackage`，最近 5 个日志每文件截尾 512KB，不含密码/令牌/私钥/WebView2 用户目录）；
- 复制诊断信息；
- 打开日志目录；
- 关闭。

## 6. 验收测试

- `tests/Scada.Desktop.Tests/SelfHealingTests.cs`：WebView2 四态/动作、配置版本备份与恢复、端口归属解析与外部进程判定、退避暂停策略、本地服务配置校验。
- 原有 `DesktopDiagnosticsTests`、`WebViewRecoveryPolicyTests`、`RestartPolicyTests`、`DesktopFaultPackageTests` 等回归通过。
- `tools/deployment/desktop/Test-DesktopDeployment.ps1` 扩展：RSA 签名合法可验证、签名不匹配升级被拒绝且 current 不变；原有安装/升级/回滚/卸载与清单篡改测试保持。
