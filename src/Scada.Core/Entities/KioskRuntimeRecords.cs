using System.ComponentModel.DataAnnotations;

namespace Scada.Core.Entities;

/// <summary>
/// Kiosk 值守会话：一块屏（终端）以当前登录账号登记的值守资格，绑定操作员与令牌会话。
/// 同一终端重新登记（切换账号、重启客户端）会吊销旧资格，旧操作员不能再确认。
/// </summary>
public sealed class KioskDutySession
{
    [MaxLength(64)] public string DutyId { get; set; } = "";
    public int PlaylistId { get; set; }
    [MaxLength(64)] public string TerminalId { get; set; } = "";
    public int UserId { get; set; }
    [MaxLength(100)] public string UserName { get; set; } = "";
    [MaxLength(64)] public string SessionId { get; set; } = "";
    [MaxLength(120)] public string SiteName { get; set; } = "";
    public int? ScreenId { get; set; }
    public int? ScreenRevision { get; set; }
    public long? LastValidDataTs { get; set; }
    public long StartedTs { get; set; }
    public long LastSeenTs { get; set; }
    public long ExpiresTs { get; set; }
    public long? RevokedTs { get; set; }
    [MaxLength(40)] public string? RevokeReason { get; set; }
}

/// <summary>轮播停留记录：某块屏在某个画面上的连续停留区间，与人工确认分开记录。</summary>
public sealed class KioskDwellRecord
{
    public long Id { get; set; }
    [MaxLength(64)] public string EntryId { get; set; } = "";
    public int PlaylistId { get; set; }
    public long PlaylistRevision { get; set; }
    [MaxLength(64)] public string DutyId { get; set; } = "";
    [MaxLength(64)] public string TerminalId { get; set; } = "";
    public int UserId { get; set; }
    [MaxLength(100)] public string UserName { get; set; } = "";
    public int ScreenId { get; set; }
    public int? ScreenRevision { get; set; }
    [MaxLength(20)] public string Trigger { get; set; } = "carousel";
    public long StartedTs { get; set; }
    public long EndedTs { get; set; }
    public long DurationMs { get; set; }
    [MaxLength(20)] public string EndReason { get; set; } = "rotated";
    public long RecordedTs { get; set; }
}

/// <summary>人工确认记录：操作员对播放列表某个修订号的显式签收；同一修订号最多一条，不重复签收。</summary>
public sealed class KioskConfirmationRecord
{
    public long Id { get; set; }
    public int PlaylistId { get; set; }
    public long PlaylistRevision { get; set; }
    [MaxLength(64)] public string DutyId { get; set; } = "";
    [MaxLength(64)] public string TerminalId { get; set; } = "";
    public int UserId { get; set; }
    [MaxLength(100)] public string UserName { get; set; } = "";
    [MaxLength(100)] public string? Workstation { get; set; }
    public int? ScreenId { get; set; }
    public int? ScreenRevision { get; set; }
    [MaxLength(64)] public string? RequestId { get; set; }
    public long ConfirmedTs { get; set; }
}