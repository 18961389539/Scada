using System.Globalization;
using Microsoft.Extensions.Options;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Server.Auth;
using Scada.Server.External;

namespace Scada.Server.Services;

/// <summary>成本限制的任务分区。各分区独立限额，互不挤占。</summary>
public enum CostLane
{
    Ai,
    History,
    Export,
    Report,
    Script,
    Analysis,
}

/// <summary>任务优先级：高优先级可占用预留槽位，等待队列按 High → Normal → Low 放行。</summary>
public enum CostTaskPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
}

/// <summary>资源限制拒绝的稳定错误码（HTTP ProblemDetails 的 code 字段）。</summary>
public static class CostLimitCodes
{
    public const string UserConcurrency = "user_concurrency_limit";
    public const string SiteConcurrency = "site_concurrency_limit";
    public const string LaneConcurrency = "lane_concurrency_limit";
    public const string DailyQuota = "daily_quota_exceeded";
    public const string QueueLimit = "queue_limit_exceeded";
    public const string PriorityDeferred = "priority_deferred";
    public const string TimeBudget = "time_budget_exceeded";
    public const string OutputLimit = "output_limit_exceeded";
    public const string RowLimit = "row_limit_exceeded";
    public const string RangeLimit = "range_limit_exceeded";
    public const string MemoryBudget = "memory_budget_exceeded";
    public const string CpuTimeLimit = "cpu_time_limit";
    public const string MemoryLimit = "memory_limit";
}

public sealed record CostDenial(string Code, string Message, CostLane Lane, string Scope, int Limit, int Active, int RetryAfterSeconds);

public sealed class CostLimitExceededException(CostDenial denial) : Exception(denial.Message)
{
    public CostDenial Denial { get; } = denial;
    public string Code => Denial.Code;
}

/// <summary>一次已准入任务的租约；Dispose 时归还分区/站点/用户并发计数。</summary>
public sealed class CostTaskLease : IDisposable
{
    private readonly CostControlService _owner;
    private int _released;

    internal CostTaskLease(CostControlService owner, CostLane lane, string userKey, CostTaskPriority priority)
    {
        _owner = owner;
        Lane = lane;
        UserKey = userKey;
        Priority = priority;
    }

    public CostLane Lane { get; }
    public string UserKey { get; }
    public CostTaskPriority Priority { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0) _owner.Release(Lane, UserKey);
    }
}

public sealed record CostLaneSnapshot(string Lane, int Limit, int Active, long Admitted, long Rejected, long TimedOut, long Completed);

public sealed record CostUserActiveSnapshot(string UserKey, int Active);

public sealed record CostQuotaUserSnapshot(string UserKey, int Tasks, int AiCalls);

public sealed record CostRejectionSnapshot(long Ts, string Lane, string UserKey, string Code, string Scope, int Limit, int Active, string Message);

public sealed record CostControlSnapshot(
    long Ts,
    int SiteLimit,
    int SiteActive,
    int SiteNormalLimit,
    int ReservedForHigh,
    int UserMaxConcurrent,
    IReadOnlyList<CostLaneSnapshot> Lanes,
    IReadOnlyList<CostUserActiveSnapshot> Users,
    string QuotaDate,
    IReadOnlyList<CostQuotaUserSnapshot> Quota,
    IReadOnlyList<CostRejectionSnapshot> RecentRejections,
    long Admitted,
    long Rejected,
    long TimedOut,
    long Completed);

/// <summary>
/// 成本限制统一准入器：单用户并发、单站点并发、分区并发、任务优先级、每日任务/AI 配额。
/// 实时采集、实时画面、报警分页与控制链路不经过本服务，因此任何 AI/脚本/导出/历史任务
/// 无论饱和或超限都不会拖慢实时采集与控制。
/// </summary>
public sealed class CostControlService
{
    private sealed class LaneState
    {
        public int Limit;
        public int Active;
        public long Admitted;
        public long Rejected;
        public long TimedOut;
        public long Completed;
    }

    private const int MaxRecentRejections = 50;

