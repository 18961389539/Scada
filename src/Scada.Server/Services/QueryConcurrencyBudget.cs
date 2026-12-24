using System.Globalization;
using Microsoft.Extensions.Options;
using Scada.Server.Endpoints;

namespace Scada.Server.Services;

/// <summary>重型查询并发预算分区：MES 大查询与文件导出互不挤占，也不进入控制/实时请求路径。</summary>
public enum QueryBudgetLane
{
    Mes,
    Export,
}

public sealed class QueryBudgetOptions
{
    public const string SectionName = "QueryBudget";

    public int MesMaxConcurrent { get; set; } = 2;
    public int ExportMaxConcurrent { get; set; } = 1;
    public int MesTimeoutSeconds { get; set; } = 30;
    public int ExportTimeoutSeconds { get; set; } = 120;
    public int RetryAfterSeconds { get; set; } = 5;
}

public sealed record QueryBudgetSnapshot(string Lane, int Limit, int Active, long Rejected, long TimedOut, long Completed, int RetryAfterSeconds);

public sealed class QueryBudgetExceededException(QueryBudgetLane lane, int limit, int retryAfterSeconds)
    : Exception($"{QueryConcurrencyBudget.LaneName(lane)} query concurrency budget is full ({limit}/{limit}).")
{
    public QueryBudgetLane Lane { get; } = lane;
    public int Limit { get; } = limit;
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}

public sealed class QueryBudgetTimeoutException(QueryBudgetLane lane, int timeoutSeconds)
    : TimeoutException($"{QueryConcurrencyBudget.LaneName(lane)} query exceeded its {timeoutSeconds}s execution budget.")
{
    public QueryBudgetLane Lane { get; } = lane;
    public int TimeoutSeconds { get; } = timeoutSeconds;
}

public sealed class QueryBudgetLease : IDisposable
{
    private readonly SemaphoreSlim _slots;
    private int _released;

    internal QueryBudgetLease(SemaphoreSlim slots, QueryBudgetLane lane)
    {
        _slots = slots;
        Lane = lane;
    }

    public QueryBudgetLane Lane { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0) _slots.Release();
    }
}

/// <summary>
/// 进程内命名并发信号量：MES 大查询与导出各有独立槽位与超时预算。
/// 槽位满时立即拒绝（不排队），避免重查询在请求线程上堆积并拖慢操作员实时画面和控制命令。
/// </summary>
public sealed class QueryConcurrencyBudget : IDisposable
{
    private sealed class LaneState(SemaphoreSlim slots, int limit, int timeoutSeconds)
    {
        public SemaphoreSlim Slots { get; } = slots;
        public int Limit { get; } = limit;
        public int TimeoutSeconds { get; } = timeoutSeconds;
        public long Rejected;
        public long TimedOut;
        public long Completed;
    }

    private readonly QueryBudgetOptions _options;
    private readonly LaneState _mes;
    private readonly LaneState _export;

    public QueryConcurrencyBudget(IOptions<QueryBudgetOptions> options)
    {
        _options = options.Value;
        var mesLimit = Math.Clamp(_options.MesMaxConcurrent, 1, 64);
        var exportLimit = Math.Clamp(_options.ExportMaxConcurrent, 1, 32);
        _mes = new LaneState(new SemaphoreSlim(mesLimit, mesLimit), mesLimit, Math.Clamp(_options.MesTimeoutSeconds, 1, 600));
        _export = new LaneState(new SemaphoreSlim(exportLimit, exportLimit), exportLimit, Math.Clamp(_options.ExportTimeoutSeconds, 1, 1800));
    }

    public static string LaneName(QueryBudgetLane lane) => lane == QueryBudgetLane.Mes ? "mes" : "export";

    public int TimeoutSeconds(QueryBudgetLane lane) => State(lane).TimeoutSeconds;

    public QueryBudgetSnapshot Snapshot(QueryBudgetLane lane)
    {
        var state = State(lane);
        return new QueryBudgetSnapshot(
            LaneName(lane),
            state.Limit,
            state.Limit - state.Slots.CurrentCount,
            Interlocked.Read(ref state.Rejected),
            Interlocked.Read(ref state.TimedOut),
            Interlocked.Read(ref state.Completed),
            Math.Clamp(_options.RetryAfterSeconds, 1, 300));
    }

