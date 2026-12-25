# 安全生产配置与密钥来源

本文对应 P0-06/P0-2。目标是在不改变业务配置和数据库格式的前提下，让生产环境的认证、外部接口和部署密钥默认安全、可诊断、可迁移，并在启动阶段 fail-fast。

## 1. 配置等级与生产启动安全门

通过 `ASPNETCORE_ENVIRONMENT` 映射四档配置等级（未知环境按 Production 处理）：

| 等级 | 用途 | 启动策略 |
|---|---|---|
| Development | 本地开发 | 可使用默认值、临时 JWT 密钥与本地 HTTP |
| Test | 自动化测试 | 可使用临时数据库、临时证书与临时 JWT 密钥 |
| Staging | 现场预验收 | 启用全部安全门禁，缺少关键配置拒绝启动 |
| Production | 生产 | 缺少关键安全配置直接在启动阶段失败 |

`Staging` / `Production` 启动时由 `ProductionConfigurationValidator` 统一评估安全配置；所有错误汇总后一次写入 `startup.log`、控制台并抛出，错误信息只含配置键和修复建议，不回显值，不会等到首个登录或请求才暴露。生产环境首次运行不再自动生成明文 HTTP 站点配置，部署时必须从 [appsettings.Production.example.json](../src/Scada.Server/appsettings.Production.example.json) 复制并补齐现场安全配置。

| 检查项 | 生产默认行为 | 修复方式 |
|---|---|---|
| `Jwt:Key` | 缺失、不足 32 字节或使用临时密钥拒绝启动 | 经环境变量或受限权限密钥文件提供随机密钥 |
| JWT 来源 | 只接受外部 Provider、环境变量、受限权限密钥文件或权限合格的站点文件 | 迁移后关闭 `Security:AllowLegacyConfigSecrets` |
| HTTPS / `AllowInsecureHttp` | 未配置 HTTPS 或可信反向代理拒绝启动；生产/预验收禁止 `Security:AllowInsecureHttp=true` | 配置 Kestrel HTTPS，或启用反向代理并设置 `Security:ReverseProxyTerminatesTls=true` |
| Secure Cookie | 未显式配置时默认 `true` | 明文 HTTP 演练才显式设 `Jwt:RequireSecureCookies=false` |
| MCP 来源 | 开启 MCP 但 `AllowedCidrs` 为空或为 `*` 时失败 | 配置明确回环/受控网段，或关闭 `Mcp:Enabled` |
| 外部 REST 认证 | 开启 REST 但 `AllowApiKey` 与 `AllowJwt` 均关闭时失败 | 至少启用一种认证方式，或关闭 `External:Rest:Enabled` |
| 反向代理 | 启用反向代理但无可信代理，或声明终结 TLS 却未启用代理时失败 | 配置 `Scada:ReverseProxy:KnownProxies` |
| 数据库连接 | 使用示例/占位连接串或 `:memory:` 时失败 | 配置现场真实持久化路径/连接串 |
| 备份/日志目录 | 目录不可写或路径实际为文件时失败 | 授予服务账号写权限 |
| 证书路径 | Kestrel/对外 TCP/OPC UA/报表/网关 CA 或吊销列表路径不存在时失败 | 放置证书或修正路径 |
| 网关 mTLS | 要求 `Gateway:MtlsMode=Strict`、客户端 CA 与 `MtlsTrustPath` 完整，禁止回环 HTTP；可信代理头需配置反向代理 | 按生产模板配置网关 mTLS |
| 主备密钥 | 启用 HA 时要求至少 32 字符并检查来源 | 通过 Secret Provider 提供，不使用明文普通配置 |

### 显式兼容开关

- `Security:AllowInsecureHttp=true`：仅在 Development/Test 等级可用；Staging/Production 会直接启动失败。
- `Security:AllowLegacyConfigSecrets=true`：允许 `Jwt:Key` / `Ha:SharedKey` 继续来自普通配置或命令行。用于旧部署迁移，生产长期配置应关闭。

仅 Test 环境便携首启会自动生成临时 `data/appsettings.Site.json`；Staging/Production 不自动生成明文风险配置，缺少配置直接 fail-fast。

## 2. Secret Provider 与来源优先级

统一接口为 `Scada.Server.Security.ISecretProvider`，启动时按以下顺序解析：

1. 外部 `ISecretProvider`（可选扩展）
2. 环境变量：`SCADA_SECRET_<大写逻辑名>`，并兼容既有双下划线形式（如 `Jwt__Key`、`Ha__SharedKey`）
3. 受限权限密钥目录（默认 `data/secrets/`）
4. 站点文件 `appsettings.Site.json`（仅当 Unix 权限不含 other 权限、group 无写/执行权限时视为受保护）
5. 旧 `IConfiguration` / 命令行（生产默认不视为可信来源）

逻辑名与文件名的映射：

