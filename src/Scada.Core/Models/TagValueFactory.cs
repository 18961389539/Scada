using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Models;

/// <summary>
/// 来源代次生成器：每次创建采集工作实例、计算测点引擎或计算任务运行实例时取一个代次。
/// 同一进程内严格递增，跨进程以 UTC 毫秒为基底，保证重启后新代次必然大于旧代次；
/// 旧代次的迟到样本因此永远不会覆盖新代次的当前值。
/// </summary>
public static class SourceGeneration
{
    private static long _last;

    public static long Next()
    {
        while (true)
        {
            var previous = Volatile.Read(ref _last);
            var candidate = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;
            if (candidate <= previous) candidate = previous + 1;
            if (Interlocked.CompareExchange(ref _last, candidate, previous) == previous) return candidate;
        }
    }
}

/// <summary>
/// 测点值的统一工厂：物理点、回读点、计算点与计算任务输出都从这里产出，
/// 保证 DataType/Unit/Source/Sequence/SourceGeneration 等解释与去重字段不会在某个调用点遗漏。
/// 时间用途约定：<see cref="TagValue.Ts"/> 是采样时间（系统 UTC 毫秒，用于新鲜度、历史、显示与排序）；
/// <see cref="TagValue.SourceTs"/> 是设备/协议时间（仅用于溯源与计算源时间，不参与新旧判断）。
/// </summary>
public static class TagValueFactory
{
    public const string DeviceSourcePrefix = "device:";
    public const string CalculatedTagSourcePrefix = "calc-tag:";
    public const string CalcJobSourcePrefix = "calc:";

    public static string DeviceSource(int deviceId) => $"{DeviceSourcePrefix}{deviceId}";
    public static string CalculatedTagSource(int tagId) => $"{CalculatedTagSourcePrefix}{tagId}";
    public static string CalcJobSource(int jobId) => $"{CalcJobSourcePrefix}{jobId}";

    /// <summary>物理测点的一次采集样本。</summary>
    public static TagValue DevicePoint(
        Tag tag,
        int deviceId,
        long? sourceGeneration,
        long? sequence,
        double value,
        TagQuality quality,
        long ts,
        long? sourceTs = null,
        string? error = null,
        string? text = null,
        bool simulated = false)
        => Build(tag.Id, tag.DataType, tag.Unit, DeviceSource(deviceId), sourceGeneration, sequence,
            value, quality, ts, sourceTs, error, tag.CalculationRevision, text, simulated);

    /// <summary>写命令执行后的回读样本：与物理点共享同一来源、代次、序号域与快照构造。</summary>
    public static TagValue ReadBack(
        Tag tag,
        int deviceId,
        long? sourceGeneration,
        long? sequence,
        double value,
        TagQuality quality,
        long ts,
        long? sourceTs = null,
        string? error = null,
        string? text = null,
        bool simulated = false)
        => DevicePoint(tag, deviceId, sourceGeneration, sequence, value, quality, ts, sourceTs, error, text, simulated);

    /// <summary>计算测点的输出样本（普通表达式或整份计算配置无效时的说明值）。</summary>
    public static TagValue CalculatedPoint(
        Tag tag,
        long? sourceGeneration,
        long? sequence,
        double value,
        TagQuality quality,
        long ts,
        long? sourceTs = null,
        string? error = null,
        bool simulated = false)
        => Build(tag.Id, tag.DataType, tag.Unit, CalculatedTagSource(tag.Id), sourceGeneration, sequence,
            value, quality, ts, sourceTs, error, tag.CalculationRevision, null, simulated);

    /// <summary>计算任务（累加/能耗/运行时长/脚本）的输出样本。</summary>
    public static TagValue CalcJobOutput(
        int tagId,
        int jobId,
        long? sourceGeneration,
        long? sequence,
        double value,
        TagQuality quality,
        long ts,
        long? sourceTs = null,
        string? error = null,
        bool simulated = false,
        TagDataType dataType = TagDataType.Float,
        string? unit = null)
        => Build(tagId, dataType, unit, CalcJobSource(jobId), sourceGeneration, sequence,
            value, quality, ts, sourceTs, error, null, null, simulated);

    /// <summary>
    /// 采集路径切换时把缓存里的最后一份样本标成 Uncertain：
    /// 保留原来的来源、文本与序号（质量异常时仍能定位来源），时间戳严格前进以免同毫秒被去重规则吞掉。
    /// <paramref name="generation"/> 是切换时分配的代次屏障：它大于旧路径 worker 的代次、小于新路径 worker 的代次，
    /// 旧路径在切换后才返回的迟到样本因代次更旧会被 <see cref="TagValueOrdering"/> 拒绝，不能覆盖不确定态或新路径的值。
    /// 未传时沿用上一份样本的代次（兼容不需要屏障的调用点与旧报文）。
    /// </summary>
    public static TagValue Uncertain(TagValue? previous, Tag tag, int deviceId, long ts, string? reason, long? generation = null)
    {
        var stamp = previous is null ? ts : Math.Max(ts, previous.Ts + 1);
        return new TagValue(tag.Id, previous?.Value ?? 0, TagQuality.Uncertain, stamp, previous?.SourceTs, reason,
            tag.CalculationRevision, previous?.Text, previous?.Simulated ?? false,
            previous?.DataType ?? tag.DataType, previous?.Unit ?? tag.Unit,
            previous?.Source ?? DeviceSource(deviceId), previous?.Sequence, generation ?? previous?.SourceGeneration);
    }

    private static TagValue Build(
        int tagId,
        TagDataType? dataType,
        string? unit,
        string source,
        long? sourceGeneration,
        long? sequence,
        double value,
        TagQuality quality,
        long ts,
        long? sourceTs,
        string? error,
        long? definitionRevision,
        string? text,
        bool simulated)
        => new(tagId, value, quality, ts, sourceTs, error, definitionRevision, text, simulated,
            dataType, unit, source, sequence, sourceGeneration);
}