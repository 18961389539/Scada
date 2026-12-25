using System.Globalization;
using Scada.Core.Security;

namespace Scada.Server.Infrastructure.Paging;

/// <summary>
/// 角色感知的页大小上限：普通用户最多 100，全部区域拥有全部权限的管理员最多 500。
/// 请求值超出上限时静默收敛到上限（并写入 X-Scada-Page-Size），不会因为大页参数把整表拉进内存。
/// </summary>
public static class PageLimits
{
    public const int DefaultPageSize = 50;
    public const int UserMaxPageSize = 100;
    public const int AdminMaxPageSize = 500;

    public const string HeaderPageSize = "X-Scada-Page-Size";
    public const string HeaderHasMore = "X-Scada-Has-More";
    public const string HeaderQueryTimeMs = "X-Scada-Query-Time-Ms";
    public const string HeaderMore = "X-Scada-More";
    public const string HeaderNext = "X-Scada-Next";

    public static bool IsAdmin(AccessContext access) => access.GlobalPermissions == Permission.All;

    public static int MaxPageSize(AccessContext access) => IsAdmin(access) ? AdminMaxPageSize : UserMaxPageSize;

    public static int Resolve(AccessContext access, int? requested = null, int fallback = DefaultPageSize)
    {
        var value = requested ?? fallback;
        return Math.Clamp(value, 1, MaxPageSize(access));
    }

    public static string FormatMs(double ms) => ms.ToString("F1", CultureInfo.InvariantCulture);
}
