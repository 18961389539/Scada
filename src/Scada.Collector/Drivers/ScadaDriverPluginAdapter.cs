using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Protocols;

namespace Scada.Collector.Drivers;

/// <summary>
/// 把稳定的 SDK v1 插件接口适配为采集器内部 <see cref="IDeviceDriver"/>。
/// 适配器统一执行超时、取消、并发上限、批量切分、地址/数据类型/字节序/质量码校验，
/// 插件只需实现连接与协议读写，不再自行猜测宿主配置或错误处理口径。
/// </summary>
public sealed class ScadaDriverPluginAdapter : IDeviceDriver
{
    private readonly IScadaDriverPlugin _plugin;
    private readonly DriverHostContext _host;
    private readonly DriverCapabilities _capabilities;
    private readonly IReadOnlyList<DriverSdkViolation> _validationViolations;
    private readonly DriverPluginRuntimeGuard? _runtimeGuard;
    private readonly SemaphoreSlim _gate;
    private readonly object _connectionLock = new();
    private DriverConnection? _connection;
    private volatile bool _disposed;
    private Action? _releaseOnDispose;
    private int _released;
    private string? _lastError;

    public ScadaDriverPluginAdapter(IScadaDriverPlugin plugin, DriverHostContext? host = null)
        : this(plugin, host, null)
    {
    }

    internal ScadaDriverPluginAdapter(IScadaDriverPlugin plugin, DriverHostContext? host, DriverPluginRuntimeGuard? runtimeGuard)
    {
        _plugin = plugin ?? throw new ArgumentNullException(nameof(plugin));
        _capabilities = plugin.Capabilities ?? DriverCapabilities.Default;
        _validationViolations = DriverSdkValidation.ValidatePlugin(plugin);
        _host = host ?? new DriverHostContext(new NoopCredentials(), new NullDriverLogger());
        _runtimeGuard = runtimeGuard;
        var concurrency = _capabilities.MaxConcurrency;
        if (runtimeGuard is not null) concurrency = Math.Min(concurrency, runtimeGuard.MaxConcurrentOperations);
        _gate = new SemaphoreSlim(Math.Clamp(concurrency, 1, DriverSdkContract.MaxConcurrencyLimit));
    }

    public bool IsConnected
    {
        get
        {
            if (_disposed) return false;
            lock (_connectionLock) return _connection is { IsConnected: true };
        }
    }

    public string? LastError
    {
        get
        {
            lock (_connectionLock) return _lastError ?? _connection?.LastError;
        }
    }

    public async Task ConnectAsync(Device device, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        await DisconnectCoreAsync(CancellationToken.None).ConfigureAwait(false);

        if (_validationViolations.Count > 0)
        {
            var first = _validationViolations[0];
            _lastError = first.Message;
            throw new DriverSdkException(first.Code, first.Message, retryable: false);
        }
        var options = BuildOptions(device);
        var violations = ValidateOptions(options);
        if (violations.Count > 0)
        {
            var first = violations[0];
            _lastError = first.Message;
            throw new DriverSdkException(first.Code, first.Message, retryable: false);
        }

        var timeoutMs = EffectiveTimeout(options.ConnectTimeoutMs, capabilityLimit: _capabilities.ConnectTimeoutMs);
        try
        {
            var connection = await CallPluginAsync(
                "连接",
                timeoutMs,
                DriverSdkErrorCodes.ConnectTimeout,
                cancellationToken,
                token => _plugin.ConnectAsync(options, token)).ConfigureAwait(false);
            if (connection is null)
                throw new DriverSdkException(DriverSdkErrorCodes.ConnectionFailed, "驱动 ConnectAsync 未返回 DriverConnection", retryable: true);
            if (!connection.IsConnected)
                throw new DriverSdkException(DriverSdkErrorCodes.ConnectionFailed,
                    connection.LastError ?? "驱动返回的连接未处于已连接状态", retryable: true);
            lock (_connectionLock)
            {
                _connection = connection;
                _lastError = null;
            }
        }
        catch (DriverSdkTimeoutException ex)
        {
            _lastError = ex.Message;
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _lastError = ex.Message;
            throw;
        }
    }

    public void Disconnect()
    {
        try
        {
            DisconnectCoreAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
        }
    }

