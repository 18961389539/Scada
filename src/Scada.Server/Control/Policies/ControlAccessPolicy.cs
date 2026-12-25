using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Security;
using Scada.Engine.Control;

namespace Scada.Server.Control.Policies;

public static class ControlAccessPolicy
{
    public static string? CanRun(AccessContext access, ControlSequence sequence)
    {
        if (!access.Has(Permission.Control, sequence.AreaId)) return "无该顺控所在区域的控制权限";
        var missing = ControlWorkflowService.Steps(sequence)
            .Where(x => x.TagId is not null)
            .Select(x => x.TagId!.Value)
            .Distinct()
            .FirstOrDefault(t => !access.CanTag(Permission.Control, t));
        return missing != 0 ? $"无步骤测点 #{missing} 所在区域的控制权限" : null;
    }
}
