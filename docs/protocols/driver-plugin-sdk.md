# 驱动插件 SDK v1

本文档面向第三方协议驱动开发者。SDK 目标是把「协议读写」与宿主职责（超时、取消、重连、
并发、批量、字节序、质量码和加载安全）分开，形成稳定、可独立测试的插件协议。

## 1. 程序集与加载约束

插件是位于 `Scada:DriverPluginRoot` 的托管 DLL，入口类型必须实现
`Scada.Core.Interfaces.IScadaDriverPlugin` 并具有公开无参构造器。宿主按以下顺序校验：

1. DLL 及插件私有依赖的 SHA-256 必须逐项出现在 `Scada:DriverPluginAllowSha256`；
2. 配置了 `Scada:DriverPluginTrustedPublicKeys` 或 `Scada:DriverPluginRequireSignature=true` 时，
   每个 DLL 旁必须有 `<Dll>.sig` 分离签名；签名算法为 RSA-SHA256 PKCS#1 v1.5，签名对象是 DLL 原始字节，
   `.sig` 为 Base64 文本；
3. 插件声明的 `SdkVersion`、`ProtocolVersion`、`MinimumRuntimeVersion` 必须与当前宿主兼容；
4. `PluginId` 必须唯一，`Version`、`Protocol`、`Capabilities` 必须通过 SDK 校验；
5. 覆盖内置协议必须在 `Scada:DriverPluginOverrideProtocols` 显式声明；
6. 插件声明的平台必须包含当前宿主平台；
7. 任一项失败只记录加载失败原因，不影响其他驱动和主程序启动。

旧的 `IDeviceDriverProvider` 实现继续兼容加载；新插件应优先实现 `IScadaDriverPlugin`。

### 1.1 包目录、版本库与安装预检

生命周期管理器随 `DriverPluginCatalog` 提供，配置 `Scada:DriverPluginRoot` 后支持两种来源：

```text
<DriverPluginRoot>/
├── packages/<pluginId>/<version>/plugin.dll (+ 私有依赖 + .sig)
├── plugin-lifecycle.json                 # 当前版本/上一版本/已安装版本/启停状态
└── *.dll                                 # 旧版扁平目录，继续兼容加载
```

- 安装/升级前必须调用 `PrecheckPackage(packageDirectory[, allowUpgrade])`，预检过程使用独立的 collectible 加载上下文，结束后卸载，不修改活动目录和生命周期状态。
- 预检检查项与稳定错误码：
  - 包文件数/总字节数超过 `DriverPluginMaxPackageFiles`/`DriverPluginMaxPackageBytes` → `driver.package_too_large`；
  - 包内所有第三方 DLL 的 SHA-256 必须命中允许列表 → `driver.sha256_not_allowed`；
  - 配置信任公钥或 `DriverPluginRequireSignature=true` 时，每个 DLL 必须有 `<Dll>.sig` 且 RSA-SHA256 PKCS#1 v1.5 验签通过 → `driver.signature_invalid`；
  - 入口必须唯一、具有公开无参构造器，SDK/协议版本、最低运行时版本、能力矩阵、平台与内置协议覆盖规则全部复用现有校验；
  - 私有依赖必须与插件 DLL 同目录、列入允许列表并通过签名验证，缺失 → `driver.dependency_missing`；
  - 引用宿主持有程序集时检查引用版本不得高于宿主版本 → `driver.dependency_version_conflict`；
  - 同依赖名称在不同已加载插件间要求不同版本 → `driver.dependency_conflict`；协议被其他插件占用 → `driver.protocol_conflict`；已安装同 PluginId 需走 `UpgradePackage` → `driver.version_conflict`。
- 安装会把包文件安全复制到 `packages/<safePluginId>/<safeVersion>/`（拒绝隐藏目录、路径穿越与宿主同名 DLL 覆盖），然后原子写入 `plugin-lifecycle.json` 并热加载；加载失败会回滚生命周期状态并删除新建目录。

### 1.2 热加载、安全卸载与版本回滚

