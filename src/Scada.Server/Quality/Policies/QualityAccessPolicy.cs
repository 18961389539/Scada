using Scada.Core.Enums;
using Scada.Core.Security;

namespace Scada.Server.Quality.Policies;

public static class QualityAccessPolicy
{
    public static bool CanView(AccessContext access, int areaId) => access.Has(Permission.View, areaId);

    public static bool CanConfigure(AccessContext access, int areaId) => access.Has(Permission.Configure, areaId);

    public static bool CanUseTag(AccessContext access, int tagId) => access.CanTag(Permission.View, tagId);
}
