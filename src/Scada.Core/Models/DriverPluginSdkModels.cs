using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;

namespace Scada.Core.Models;

/// <summary>第三方驱动插件必须实现的 SDK 协议版本。</summary>
public static class DriverSdkContract
{
    public const int CurrentSdkVersion = 1;
    public const int CurrentProtocolVersion = 1;
    public const string MinimumRuntimeVersion = Scada.Core.Versioning.ProductVersion.Current;
    public const int MaxConcurrencyLimit = 32;
    public const int MaxBatchSizeLimit = 5000;
    public const int MaxTimeoutMs = 600_000;
}

/// <summary>SDK 稳定错误码。第三方插件返回错误或抛出 DriverSdkException 时使用同一套码。</summary>
public static class DriverSdkErrorCodes
{
    public const string SdkVersionUnsupported = "driver.sdk_version_unsupported";
    public const string ProtocolVersionUnsupported = "driver.protocol_version_unsupported";
    public const string RuntimeVersionUnsupported = "driver.runtime_version_unsupported";
    public const string PluginIdInvalid = "driver.plugin_id_invalid";
    public const string PluginVersionInvalid = "driver.plugin_version_invalid";
    public const string ProtocolInvalid = "driver.protocol_invalid";
    public const string CapabilityInvalid = "driver.capability_invalid";
    public const string TimeoutInvalid = "driver.timeout_invalid";
    public const string ReconnectInvalid = "driver.reconnect_invalid";
    public const string ConcurrencyInvalid = "driver.concurrency_invalid";
    public const string BatchInvalid = "driver.batch_invalid";
    public const string ConnectTimeout = "driver.connect_timeout";
    public const string ReadTimeout = "driver.read_timeout";
    public const string WriteTimeout = "driver.write_timeout";
    public const string ConnectionFailed = "driver.connection_failed";
    public const string NotConnected = "driver.not_connected";
    public const string DeviceRestarted = "driver.device_restarted";
    public const string AddressInvalid = "driver.address_invalid";
    public const string DataTypeUnsupported = "driver.data_type_unsupported";
    public const string ByteOrderInvalid = "driver.byte_order_invalid";
    public const string QualityInvalid = "driver.quality_invalid";
    public const string BatchLimitExceeded = "driver.batch_limit_exceeded";
    public const string ConcurrencyLimitExceeded = "driver.concurrency_limit_exceeded";
    public const string ProtocolError = "driver.protocol_error";
    public const string WriteFailed = "driver.write_failed";
    public const string MalformedResponse = "driver.malformed_response";
    public const string Cancelled = "driver.cancelled";
    public const string PackageInvalid = "driver.package_invalid";
    public const string PackageTooLarge = "driver.package_too_large";
    public const string PackageMultiplePlugins = "driver.package_multiple_plugins";
    public const string DependencyMissing = "driver.dependency_missing";
    public const string DependencyConflict = "driver.dependency_conflict";
    public const string DependencyVersionConflict = "driver.dependency_version_conflict";
    public const string VersionConflict = "driver.version_conflict";
    public const string QuotaExceeded = "driver.quota_exceeded";
    public const string PluginQuarantined = "driver.plugin_quarantined";
    public const string RollbackFailed = "driver.rollback_failed";
}

public sealed record DriverSdkViolation(string Code, string Message);

public sealed class DriverSdkException(string code, string message, bool retryable = false, Exception? inner = null, int? tagId = null)
    : Exception(message, inner)
{
    public string Code { get; } = code;
    public bool Retryable { get; } = retryable;
    public int? TagId { get; } = tagId;
}

public sealed class DriverSdkTimeoutException(string code, string message, Exception? inner = null, int? tagId = null)
    : TimeoutException(message, inner)
{
    public string Code { get; } = code;
    public int? TagId { get; } = tagId;
    public bool Retryable => true;
}

/// <summary>驱动重连退避声明；Attempt 从 1 开始，0 表示不限制次数。</summary>
public sealed record DriverReconnectPolicy
{
    public bool Enabled { get; init; } = true;
    public int MaxAttempts { get; init; } = 5;
    public int InitialDelayMs { get; init; } = 1000;
    public int MaxDelayMs { get; init; } = 30_000;
    public double BackoffFactor { get; init; } = 2.0;
    public int StableResetMs { get; init; } = 5000;

