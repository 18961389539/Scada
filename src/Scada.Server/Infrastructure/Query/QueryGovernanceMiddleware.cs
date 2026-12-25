using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Options;
using Scada.Server.Infrastructure.Paging;

namespace Scada.Server.Infrastructure.Query;

/// <summary>
/// 统一写入 X-Scada-Page-Size / X-Scada-Has-More / X-Scada-Query-Time-Ms，
/// 并统计每个 GET /api 响应体大小：超限写告警日志并上报 OTel/Prometheus 指标。
/// 排在响应压缩之后：统计的是未经压缩的 JSON 体积。
/// </summary>
public sealed class QueryGovernanceMiddleware(
    RequestDelegate next,
    ILogger<QueryGovernanceMiddleware> logger,
    QueryGovernanceMonitor monitor,
    IOptions<QueryGovernanceOptions> options)
{
    private readonly QueryGovernanceOptions _options = options.Value;

    public async Task InvokeAsync(HttpContext http)
    {
        var path = http.Request.Path;
        if (!path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            || (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method)))
        {
            await next(http);
            return;
        }

        var sw = Stopwatch.StartNew();
        var route = http.GetEndpoint()?.DisplayName ?? path.Value ?? "/api";
        var state = PageGovernance.State(http);
        var counter = new CountingBodyStream(http.Response.Body);
        http.Response.Body = counter;
        http.Response.OnStarting(() =>
        {
            var headers = http.Response.Headers;
            if (state.RecordedByEndpoint)
            {
                headers[PageLimits.HeaderPageSize] = state.PageSize.ToString(CultureInfo.InvariantCulture);
                headers[PageLimits.HeaderHasMore] = state.HasMore ? "1" : "0";
            }
            else
            {
                if (!headers.ContainsKey(PageLimits.HeaderPageSize))
                    headers[PageLimits.HeaderPageSize] = ResolveFallbackSize(http).ToString(CultureInfo.InvariantCulture);
                if (!headers.ContainsKey(PageLimits.HeaderHasMore))
                    headers[PageLimits.HeaderHasMore] = headers[PageLimits.HeaderMore] == "1" ? "1" : "0";
            }
            headers[PageLimits.HeaderQueryTimeMs] = PageLimits.FormatMs(state.QueryTimeMs ?? sw.Elapsed.TotalMilliseconds);
            return Task.CompletedTask;
        });

        try
        {
            await next(http);
        }
        finally
        {
            sw.Stop();
            http.Response.Body = counter.Inner;
            monitor.RecordRequest(route, counter.BytesWritten, sw.Elapsed.TotalMilliseconds,
                _options.ResponseSizeLimitBytes, _options.SlowQueryThresholdMs, logger);
        }
    }

    private static int ResolveFallbackSize(HttpContext http)
    {
        var raw = http.Request.Query["pageSize"].FirstOrDefault()
            ?? http.Request.Query["take"].FirstOrDefault()
            ?? http.Request.Query["limit"].FirstOrDefault();
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, 1, PageLimits.AdminMaxPageSize)
            : PageLimits.DefaultPageSize;
    }

    private sealed class CountingBodyStream(Stream inner) : Stream
    {
        public Stream Inner { get; } = inner;
        public long BytesWritten { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => Inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => Inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            BytesWritten += count;
            Inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            BytesWritten += buffer.Length;
            Inner.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            BytesWritten += count;
            return Inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            BytesWritten += buffer.Length;
            return Inner.WriteAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            // 还原后的原始流由 Kestrel/TestServer 管理，这里只断开引用。
        }
    }
}
