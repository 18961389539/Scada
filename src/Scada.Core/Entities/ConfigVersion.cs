namespace Scada.Core.Entities;

// 配置版本快照：整个工程（区域、角色、设备、测点、计算、报警规则、报表模板、对象模板、画面）的导出包，只追加不修改。
public sealed class ConfigVersion
{
    public int Id { get; set; }
    // manual=手动；import=导入发布后；pre-import=导入前；rollback=回滚后；pre-rollback=回滚前；screen-publish=画面发布后
    public string Kind { get; set; } = "manual";
    public string Note { get; set; } = string.Empty;
    // 变更原因：手动快照取备注，导入/回滚取请求里填写的原因（未填时用操作名称）。
    public string ChangeReason { get; set; } = string.Empty;
    public long CreatedTs { get; set; }
    public int? CreatedByUserId { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    // 上一版配置版本，形成只追加的版本链；旧数据升级后为 null。
    public int? PreviousVersionId { get; set; }
    public string PackageJson { get; set; } = "{}";
    // 内容哈希（不含导出时间/导出人），用于判断两个版本是否相同及并发检测。
    public string ContentSha256 { get; set; } = string.Empty;
    public string SummaryJson { get; set; } = "{}";
    // 工程发布状态机的最后一次持久状态：服务重启后按版本恢复，迟到的旧阶段事件不能回退该状态。
    public string? PublishState { get; set; }
    public string? PublishErrorCode { get; set; }
    public string? PublishCorrelationId { get; set; }
    public long? PublishUpdatedTs { get; set; }
}