    private readonly CostControlOptions _options;
    private readonly object _gate = new();
    private readonly Dictionary<CostLane, LaneState> _lanes = new();
    private readonly Dictionary<string, int> _userActive = new(StringComparer.Ordinal);
    private readonly int[] _waiting = new int[3];
    private readonly CostQuotaStore _quota;
    private readonly Queue<CostRejectionSnapshot> _recentRejections = new();
    private int _siteActive;
    private long _admitted;
    private long _rejected;
    private long _timedOut;
    private long _completed;

    public CostControlService(IOptions<CostControlOptions> options, IOptions<ScadaSettings>? scada = null)
    {
        _options = options.Value;
        foreach (var lane in Enum.GetValues<CostLane>())
            _lanes[lane] = new LaneState { Limit = _options.LaneLimit(lane) };
        var quotaPath = !string.IsNullOrWhiteSpace(_options.QuotaStatePath) ? _options.QuotaStatePath : null;
        if (quotaPath is null && scada is not null)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(scada.Value.ConfigDbPath));
            if (!string.IsNullOrEmpty(dir)) quotaPath = Path.Combine(dir, "cost-control", "quotas.json");
        }
        _quota = new CostQuotaStore(quotaPath);
    }

    public CostControlOptions Options => _options;
    public string QuotaDate => _quota.Day;

    public static string LaneKey(CostLane lane) => lane switch
    {
        CostLane.Ai => "ai",
        CostLane.History => "history",
        CostLane.Export => "export",
        CostLane.Report => "report",
        CostLane.Script => "script",
        CostLane.Analysis => "analysis",
        _ => "unknown"
    };

    public static string LaneLabel(CostLane lane) => lane switch
    {
        CostLane.Ai => "AI 查询",
        CostLane.History => "历史查询",
        CostLane.Export => "报表导出",
        CostLane.Report => "报表生成",
        CostLane.Script => "脚本执行",
        CostLane.Analysis => "分析查询",
        _ => "重型任务"
    };

    /// <summary>尝试立即准入；不排队。被拒绝时返回明确错误码与文案。</summary>
    public bool TryAcquire(CostLane lane, string userKey, CostTaskPriority priority, out CostTaskLease lease, out CostDenial? denial)
    {
        lock (_gate)
        {
            var ok = TryAcquireCore(lane, userKey, priority, true, out lease, out denial);
            if (!ok) RecordRejectionCore(lane, userKey, denial!);
            return ok;
        }
    }

    /// <summary>后台任务准入：槽位不足时按优先级等待（高优先级先放行）；配额耗尽立即失败。</summary>
    /// <param name="consumeQuota">false 表示配额已在入队时扣减（后台作业），此处只做并发准入。</param>
    public async Task<CostTaskLease> AcquireAsync(CostLane lane, string userKey, CostTaskPriority priority, CancellationToken ct = default, bool consumeQuota = true)
    {
        // 整个等待期间都登记在 _waiting 里，低优先级尝试看到更高优先级的等待者会主动让行。
        lock (_gate) _waiting[(int)priority]++;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    if (TryAcquireCore(lane, userKey, priority, consumeQuota, out var lease, out var denial)) return lease;
                    if (denial!.Code is CostLimitCodes.DailyQuota)
                    {
                        RecordRejectionCore(lane, userKey, denial);
                        throw new CostLimitExceededException(denial);
                    }
                }
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_gate) _waiting[(int)priority]--;
        }
    }

    /// <summary>只检查/消费一次配额（不占用并发槽位），用于入队型任务（AI 诊断作业、后台历史作业）。</summary>
    public bool TryConsumeQuota(CostLane lane, string userKey, out CostDenial? denial)
    {
        lock (_gate)
        {
            denial = null;
            if (_quota.TryConsume(userKey, lane == CostLane.Ai, _options.UserDailyTaskQuota, _options.UserDailyAiQuota,
                    out var used, out var limit, out var aiExceeded)) return true;
            var message = aiExceeded
                ? $"今日 AI 调用配额已用尽（{used}/{limit}），请明日再试；实时采集与控制不受影响"
                : $"今日任务配额已用尽（{used}/{limit}），请明日再试；实时采集与控制不受影响";
            denial = new CostDenial(CostLimitCodes.DailyQuota, message, lane, "user", limit, used,
                Math.Clamp(_options.RetryAfterSeconds, 1, 300));
            RecordRejectionCore(lane, userKey, denial);
            return false;
        }
    }

    public void RecordTimeout(CostLane lane)
    {
        lock (_gate)
        {
            _lanes[lane].TimedOut++;
            _timedOut++;
        }
    }

    /// <summary>按分辨率估算源数据行数（Raw 按 1Hz 保守估计），用于决定是否转后台作业。</summary>
    public long EstimateHistorySourceRows(int tagCount, long fromMs, long toMs, HistoryResolution resolution)
    {
        var span = Math.Max(0, toMs - fromMs);
        var perTag = resolution switch
        {
            HistoryResolution.Raw => span / 1000,
            HistoryResolution.FiveMinute => span / 300_000,
            HistoryResolution.Hour => span / 3_600_000,
            _ => span / 300_000
        };
        return Math.Max(1, perTag) * Math.Max(1, tagCount);
    }

    /// <summary>大范围历史查询自动转后台任务：跨度超过阈值天数或估算源行数超过阈值。</summary>
    public bool ShouldRunHistoryInBackground(int tagCount, long fromMs, long toMs, HistoryResolution resolution)
    {
        if (_options.HistoryBackgroundThresholdDays > 0
            && toMs - fromMs > (long)TimeSpan.FromDays(_options.HistoryBackgroundThresholdDays).TotalMilliseconds) return true;
        return _options.HistoryBackgroundThresholdRows > 0
            && EstimateHistorySourceRows(tagCount, fromMs, toMs, resolution) > _options.HistoryBackgroundThresholdRows;
    }

    public CostControlSnapshot Snapshot()
    {
        lock (_gate)
        {
            var quota = _quota.Snapshot().Select(x => new CostQuotaUserSnapshot(x.UserKey, x.Tasks, x.AiCalls)).ToArray();
            var normalLimit = Math.Max(1, _options.NormalizedSiteLimit - _options.NormalizedReservedSlots);
            return new CostControlSnapshot(
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                _options.NormalizedSiteLimit,
                _siteActive,
                normalLimit,
                _options.NormalizedReservedSlots,
                _options.NormalizedUserLimit,
                _lanes.OrderBy(pair => pair.Key).Select(pair => new CostLaneSnapshot(
                    LaneKey(pair.Key), pair.Value.Limit, pair.Value.Active, pair.Value.Admitted,
                    pair.Value.Rejected, pair.Value.TimedOut, pair.Value.Completed)).ToArray(),
                _userActive.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => new CostUserActiveSnapshot(pair.Key, pair.Value)).ToArray(),
                _quota.Day,
                quota,
                _recentRejections.Reverse().ToArray(),
                _admitted, _rejected, _timedOut, _completed);
        }
    }

    internal void Release(CostLane lane, string userKey)
    {
        lock (_gate)
        {
            var state = _lanes[lane];
            if (state.Active > 0) state.Active--;
            if (_siteActive > 0) _siteActive--;
            if (_userActive.TryGetValue(userKey, out var count))
            {
                if (count <= 1) _userActive.Remove(userKey);
                else _userActive[userKey] = count - 1;
            }
            state.Completed++;
            _completed++;
        }
    }

    private bool TryAcquireCore(CostLane lane, string userKey, CostTaskPriority priority, bool consumeQuota, out CostTaskLease lease, out CostDenial? denial)
    {
        lease = null!;
        denial = null;
        if (string.IsNullOrWhiteSpace(userKey)) userKey = "anonymous";
        var retryAfter = Math.Clamp(_options.RetryAfterSeconds, 1, 300);
        var laneState = _lanes[lane];
        var userLimit = _options.NormalizedUserLimit;

        // 1) 单用户并发上限
        var userActive = _userActive.GetValueOrDefault(userKey);
        if (userActive >= userLimit)
        {
            denial = new CostDenial(CostLimitCodes.UserConcurrency,
                $"单用户并发已达上限（{userActive}/{userLimit}），请等待当前任务完成后再试；实时采集与控制不受影响",
                lane, "user", userLimit, userActive, retryAfter);
            return false;
        }

        // 2) 优先级：存在更高优先级等待者时，低优先级任务让行（仅后台队列会注册等待）。
        if (priority < CostTaskPriority.High)
        {
            var higherWaiting = 0;
            for (var p = (int)priority + 1; p <= (int)CostTaskPriority.High; p++) higherWaiting += _waiting[p];
            if (higherWaiting > 0)
            {
                denial = new CostDenial(CostLimitCodes.PriorityDeferred, "高优先级任务正在排队，当前后台任务暂缓启动",
                    lane, "priority", 1, 0, 1);
                return false;
            }
        }

        // 3) 分区并发上限
        if (laneState.Active >= laneState.Limit)
        {
            denial = new CostDenial(CostLimitCodes.LaneConcurrency,
                $"{LaneLabel(lane)}并发已达上限（{laneState.Active}/{laneState.Limit}），请稍后重试；实时采集与控制不受影响",
                lane, "lane", laneState.Limit, laneState.Active, retryAfter);
            return false;
        }

        // 4) 单站点并发上限：High 可用全部槽位，Normal/Low 不能占用预留槽位。
        var siteLimit = _options.NormalizedSiteLimit;
        var normalLimit = Math.Max(1, siteLimit - _options.NormalizedReservedSlots);
        var allowedSite = priority == CostTaskPriority.High ? siteLimit : normalLimit;
        if (_siteActive >= allowedSite)
        {
            denial = new CostDenial(CostLimitCodes.SiteConcurrency,
                $"站点重型任务并发已达上限（{_siteActive}/{allowedSite}），请稍后重试；实时采集与控制不受影响",
                lane, "site", allowedSite, _siteActive, retryAfter);
            return false;
        }

        // 5) 每日任务/AI 配额（准入时消费；并发被拒绝的请求不扣配额）。
        if (consumeQuota && !_quota.TryConsume(userKey, lane == CostLane.Ai, _options.UserDailyTaskQuota, _options.UserDailyAiQuota,
                out var used, out var limit, out var aiExceeded))
        {
            var message = aiExceeded
                ? $"今日 AI 调用配额已用尽（{used}/{limit}），请明日再试；实时采集与控制不受影响"
                : $"今日任务配额已用尽（{used}/{limit}），请明日再试；实时采集与控制不受影响";
            denial = new CostDenial(CostLimitCodes.DailyQuota, message, lane, "user", limit, used, retryAfter);
            return false;
        }

        laneState.Active++;
        laneState.Admitted++;
        _siteActive++;
        _userActive[userKey] = userActive + 1;
        _admitted++;
        lease = new CostTaskLease(this, lane, userKey, priority);
        return true;
    }

    private void RecordRejectionCore(CostLane lane, string userKey, CostDenial denial)
    {
        _lanes[lane].Rejected++;
        _rejected++;
        _recentRejections.Enqueue(new CostRejectionSnapshot(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), LaneKey(lane), userKey, denial.Code,
            denial.Scope, denial.Limit, denial.Active, denial.Message));
        while (_recentRejections.Count > MaxRecentRejections) _recentRejections.Dequeue();
    }
}

/// <summary>调用方身份键：API 密钥按密钥 ID、登录用户按用户 ID、匿名按来源地址分桶。</summary>
public static class CostControlIdentity
{
    public static string Resolve(HttpContext http)
    {
        if (http.GetExternalKey() is { } key) return "apikey:" + key.Id.ToString(CultureInfo.InvariantCulture);
        if (http.User.GetUserId() is int userId) return "user:" + userId.ToString(CultureInfo.InvariantCulture);
        var ip = http.Connection.RemoteIpAddress?.ToString();
        return string.IsNullOrEmpty(ip) ? "anonymous" : "ip:" + ip;
    }
}