using System.Text.Json.Serialization;
using Scada.Core.Enums;

namespace Scada.Core.Entities;

public enum SpcChartType { Individuals = 0, XbarR = 1 }

public enum SpcSamplingMode { Timer = 0, PerPiece = 1, PerNewSample = 2 }

public enum SpcViolationRule { Beyond3Sigma = 0, TwoOfThreeBeyond2Sigma = 1, FourOfFiveBeyond1Sigma = 2, EightOnOneSide = 3, RangeBeyondLimit = 4 }

/// <summary>SPC 控制图配置：每个图绑定一个测点，按采样周期与子组大小形成子组。</summary>
public sealed class SpcChart : IAuditedEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int AreaId { get; set; } = Area.DefaultId;
    public int TagId { get; set; }
    public SpcChartType ChartType { get; set; } = SpcChartType.Individuals;
    public int SubgroupSize { get; set; } = 1;
    // 采样方式：定时、每件一次、每个新样本一次。后两者不按周期采样。
    public SpcSamplingMode SamplingMode { get; set; } = SpcSamplingMode.Timer;
    public int SamplingIntervalSec { get; set; } = 60;
    // 基线维度：按产品、设备、工艺版本隔离基线；任一变化切换采样代次并重新建立基线。
    public int? ProductId { get; set; }
    public int? DeviceId { get; set; }
    public string ProcessVersion { get; set; } = "";
    public int BaselineSubgroups { get; set; } = 25;
    public bool AutoLimits { get; set; } = true;
    public double? CenterLine { get; set; }
    public double? UpperControlLimit { get; set; }
    public double? LowerControlLimit { get; set; }
    public double? RangeCenter { get; set; }
    public double? RangeUpperControlLimit { get; set; }
    public double? RangeLowerControlLimit { get; set; }
    // 自动控制限建立时刻；为空表示仍在用临时控制限，达到基线子组数后冻结。
    public long? LimitsEstablishedTs { get; set; }
    public double? SpecUpperLimit { get; set; }
    public double? SpecLowerLimit { get; set; }
    public bool RuleBeyond3Sigma { get; set; } = true;
    public bool RuleTwoOfThreeBeyond2Sigma { get; set; } = true;
    public bool RuleFourOfFiveBeyond1Sigma { get; set; } = true;
    public bool RuleEightOnOneSide { get; set; } = true;
    public bool RuleRangeBeyondLimit { get; set; } = true;
    // 基线建立中命中的判异只记预警，不生成正式报警；正式报警策略（级别）单独配置。
    public bool AlarmDuringBaseline { get; set; }
    // 正式报警级别；为空时按规则默认（超出 3σ 为严重，其余为警告）。
    public AlarmLevel? FormalAlarmLevel { get; set; }
    public string Description { get; set; } = "";
    // 采样代次：采样、违规记录都带代次。测点/图类型/子组/周期/基线/控制限变化时递增，
    // 旧样本不参与新图计算；仅改名称、说明或启用状态时保持不变。
    public int Revision { get; set; } = 1;
    // 并发版本号：任何修改都递增，用于乐观并发校验。
    public int ConfigVersion { get; set; } = 1;
    public long CreatedTs { get; set; }
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";

    [JsonIgnore] public string AuditTargetType => "SpcChart";
    [JsonIgnore] public string AuditLabel => "SPC 控制图";
    [JsonIgnore] public string AuditName => Name;
}

/// <summary>SPC 子组样本：均值图与极差图共用一个记录，控制限快照按采样时刻保存。</summary>
public sealed class SpcSample
{
    public long Id { get; set; }
    public int ChartId { get; set; }
    public int Revision { get; set; }
    public long Ts { get; set; }
    public double Mean { get; set; }
    public double Range { get; set; }
    public int SubgroupSize { get; set; }
    public string ValuesJson { get; set; } = "[]";
    public double? CenterLine { get; set; }
    public double? UpperControlLimit { get; set; }
    public double? LowerControlLimit { get; set; }
    public double? RangeCenter { get; set; }
    public double? RangeUpperControlLimit { get; set; }
    public double? RangeLowerControlLimit { get; set; }
    // 逗号分隔的规则编码，例如 Beyond3Sigma,RangeBeyondLimit。
    public string RuleCodes { get; set; } = "";
    // 采样中断后的首个样本：曲线断线，连续型判异规则重新计数。
    public bool GapBefore { get; set; }
    // 单值图恢复首点/首点没有可比较的前值时，移动极差无效（显示 --、不参与 MR 均值与极差判异）。
    public bool RangeValid { get; set; } = true;
    // 本样本采用的控制限是否仍在基线建立阶段：预警与正式报警据此区分。
    public bool LimitsProvisional { get; set; }
    public double? Cp { get; set; }
    public double? Cpk { get; set; }
    // 产样本时采用的口径版本与规则指纹，用于历史重算与同图对比。
    public int RuleVersion { get; set; }
    public string RuleSetHash { get; set; } = "";
}

/// <summary>SPC 控制限基线：自动控制限冻结时按图、代次与产品/设备/工艺版本留档，便于跨版本追溯。</summary>
public sealed class SpcBaseline
{
    public long Id { get; set; }
    public int ChartId { get; set; }
    public int Revision { get; set; }
    public int? ProductId { get; set; }
    public int? DeviceId { get; set; }
    public string ProcessVersion { get; set; } = "";
    public long EstablishedTs { get; set; }
    public int SubgroupCount { get; set; }
    public double CenterLine { get; set; }
    public double UpperControlLimit { get; set; }
    public double LowerControlLimit { get; set; }
    public double? RangeCenter { get; set; }
    public double? RangeUpperControlLimit { get; set; }
    public double? RangeLowerControlLimit { get; set; }
    public double SigmaWithin { get; set; }
}

/// <summary>SPC 判异事件：同一图同一规则持续失控时只保留一条未恢复记录。</summary>
public sealed class SpcViolation
{
    public long Id { get; set; }
    public int ChartId { get; set; }
    public int Revision { get; set; }
    public long SampleId { get; set; }
    public SpcViolationRule Rule { get; set; }
    public long Ts { get; set; }
    public int? AlarmEventId { get; set; }
    public long? RecoveredTs { get; set; }
    public string Message { get; set; } = "";
    // 基线建立中的预警：不带正式报警事件，确认/恢复策略与正式失控分开。
    public bool IsProvisional { get; set; }
}
