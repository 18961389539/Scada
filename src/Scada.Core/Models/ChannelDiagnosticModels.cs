namespace Scada.Core.Models;

/// <summary>
/// 共享通道的总线级观测快照。
///
/// 共享总线上真正的稀缺资源是「链路占用时间」而不是连接数：一条 9600 波特率的 RS-485
/// 每秒只能承载有限个事务，任何成员读得过久都会摊薄其它成员的采样周期。
/// 因此这里统计的是排队与占用，而不是吞吐——运维要回答的是「谁在吃总线、吃了多少、有没有人排队、
/// 超时的时间主要花在谁身上，以及各扫描周期档位实际跑出了多少延迟」。
/// </summary>
/// <param name="Name">通道名。采集引擎不加载通道主数据，由接口层补齐。</param>
/// <param name="Protocol">通道协议，同样由接口层补齐。</param>
/// <param name="Endpoint">端点指纹（协议 + 主机端口或串口参数），端点变了就是另一条链路。</param>
/// <param name="Observed">本采集节点是否有这条通道的运行实例。为 false 时所有指标都没有观测依据，
/// 不能把全零当成“实测为零”。</param>
/// <param name="Observer">产生观测的采集节点名。</param>
/// <param name="BusyPercent">自链路建立以来，被事务占用的时间占比。</param>
/// <param name="SlowQueues">排队超过 <see cref="BusPolicies.SlowQueueMs"/> 的事务数，即总线争用次数。</param>
/// <param name="TopTimeoutContributor">超时占用总线时间最多的成员；还没有超时事务时为 null。</param>
/// <param name="ScanCycles">按扫描周期（每台设备每个测点档位的有效采集周期，毫秒）分组的实际读取延迟；
/// 没有运行中的采集任务或尚无采样时为 null。</param>
public sealed record ChannelStatistics(
    int ChannelId,
    string Name,
    string Protocol,
    string Endpoint,
    bool Observed,
    string Observer,
    bool Connected,
    int Connections,
    int LeaseCount,
    long Transactions,
    double BusyPercent,
    double WaitAvgMs,
    double WaitMaxMs,
    long SlowQueues,
    string? LastError,
    long CapturedTs,
    IReadOnlyList<ChannelMemberStatistics> Members,
    ChannelTimeoutContributor? TopTimeoutContributor = null,
    IReadOnlyList<ChannelScanCycleLatency>? ScanCycles = null,
    ChannelLoadForecast? LoadForecast = null);

/// <summary>通道上单个成员设备对总线的占用。</summary>
/// <param name="BusySharePercent">该成员占用时间占整条总线事务时间的比例，用来定位「谁把总线吃满了」。</param>
/// <param name="WaitAvgMs">该成员每次事务平均排队时长；持续上升说明总线已经过载。</param>
/// <param name="Timeouts">该成员判定为超时的事务数（异常类型或消息归类为超时，含响应超时）。</param>
/// <param name="TimeoutMs">该成员超时事务累计占用的总线时间；它衡量「超时把总线拖住了多久」。</param>
/// <param name="BusyAvgMs">该成员单次事务平均占用总线时长（排队之外的链路时间），用来区分「自身读得慢」与「在排队」。</param>
/// <param name="BusyMaxMs">该成员单次事务最长占用总线时长。</param>
public sealed record ChannelMemberStatistics(
    int DeviceId,
    string DeviceName,
    int Station,
    long Transactions,
    long SlowQueues,
    long Failures,
    double WaitAvgMs,
    double WaitMaxMs,
    double BusyMs,
    double BusySharePercent,
    long LastTransactionTs,
    long Timeouts = 0,
    double TimeoutMs = 0,
    double BusyAvgMs = 0,
    double BusyMaxMs = 0);

/// <summary>超时贡献最大的设备：按超时事务占用的总线时间排序，并列时取超时次数更多者。</summary>
/// <param name="TimeoutSharePercent">该设备超时占用时间占通道全部超时占用时间的比例。</param>
/// <param name="BusySharePercent">该设备事务占用时间占通道全部事务占用时间的比例。</param>
public sealed record ChannelTimeoutContributor(
    int DeviceId,
    string DeviceName,
    int Station,
    long Timeouts,
    double TimeoutMs,
    double TimeoutSharePercent,
    double BusySharePercent);

