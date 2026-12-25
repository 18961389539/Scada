using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Security;

namespace Scada.Server.Oee.Policies;

public static class OeeAccessPolicy
{
    public static bool CanViewLine(AccessContext access, ProductionLine line) => access.Has(Permission.View, line.AreaId);

    public static bool CanConfigureAreaOrGlobal(AccessContext access, int? areaId) =>
        areaId is int area ? access.Has(Permission.Configure, area) : access.HasGlobal(Permission.Configure);
}