`DriverPluginCatalog` 提供：

| API | 行为 |
| --- | --- |
| `InstallPackage(packageDirectory)` | 预检通过后安装首个版本并激活；同 PluginId 已激活时拒绝，需走升级 |
| `UpgradePackage(packageDirectory)` | 预检通过后复制新版本，记录 `PreviousVersion`，热切换到新版本；加载失败自动恢复旧状态 |
| `RollbackPlugin(pluginId)` | 将 `ActiveVersion` 与 `PreviousVersion` 互换并热加载；失败恢复到回滚前状态 |
| `UnloadPlugin(pluginId)` | 停用并禁止新设备创建插件实例；已有设备实例继续使用旧上下文，最后一个适配器释放后卸载 collectible 上下文 |
| `ActivatePlugin(pluginId, version?)` | 重新启用已安装版本（可用于卸载恢复或手动切换版本） |
| `Reload()` | 重新扫描根目录与活动版本；注册表变化触发 `Changed` 事件，`CollectorEngine` 订阅后请求设备重载 |

安全卸载不会在设备仍持有驱动实例时强行卸载程序集：`PendingUnloadContexts` 反映等待活动实例释放的上下文数，`DriverPluginCatalogSnapshot` 同时返回生命周期条目和 `PendingUnloadContexts`。旧上下文释放后无需重启进程即可完成卸载；升级/回滚期间新建设备使用新版本，旧设备在重载完成后切换到新版本。

### 1.3 运行资源配额与异常自动隔离

宿主为每个插件创建共享运行守卫（同一插件所有设备实例共享）：

| 配置 | 默认 | 说明 |
| --- | ---: | --- |
| `Scada:DriverPluginMaxConcurrentOperations` | 32 | 每插件并发调用上限，同时受能力声明 `MaxConcurrency` 约束，取较小值 |
| `Scada:DriverPluginMaxOperationsPerSecond` | 200 | 每插件每秒调用令牌桶配额；0 表示不限制；超限返回 `driver.quota_exceeded`（可重试） |
| `Scada:DriverPluginFailureThreshold` | 3 | 连续非取消/非超时异常达到阈值后自动隔离 |
| `Scada:DriverPluginQuarantineMs` | 60000 | 隔离冷却时间；冷却结束只放行一个探测请求，成功后解除隔离，失败则重新隔离 |
| `Scada:DriverPluginMaxPackageFiles` | 512 | 安装包文件数上限 |
| `Scada:DriverPluginMaxPackageBytes` | 268435456 | 安装包总字节上限（默认 256 MiB） |

运行诊断快照（`DriverRegistration.Runtime` / `DriverPluginCatalogSnapshot`）包含 `quarantined`、`quarantinedUntilTs`、`consecutiveFailures`、`calls`、`failures`、`timeouts`、`quotaRejections`、`quarantineRejections`、`operationsPerSecondLimit`、`maxConcurrentOperations` 与 `activeLeases`。隔离或配额拒绝不会误报为“设备离线”：读取返回稳定 `driver.plugin_quarantined` / `driver.quota_exceeded`，控制写入按 `NotSent` 处理，不自动重发。

### 1.4 诊断与能力矩阵

`DriverPluginCatalog.Snapshot(builtIns)` 返回每个驱动的：

- `Capabilities`：当前生效的完整能力矩阵（与 `/api/protocols/capabilities` 使用同一份声明）；
- `Dependencies`：宿主共享依赖与包内私有依赖名/版本/SHA-256；
- `Runtime`：配额、隔离与调用计数；
- `Lifecycle`：插件当前版本、上一版本、启停状态、已安装版本与最后错误；
- `Failures`：每个文件/包被拒绝的稳定错误码与原因；
- `PendingUnloadContexts`：等待活动设备实例释放的安全卸载上下文数。

## 2. 插件接口