    public int DelayForAttempt(int attempt)
    {
        if (!Enabled || attempt <= 0) return 0;
        if (MaxAttempts > 0 && attempt > MaxAttempts) return -1;
        var delay = InitialDelayMs * Math.Pow(Math.Max(1, BackoffFactor), Math.Max(0, attempt - 1));
        return (int)Math.Clamp(Math.Round(delay), InitialDelayMs, Math.Max(InitialDelayMs, MaxDelayMs));
    }
}

/// <summary>
/// 传给插件的连接参数。插件实例按设备创建；该对象仅在单次 ConnectAsync 调用内有效。
/// 所有超时、并发和批量上限都来自插件能力声明，宿主适配器会按同一份值强制执行。
/// </summary>
public sealed record DriverConnectionOptions
{
    public int DeviceId { get; init; }
    public string DeviceName { get; init; } = "";
    public string Protocol { get; init; } = "";
    public int ProtocolVersion { get; init; } = DriverSdkContract.CurrentProtocolVersion;
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public string SerialPort { get; init; } = "";
    public string ProtocolOptions { get; init; } = "";
    public ByteOrder ByteOrder { get; init; } = ByteOrder.ABCD;
    public IReadOnlyList<TagDataType> SupportedDataTypes { get; init; } = DriverCapabilities.DefaultDataTypes;
    public IReadOnlyList<ByteOrder> SupportedByteOrders { get; init; } = DriverCapabilities.DefaultByteOrders;
    public int ConnectTimeoutMs { get; init; } = 3000;
    public int ReadTimeoutMs { get; init; } = 3000;
    public int WriteTimeoutMs { get; init; } = 5000;
    public int MaxConcurrency { get; init; } = 1;
    public int MaxBatchSize { get; init; } = 256;
    public DriverReconnectPolicy Reconnect { get; init; } = new();
    public DriverHostContext? HostContext { get; init; }
}

/// <summary>插件连接句柄。插件发生断线/设备重启时必须调用 MarkDisconnected，随后由宿主重连。</summary>
public class DriverConnection : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task>? _onClose;
    private int _closed;
    private volatile bool _isConnected = true;
    private volatile string? _lastError;

    public DriverConnection(string? connectionId = null, DateTimeOffset? connectedAt = null,
        Func<CancellationToken, Task>? onClose = null)
    {
        ConnectionId = string.IsNullOrWhiteSpace(connectionId) ? Guid.NewGuid().ToString("N") : connectionId;
        ConnectedAt = connectedAt ?? DateTimeOffset.UtcNow;
        _onClose = onClose;
    }

    public string ConnectionId { get; }
    public DateTimeOffset ConnectedAt { get; }
    public bool IsConnected { get => _isConnected; private set => _isConnected = value; }
    public string? LastError { get => _lastError; private set => _lastError = value; }

    public void MarkDisconnected(string? error = null)
    {
        IsConnected = false;
        LastError = error;
    }

    public void MarkConnected()
    {
        IsConnected = true;
        LastError = null;
    }

    public virtual async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        IsConnected = false;
        if (_onClose is not null) await _onClose(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}

public sealed record ReadRequest(
    int TagId,
    int Address = 0,
    TagDataType DataType = TagDataType.UInt16,
    ByteOrder ByteOrder = ByteOrder.ABCD,
    int Length = 1,
    string? AddressText = null,
    TagArea Area = TagArea.HoldingRegister,
    int BitOffset = 0,
    int TextLength = 0,
    int DbNumber = 1,
    int RequestId = 0);

public sealed record DriverReadValue(
    int TagId,
    double Value,
    TagQuality Quality = TagQuality.Good,
    string? Text = null,
    long? SourceTs = null,
    string? Error = null,
    string? ErrorCode = null,
    int RequestId = 0,
    bool Simulated = false);

public sealed record ReadResult(IReadOnlyList<DriverReadValue> Values, string? ErrorCode = null, string? ErrorMessage = null)
{
    public static ReadResult Ok(IReadOnlyList<DriverReadValue> values) => new(values);
    public static ReadResult Failed(string errorCode, string errorMessage) => new([], errorCode, errorMessage);
    public bool Success => string.IsNullOrWhiteSpace(ErrorCode);
    public IReadOnlyList<DriverReadValue> Items => Values;
    public IReadOnlyList<DriverReadValue> Results => Values;
    public string? Message => ErrorMessage;
}

