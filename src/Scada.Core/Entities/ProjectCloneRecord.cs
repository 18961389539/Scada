namespace Scada.Core.Entities;

/// <summary>
/// 从模板新建（复制）工程的记录：保存源模板版本、渲染参数、对象映射与安全默认值，
/// 供第 07 项跨项目同步复用基线映射；一次提交对应一个配置版本号。
/// </summary>
public sealed class ProjectCloneRecord
{
    public int Id { get; set; }
    public string PackId { get; set; } = "";
    public string PackVersion { get; set; } = "";
    public string PackSource { get; set; } = "";
    public string PackChecksum { get; set; } = "";
    public string ParametersJson { get; set; } = "{}";
    public string MappingJson { get; set; } = "[]";
    public string SafetyJson { get; set; } = "{}";
    public int? VersionId { get; set; }
    public string Operator { get; set; } = "";
    public long CreatedTs { get; set; }
    public string Notes { get; set; } = "";
}
