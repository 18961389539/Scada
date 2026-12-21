using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Scada.Core.Models;

namespace Scada.Core.Entities;

// 运行布局：多显示器、每屏若干区域（总览画面、报警横幅、报警列表、详情画面等）。
public sealed class HmiLayout
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string DocumentJson { get; set; } = "{}";
    public int Revision { get; set; } = 1;
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    public string? PublishedName { get; set; }
    public string? PublishedJson { get; set; }
    public int? PublishedRevision { get; set; }
    public long? PublishedTs { get; set; }
    public string? PublishedBy { get; set; }
}

// 每次发布都追加快照。回退也创建新版本，历史版本不被覆盖。
public sealed class HmiLayoutVersion
{
    public int Id { get; set; }
    public int LayoutId { get; set; }
    public int Revision { get; set; }
    public string Name { get; set; } = "";
    public string DocumentJson { get; set; } = "{}";
    public long PublishedTs { get; set; }
    public string PublishedBy { get; set; } = "";
    public string Note { get; set; } = "";
    public int? RestoredFromRevision { get; set; }
    public string Kind { get; set; } = "publish";
    /// <summary>发布时记下的画面修订，JSON 对象如 {"12":3}。缺省时预览按发布时间查找。</summary>
    public string? ScreenRevisionsJson { get; set; }
    /// <summary>发布时生成的依赖版本清单（布局、画面、图元与绑定对象），JSON。</summary>
    public string? ManifestJson { get; set; }
    /// <summary>依赖清单指纹（不含生成时间），用于和发布前预览比对。</summary>
    public string? ManifestFingerprint { get; set; }
}

// 操作员工作站：浏览器在本机登记工作站名称后，自动打开分配给它的运行布局。属于现场环境，不随工程包迁移。
public sealed class HmiWorkstation : IAuditedEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public int? LayoutId { get; set; }
    // 该工作站是否允许控制（例如走廊大屏只监视）；与用户权限同时生效，服务端强制。
    public bool AllowControl { get; set; } = true;
    public long UpdatedTs { get; set; }
    public string UpdatedBy { get; set; } = "";
    /// <summary>逻辑显示器到本机显示器的映射 JSON，不随工程包迁移。</summary>
    public string? MonitorMapJson { get; set; }
    /// <summary>最近一次桌面或控制台心跳（Unix 毫秒）。</summary>
    public long LastSeenTs { get; set; }
    /// <summary>桌面心跳上报的本机显示器名单 JSON，用于把逻辑映射对到 WinForms DeviceName。</summary>
    public string? DisplaysJson { get; set; }
    [NotMapped] public bool Online { get; set; }
    [NotMapped] public string? LayoutName { get; set; }
    [NotMapped] public IReadOnlyList<HmiMonitorMapping>? MonitorMap { get; set; }
    [NotMapped] public IReadOnlyList<HmiReportedDisplay>? ReportedDisplays { get; set; }
    // 期望（服务端已发布布局/画面版本）与实际加载（控制台上报）对照，不落库。
    [NotMapped] public bool RuntimeReported { get; set; }
    [NotMapped] public int? ExpectedLayoutRevision { get; set; }
    [NotMapped] public int? ExpectedMonitorCount { get; set; }
    [NotMapped] public IReadOnlyDictionary<int, int>? ExpectedScreenRevisions { get; set; }
    [NotMapped] public int? LoadedLayoutId { get; set; }
    [NotMapped] public int? LoadedLayoutRevision { get; set; }
    [NotMapped] public int? LoadedMonitorCount { get; set; }
    [NotMapped] public IReadOnlyDictionary<int, int>? LoadedScreenRevisions { get; set; }
    [NotMapped] public string? RuntimeLoadError { get; set; }
    [NotMapped] public long? RuntimeReportedTs { get; set; }
    [NotMapped] public string VersionStatus { get; set; } = HmiWorkstationVersion.Unknown;

    [JsonIgnore] public string AuditTargetType => "HmiWorkstation";
    [JsonIgnore] public string AuditLabel => "工作站";
    [JsonIgnore] public string AuditName => Name;
}
