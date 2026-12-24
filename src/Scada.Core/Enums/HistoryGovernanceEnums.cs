namespace Scada.Core.Enums;

/// <summary>历史数据存储分层：实时缓存 → 在线历史库 → 压缩归档库。</summary>
public enum HistoryTier
{
    Realtime,
    History,
    Archive
}

/// <summary>归档包的时间粒度：按月打包整个原始月库，或按 UTC 日拆成独立日包。</summary>
public enum HistoryArchiveGranularity
{
    Month,
    Day
}