namespace Scada.Core.Models;

/// <summary>
/// 测点值的新旧判定：来源（Source）隔离不同生产者，代次（SourceGeneration）隔离同一来源的重启/重建，
/// 序号（Sequence）在同一来源同一代次内单调递增。
/// 规则：
/// 1. 来源不同的值只按采样时间（Ts）比较；完全没有来源字段的历史裸值保持旧覆盖语义。
/// 2. 同来源且代次齐全：代次更大的胜出，旧代次即使时间/序号更大也拒绝（重启后旧实例迟到值不覆盖新值）。
/// 3. 同来源同代次序号齐全：序号更大即接受，允许跳号（跳号不代表丢数）；序号更小拒绝；
///    同序号只有采样时间更新才接受，完全相同的“来源＋代次＋测点＋序号”视为重复样本。
/// 4. 缺少身份字段时退回采样时间比较，保持对旧数据与旧调用方的兼容。
/// </summary>
public static class TagValueOrdering
{
    public static bool ShouldAccept(TagValue? current, TagValue incoming)
    {
        if (current is null || current.TagId != incoming.TagId) return true;
        if (current.Source is null && incoming.Source is null) return true;
        if (current.Source is null || incoming.Source is null ||
            !string.Equals(current.Source, incoming.Source, StringComparison.Ordinal))
            return incoming.Ts >= current.Ts;

        if (current.SourceGeneration is long currentGeneration && incoming.SourceGeneration is long incomingGeneration &&
            currentGeneration != incomingGeneration)
            return incomingGeneration > currentGeneration;

        if (current.Sequence is long currentSequence && incoming.Sequence is long incomingSequence)
        {
            if (incomingSequence != currentSequence) return incomingSequence > currentSequence;
            return incoming.Ts > current.Ts;
        }

        return incoming.Ts >= current.Ts;
    }

    /// <summary>按“来源＋代次＋测点＋序号”辨识同一份样本（重复副本）。</summary>
    public static bool IsSameSample(TagValue left, TagValue right)
        => left.TagId == right.TagId &&
           left.Source is not null && left.SourceGeneration is not null && left.Sequence is not null &&
           string.Equals(left.Source, right.Source, StringComparison.Ordinal) &&
           left.SourceGeneration == right.SourceGeneration &&
           left.Sequence == right.Sequence;
}