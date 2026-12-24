using System.Diagnostics;

namespace Scada.Server.Middleware;

/// <summary>
/// 请求级追踪号上下文：统一错误响应、未处理异常与日志使用同一个 traceId。
/// 由 ApiVersionMiddleware 在 /api 请求入口写入，请求结束恢复，避免异步流程之间串号。
/// </summary>
public static class RequestTrace
{
    private static readonly AsyncLocal<string?> Current = new();

    public static string? TraceId => Current.Value;

    public static string Resolve(HttpContext context) =>
        Activity.Current?.TraceId.ToHexString() is { Length: > 0 } activityTrace ? activityTrace : context.TraceIdentifier;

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