    public bool TryAcquire(QueryBudgetLane lane, out QueryBudgetLease lease)
    {
        var state = State(lane);
        if (state.Slots.Wait(0))
        {
            lease = new QueryBudgetLease(state.Slots, lane);
            return true;
        }

        Interlocked.Increment(ref state.Rejected);
        lease = null!;
        return false;
    }

    public QueryBudgetLease Acquire(QueryBudgetLane lane)
    {
        if (TryAcquire(lane, out var lease)) return lease;
        var snapshot = Snapshot(lane);
        throw new QueryBudgetExceededException(lane, snapshot.Limit, snapshot.RetryAfterSeconds);
    }

    public async Task<T> RunAsync<T>(QueryBudgetLane lane, Func<CancellationToken, Task<T>> query, CancellationToken ct)
    {
        using var lease = Acquire(lane);
        var state = State(lane);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(state.TimeoutSeconds));
        try
        {
            var result = await query(timeout.Token);
            Interlocked.Increment(ref state.Completed);
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            Interlocked.Increment(ref state.TimedOut);
            throw new QueryBudgetTimeoutException(lane, state.TimeoutSeconds);
        }
    }

    private LaneState State(QueryBudgetLane lane) => lane switch
    {
        QueryBudgetLane.Mes => _mes,
        QueryBudgetLane.Export => _export,
        _ => throw new ArgumentOutOfRangeException(nameof(lane), lane, "Unknown query budget lane.")
    };

    public void Dispose()
    {
        _mes.Slots.Dispose();
        _export.Slots.Dispose();
    }
}

public sealed record QueryBudgetMetadata(QueryBudgetLane Lane);

/// <summary>端点过滤器：按分区占用并发槽位，满时返回 503 ProblemDetails + Retry-After；不触碰实时/控制端点。</summary>
public sealed class QueryBudgetFilter(QueryBudgetLane lane) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var budget = http.RequestServices.GetRequiredService<QueryConcurrencyBudget>();
        if (!budget.TryAcquire(lane, out var lease))
        {
            var snapshot = budget.Snapshot(lane);
            var message = lane == QueryBudgetLane.Mes
                ? $"MES 查询并发预算已满（{snapshot.Active}/{snapshot.Limit}），请稍后重试；实时画面与控制请求不受影响"
                : $"导出并发预算已满（{snapshot.Active}/{snapshot.Limit}），请稍后重试；实时画面与控制请求不受影响";
            http.Response.Headers.RetryAfter = snapshot.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            http.Response.Headers["X-Scada-Query-Budget"] = QueryConcurrencyBudget.LaneName(lane);
            return ApiProblem.ServiceUnavailable(
                message,
                "query_budget_exhausted",
                ("lane", QueryConcurrencyBudget.LaneName(lane)),
                ("limit", snapshot.Limit),
                ("active", snapshot.Active),
                ("retryAfterSeconds", snapshot.RetryAfterSeconds));
        }

        try
        {
            // 评审项 09：在分区预算之内再施加单用户/单站点并发与每日任务配额。
            // 实时画面、报警分页与控制链路不经过该过滤器，因此无论这里如何饱和都不受影响。
            var cost = http.RequestServices.GetRequiredService<CostControlService>();
            var costLane = lane == QueryBudgetLane.Export ? CostLane.Export : CostLane.Analysis;
            if (!cost.TryAcquire(costLane, CostControlIdentity.Resolve(http), CostTaskPriority.Normal, out var costLease, out var denial))
                return CostControlHttp.Problem(denial!, http.Response);
            try
            {
                return await next(context);
            }
            finally
            {
                costLease.Dispose();
            }
        }
        finally
        {
            lease.Dispose();
        }
    }
}

public static class QueryBudgetEndpointExtensions
{
    public static RouteHandlerBuilder WithQueryBudget(this RouteHandlerBuilder builder, QueryBudgetLane lane) =>
        builder.WithMetadata(new QueryBudgetMetadata(lane)).AddEndpointFilter(new QueryBudgetFilter(lane));

    public static RouteGroupBuilder WithQueryBudget(this RouteGroupBuilder builder, QueryBudgetLane lane) =>
        builder.WithMetadata(new QueryBudgetMetadata(lane)).AddEndpointFilter(new QueryBudgetFilter(lane));
}