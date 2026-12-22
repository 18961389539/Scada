using Scada.Core.Models;

namespace Scada.Gateway;

// 实时上传与历史补传的资源预算策略：中心负载越高，历史补传间隔越大、字节预算越低；
// 实时上传只受自己的 RealtimeIntervalMs 约束，不共用补传的等待时间。
public static class GatewayUploadBudgetPolicy
{
    public static double IntervalFactor(GatewayServerLoad? load) => load?.Level switch
    {
        GatewayServerLoadLevels.Overloaded => 4.0,
        GatewayServerLoadLevels.Busy => 2.0,
        _ => 1.0
    };

    public static double ByteFactor(GatewayServerLoad? load) => load?.Level switch
    {
        GatewayServerLoadLevels.Overloaded => 0.25,
        GatewayServerLoadLevels.Busy => 0.5,
        _ => 1.0
    };

    public static int EffectiveIntervalMs(GatewayUploadBudgetOptions options, GatewayServerLoad? load)
    {
        var recommended = load?.RecommendedBackfillIntervalMs ?? 0;
        var ms = Math.Max(options.BackfillIntervalMs * IntervalFactor(load), recommended);
        return (int)Math.Clamp(Math.Round(ms), 0, 600000);
    }

    public static long EffectiveBytesPerSecond(GatewayUploadBudgetOptions options, GatewayServerLoad? load)
    {
        if (options.BackfillBytesPerSecond <= 0) return 0;
        return Math.Max(1, (long)Math.Floor(options.BackfillBytesPerSecond * ByteFactor(load)));
    }

    public static GatewayUploadBudgetStatus Status(GatewayUploadBudgetOptions options, GatewayServerLoad? load, long throttledWaitMs = 0)
    {
        options.Validate();
        load ??= GatewayServerLoad.NormalDefault();
        var interval = EffectiveIntervalMs(options, load);
        var bytes = EffectiveBytesPerSecond(options, load);
        var factor = ByteFactor(load);
        var throttled = factor < 1 || interval > options.BackfillIntervalMs
            || (options.BackfillBytesPerSecond > 0 && bytes < options.BackfillBytesPerSecond);
        return new(options.RealtimeIntervalMs, options.BackfillIntervalMs, options.BackfillBytesPerSecond,
            interval, bytes, load.Level, Math.Round(load.Score, 4), factor, throttled,
            (int)Math.Round(Math.Clamp(load.RealtimeReservedRatio, 0, 1) * 100), Math.Max(0, throttledWaitMs), load.ComputedTs);
    }
}