```csharp
public interface IScadaDriverPlugin
{
    string PluginId { get; }
    string Version { get; }
    string Protocol { get; }             // 必须可解析为 ProtocolType
    DriverCapabilities Capabilities { get; }

    int SdkVersion { get; }              // 默认当前 SDK 版本 1
    int ProtocolVersion { get; }         // 默认当前协议版本 1
    string MinimumRuntimeVersion { get; } // 默认当前运行时最低版本

    Task<DriverConnection> ConnectAsync(
        DriverConnectionOptions options,
        CancellationToken cancellationToken);

    Task<ReadResult> ReadAsync(
        IReadOnlyList<ReadRequest> requests,
        CancellationToken cancellationToken);

    Task<WriteResult> WriteAsync(
        IReadOnlyList<WriteRequest> requests,
        CancellationToken cancellationToken);
}
```

插件实例按设备创建，不跨设备复用；一个实例同一时刻只保留一个活动 `DriverConnection`。
插件必须遵守传入的取消令牌；连接断开或设备重启时调用 `DriverConnection.MarkDisconnected()`，
由宿主采集循环按退避策略重新调用 `ConnectAsync`。

## 3. 必须声明的运行约束

所有约束都在 `DriverCapabilities`（默认值见 `Scada.Core.Models.DriverCapabilities`）和
`DriverSdkContract` 中声明，宿主 `ScadaDriverPluginAdapter` 在每次调用时强制执行：

| 约束 | 字段 | 规则 |
| --- | --- | --- |
| SDK 版本 | `SdkVersion` | 必须等于 `DriverSdkContract.CurrentSdkVersion`（当前 `1`）。 |
| 协议版本 | `ProtocolVersion` | 必须等于 `DriverSdkContract.CurrentProtocolVersion`（当前 `1`）。 |
| 插件版本 | `Version`、`PluginId` | `PluginId` 1～128 位字母/数字/`. _ -`，全局唯一；`Version` 非空且≤64 字符。 |
| 最小运行时 | `MinimumRuntimeVersion` | 必须不高于当前产品版本 `ProductVersion.Current`。 |
| 程序集完整性 | SHA-256 + `.sig` | SHA-256 必须命中允许列表；配置信任公钥时强制验证 RSA-SHA256 分离签名。 |
| 能力声明 | `Capabilities` | `DriverCapabilityCatalog.Validate` 校验能力矩阵非空、平台/读取上限合法。 |
| 连接超时 | `ConnectTimeoutMs` | 1～600000 ms；实际超时取设备 `TimeoutMs` 与能力上限的较小值，适配器以 `CancelAfter` 终止 `ConnectAsync` 并映射 `driver.connect_timeout`。 |
| 读取超时 | `ReadTimeoutMs` | 1～600000 ms；同样受设备 `TimeoutMs` 约束，适配器映射 `driver.read_timeout`。 |
| 写入超时 | `WriteTimeoutMs` | 1～600000 ms；同样受设备 `TimeoutMs` 约束，适配器映射 `driver.write_timeout`，写入结果按未知处理，不自动重发。 |
| 重连策略 | `Reconnect` | 声明 `Enabled/MaxAttempts/InitialDelayMs/MaxDelayMs/BackoffFactor/StableResetMs`；非法组合拒绝加载。 |
| 最大并发 | `MaxConcurrency` | 1～32；适配器用信号量保证同一插件实例并发事务不超过上限。 |
| 最大批量 | `MaxBatchSize`、`MaxBatchPoints` | 1～5000；读取计划按两者较小值自动切批，插件单次收到的请求数不超过上限。 |
| 字节序 | `SupportedByteOrders` + 每请求 `ByteOrder` | 仅支持 `ABCD/BADC/CDAB/DCBA`；设备声明与请求不支持时该点返回 Bad（`driver.byte_order_invalid`）。 |
| 数据类型映射 | `SupportedDataTypes`、`SupportsText` + 每请求 `DataType` | 数值类型使用 `TagDataType`；字符串只在 `SupportsText=true` 且类型为 `String` 时允许，否则 `driver.data_type_unsupported`。 |
| 质量码映射 | `DriverReadValue.Quality` | 必须映射为平台 `TagQuality`（`Good/Uncertain/Bad/CommFailure`）；非法枚举值记为 Bad + `driver.quality_invalid`。 |

