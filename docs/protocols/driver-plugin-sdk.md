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
    "DriverPluginRequireSignature": true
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

运行：

```powershell
dotnet test tests\Scada.Collector.Tests\Scada.Collector.Tests.csproj --filter "FullyQualifiedName~DriverSdk"
```
