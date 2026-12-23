namespace Scada.Core.Models;

/// <summary>
/// 交付任务状态的统一约定（B0-4）。配置变更类任务从预览走到生效/回退，
/// 导出类任务只记录生成、审核、归档；未知状态不得被当作成功或终态。
/// 状态码为稳定字符串，接口与导出直接复用，不随界面语言变化。
/// </summary>
public static class DeliveryTaskState
{
    // 配置变更类任务
    public const string Previewed = "previewed";
    public const string Approved = "approved";
    public const string Executing = "executing";
    public const string SavedPendingPublish = "saved-pending-publish";
    public const string Effective = "effective";
    public const string Failed = "failed";
    public const string RolledBack = "rolled-back";

    // 导出类任务只记录生成、审核、归档
    public const string Generated = "generated";
    public const string Reviewed = "reviewed";
    public const string Archived = "archived";

    public const string ConfigurationKind = "configuration";
    public const string ExportKind = "export";

    public static readonly IReadOnlyList<string> ConfigurationStates =
        [Previewed, Approved, Executing, SavedPendingPublish, Effective, Failed, RolledBack];

    public static readonly IReadOnlyList<string> ExportStates = [Generated, Reviewed, Archived];

    public static bool IsKnownKind(string? kind) => kind is ConfigurationKind or ExportKind;

    public static bool IsKnownState(string? kind, string? state) => kind switch
    {
        ConfigurationKind => ConfigurationStates.Contains(state),
        ExportKind => ExportStates.Contains(state),
        _ => false
    };

    public static bool IsTerminal(string? kind, string? state) => kind switch
    {
        ConfigurationKind => state == RolledBack,
        ExportKind => state == Archived,
        _ => false
    };

    /// <summary>只允许沿已定义的边前进；任一状态不可识别时一律拒绝。重试发布等重复动作不视为状态转换。</summary>
    public static bool CanTransition(string? kind, string? from, string? to)
    {
        if (!IsKnownState(kind, from) || !IsKnownState(kind, to)) return false;
        return NextStates(kind, from).Contains(to);
    }

    public static IReadOnlyList<string> NextStates(string? kind, string? state) => (kind, state) switch
    {
        (ConfigurationKind, Previewed) => [Approved, Failed],
        (ConfigurationKind, Approved) => [Executing, Failed],
        (ConfigurationKind, Executing) => [SavedPendingPublish, Failed],
        (ConfigurationKind, SavedPendingPublish) => [Effective, Failed],
        (ConfigurationKind, Effective) => [RolledBack],
        (ConfigurationKind, Failed) => [RolledBack],
        (ExportKind, Generated) => [Reviewed],
        (ExportKind, Reviewed) => [Archived],
        _ => []
    };

    public static string Label(string? kind, string? state) => state switch
    {
        Previewed => "已预览",
        Approved => "已批准",
        Executing => "执行中",
        SavedPendingPublish => "已保存待发布",
        Effective => "已生效",
        Failed => "失败",
        RolledBack => "已回退",
        Generated => "已生成",
        Reviewed => "已审核",
        Archived => "已归档",
        _ => string.IsNullOrWhiteSpace(state) ? "未知状态（空）" : $"未知状态（{state}）"
    };
}
