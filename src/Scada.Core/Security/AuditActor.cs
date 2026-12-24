using System.Runtime.CompilerServices;

namespace Scada.Core.Security;

/// <summary>
/// 一次操作的身份：谁改的、从哪来。审计行不再依赖 HttpContext，
/// 后台任务、MCP、命令行工具都能给出明确身份，而不是落成空用户名。
/// </summary>
public sealed record AuditActor(int? UserId, string UserName, string Source)
{
    public static readonly AuditActor System = new(null, "system", "system");
    public static readonly AuditActor Anonymous = new(null, "anonymous", "http");
}

/// <summary>
/// 当前异步流的审计身份与抑制开关。用 AsyncLocal 而不是 DI：
/// 拦截器是在 <c>AddDbContextFactory</c> 里构造的单例（跟着 options 走），拿不到请求作用域；
/// 而身份本来就随请求流动，AsyncLocal 正好是它的生命周期。
/// </summary>
public static class AuditContext
{
    private static readonly AsyncLocal<AuditActor?> Actor = new();
    private static readonly AsyncLocal<int> Depth = new();
    // 请求级附带的操作元数据：原因与命令号。显式参数优先，没有时由审计写入自动带上。
    private static readonly AsyncLocal<string?> Reason = new();
    private static readonly AsyncLocal<string?> CommandId = new();
    // 本次请求写进过审计发件箱：请求结束前由端点过滤器补一次内联投递。
    // AsyncLocal 直接赋新值只在被调用方可见，过滤器在 next 之后读不到；
    // 这里传的是一个可变引用，调用方与被调用方改的是同一个对象。
    private static readonly AsyncLocal<StrongBox<bool>?> PendingFlush = new();

    public static AuditActor Current => Actor.Value ?? AuditActor.System;

    public static string? CurrentReason => Reason.Value;
    public static string? CurrentCommandId => CommandId.Value;

    /// <summary>在当前异步流补充原因/命令号；离开作用域后恢复上一层的值。</summary>
    public static IDisposable WithMetadata(string? reason, string? commandId)
    {
        var previousReason = Reason.Value;
        var previousCommandId = CommandId.Value;
        if (!string.IsNullOrWhiteSpace(reason)) Reason.Value = reason.Trim();
        if (!string.IsNullOrWhiteSpace(commandId)) CommandId.Value = commandId.Trim();
        return new Restore(() =>
        {
            Reason.Value = previousReason;
            CommandId.Value = previousCommandId;
        });
    }

    /// <summary>请求级作用域：分配一个待投递标记，释放时恢复上一层的标记。</summary>
    public static IDisposable BeginRequest()
    {
        var previous = PendingFlush.Value;
        PendingFlush.Value = new StrongBox<bool>(false);
        return new Restore(() => PendingFlush.Value = previous);
    }

    public static void MarkPendingFlush()
    {
        if (PendingFlush.Value is { } box) box.Value = true;
    }

    public static bool ConsumePendingFlush()
    {
        if (PendingFlush.Value is not { Value: true } box) return false;
        box.Value = false;
        return true;
    }

    public static void ResetPendingFlush()
    {
        if (PendingFlush.Value is { } box) box.Value = false;
    }

    /// <summary>工程导入这类批量操作会一次性改动上千行，逐行写审计会淹没有效信息，也拖慢事务。</summary>
    public static bool Suppressed => Depth.Value > 0;

    public static IDisposable Begin(AuditActor actor)
    {
        var previous = Actor.Value;
        Actor.Value = actor;
        return new Restore(() => Actor.Value = previous);
    }

    public static IDisposable Suppress()
    {
        Depth.Value++;
        return new Restore(() => Depth.Value--);
    }

    private sealed class Restore(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}

/// <summary>
/// 请求级关联号：一次操作（界面/REST/TCP/MCP/脚本）在控制、审批、网关、审计之间保持同一个
/// CorrelationId，任何一次控制都能凭它把意图、结果、回执与审核串起来。
/// </summary>
public static class CorrelationContext
{
    private static readonly AsyncLocal<string?> Value = new();

    public const string HeaderName = "X-Correlation-Id";
    public const string ScadaHeaderName = "X-Scada-Correlation-Id";
    public const int MaxLength = 100;

    public static string? Current => Value.Value;

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>当前 OpenTelemetry Activity 的 W3C TraceId；没有活动时为 null。</summary>
    public static string? CurrentTraceId =>
        System.Diagnostics.Activity.Current is { } activity && activity.TraceId != default
            ? activity.TraceId.ToHexString()
            : null;

    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var value = raw.Trim();
        if (value.Length > MaxLength) value = value[..MaxLength];
        return value;
    }

    public static IDisposable With(string? correlationId)
    {
        var previous = Value.Value;
        Value.Value = Normalize(correlationId);
        return new Restore(() => Value.Value = previous);
    }

    private sealed class Restore(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