字节序和寄存器值的实际编解码可复用
`Scada.Protocols.DriverDataMapper` / `RegisterValueCodec`；质量码统一使用
`Scada.Core.Enums.TagQuality`，不要返回协议私有数字。

## 4. 请求与结果模型

- `DriverConnectionOptions`：包含设备编号/名称、协议、协议版本、Host/Port/串口、协议参数、
  字节序、支持的数据类型/字节序、连接/读取/写入超时、并发、批量、重连策略与宿主日志/凭据上下文。
- `ReadRequest`：`RequestId`、`TagId`、`Address`、`AddressText`（文本寻址协议）、`Area`、`DataType`、
  `ByteOrder`、`Length`、`BitOffset`、`TextLength`、`DbNumber`。
- `ReadResult`：按请求返回 `DriverReadValue`（`TagId`、`Value`、`Quality`、`Text`、`SourceTs`、`Error/ErrorCode`）。
  适配器优先按 `RequestId` 匹配，其次按 `TagId` 匹配；缺失结果记为 Bad。
- `WriteRequest`：同 `ReadRequest` 加 `Value`/`Text`；`WriteResult` 返回逐项 `DriverWriteValue`
  （`Success`、`Message`、`ReadBack/ReadBackText`、`ErrorCode/ErrorMessage`、`Outcome`）。
- `DriverConnection`：`ConnectionId`、`IsConnected`、`LastError`、`MarkDisconnected()`、`CloseAsync()`。
- `DriverSdkException` / `DriverSdkTimeoutException`：带稳定 `Code`、`Retryable`、可选 `TagId`；
  常见错误码定义在 `DriverSdkErrorCodes`。

适配器会把单点地址/数据类型/字节序/质量码错误映射为对应测点的 `TagQuality.Bad`，
不会因为一个测点的组态错误把整台设备误报为离线；连接失败、读取超时和写入失败则进入
采集断线/命令结果未知分类，不自动重复下发。

## 5. 最小示例

```csharp
public sealed class ExampleDriver : IScadaDriverPlugin
{
    public string PluginId => "example.modbus";
    public string Version => "1.0.0";
    public string Protocol => "ModbusTcp";

    public DriverCapabilities Capabilities { get; } = new()
    {
        MaxReadRegisters = 125,
        MaxBatchPoints = 125,
        MaxBatchSize = 125,
        MaxConcurrency = 1,
        ConnectTimeoutMs = 3000,
        ReadTimeoutMs = 3000,
        WriteTimeoutMs = 5000,
        SupportsText = true,
        SupportsBatchRead = true,
        MaxAddressRange = 65535,
        SupportedDataTypes = DriverCapabilities.DefaultDataTypes,
        SupportedByteOrders = DriverCapabilities.DefaultByteOrders
    };

    public Task<DriverConnection> ConnectAsync(DriverConnectionOptions options, CancellationToken ct)
        => Task.FromResult(new DriverConnection());

    public Task<ReadResult> ReadAsync(IReadOnlyList<ReadRequest> requests, CancellationToken ct)
    {
        var values = requests.Select(r => new DriverReadValue(r.TagId, 0, TagQuality.Good, RequestId: r.RequestId)).ToArray();
        return Task.FromResult(ReadResult.Ok(values));
    }

    public Task<WriteResult> WriteAsync(IReadOnlyList<WriteRequest> requests, CancellationToken ct)
    {
        var values = requests.Select(r => new DriverWriteValue(r.TagId, true, RequestId: r.RequestId)).ToArray();
        return Task.FromResult(WriteResult.Ok(values));
    }
}
```

插件项目只需引用 `Scada.Core`；编译产物放入 `DriverPluginRoot`，把 DLL（及私有依赖）的
SHA-256 加入 `DriverPluginAllowSha256`。生产环境配置信任公钥并签名：