public sealed record WriteRequest(
    int TagId,
    double Value = 0,
    TagDataType DataType = TagDataType.UInt16,
    ByteOrder ByteOrder = ByteOrder.ABCD,
    int Address = 0,
    string? AddressText = null,
    TagArea Area = TagArea.HoldingRegister,
    int BitOffset = 0,
    int TextLength = 0,
    int DbNumber = 1,
    int Length = 1,
    string? Text = null,
    int RequestId = 0);

public sealed record DriverWriteValue(
    int TagId,
    bool Success,
    string Message = "",
    double? ReadBack = null,
    string? ReadBackText = null,
    string? ErrorCode = null,
    GatewayCommandOutcome? Outcome = null,
    int RequestId = 0,
    string? ErrorMessage = null);

public sealed record WriteResult(IReadOnlyList<DriverWriteValue> Values, string? ErrorCode = null, string? ErrorMessage = null)
{
    private readonly bool? _explicitSuccess;

    public WriteResult(bool success, string? message = null, string? errorCode = null) : this([], errorCode, message)
    {
        _explicitSuccess = success;
    }

    public static WriteResult Ok(IReadOnlyList<DriverWriteValue> values) => new(values);
    public static WriteResult Failed(string errorCode, string errorMessage) => new([], errorCode, errorMessage);
    public bool Success => _explicitSuccess ?? (string.IsNullOrWhiteSpace(ErrorCode)
        && Values is { Count: > 0 } && Values.All(x => x.Success));
    public IReadOnlyList<DriverWriteValue> Items => Values;
    public IReadOnlyList<DriverWriteValue> Results => Values;
    public string Message => ErrorMessage ?? (Values is { Count: > 0 } ? Values[0].Message : "");
}

