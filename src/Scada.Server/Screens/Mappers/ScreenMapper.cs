using System.Text.Json;
using Scada.Core.Configuration;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Server.Endpoints;
using Scada.Server.Screens.Dtos;
using Scada.Server.Services;

namespace Scada.Server.Screens.Mappers;

public static class ScreenMapper
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ScreenFolderView FolderView(ProcessScreenFolder x) =>
        new(x.Id, x.AreaId, x.ParentId, x.Name, x.SortOrder, x.Revision);

    public static IResult FolderConflict(ValidationIssue? issue) =>
        ApiProblem.Conflict(ConfigRevision.ConflictMessage,
            new[] { (issue ?? new ValidationIssue(ConfigRevision.ConflictCode, ConfigRevision.Field, ConfigRevision.ConflictMessage)).ToApiIssue() });

    public static IResult MapWrite(ScreenCommandResult result, bool created = false)
    {
        if (result.Success)
        {
            var body = new { result.Screen!.Id, result.Screen.Revision, result.Screen.AreaId, result.Screen.FolderId };
            return created ? Results.Created($"/api/screens/{result.Screen.Id}", body) : Results.Ok(body);
        }
        return result.Error switch
        {
            ScreenCommandError.InvalidName => EndpointHelpers.BadRequest("画面名称须为 1～100 个字符"),
            ScreenCommandError.InvalidNote => EndpointHelpers.BadRequest(result.Message ?? "说明无效"),
            ScreenCommandError.InvalidDocument => ApiProblem.BadRequest("画面格式无效", result.Issues),
            ScreenCommandError.EmptyDocument => EndpointHelpers.BadRequest("画面内容不能为空"),
            ScreenCommandError.Unreadable => EndpointHelpers.BadRequest(result.Message ?? "画面内容无法解析"),
            ScreenCommandError.AreaMissing => EndpointHelpers.BadRequest("区域不存在"),
            ScreenCommandError.AreaMismatch => EndpointHelpers.BadRequest(result.Message ?? "画面绑定了其他区域的测点"),
            ScreenCommandError.NotFound or ScreenCommandError.VersionNotFound => Results.NotFound(),
            ScreenCommandError.Conflict => Conflict(),
            ScreenCommandError.ValidationFailed => ApiProblem.BadRequest(result.Message ?? "发布校验未通过", result.Issues,
                "validation_failed", ("warnings", result.Warnings), ("validation", result.Validation)),
            ScreenCommandError.WarningsUnconfirmed => ApiProblem.Create(StatusCodes.Status409Conflict, "warnings_require_confirmation",
                result.Message ?? "发布前检查存在警告项，确认后才能发布新版本", ScadaErrorCategory.Business, null,
                extra: [("warnings", result.Warnings), ("validation", result.Validation)]),
            ScreenCommandError.FolderInvalid => EndpointHelpers.BadRequest(result.Message ?? "文件夹无效"),
            _ => EndpointHelpers.BadRequest(result.Message ?? "画面写入失败")
        };
    }

    public static IResult Conflict() => ApiProblem.Conflict("画面已被其他窗口修改，请重新打开并合并修改");

    public static IResult Denied() => ApiProblem.FromStatus(403, "需要该画面所属区域的配置权限");
}