```json
{
  "Scada": {
    "DriverPluginRoot": "/opt/scada/drivers",
    "DriverPluginAllowSha256": ["<hex-sha256>"],
    "DriverPluginTrustedPublicKeys": ["-----BEGIN PUBLIC KEY-----\n...\n-----END PUBLIC KEY-----"],
    "DriverPluginRequireSignature": true,
    "DriverPluginMaxConcurrentOperations": 32,
    "DriverPluginMaxOperationsPerSecond": 200,
    "DriverPluginFailureThreshold": 3,
    "DriverPluginQuarantineMs": 60000,
    "DriverPluginMaxPackageFiles": 512,
    "DriverPluginMaxPackageBytes": 268435456
  }
}
```

签名文件命名为 `ExampleDriver.dll.sig`，为 DLL 原始字节的 RSA-SHA256 PKCS#1 v1.5 签名 Base64 文本。

## 6. 统一一致性测试

`tests/Scada.Collector.Tests/DriverSdkConformanceTests.cs` 通过同一个
`ScadaDriverPluginAdapter` 对 SDK 插件执行以下统一场景（每个驱动实现都必须满足）：

1. 正常连接、读取、写入、断开与重连；
2. 连接/读取/写入超时返回稳定错误码，且设备 `TimeoutMs` 不会被能力上限或忽略的配置绕过；
3. 取消令牌生效（调用前取消与在途取消都不会被误判为超时）；
4. 写入失败返回失败结果且命令结果不自动重发；
5. 设备重启/连接断开后 `IsConnected=false` 并可重新连接；
6. 非法地址不发送到驱动，返回 `driver.address_invalid`；
7. 不支持的数据类型返回 `driver.data_type_unsupported`；
8. 非法字节序返回 `driver.byte_order_invalid`；
9. `Good → Uncertain → Bad` 质量码原样映射；
10. 读取批量超过 `MaxBatchSize/MaxBatchPoints` 时自动切批且每批不超限；
11. 并发调用不超过 `MaxConcurrency`；
12. 每个内置协议的能力矩阵都通过 SDK 运行时约束校验；
13. 插件目录加载、SHA-256、RSA 签名、版本/运行时/能力校验有独立测试。

插件生命周期回归位于 `tests/Scada.Collector.Tests/DriverSdkLifecycleTests.cs`：

1. 安装前兼容性预检（哈希、签名、SDK 版本、缺失依赖）；
2. 依赖版本冲突在安装第二插件前被拒绝且不污染活动目录；
3. 安装 → 升级 → 回滚 → 热卸载 → 重新激活的完整闭环；
4. 安全卸载等待活动驱动实例释放（`PendingUnloadContexts` 从 1 回到 0）；
5. 运行资源配额 `driver.quota_exceeded` 与连续异常 `driver.plugin_quarantined` 自动隔离/冷却探测；
6. 诊断快照暴露版本、依赖、能力矩阵、运行计数与生命周期状态。

运行：

```powershell
dotnet test tests\Scada.Collector.Tests\Scada.Collector.Tests.csproj --filter "FullyQualifiedName~DriverSdk"
```

## 7. 统一运行时包信任链与审计（驱动 / 行业包 / 脚本包）

驱动插件、行业包、脚本包以及服务端/网关/桌面/备份工具发布包共用同一套信任声明、验签和安装事务，工具位于 `tools/release/`：

| 工具 | 职责 |
|---|---|
| `runtime-trust.mjs` | 统一信任声明、版本比较、签名验证、公钥轮换/吊销、统一审计条目 |
| `sign-runtime-package.mjs` | 生成 `runtime-package-trust.json` 与 `runtime-package-trust.sig` |
| `verify-runtime-package.mjs` | 安装前/发布前校验，可输出统一审计 |
| `install-runtime-package.mjs` | 备份 → staging → 原子切换 → 切换后复核；失败或中途断电自动恢复上一版本 |
| `finalize-package.mjs` / `verify-release-package.mjs` | 发布包流水线生成与校验统一信任声明（R09） |