/// <summary>
/// SDK 元数据/限制校验。加载插件前先执行，失败项带稳定错误码，避免坏插件导致宿主异常。
/// </summary>
public static class DriverSdkValidation
{
    public static IReadOnlyList<DriverSdkViolation> ValidatePlugin(IScadaDriverPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var issues = new List<DriverSdkViolation>();
        if (string.IsNullOrWhiteSpace(plugin.PluginId) || plugin.PluginId.Length > 128
            || plugin.PluginId.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')))
            issues.Add(new(DriverSdkErrorCodes.PluginIdInvalid, "PluginId 必须为 1～128 位字母、数字或 . _ -"));
        if (string.IsNullOrWhiteSpace(plugin.Version) || plugin.Version.Length > 64)
            issues.Add(new(DriverSdkErrorCodes.PluginVersionInvalid, "插件版本不能为空且不得超过 64 个字符"));
        if (!Enum.TryParse<ProtocolType>(plugin.Protocol, ignoreCase: true, out var protocol)
            || !Enum.IsDefined(protocol) || string.IsNullOrWhiteSpace(plugin.Protocol))
            issues.Add(new(DriverSdkErrorCodes.ProtocolInvalid, $"协议标识无效：{plugin.Protocol}"));
        if (plugin.SdkVersion != DriverSdkContract.CurrentSdkVersion)
            issues.Add(new(DriverSdkErrorCodes.SdkVersionUnsupported,
                $"插件 SDK 版本 {plugin.SdkVersion} 不受支持，当前要求 {DriverSdkContract.CurrentSdkVersion}"));
        if (plugin.ProtocolVersion != DriverSdkContract.CurrentProtocolVersion)
            issues.Add(new(DriverSdkErrorCodes.ProtocolVersionUnsupported,
                $"插件协议版本 {plugin.ProtocolVersion} 不受支持，当前要求 {DriverSdkContract.CurrentProtocolVersion}"));
        if (string.IsNullOrWhiteSpace(plugin.MinimumRuntimeVersion)
            || !Scada.Core.Versioning.ProductVersion.IsCompatible(plugin.MinimumRuntimeVersion))
            issues.Add(new(DriverSdkErrorCodes.RuntimeVersionUnsupported,
                $"插件要求的最低运行时版本 {plugin.MinimumRuntimeVersion} 高于当前版本 {DriverSdkContract.MinimumRuntimeVersion}"));
        if (plugin.Capabilities is null)
            issues.Add(new(DriverSdkErrorCodes.CapabilityInvalid, "Capabilities 不能为空"));
        else
            issues.AddRange(ValidateCapabilities(plugin.Capabilities));
        return issues;
    }

    public static IReadOnlyList<DriverSdkViolation> ValidateCapabilities(DriverCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        var issues = new List<DriverSdkViolation>();
        if (capabilities.SupportedPlatforms is not { Count: > 0 }
            || capabilities.SupportedPlatforms.Any(string.IsNullOrWhiteSpace))
            issues.Add(new(DriverSdkErrorCodes.CapabilityInvalid, "SupportedPlatforms 不能为空"));
        if (capabilities.RecommendedScanPeriodMs is < 100 or > 600_000)
            issues.Add(new(DriverSdkErrorCodes.CapabilityInvalid, "RecommendedScanPeriodMs 须在 100～600000 毫秒之间"));
        if (capabilities.MaxReadTags <= 0 || capabilities.MaxBatchPoints <= 0)
            issues.Add(new(DriverSdkErrorCodes.CapabilityInvalid, "MaxReadTags/MaxBatchPoints 必须大于 0"));
        if (capabilities.MaxReadRegisters < 0 || capabilities.MaxReadBits < 0 || capabilities.MaxReadBytes < 0
            || capabilities.ReadBackDelayMs < 0)
            issues.Add(new(DriverSdkErrorCodes.CapabilityInvalid, "读取上限与回读延迟不能为负数"));
        if (capabilities.MaxConcurrency is < 1 or > DriverSdkContract.MaxConcurrencyLimit)
            issues.Add(new(DriverSdkErrorCodes.ConcurrencyInvalid,
                $"MaxConcurrency 须在 1～{DriverSdkContract.MaxConcurrencyLimit} 之间"));
        if (capabilities.MaxBatchSize is < 1 or > DriverSdkContract.MaxBatchSizeLimit)
            issues.Add(new(DriverSdkErrorCodes.BatchInvalid,
                $"MaxBatchSize 须在 1～{DriverSdkContract.MaxBatchSizeLimit} 之间"));
        if (capabilities.ConnectTimeoutMs is < 1 or > DriverSdkContract.MaxTimeoutMs
            || capabilities.ReadTimeoutMs is < 1 or > DriverSdkContract.MaxTimeoutMs
            || capabilities.WriteTimeoutMs is < 1 or > DriverSdkContract.MaxTimeoutMs)
            issues.Add(new(DriverSdkErrorCodes.TimeoutInvalid,
                $"连接/读取/写入超时须在 1～{DriverSdkContract.MaxTimeoutMs} 毫秒之间"));
        var reconnect = capabilities.Reconnect;
        if (reconnect is null)
            issues.Add(new(DriverSdkErrorCodes.ReconnectInvalid, "Reconnect 策略不能为空"));
        else if (reconnect.InitialDelayMs < 1 || reconnect.MaxDelayMs < reconnect.InitialDelayMs
                 || reconnect.MaxDelayMs > DriverSdkContract.MaxTimeoutMs
                 || !double.IsFinite(reconnect.BackoffFactor) || reconnect.BackoffFactor is < 1 or > 10
                 || reconnect.MaxAttempts is < 0 or > 100 || reconnect.StableResetMs is < 0 or > DriverSdkContract.MaxTimeoutMs)
            issues.Add(new(DriverSdkErrorCodes.ReconnectInvalid, "Reconnect 策略参数无效"));
        if (capabilities.SupportedDataTypes is not { Count: > 0 }
            || capabilities.SupportedDataTypes.Any(t => !Enum.IsDefined(t)))
            issues.Add(new(DriverSdkErrorCodes.CapabilityInvalid, "SupportedDataTypes 必须声明有效的数据类型"));
        if (capabilities.SupportedByteOrders is not { Count: > 0 }
            || capabilities.SupportedByteOrders.Any(o => !Enum.IsDefined(o)))
            issues.Add(new(DriverSdkErrorCodes.CapabilityInvalid, "SupportedByteOrders 必须声明有效的字节序"));
        return issues;
    }
}
