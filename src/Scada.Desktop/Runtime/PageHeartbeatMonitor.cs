namespace Scada.Desktop.Runtime;

/// <summary>当前进程内发生过的页面心跳超时诊断结果。</summary>
internal sealed class PageProbeData
{
    [System.Text.Json.Serialization.JsonPropertyName("ok")] public bool Ok { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("route")] public string? Route { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("hub")] public string? HubState { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("vis")] public string? Visibility { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("subs")] public int ServerSubscribed { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("req")] public int Requested { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("blocked")] public int BlockedSubmissions { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("t")] public long PageTimeMs { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("err")] public string? Error { get; set; }
}

internal enum PageHeartbeatResult
{
    /// <summary>正常响应。</summary>
    Healthy,
    /// <summary>单次未在时限内响应，尚未达到超时判定阈值。</summary>
    Missed,
    /// <summary>连续未响应达到阈值，判定为页面卡死/心跳超时。</summary>
    TimedOut,
    /// <summary>超时后重新收到响应。</summary>
    Restored
}

/// <summary>
/// 页面心跳脚本与判定。心跳通过 ExecuteScriptAsync 在渲染进程里执行并读取
/// location/hub 诊断，不依赖页面主动 postMessage，因此渲染进程卡死时表现为无响应（超时）。
/// </summary>
internal static class PageHeartbeatScript
{
    public const int IntervalMs = 5_000;
    public const int ProbeTimeoutMs = 4_000;

    public static string Build() =>
        "(function(){try{"
        + "var d=(typeof window.__scadaHubDiagnostics==='function')?window.__scadaHubDiagnostics():null;"
        + "var g=window.__scadaDesktopRecoveryGuard||null;"
        + "return JSON.stringify({ok:true,route:String(location.pathname||'')+String(location.search||'')+String(location.hash||''),"
        + "hub:d?String(d.state||''):null,subs:d?(Number(d.serverSubscribedCount)||0):0,req:d?(Number(d.tagSubscriptionCount)||0):0,"
        + "blocked:g?(Number(g.blocked)||0):0,vis:String(document.visibilityState||''),t:Date.now()});"
        + "}catch(e){return JSON.stringify({ok:true,route:String(location.pathname||''),err:String(e&&e.message||e)});}})()";

    /// <summary>解析 ExecuteScriptAsync 的返回值（JSON 字符串字面量，内容为心跳 JSON）。</summary>
    public static PageProbeData? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (trimmed is "null" or "undefined") return null;
        try
        {
            if (trimmed.StartsWith('"'))
            {
                var inner = System.Text.Json.JsonSerializer.Deserialize<string>(trimmed);
                if (string.IsNullOrWhiteSpace(inner)) return null;
                return System.Text.Json.JsonSerializer.Deserialize<PageProbeData>(inner, JsonOptions);
            }
            return System.Text.Json.JsonSerializer.Deserialize<PageProbeData>(trimmed, JsonOptions);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new(System.Text.Json.JsonSerializerDefaults.Web);
}

/// <summary>
/// 页面心跳跟踪器：记录最近成功时间、延迟、连续未响应次数；连续超过阈值判定页面异常。
/// 纯逻辑，不访问 WebView，可用虚拟时钟直接测试。
/// </summary>
internal sealed class PageHeartbeatTracker
{
    private readonly int _timeoutThreshold;

    public PageHeartbeatTracker(int timeoutThreshold = 2)
    {
        _timeoutThreshold = Math.Max(1, timeoutThreshold);
    }

    public DateTime? LastAttemptUtc { get; private set; }
    public DateTime? LastSuccessUtc { get; private set; }
    public long? LastLatencyMs { get; private set; }
    public int ConsecutiveTimeouts { get; private set; }
    public int TotalTimeouts { get; private set; }
    public bool IsTimedOut { get; private set; }
    public PageProbeData? LastData { get; private set; }

    public PageHeartbeatResult RecordSuccess(DateTime utcNow, PageProbeData data, long latencyMs)
    {
        LastAttemptUtc = utcNow;
        LastSuccessUtc = utcNow;
        LastLatencyMs = Math.Max(0, latencyMs);
        ConsecutiveTimeouts = 0;
        LastData = data;
        if (IsTimedOut)
        {
            IsTimedOut = false;
            return PageHeartbeatResult.Restored;
        }
        return PageHeartbeatResult.Healthy;
    }

    public PageHeartbeatResult RecordTimeout(DateTime utcNow, long elapsedMs)
    {
        LastAttemptUtc = utcNow;
        ConsecutiveTimeouts++;
        TotalTimeouts++;
        if (ConsecutiveTimeouts >= _timeoutThreshold)
        {
            IsTimedOut = true;
            return PageHeartbeatResult.TimedOut;
        }
        return PageHeartbeatResult.Missed;
    }

    /// <summary>发起恢复前清零连续计数，使恢复后的页面重新累计；历史超时总数保留用于诊断。</summary>
    public void ResetAfterRecovery()
    {
        ConsecutiveTimeouts = 0;
        IsTimedOut = false;
    }

    /// <summary>用于覆盖层与诊断清单的超时说明：最后一次成功时间、连续超时次数、页面内已知状态。</summary>
    public string DescribeTimeout(TimeSpan probeTimeout)
    {
        var lastOk = LastSuccessUtc is { } ok ? ok.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "尚无成功记录";
        var route = string.IsNullOrWhiteSpace(LastData?.Route) ? "未知" : LastData!.Route!;
        var hub = string.IsNullOrWhiteSpace(LastData?.HubState) ? "未知" : LastData!.HubState!;
        return $"页面心跳连续 {ConsecutiveTimeouts} 次超过 {Math.Max(1, (int)probeTimeout.TotalSeconds)} 秒未响应（最后成功：{lastOk}，页面 {route}，实时连接 {hub}）";
    }
}