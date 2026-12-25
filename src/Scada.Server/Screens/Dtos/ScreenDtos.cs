using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Server.Auth;

namespace Scada.Server.Screens.Dtos;

public sealed record ScreenCreateRequest(string Name, int? AreaId = null, int? FolderId = null);
public sealed record ScreenSaveRequest(string Name, int Revision, ScreenDocument Document, int? AreaId = null, bool UpdateArea = false, int? FolderId = null, bool UpdateFolder = false);
public sealed record ScreenFolderRequest(string Name, int? AreaId = null, int? ParentId = null, int SortOrder = 0, long? Revision = null);
public sealed record ScreenFolderView(int Id, int? AreaId, int? ParentId, string Name, int SortOrder, long Revision);
public sealed record ScreenFolderMoveRequest(int? FolderId);
// ConfirmWarnings：发布前检查只有警告项时，调用方在用户确认后显式传 true 才允许发布；严重错误始终阻断。
public sealed record ScreenRevisionRequest(int Revision, string? Note = null, bool ConfirmWarnings = false);
public sealed record ScreenRollbackRequest(int Revision, int TargetRevision, string? Note);
public sealed record ScreenRuntimeReportRequest(string Kind, string? Message = null, int? PublishedRevision = null);
public sealed record ScreenCommandRequest(int PublishedRevision, Guid? RequestId = null, bool Confirmed = false, double? Value = null, string? Operation = null, string? Phase = null,
    Guid? CommandId = null);
public sealed record ScreenThumbnailNode(string Id, string Type, double X, double Y, double Width, double Height, double Rotation, string Color, string? Text, IReadOnlyList<ScreenPoint>? Points);
public sealed record ScreenThumbnail(double Width, double Height, string Background, bool Truncated, IReadOnlyList<ScreenThumbnailNode> Nodes);
public sealed record ScreenTagScreen(int Id, string Name);
/// <summary>测点 → 已发布画面索引的一行；用于运行端从报警直接跳转画面。</summary>
public sealed record ScreenTagIndexEntry(int TagId, IReadOnlyList<ScreenTagScreen> Screens);
/// <summary>画面 → 测点/设备名索引的一行；用于画面目录按测点或设备名检索。</summary>
public sealed record ScreenSearchTermRow(int ScreenId, IReadOnlyList<string> Terms);
/// <summary>画面被谁引用：布局、工作站、对象实例与其他画面；列表只返回前若干个名称，避免大现场响应膨胀。</summary>
public sealed record ScreenRefsView(IReadOnlyList<string> Workstations, int WorkstationCount, IReadOnlyList<string> Screens, int ScreenCount, IReadOnlyList<string> Objects, int ObjectCount, bool Unreadable);

