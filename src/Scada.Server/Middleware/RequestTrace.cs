using System.Diagnostics;

namespace Scada.Server.Middleware;

/// <summary>
/// 请求级追踪号上下文：统一错误响应、未处理异常与日志使用同一个 traceId。
/// 由 ApiVersionMiddleware 在 /api 请求入口写入，请求结束恢复，避免异步流程之间串号。
/// </summary>
public static class RequestTrace
{
    public const string HeaderName = "X-Trace-Id";
    public const string ItemKey = "Scada.TraceId";
    private static readonly AsyncLocal<string?> Current = new();

    public static string? TraceId => Current.Value;

    public static string Resolve(HttpContext context)
    {
        if (context.Items.TryGetValue(ItemKey, out var existing) && existing is string known && IsTraceId(known)) return known;
        // 优先当前 OTel Activity（采样关闭时也保留 RecordOnly TraceId）；未启用 OTel 时按 W3C traceparent /
        // X-Trace-Id / 随机 128 位 ID 生成，保证每个 HTTP 请求无论成功失败都有 32 位十六进制追踪号。
        if (Activity.Current is { TraceId: var activityTrace } && activityTrace != default)
            return Store(context, activityTrace.ToHexString());
        var traceparent = context.Request.Headers["traceparent"].ToString();
        if (traceparent.Length >= 35 && traceparent[2] == '-' && traceparent[34] == '-'
            && IsTraceId(traceparent.AsSpan(3, 32)))
            return Store(context, traceparent.Substring(3, 32).ToLowerInvariant());
        var supplied = context.Request.Headers[HeaderName].ToString().Trim();
        if (IsTraceId(supplied)) return Store(context, supplied.ToLowerInvariant());
        return Store(context, ActivityTraceId.CreateRandom().ToHexString());
    }

    private static string Store(HttpContext context, string traceId)
    {
        context.Items[ItemKey] = traceId;
        return traceId;
    }

    private static bool IsTraceId(string value) => value.Length == 32 && IsTraceId(value.AsSpan());
    private static bool IsTraceId(ReadOnlySpan<char> value)
    {
        if (value.Length != 32) return false;
        foreach (var c in value) if (!Uri.IsHexDigit(c)) return false;
        foreach (var c in value) if (c != '0') return true;
        return false; // 全零不是合法的 W3C TraceId
    }

    public static IDisposable Begin(string traceId)
    {
        var previous = Current.Value;
        Current.Value = traceId;
        return new Scope(previous);
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}
