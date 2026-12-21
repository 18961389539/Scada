namespace Scada.Core.Models;

// 顺控每一步执行时间线上的一条证据。StepsJson 直接序列化，老运行反序列化得到空列表。
// Kind: precondition | command | readback | feedback | timeout | exit | interruption | takeover | restart | feedback-late | lockout
public sealed class ControlStepEvent
{
    public long Ts { get; set; }
    public string Kind { get; set; } = "";
    public string Message { get; set; } = "";
    public int? TagId { get; set; }
    public double? Value { get; set; }
    public double? ReadBack { get; set; }
    public string? ReadBackText { get; set; }
    public Guid? CommandId { get; set; }
    public string? Outcome { get; set; }
    public string? Actor { get; set; }
    public string? Expression { get; set; }
    public int? TimeoutMs { get; set; }
    public string? ExitKind { get; set; }
    public string? ExitTo { get; set; }
    // 结果不确定：必须转现场核对，运行不得自动继续、不得自动重发。
    public bool NeedsReview { get; set; }
}
