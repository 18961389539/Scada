using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Security;
using Scada.Engine.Control;

namespace Scada.Server.Recipes.Policies;

public static class RecipeAccessPolicy
{
    public static string? DownloadDenial(AccessContext access, RecipeTemplate template, RecipeVersion? version = null)
    {
        if (!access.Has(Permission.Control, template.AreaId)) return "无该配方所在区域的控制权限";
        var parameters = version is null ? RecipeService.Parameters(template) : RecipeService.Parameters(version, template);
        var missing = parameters.FirstOrDefault(p => !access.CanTag(Permission.Control, p.TagId));
        if (missing is not null) return $"无参数 {missing.Name}（测点 #{missing.TagId}）所在区域的控制权限";
        var missingStaging = parameters.FirstOrDefault(p => p.StagingTagId is int id && !access.CanTag(Permission.Control, id));
        if (missingStaging is not null) return $"无参数 {missingStaging.Name} 暂存区测点 #{missingStaging.StagingTagId} 所在区域的控制权限";
        if (version?.StagingApplyTagId is int applyTagId && !access.CanTag(Permission.Control, applyTagId))
            return $"无整组生效信号测点 #{applyTagId} 所在区域的控制权限";
        return null;
    }
}
