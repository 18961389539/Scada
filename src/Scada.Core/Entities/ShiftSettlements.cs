namespace Scada.Core.Entities;

/// <summary>
/// 跨午夜班次结算记录：固定结算时区、工厂日历版本与公式版本，并保存当时的任务配置与输入窗口摘要。
/// 重算时使用记录中冻结的时区/日历/公式，保证同一班次重复重算产量与时间窗一致；
/// 修改公式后的差异由对比服务以同一时间窗重放并解释来源。
/// </summary>
public sealed class ShiftSettlement
{
    public long Id { get; set; }
    public int JobId { get; set; }
    public string ShiftKey { get; set; } = string.Empty;
    public string ShiftStarts { get; set; } = string.Empty;
    public long FromTs { get; set; }
    public long ToTs { get; set; }
    public string TimeZoneId { get; set; } = string.Empty;
    public long CalendarVersion { get; set; }
    public long FormulaVersion { get; set; }
    public string FormulaHash { get; set; } = string.Empty;
    public string Formula { get; set; } = string.Empty;
    public string ConfigJson { get; set; } = "{}";
    public string ValuesJson { get; set; } = "{}";
    public int SampleCount { get; set; }
    public int AbnormalSamples { get; set; }
    public bool IncludesSimulation { get; set; }
    public double HoldSec { get; set; }
    public double ZeroSec { get; set; }
    public double SkipSec { get; set; }
    public string InputDigest { get; set; } = string.Empty;
    public long SettledAtTs { get; set; }
    public string SettledBy { get; set; } = string.Empty;
    public string? Note { get; set; }
}
