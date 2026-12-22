using System.Globalization;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;

namespace Scada.Engine.Control;

/// <summary>
/// 控制条件（联锁许可、顺控条件、配方预检查、独立反馈）引用测点的统一数据校验。
/// 所有条件取值先经过这里：测点存在、质量为 Good、时间戳未超前、未超过有效期、非仿真（目标设备也未仿真）、数值有限。
/// 过期判定复用 <see cref="TagFreshness.StaleAfterMs"/>，与报警/对外读取同一口径，避免冻结的合格值继续参与判断。
/// </summary>
public sealed class ControlConditionValidator
{
    // 允许的时钟抖动；超过当前时间这么多即视为时间戳异常超前（与网关死信回放口径一致）。
    public const long FutureTimestampToleranceMs = 1_000;

    private readonly IConfigSnapshot _config;
    private readonly IRealtimeCache _cache;
    private readonly Func<long> _nowMs;

    public ControlConditionValidator(IConfigSnapshot config, IRealtimeCache cache, Func<long>? nowMs = null)
    {
        _config = config;
        _cache = cache;
        _nowMs = nowMs ?? ScadaTime.NowMs;
    }

    public long NowMs => _nowMs();

    /// <summary>按测点编号读取实时缓存并校验；测点不存在（例如联锁引用的测点已被删除）同样拒绝。</summary>
    public ControlConditionResult Validate(int tagId, bool allowSimulated = false)
    {
        if (!_config.TryGetTag(tagId, out var tag))
            return ControlConditionResult.Reject(tagId, null, ControlConditionFailure.TagMissing,
                $"条件引用的测点 #{tagId} 不存在或已删除，拒绝执行");
        Device? device = null;
        if (tag.DeviceId is int deviceId) _config.TryGetDevice(deviceId, out device);
        return Validate(tag, device, _cache.Get(tagId), allowSimulated, _nowMs());
    }

    public ControlConditionResult Validate(Tag tag, Device? device, TagValue? cached, bool allowSimulated = false) =>
        Validate(tag, device, cached, allowSimulated, _nowMs());

    public ControlConditionResult Validate(Tag tag, Device? device, TagValue? cached, bool allowSimulated, long nowMs)
    {
        var tagId = tag.Id;
        var name = string.IsNullOrWhiteSpace(tag.Name) ? $"#{tagId}" : tag.Name;
        var staleAfterMs = TagFreshness.StaleAfterMs(tag, device);
        var label = $"条件引用的测点「{name}」#{tagId}";

        if (cached is null)
            return ControlConditionResult.Reject(tagId, name, ControlConditionFailure.NoValue,
                $"{label} 无有效值：尚无采样值", staleAfterMs: staleAfterMs);

        if (cached.Quality != TagQuality.Good)
        {
            var failure = cached.Quality switch
            {
                TagQuality.Bad => ControlConditionFailure.QualityBad,
                TagQuality.Uncertain => ControlConditionFailure.QualityUncertain,
                _ => ControlConditionFailure.QualityUnavailable
            };
            var quality = cached.Quality switch
            {
                TagQuality.Bad => "数据质量为 Bad（质量无效）",
                TagQuality.Uncertain => "数据质量为 Uncertain（质量不确定）",
                TagQuality.CommFailure => "数据质量为 CommFailure（通讯中断）",
                _ => $"数据质量为 {cached.Quality}（质量无效）"
            };
            if (!string.IsNullOrWhiteSpace(cached.Error)) quality += $"，{cached.Error.Trim()}";
            return ControlConditionResult.Reject(tagId, name, failure,
                $"{label} 无有效值：{quality}，数据时间 {FormatTime(cached.Ts)}",
                cached.Value, cached.Ts, staleAfterMs);
        }

        var ageMs = nowMs - cached.Ts;
        if (ageMs > staleAfterMs)
        {
            var overdueMs = ageMs - staleAfterMs;
            return ControlConditionResult.Reject(tagId, name, ControlConditionFailure.Stale,
                $"{label} 数据已过期：数据时间 {FormatTime(cached.Ts)}，有效期 {staleAfterMs} 毫秒，已超时 {overdueMs} 毫秒，拒绝执行",
                cached.Value, cached.Ts, staleAfterMs);
        }

        if (cached.Ts > nowMs + FutureTimestampToleranceMs)
        {
            var aheadMs = cached.Ts - nowMs;
            return ControlConditionResult.Reject(tagId, name, ControlConditionFailure.FutureTimestamp,
                $"{label} 时间戳异常超前：数据时间 {FormatTime(cached.Ts)}，超前当前时间 {aheadMs} 毫秒，允许 {FutureTimestampToleranceMs} 毫秒，拒绝执行",
                cached.Value, cached.Ts, staleAfterMs);
        }

        if (IsSimulatedInput(cached, device) && !allowSimulated)
            return ControlConditionResult.Reject(tagId, name, ControlConditionFailure.Simulated,
                $"{label} 为仿真值，数据时间 {FormatTime(cached.Ts)}，无法判定",
                cached.Value, cached.Ts, staleAfterMs);

        if (!double.IsFinite(cached.Value))
        {
            var nonFinite = double.IsNaN(cached.Value) ? "NaN" : cached.Value > 0 ? "Infinity" : "-Infinity";
            return ControlConditionResult.Reject(tagId, name, ControlConditionFailure.NonFinite,
                $"{label} 数值无效（{nonFinite}），数据时间 {FormatTime(cached.Ts)}，拒绝执行",
                cached.Value, cached.Ts, staleAfterMs);
        }

        return ControlConditionResult.Pass(tagId, name, cached, staleAfterMs);
    }

    public static bool IsSimulatedInput(TagValue? cached, Device? device) =>
        cached is { Simulated: true } || device is { SimulationEnabled: true };

    public static string FormatTime(long ts) =>
        DateTimeOffset.FromUnixTimeMilliseconds(ts).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}