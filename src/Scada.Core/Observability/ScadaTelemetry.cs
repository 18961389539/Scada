using System.Diagnostics;
using Scada.Core.Security;

namespace Scada.Core.Observability;

/// <summary>
/// 进程内统一的 OpenTelemetry 源名。Server、Collector、Engine、Gateway.Host 共用同一组常量，
/// 避免组合根订阅的 source/meter 名称与业务埋点漂移（漏订阅时活动直接变成 null）。
/// </summary>
public static class ScadaTelemetry
{
    public const string CollectorSourceName = "Scada.Collector";
    public const string HistorySourceName = "Scada.History";
    public const string GatewaySourceName = "Scada.Gateway";
    public const string ScriptSourceName = "Scada.Script";
    public const string EngineSourceName = "Scada.Engine";
    public const string DatabaseSourceName = "Scada.Database";
    public const string CollectorMeterName = "Scada.Collector";
    public const string MeterName = "Scada.Observability";

    public static readonly ActivitySource Collector = new(CollectorSourceName, "1.0.0");
    public static readonly ActivitySource History = new(HistorySourceName, "1.0.0");
    public static readonly ActivitySource Gateway = new(GatewaySourceName, "1.0.0");
    public static readonly ActivitySource Script = new(ScriptSourceName, "1.0.0");
    public static readonly ActivitySource Engine = new(EngineSourceName, "1.0.0");
    public static readonly ActivitySource Database = new(DatabaseSourceName, "1.0.0");

    public static readonly string[] TraceSourceNames =
    [
        CollectorSourceName,
        HistorySourceName,
        GatewaySourceName,
        ScriptSourceName,
        EngineSourceName,
        DatabaseSourceName,
    ];

    public static readonly string[] MeterNames =
    [
        CollectorMeterName,
        MeterName,
    ];

    public static string? CurrentTraceId =>
        Activity.Current is { } activity && activity.TraceId != default
            ? activity.TraceId.ToHexString()
            : null;

    /// <summary>
    /// 创建内部 span：优先显式父上下文，其次当前 Activity，再用 CorrelationId
    /// （当它恰好是 32 位十六进制 OTel TraceId 时）重建同一条 trace 的父上下文。
    /// 最后才让 ActivitySource 自建全新 trace。
    /// </summary>
    public static Activity? StartActivity(
        ActivitySource source,
        string name,
        ActivityKind kind = ActivityKind.Internal,
        ActivityContext? parent = null,
        bool allowCurrentActivity = true)
    {
        if (parent is { } explicitParent && explicitParent != default)
            return source.StartActivity(name, kind, explicitParent);
        if (allowCurrentActivity && Activity.Current is { } current && current.Context != default)
            return source.StartActivity(name, kind, current.Context);
        if (TryCorrelationContext(CorrelationContext.Current, out var fromCorrelation))
            return source.StartActivity(name, kind, fromCorrelation);
        return source.StartActivity(name, kind, default(ActivityContext));
    }

    /// <summary>调用方已保存 CorrelationId 时，用于跨队列/跨进程恢复同一条 trace。</summary>
    public static ActivityContext? ParentContextFor(string? correlationId)
    {
        if (Activity.Current is { } current && current.Context != default) return current.Context;
        return TryCorrelationContext(correlationId, out var context) ? context : null;
    }

    /// <summary>已持久化的 CorrelationId 优先于当前执行线程上的 Activity，用于跨进程/队列恢复。</summary>
    public static ActivityContext? ContextForCorrelation(string? correlationId)
    {
        if (TryCorrelationContext(correlationId, out var context)) return context;
        return Activity.Current is { } current && current.Context != default ? current.Context : null;
    }

    public static bool TryCorrelationContext(string? correlationId, out ActivityContext context)
    {
        context = default;
        if (string.IsNullOrWhiteSpace(correlationId)) return false;
        var id = correlationId.Trim();
        if (id.Length != 32) return false;
        try
        {
            var traceId = ActivityTraceId.CreateFromString(id.AsSpan());
            if (traceId == default) return false;
            // 跨进程/跨持久化队列只保存了 TraceId（CorrelationId），没有原始 SpanId。
            // 用随机 SpanId 建立同 TraceId 的远端父上下文，保证链路分组不中断。
            context = new ActivityContext(traceId, ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded, isRemote: true);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
