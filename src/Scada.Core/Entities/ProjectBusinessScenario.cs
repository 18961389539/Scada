using System.Text.Json.Serialization;

namespace Scada.Core.Entities;

/// <summary>
/// 工程业务场景回归测试：工程师用"模拟输入 → 预期结果"描述自己工程应满足的业务行为
/// （如电流 120 产生过载报警、Running=false 开始停机计时、Complete 上升沿产量 +1）。
/// 场景随配置库保存，发布前与项目验收时自动在隔离仿真中执行，不向现场设备写任何值。
/// </summary>
public sealed class ProjectBusinessScenario : IAuditedEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>发布门禁：为 true 且场景失败时阻断工程发布。</summary>
    public bool BlockPublish { get; set; } = true;
    /// <summary>业务场景动作序列（JSON 数组，见 BusinessScenarioStep）。</summary>
    public string StepsJson { get; set; } = "[]";
    /// <summary>预期结果（JSON 数组，见 BusinessScenarioAssertion）。</summary>
    public string AssertionsJson { get; set; } = "[]";
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";

    [JsonIgnore] public string AuditTargetType => "ProjectBusinessScenario";
    [JsonIgnore] public string AuditLabel => "业务回归场景";
    [JsonIgnore] public string AuditName => Name;
}