    public async Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureConnected();
        var requests = BuildReadRequests(device, plan, out var order);
        var results = new Dictionary<int, RawTagValue>();

        // 地址/类型/字节序问题按测点返回 Bad，不把单点组态错误误报成设备离线。
        var valid = new List<ReadRequest>();
        foreach (var request in requests)
        {
            if (DriverDataMapper.ValidateReadRequest(request, _capabilities, device.ByteOrder) is { } violation)
            {
                results[request.TagId] = Bad(request.TagId, violation.Code, violation.Message);
                continue;
            }
            valid.Add(request);
        }

        var batchSize = EffectiveBatchSize();
        var readTimeoutMs = EffectiveTimeout(device.TimeoutMs, _capabilities.ReadTimeoutMs);
        foreach (var batch in Chunk(valid, batchSize))
        {
            var values = await ReadBatchAsync(batch, readTimeoutMs, cancellationToken).ConfigureAwait(false);
            foreach (var value in values) results[value.TagId] = value;
        }

        return order.Select(tagId => results.TryGetValue(tagId, out var value)
            ? value
            : Bad(tagId, DriverSdkErrorCodes.MalformedResponse, "驱动未返回该测点的读取结果")).ToList();
    }

    public async Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureConnected();
        var request = new WriteRequest(
            tag.Id,
            value,
            tag.DataType,
            device.ByteOrder,
            tag.Address,
            string.IsNullOrWhiteSpace(tag.NodeId) ? null : tag.NodeId,
            tag.Area,
            tag.BitOffset,
            tag.DataType == TagDataType.String ? tag.TextLength : 0,
            tag.DbNumber,
            RequestLength(tag.DataType, tag.BitOffset, tag.TextLength),
            null,
            1);
        var writeTimeoutMs = EffectiveTimeout(device.TimeoutMs, _capabilities.WriteTimeoutMs);
        await WriteBatchAsync([request], device.ByteOrder, writeTimeoutMs, cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteTextAsync(Device device, Tag tag, string value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureConnected();
        if (!_capabilities.SupportsText)
            throw CommandFailure.Tag(new DriverSdkException(DriverSdkErrorCodes.DataTypeUnsupported,
                "该驱动未声明支持字符串写入", tagId: tag.Id), GatewayCommandOutcome.NotSent);
        var request = new WriteRequest(
            tag.Id,
            0,
            TagDataType.String,
            device.ByteOrder,
            tag.Address,
            string.IsNullOrWhiteSpace(tag.NodeId) ? null : tag.NodeId,
            tag.Area,
            tag.BitOffset,
            tag.TextLength,
            tag.DbNumber,
            RequestLength(TagDataType.String, tag.BitOffset, tag.TextLength),
            value,
            1);
        var writeTimeoutMs = EffectiveTimeout(device.TimeoutMs, _capabilities.WriteTimeoutMs);
        await WriteBatchAsync([request], device.ByteOrder, writeTimeoutMs, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            await DisconnectCoreAsync(CancellationToken.None).ConfigureAwait(false);
            _gate.Dispose();
        }
        finally
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                _releaseOnDispose?.Invoke();
        }
    }

    internal void RegisterRelease(Action release) => _releaseOnDispose = release;

    private async Task<IReadOnlyList<RawTagValue>> ReadBatchAsync(IReadOnlyList<ReadRequest> batch,
        int timeoutMs, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ReadResult? result;
            try
            {
                result = await CallPluginAsync(
                    "读取",
                    timeoutMs,
                    DriverSdkErrorCodes.ReadTimeout,
                    cancellationToken,
                    token => _plugin.ReadAsync(batch, token)).ConfigureAwait(false);
            }
            catch (DriverSdkTimeoutException ex)
            {
                _lastError = ex.Message;
                throw;
            }
            catch (DriverSdkException ex) when (IsConnectionLoss(ex.Code))
            {
                MarkConnectionDisconnected(ex.Message);
                throw;
            }
            catch (DriverSdkException ex) when (ex.Code is DriverSdkErrorCodes.QuotaExceeded or DriverSdkErrorCodes.PluginQuarantined)
            {
                _lastError = ex.Message;
                throw;
            }
            if (result is null)
                throw new DriverSdkException(DriverSdkErrorCodes.MalformedResponse, "驱动 ReadAsync 返回空结果");
            if (!result.Success)
            {
                var failure = new DriverSdkException(result.ErrorCode ?? DriverSdkErrorCodes.ProtocolError,
                    result.ErrorMessage ?? "驱动读取失败", retryable: true);
                if (IsConnectionLoss(failure.Code)) MarkConnectionDisconnected(failure.Message);
                throw failure;
            }

            var values = result.Values ?? [];
            var byRequest = values.Where(x => x.RequestId > 0).GroupBy(x => x.RequestId).ToDictionary(g => g.Key, g => g.First());
            var byTag = values.GroupBy(x => x.TagId).ToDictionary(g => g.Key, g => g.First());
            var mapped = new List<RawTagValue>(batch.Count);
            foreach (var request in batch)
            {
                if (!byRequest.TryGetValue(request.RequestId, out var value) && !byTag.TryGetValue(request.TagId, out value))
                {
                    mapped.Add(Bad(request.TagId, DriverSdkErrorCodes.MalformedResponse, "驱动未返回该请求的结果"));
                    continue;
                }
                if (!Enum.IsDefined(value.Quality))
                {
                    mapped.Add(Bad(request.TagId, DriverSdkErrorCodes.QualityInvalid,
                        $"驱动返回了未知质量码 {(int)value.Quality}"));
                    continue;
                }
                var quality = DriverDataMapper.NormalizeQuality(value.Quality);
                var error = string.IsNullOrWhiteSpace(value.ErrorCode) ? value.Error : $"{value.ErrorCode}: {value.Error}";
                if (!string.IsNullOrWhiteSpace(value.ErrorCode) && quality == TagQuality.Good) quality = TagQuality.Bad;
                mapped.Add(new RawTagValue(request.TagId, value.Value, quality, value.SourceTs, error, value.Text, value.Simulated));
            }
            return mapped;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WriteBatchAsync(IReadOnlyList<WriteRequest> batch, ByteOrder deviceByteOrder,
        int timeoutMs, CancellationToken cancellationToken)
    {
        foreach (var request in batch)
        {
            if (DriverDataMapper.ValidateWriteRequest(request, _capabilities, deviceByteOrder) is { } violation)
                throw CommandFailure.Tag(new DriverSdkException(violation.Code, violation.Message, tagId: request.TagId),
                    GatewayCommandOutcome.NotSent);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            WriteResult? result;
            try
            {
                result = await CallPluginAsync(
                    "写入",
                    timeoutMs,
                    DriverSdkErrorCodes.WriteTimeout,
                    cancellationToken,
                    token => _plugin.WriteAsync(batch, token)).ConfigureAwait(false);
            }
            catch (DriverSdkTimeoutException ex)
            {
                _lastError = ex.Message;
                throw CommandFailure.Tag(ex, GatewayCommandOutcome.Unknown);
            }
            catch (DriverSdkException ex) when (IsConnectionLoss(ex.Code))
            {
                MarkConnectionDisconnected(ex.Message);
                throw CommandFailure.Tag(ex, GatewayCommandOutcome.Unknown);
            }
            catch (DriverSdkException ex) when (ex.Code is DriverSdkErrorCodes.QuotaExceeded or DriverSdkErrorCodes.PluginQuarantined)
            {
                _lastError = ex.Message;
                throw CommandFailure.Tag(ex, GatewayCommandOutcome.NotSent);
            }
            if (result is null)
                throw CommandFailure.Tag(new DriverSdkException(DriverSdkErrorCodes.MalformedResponse,
                    "驱动 WriteAsync 返回空结果"), GatewayCommandOutcome.Failed);
            var item = result.Values?.FirstOrDefault(x => x.RequestId == batch[0].RequestId)
                ?? result.Values?.FirstOrDefault(x => x.TagId == batch[0].TagId)
                ?? result.Values?.FirstOrDefault();
            if (!result.Success || item is { Success: false })
            {
                var code = item?.ErrorCode ?? result.ErrorCode ?? DriverSdkErrorCodes.WriteFailed;
                var message = item?.ErrorMessage ?? item?.Message ?? result.ErrorMessage ?? "驱动写入失败";
                var outcome = item?.Outcome
                    ?? (IsConnectionLoss(code) || code.Contains("timeout", StringComparison.OrdinalIgnoreCase)
                        || code.Contains("unknown", StringComparison.OrdinalIgnoreCase)
                        ? GatewayCommandOutcome.Unknown
                        : GatewayCommandOutcome.Failed);
                if (IsConnectionLoss(code)) MarkConnectionDisconnected(message);
                throw CommandFailure.Tag(new DriverSdkException(code, message, retryable: outcome == GatewayCommandOutcome.Unknown,
                    tagId: batch[0].TagId), outcome);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DisconnectCoreAsync(CancellationToken cancellationToken)
    {
        DriverConnection? connection;
        lock (_connectionLock)
        {
            connection = _connection;
            _connection = null;
        }
        if (connection is null) return;
        try
        {
            await connection.CloseAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private DriverConnectionOptions BuildOptions(Device device) => new()
    {
        DeviceId = device.Id,
        DeviceName = device.Name,
        Protocol = device.Protocol.ToString(),
        ProtocolVersion = _plugin.ProtocolVersion,
        Host = device.Host,
        Port = device.Port,
        SerialPort = device.SerialPort,
        ProtocolOptions = device.ProtocolOptions,
        ByteOrder = device.ByteOrder,
        SupportedDataTypes = _capabilities.SupportedDataTypes,
        SupportedByteOrders = _capabilities.SupportedByteOrders,
        ConnectTimeoutMs = EffectiveTimeout(device.TimeoutMs, _capabilities.ConnectTimeoutMs),
        ReadTimeoutMs = EffectiveTimeout(device.TimeoutMs, _capabilities.ReadTimeoutMs),
        WriteTimeoutMs = EffectiveTimeout(device.TimeoutMs, _capabilities.WriteTimeoutMs),
        MaxConcurrency = _capabilities.MaxConcurrency,
        MaxBatchSize = EffectiveBatchSize(),
        Reconnect = _capabilities.Reconnect,
        HostContext = _host
    };

    private static IReadOnlyList<DriverSdkViolation> ValidateOptions(DriverConnectionOptions options)
    {
        var issues = DriverSdkValidation.ValidateCapabilities(new DriverCapabilities
        {
            SupportedPlatforms = DriverCapabilities.DesktopPlatforms,
            SupportedDataTypes = options.SupportedDataTypes,
            SupportedByteOrders = options.SupportedByteOrders,
            ConnectTimeoutMs = options.ConnectTimeoutMs,
            ReadTimeoutMs = options.ReadTimeoutMs,
            WriteTimeoutMs = options.WriteTimeoutMs,
            MaxConcurrency = options.MaxConcurrency,
            MaxBatchSize = options.MaxBatchSize,
            Reconnect = options.Reconnect
        }).ToList();
        if (!DriverDataMapper.IsValidByteOrder(options.ByteOrder))
            issues.Add(new(DriverSdkErrorCodes.ByteOrderInvalid, $"设备字节序 {(int)options.ByteOrder} 无效"));
        if (options.DeviceId <= 0)
            issues.Add(new(DriverSdkErrorCodes.CapabilityInvalid, "设备编号必须大于 0"));
        return issues;
    }

    private void EnsureConnected()
    {
        if (!IsConnected)
            throw new DriverSdkException(DriverSdkErrorCodes.NotConnected,
                LastError ?? "驱动尚未连接，请先完成 ConnectAsync", retryable: true);
    }

    private static bool IsConnectionLoss(string code) => code is
        DriverSdkErrorCodes.ConnectionFailed or DriverSdkErrorCodes.NotConnected or DriverSdkErrorCodes.DeviceRestarted;

    private void MarkConnectionDisconnected(string? error)
    {
        lock (_connectionLock) _connection?.MarkDisconnected(error);
        _lastError = error;
    }

    private List<ReadRequest> BuildReadRequests(Device device, ReadPlan plan, out IReadOnlyList<int> order)
    {
        var tags = plan.Tags.ToDictionary(x => x.Id);
        var ids = new List<int>();
        var requests = new List<ReadRequest>();
        var nextId = 1;
        if (plan.Blocks.Count > 0)
        {
            foreach (var block in plan.Blocks)
            {
                foreach (var item in block.Tags)
                {
                    var address = block.StartAddress + item.Offset;
                    tags.TryGetValue(item.TagId, out var tag);
                    ids.Add(item.TagId);
                    requests.Add(new ReadRequest(
                        item.TagId,
                        address,
                        item.DataType,
                        item.ByteOrder,
                        RequestLength(item.DataType, item.BitOffset, item.TextLength),
                        string.IsNullOrWhiteSpace(tag?.NodeId) ? null : tag!.NodeId,
                        block.Area,
                        item.BitOffset,
                        item.TextLength,
                        block.DbNumber,
                        nextId++));
                }
            }
        }
        foreach (var tag in plan.Tags)
        {
            if (ids.Contains(tag.Id)) continue;
            ids.Add(tag.Id);
            requests.Add(new ReadRequest(
                tag.Id,
                tag.Address,
                tag.DataType,
                device.ByteOrder,
                RequestLength(tag.DataType, tag.BitOffset, tag.TextLength),
                string.IsNullOrWhiteSpace(tag.NodeId) ? null : tag.NodeId,
                tag.Area,
                tag.BitOffset,
                tag.DataType == TagDataType.String ? tag.TextLength : 0,
                tag.DbNumber,
                nextId++));
        }
        order = ids;
        return requests;
    }

    private int EffectiveBatchSize()
    {
        var declared = _capabilities.MaxBatchPoints > 0 ? _capabilities.MaxBatchPoints : DriverSdkContract.MaxBatchSizeLimit;
        var configured = _capabilities.MaxBatchSize > 0 ? _capabilities.MaxBatchSize : declared;
        return Math.Max(1, Math.Min(Math.Min(declared, configured), DriverSdkContract.MaxBatchSizeLimit));
    }

    private static int EffectiveTimeout(int configured, int capabilityLimit)
    {
        var limit = capabilityLimit > 0 ? capabilityLimit : 3000;
        if (configured <= 0) return limit;
        return Math.Clamp(Math.Min(configured, limit), 1, DriverSdkContract.MaxTimeoutMs);
    }

    private static int RequestLength(TagDataType dataType, int bitOffset, int textLength) =>
        dataType switch
        {
            TagDataType.String => Math.Max(1, (textLength + 1) / 2),
            _ when bitOffset > 0 => 1,
            _ => Math.Max(1, RegisterValueCodec.RegisterCount(dataType))
        };

    private static RawTagValue Bad(int tagId, string code, string message) =>
        new(tagId, 0, TagQuality.Bad, Error: $"{code}: {message}");

    private static IEnumerable<IReadOnlyList<T>> Chunk<T>(IReadOnlyList<T> source, int size)
    {
        for (var i = 0; i < source.Count; i += size)
            yield return source.Skip(i).Take(size).ToArray();
    }

    private static async Task<T> RunWithTimeoutAsync<T>(int timeoutMs, string timeoutCode, string operation,
        CancellationToken cancellationToken, Func<CancellationToken, Task<T>> action)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Math.Max(1, timeoutMs));
        try
        {
            return await action(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DriverSdkTimeoutException(timeoutCode, $"{operation}超过 {timeoutMs} 毫秒未完成，已取消");
        }
    }

    private async Task<T> CallPluginAsync<T>(string operation, int timeoutMs, string timeoutCode,
        CancellationToken cancellationToken, Func<CancellationToken, Task<T>> action)
    {
        _runtimeGuard?.BeforeCall(operation);
        try
        {
            var result = await RunWithTimeoutAsync(timeoutMs, timeoutCode, operation, cancellationToken, action)
                .ConfigureAwait(false);
            _runtimeGuard?.RecordSuccess();
            return result;
        }
        catch (DriverSdkTimeoutException)
        {
            _runtimeGuard?.RecordTimeout();
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _runtimeGuard?.RecordCancelled();
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _runtimeGuard?.RecordFailure(ex);
            throw;
        }
    }

    private sealed class NoopCredentials : IDeviceCredentials
    {
        public string Protect(string password) => password;
        public string Unprotect(string protectedPassword) => protectedPassword;
    }

    private sealed class NullDriverLogger : IDriverLogger
    {
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warn(string message, Exception? exception = null) { }
        public void Error(string message, Exception? exception = null) { }
    }
}