/// <summary>某个扫描周期档位（毫秒）下各设备的实际读取延迟分组。</summary>
/// <param name="IntervalMs">该组的有效扫描周期（毫秒）。</param>
/// <param name="DeviceCount">该档位上的设备数。</param>
/// <param name="Samples">最近窗口内的读取样本数（每档每设备最多保留 120 条，与采集诊断同口径）。</param>
/// <param name="Failures">样本中读取失败的次数。</param>
/// <param name="AvgMs">该档位实测读取耗时平均值。</param>
/// <param name="P95Ms">该档位实测读取耗时 P95。</param>
/// <param name="MaxMs">该档位实测读取耗时最大值。</param>
/// <param name="Members">该档位下逐设备的实际延迟，按 P95 降序。</param>
public sealed record ChannelScanCycleLatency(
    int IntervalMs,
    int DeviceCount,
    long Samples,
    long Failures,
    double AvgMs,
    double P95Ms,
    double MaxMs,
    IReadOnlyList<ChannelScanCycleMemberLatency> Members);

/// <summary>扫描周期分组内的单台设备实际读取延迟（来自采集任务最近窗口的读取样本）。</summary>
public sealed record ChannelScanCycleMemberLatency(
    int DeviceId,
    string DeviceName,
    long Samples,
    long Failures,
    double AvgMs,
    double P95Ms,
    double MaxMs);

/// <summary>
/// 扫描周期延迟分组的纯计算入口：采集器把每台设备每个档位的实测读取耗时交给这里，
/// 按周期档位聚合。集中在一处便于单元测试，也保证「按扫描周期分组」的口径只有一份。
/// </summary>
public static class ChannelScanCycleLatencyBuilder
{
    public static IReadOnlyList<ChannelScanCycleLatency> Build(IEnumerable<ChannelScanCycleLane> lanes)
    {
        var list = lanes.ToList();
        if (list.Count == 0) return [];
        return list
            .GroupBy(x => x.IntervalMs)
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                var members = group
                    .GroupBy(x => x.DeviceId)
                    .Select(device =>
                    {
                        var durations = device.SelectMany(x => x.Durations).Order().ToArray();
                        var failures = device.Sum(x => x.Failures);
                        return (Member: new ChannelScanCycleMemberLatency(device.Key, device.Select(x => x.DeviceName).FirstOrDefault() ?? $"#{device.Key}",
                            durations.LongLength, failures, Average(durations), Percentile95(durations), durations.Length == 0 ? 0 : Math.Round(durations[^1], 1)), Durations: durations);
                    })
                    .OrderByDescending(x => x.Member.P95Ms).ThenBy(x => x.Member.DeviceId)
                    .ToList();
                var all = members.SelectMany(x => x.Durations).Order().ToArray();
                return new ChannelScanCycleLatency(
                    group.Key,
                    members.Count,
                    all.LongLength,
                    members.Sum(x => x.Member.Failures),
                    Average(all),
                    Percentile95(all),
                    all.Length == 0 ? 0 : Math.Round(all[^1], 1),
                    members.Select(x => x.Member).ToList());
            })
            .ToList();
    }

    internal static double Average(double[] ordered) => ordered.Length == 0 ? 0 : Math.Round(ordered.Average(), 1);

    internal static double Percentile95(double[] ordered) => ordered.Length == 0 ? 0 : Math.Round(ordered[(int)Math.Ceiling(ordered.Length * .95) - 1], 1);
}

/// <summary>采集器交给 <see cref="ChannelScanCycleLatencyBuilder"/> 的单个设备档位延迟样本。</summary>
public sealed record ChannelScanCycleLane(int DeviceId, string DeviceName, int IntervalMs, IReadOnlyList<double> Durations, long Failures = 0);

public static class BusPolicies
{
    /// <summary>排队超过这个时长就记为一次总线争用。低于该值属于正常的调度抖动。</summary>
    public const int SlowQueueMs = 50;

    /// <summary>连接建立预算的下限：再短会把正常的 TLS/串口初始化判成超时。</summary>
    public const int MinConnectBudgetMs = 3_000;

    /// <summary>连接建立预算的上限：不可达端点的 TCP SYN 超时（Windows 约 21s）会把整条总线卡住。</summary>
    public const int MaxConnectBudgetMs = 20_000;

    /// <summary>连接预算 = 设备超时的两倍，并夹取到上下限之间。</summary>
    public static int ConnectBudgetMs(int deviceTimeoutMs) =>
        Math.Clamp(deviceTimeoutMs * 2, MinConnectBudgetMs, MaxConnectBudgetMs);
}