### 7.1 统一信任声明

`runtime-package-trust.json` 必须声明：`schemaVersion`、`packageKind`（`driver` / `industry-pack` / `script-pack` / `server` / `gateway` / `desktop` / `backup-tool`）、`packageId`、`issuer`（签发者）、`version`、`minimumRuntimeVersion`、`dependencyDigest`（依赖清单 SHA-256）、`validFrom`、`validTo`、`keyId` 与逐文件 `files` SHA-256；`runtime-package-trust.sig` 为 RSA-SHA256 PKCS#1 v1.5 对规范声明的 Base64 签名，与发布包签名算法一致。

安装前强制校验：签名与逐文件完整性（修改任一文件即失败）、受信任且未吊销的公钥、有效期（过期包拒绝）、最低运行时版本、**禁止降级**（低版本不能覆盖高版本）。

运行时已内建同一声明的校验器 `Scada.Core.Security.RuntimePackageTrustVerifier`（`src/Scada.Core/Security/RuntimePackageTrust.cs`）：`DriverPluginPolicy.VerifyRuntimeTrust`、`IndustryPackService.InstallAsync` 与 `ScriptPublicationSignature.VerifyWithTrustDeclaration` 共用该语义，并与 Node 工具链签名双向兼容（见 `tests/Scada.Core.Tests/RuntimePackageTrustTests.cs`）。

### 7.2 公钥轮换与旧证书吊销

统一信任策略（模板见 `tools/release/runtime-trust-policy.template.json`）维护 `activeKeys`（`keyId` → PEM）、`revokedKeys`、`revokedFingerprints` 与 `rotationGraceDays`。轮换时先登记新 `keyId`，保留旧密钥至宽限期结束，随后把旧 `keyId` 或 SPKI 指纹移入吊销列表；被吊销密钥签发的包、使用错误公钥或不在此策略登记的包一律拒绝。

### 7.3 失败自动恢复与断电恢复

`install-runtime-package.mjs` 先将上一版本备份到 `.rollback/<kind>-<id>/<timestamp>/`，写入 `install-state.json` 事务状态（`staging → switching → committed`），切换后复核逐文件哈希。任何失败或进程中断（含断电）后，下次调用检测到非 `committed` 状态即从备份恢复上一版本，并记录 `action=recover, result=restored` 的审计。

### 7.4 统一审计格式

三类运行时包统一追加 JSONL（默认 `<install-root>/runtime-package-audit.jsonl`），字段固定：

| 字段 | 含义 |
|---|---|
| `tsUtc` / `auditSchemaVersion` | UTC 时间 / 审计格式版本（当前 1） |
| `packageKind` / `packageId` / `version` / `previousVersion` | 包类别、标识、候选与上一版本 |
| `issuer` / `keyId` / `artifactSha256` / `dependencyDigest` | 签发者、密钥编号、声明与签名摘要、依赖摘要 |
| `source` / `installedBy` | 包来源、安装人 |
| `action` / `result` / `reason` / `restoredFrom` | 动作（sign/verify/install/recover）、结果、原因、恢复备份路径 |

```bash
# 签名、安装前校验与统一安装事务
node tools/release/sign-runtime-package.mjs <pkg> --package-kind driver --package-id example.modbus \
  --issuer "Scada Release" --version 2.0.0 --minimum-runtime-version 1.0.0 \
  --valid-from 2026-12-26T00:00:00Z --valid-to 2027-12-26T00:00:00Z \
  --key-id scada-release-2026 --private-key <private.pem> --public-key-out <public.pem>
node tools/release/verify-runtime-package.mjs <pkg> --trust-policy <policy.json> \
  --installed-version 1.0.0 --current-runtime-version 1.0.0 --installed-by operator
node tools/release/install-runtime-package.mjs <pkg> --install-root <root> \
  --trust-policy <policy.json> --installed-by operator --source local-file
```
