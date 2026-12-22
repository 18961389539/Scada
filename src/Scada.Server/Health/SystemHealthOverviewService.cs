using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Auditing;
using Scada.Engine.Alarms;
using Scada.Engine.History;
using Scada.Engine.Maintenance;
using Scada.Engine.Notifications;
using Scada.Server.Services;

namespace Scada.Server.Health;

// 统一运行健康中心聚合服务。
// 每个模块独立探测、并行执行，并用独立的超时决策点隔离：即使某个探针不响应取消令牌，
// 也只是该模块返回 timeout，不会拖住其他模块。采样时间由聚合层在探针返回时打点。
public sealed class SystemHealthOverviewService(
    IEnumerable<ISystemHealthProbe> probes,
    IOptions<ScadaSettings> options)
{
    public const int MinRefreshSeconds = 1;
    public const int MaxRefreshSeconds = 300;
    public const int MinModuleTimeoutMs = 50;
    public const int MaxModuleTimeoutMs = 60_000;

    private static readonly string[] ModuleOrder =
    [
        "service", "devices", "tags", "history", "database",
        "alarms", "notifications", "control", "audit", "gateway"
    ];

    private static readonly Dictionary<string, int> OrderIndex = ModuleOrder
        .Select((module, index) => (module, index))
        .ToDictionary(x => x.module, x => x.index, StringComparer.Ordinal);

    private readonly IReadOnlyList<ISystemHealthProbe> _probes = probes.ToList();

    public int RefreshIntervalSeconds => Math.Clamp(options.Value.SystemHealthRefreshSeconds, MinRefreshSeconds, MaxRefreshSeconds);

    public int ModuleTimeoutMs => Math.Clamp(options.Value.SystemHealthModuleTimeoutMs, MinModuleTimeoutMs, MaxModuleTimeoutMs);

    public async Task<SystemHealthOverview> CollectAsync(bool includeSensitive, CancellationToken cancellationToken = default)
    {
        var timeoutMs = ModuleTimeoutMs;
        var context = new SystemHealthProbeContext(includeSensitive, ScadaTime.NowMs());
        var tasks = _probes.Select(probe => RunProbeAsync(probe, context, timeoutMs, cancellationToken)).ToArray();
        var modules = (await Task.WhenAll(tasks))
            .OrderBy(x => OrderIndex.TryGetValue(x.Module, out var index) ? index : int.MaxValue)
            .ThenBy(x => x.Module, StringComparer.Ordinal)
            .ToList();

        var issues = modules
            .SelectMany(module => module.Issues)
            .OrderBy(issue => issue.Severity == SystemHealthSeverities.Error ? 0 : 1)
            .ThenBy(issue => OrderIndex.TryGetValue(issue.Module, out var index) ? index : int.MaxValue)
            .ToList();

        var overall = modules.Any(x => x.Status is SystemHealthStatuses.Error or SystemHealthStatuses.Timeout)
            ? SystemHealthStatuses.Error
            : modules.Any(x => x.Status == SystemHealthStatuses.Warning)
                ? SystemHealthStatuses.Warning
                : SystemHealthStatuses.Ok;

        return new SystemHealthOverview(
            overall,
            ScadaTime.NowMs(),
            RefreshIntervalSeconds,
            timeoutMs,
            !includeSensitive,
            includeSensitive ? "system" : "restricted",
            modules,
            issues);
    }

    public static string DefaultDetailPath(string module, bool includeSensitive) => (module, includeSensitive) switch
    {
        ("service", true) => "/system?tab=health",
        ("service", false) => "/overview",
        ("devices", true) => "/system?tab=health",
        ("devices", false) => "/realtime",
        ("tags", _) => "/realtime",
        ("history", _) => "/trends",
        ("database", true) => "/ops",
        ("database", false) => "/trends",
        ("alarms", _) => "/alarms",
        ("notifications", true) => "/config/notifications?tab=failed",
        ("notifications", false) => "/alarms",
        ("control", _) => "/control",
        ("audit", true) => "/system?tab=logs",
        ("audit", false) => "/overview",
        ("gateway", true) => "/config/gateways",
        ("gateway", false) => "/overview",
        _ => "/overview"
    };

    private static async Task<SystemHealthModule> RunProbeAsync(
        ISystemHealthProbe probe, SystemHealthProbeContext context, int timeoutMs, CancellationToken cancellationToken)
    {
        var module = probe.Module;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var watch = Stopwatch.StartNew();
        Task<SystemHealthModule> task;
        try
        {
            task = probe.CollectAsync(context, timeoutCts.Token);
        }
        catch (Exception ex)
        {
            return FailedModule(module, context, watch.ElapsedMilliseconds, ex);
        }

        var delay = Task.Delay(timeoutMs, CancellationToken.None);
        var winner = await Task.WhenAny(task, delay);
        if (winner != task)
        {
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            timeoutCts.Cancel();
            ObserveFault(task);
            return TimedOutModule(module, context, timeoutMs, watch.ElapsedMilliseconds);
        }

        try
        {
            var result = await task;
            var sampledAt = ScadaTime.NowMs();
            var issues = result.Issues ?? [];
            if (!context.IncludeSensitive)
                issues = issues.Select(issue => issue.DiagnosticDetail is null ? issue : issue with { DiagnosticDetail = null }).ToList();
            var detail = string.IsNullOrWhiteSpace(result.DetailPath)
                ? DefaultDetailPath(module, context.IncludeSensitive)
                : result.DetailPath;
            var normalizedIssues = issues.Select(issue => issue with
            {
                Module = string.IsNullOrWhiteSpace(issue.Module) ? module : issue.Module,
                DetailPath = string.IsNullOrWhiteSpace(issue.DetailPath) ? detail : issue.DetailPath,
                DetectedAt = issue.DetectedAt > 0 ? issue.DetectedAt : sampledAt,
                DiagnosticDetail = context.IncludeSensitive ? issue.DiagnosticDetail : null
            }).ToList();
            var status = NormalizeStatus(result.Status, normalizedIssues);
            return result with
            {
                Module = module,
                Status = status,
                SampledAt = sampledAt,
                DurationMs = watch.ElapsedMilliseconds,
                TimedOut = false,
                DetailPath = detail,
                Metrics = result.Metrics ?? [],
                Issues = normalizedIssues
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TimedOutModule(module, context, timeoutMs, watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return FailedModule(module, context, watch.ElapsedMilliseconds, ex);
        }
    }

    private static string NormalizeStatus(string? status, IReadOnlyList<SystemHealthIssue> issues)
    {
        if (issues.Any(x => x.Severity == SystemHealthSeverities.Error)) return SystemHealthStatuses.Error;
        if (status is SystemHealthStatuses.Error or SystemHealthStatuses.Timeout) return SystemHealthStatuses.Error;
        if (issues.Any(x => x.Severity == SystemHealthSeverities.Warning) || status == SystemHealthStatuses.Warning) return SystemHealthStatuses.Warning;
        return SystemHealthStatuses.Ok;
    }

    private static SystemHealthModule TimedOutModule(string module, SystemHealthProbeContext context, int timeoutMs, long elapsedMs)
    {
        var now = ScadaTime.NowMs();
        var detail = DefaultDetailPath(module, context.IncludeSensitive);
        var issue = new SystemHealthIssue(
            $"{module}_timeout",
            module,
            SystemHealthSeverities.Error,
            SystemHealthIssueTexts.TimeoutTitle,
            SystemHealthIssueTexts.TimeoutCause,
            SystemHealthIssueTexts.TimeoutImpact,
            SystemHealthIssueTexts.TimeoutSuggestion,
            detail,
            now,
            context.IncludeSensitive ? $"module={module}; timeoutMs={timeoutMs}; elapsedMs={elapsedMs}" : null);
        return new SystemHealthModule(module, SystemHealthStatuses.Timeout, now, elapsedMs, true, detail, [], [issue]);
    }

    private static SystemHealthModule FailedModule(string module, SystemHealthProbeContext context, long elapsedMs, Exception ex)
    {
        var now = ScadaTime.NowMs();
        var detail = DefaultDetailPath(module, context.IncludeSensitive);
        var issue = new SystemHealthIssue(
            $"{module}_failed",
            module,
            SystemHealthSeverities.Error,
            SystemHealthIssueTexts.ErrorTitle,
            SystemHealthIssueTexts.ErrorCause,
            SystemHealthIssueTexts.ErrorImpact,
            SystemHealthIssueTexts.ErrorSuggestion,
            detail,
            now,
            context.IncludeSensitive ? $"{ex.GetType().Name}: {ex.Message}" : null);
        return new SystemHealthModule(module, SystemHealthStatuses.Error, now, elapsedMs, false, detail, [], [issue]);
    }

    private static void ObserveFault(Task task)
    {
        _ = task.ContinueWith(completed => _ = completed.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}

public static class SystemHealthOverviewServiceCollectionExtensions
{
    /// <summary>注册统一运行健康中心的聚合服务与十个内置模块探针。</summary>
    public static IServiceCollection AddScadaSystemHealthOverview(this IServiceCollection services)
    {
        services.AddSingleton<ISystemHealthProbe, ServiceHealthProbe>();
        services.AddSingleton<ISystemHealthProbe, DeviceCommHealthProbe>();
        services.AddSingleton<ISystemHealthProbe, TagAcquisitionHealthProbe>();
        services.AddSingleton<ISystemHealthProbe, HistoryHealthProbe>();
        services.AddSingleton<ISystemHealthProbe, DatabaseHealthProbe>();
        services.AddSingleton<ISystemHealthProbe>(sp => new AlarmsHealthProbe(
            sp.GetRequiredService<AlarmService>(),
            sp.GetRequiredService<AlarmFloodGuard>(),
            sp.GetService<AlarmEngine>()));
        services.AddSingleton<ISystemHealthProbe, NotificationsHealthProbe>();
        services.AddSingleton<ISystemHealthProbe, ControlHealthProbe>();
        services.AddSingleton<ISystemHealthProbe>(sp => new AuditHealthProbe(
            sp.GetRequiredService<AuditOutboxHealthState>(),
            sp.GetService<Scada.Engine.Control.ControlAuditService>()));
        services.AddSingleton<ISystemHealthProbe, GatewayHealthProbe>();
        services.AddSingleton<SystemHealthOverviewService>();
        return services;
    }
}