| 逻辑名 | 推荐环境变量 | 密钥文件名 |
|---|---|---|
| `Jwt:Key` | `SCADA_SECRET_JWT_KEY` | `secrets/jwt-key` |
| `Ha:SharedKey` | `SCADA_SECRET_HA_SHARED_KEY` | `secrets/ha-shared-key` |
| `Ha:SharedKeyPrevious`（仅轮换过渡期） | `SCADA_SECRET_HA_SHARED_KEY_PREVIOUS` | `secrets/ha-shared-key-previous` |
| `Scada:BackupPassword` | `SCADA_SECRET_SCADA_BACKUP_PASSWORD` | `secrets/scada-backup-password` |
| `Scada:BackupPasswordPrevious` | `SCADA_SECRET_SCADA_BACKUP_PASSWORD_PREVIOUS` | `secrets/scada-backup-password-previous` |
| `Scada:MetricsToken` | `SCADA_SECRET_SCADA_METRICS_TOKEN` | `secrets/scada-metrics-token` |
| `External:Tcp:TlsCertPassword` | `SCADA_SECRET_EXTERNAL_TCP_TLS_CERT_PASSWORD` | `secrets/external-tcp-tls-cert-password` |
| `External:OpcUa:ServerCertPassword` | `SCADA_SECRET_EXTERNAL_OPCUA_SERVER_CERT_PASSWORD` | `secrets/external-opcua-server-cert-password` |
| `Kestrel:Certificates:Default:Password` | `SCADA_SECRET_KESTREL_CERTIFICATES_DEFAULT_PASSWORD` | `secrets/kestrel-certificates-default-password` |
| `History:PostgresConnectionString`（仅可选后端） | `SCADA_SECRET_HISTORY_POSTGRES_CONNECTION_STRING` | `secrets/history-postgres-connection-string` |

也支持 Windows 证书存储：在 `Security:WindowsCertificateThumbprints` 中把 `jwt-key`、`ha-shared-key` 等文件名映射到 `LocalMachine`（或 `CurrentUser`）个人证书存储里带私钥的证书 SHA-256 指纹，启动时导出确定性的 PKCS#8 Base64 材料作为密钥。证书必须由服务账号可读，缺失或指纹错误按来源错误处理。

解析后的值只在启动装配时回填内存配置，不写回 `appsettings.json`、不进入日志、诊断包或普通 API。Unix 上密钥文件建议 `chmod 600`（站点文件沿用安装器的 `640` 也可），目录至少确保同组和其他用户不可写；权限过宽时该来源直接报错，不会静默回退到旧配置。

新部署参考 [appsettings.Production.example.json](../src/Scada.Server/appsettings.Production.example.json)：示例中所有密钥为空，必须由环境变量或密钥文件注入。

## 3. 对外服务独立边界

| 服务 | 独立开关 | 默认访问策略 |
|---|---|---|
| 对外 REST `/api/v1` | `External:Rest:Enabled` | API Key scope；`AllowJwt` 控制是否允许登录 JWT。关闭后路由不注册，返回 404 |
| MCP `/api/mcp` | `Mcp:Enabled` | 来源仅回环；写工具按四项独立授权 |
| AI `/api/ai` | `Scada:Ai:Enabled` | 只读、API Key/JWT + scope/区域/限流 |
| OPC UA | `External:OpcUa:Enabled` | 默认关闭，匿名默认关闭，写入默认关闭 |
| 对外 TCP | `External:Tcp:Enabled` + `ListenAddress` / `Port` | 默认关闭；空 IP 白名单拒绝全部，API Key scope 决定权限 |

API Key 仍只在创建时返回一次明文，数据库只保存前缀与 SHA-256 哈希；设备口令与通知凭据仍用 ASP.NET Data Protection 独立 purpose 加密，不因本任务改变存储格式。

## 4. 脱敏诊断与扫描

- 启动日志汇总“安全配置诊断：通过/告警数”，只列密钥名和来源，不列值。
- `GET /api/security/diagnostics` 需要 `global-system` 权限，返回检查项、密钥来源/受保护状态和对外服务暴露面。
- 诊断包 `DiagnosticService.Redact` 增补 `Jwt:Key`、`SharedKey`、`SCADA_SECRET_*` 键值脱敏。
- `node tools/security/scan-secrets.mjs` 默认扫描 Git 跟踪文件；也可传入日志目录或解压后的诊断包目录。CI 必须执行该脚本与自测。

## 5. 旧部署迁移

1. 升级前备份站点文件与 `data/`。
2. 将 `Jwt:Key`、`Ha:SharedKey`、备份口令、证书口令迁移到环境变量或 `data/secrets/`，设置文件权限。
3. 从站点配置移除 `Security:AllowInsecureHttp` 并配置 HTTPS；Development/Test 如临时使用明文 HTTP，仅在对应等级保留显式开关。
4. 确认启动日志与 `/api/security/diagnostics` 无错误；如临时启用 `Security:AllowLegacyConfigSecrets`，迁移完成后改回 `false`。
5. 轮换曾出现在仓库、日志或普通配置中的 JWT/HA 密钥；删除文件不能替代轮换。
