using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Security;

[Flags]
public enum Permission
{
    None = 0,
    View = 1,          // 查看实时/历史/报警/报表
    Control = 2,       // 下发控制命令、设备连通测试
    AckAlarm = 4,      // 确认报警
    Configure = 8,     // 设备、测点、报警规则、画面等配置
    ManageUsers = 16,  // 用户、角色、授权管理
    System = 32,       // 审计日志、备份、诊断等系统维护
    All = View | Control | AckAlarm | Configure | ManageUsers | System
}

public static class Permissions
{
    public static readonly Permission[] Each = [Permission.View, Permission.Control, Permission.AckAlarm, Permission.Configure, Permission.ManageUsers, Permission.System];

    // 三种内置角色保持原语义，并视为“全部区域”授权。
    public static Permission ForBuiltIn(UserRole role) => role switch
    {
        UserRole.Viewer => Permission.View,
        UserRole.Operator => Permission.View | Permission.Control | Permission.AckAlarm,
        UserRole.Admin => Permission.All,
        _ => Permission.None
    };

    public static string[] Names(Permission permissions) =>
        Each.Where(p => permissions.HasFlag(p)).Select(p => p.ToString()).ToArray();
}

// 一条授权：权限集合 + 区域（null 表示全部区域）。
public sealed record AccessGrant(Permission Permissions, int? AreaId);

// 授权判定所需的只读模型：设备→区域、测点→所需区域集合、用户→授权列表。
public sealed class AccessModel
{
    private static readonly int[] DefaultAreas = [Area.DefaultId];

    /// <summary>
    /// 计算测点依赖链的解析上限，与 <c>CalculationGraph</c> 的 64 层限制保持一致。
    /// 工程包可以导入任意深度（校验只在计算任务保存时跑），权限模型却在启动/刷新路径上构建，
    /// 没有上限时一条构造过的万级链会把进程直接打栈溢出。
    /// </summary>
    public const int MaxDependencyDepth = 64;

    public AccessModel(
        IReadOnlyDictionary<int, int> deviceAreas,
        IReadOnlyDictionary<int, int[]> tagAreas,
        IReadOnlyDictionary<int, IReadOnlyList<AccessGrant>> userGrants,
        long builtAt)
    {
        DeviceAreas = deviceAreas;
        TagAreas = tagAreas;
        UserGrants = userGrants;
        BuiltAt = builtAt;
    }

    public IReadOnlyDictionary<int, int> DeviceAreas { get; }
    public IReadOnlyDictionary<int, int[]> TagAreas { get; }
    public IReadOnlyDictionary<int, IReadOnlyList<AccessGrant>> UserGrants { get; }
    public long BuiltAt { get; }

    public AccessContext For(int? userId) =>
        new(userId, userId is int id && UserGrants.TryGetValue(id, out var grants) ? grants : [], this);

    public static AccessModel Build(
        IEnumerable<(int Id, int AreaId)> devices,
        IEnumerable<(int Id, TagKind Kind, int? DeviceId, int? AreaId)> tags,
        IEnumerable<(int TagId, int InputTagId)> dependencies,
        IEnumerable<(int Id, UserRole Role, bool Enabled)> users,
        IEnumerable<(int UserId, Permission Permissions, int? AreaId)> assignments,
        long builtAt)
    {
        var deviceAreas = devices.ToDictionary(x => x.Id, x => x.AreaId);
        var tagList = tags.ToDictionary(x => x.Id);
        var inputs = new Dictionary<int, List<int>>();
        foreach (var dep in dependencies)
        {
            if (!inputs.TryGetValue(dep.TagId, out var list))
                inputs[dep.TagId] = list = [];
            list.Add(dep.InputTagId);
        }
        var resolved = new Dictionary<int, int[]>();
        var visiting = new HashSet<int>();

        // 单个复用 visiting，避免为每个测点分配一个 HashSet（十万级测点时这是主要分配来源）。
        int[] Resolve(int tagId, int depth)
        {
            if (resolved.TryGetValue(tagId, out var cached)) return cached;
            if (depth > MaxDependencyDepth) return DefaultAreas;
            if (!tagList.TryGetValue(tagId, out var tag)) return DefaultAreas;
            int[] areas;
            if (tag.Kind == TagKind.Physical)
                areas = tag.DeviceId is int d && deviceAreas.TryGetValue(d, out var a) ? [a] : DefaultAreas;
            else if (tag.AreaId is int explicitArea)
                areas = [explicitArea];
            else
            {
                if (!visiting.Add(tagId)) return DefaultAreas;
                // 未显式指定区域的计算测点：必须对全部输入测点所在区域有权限，避免借计算测点越权读取。
                var set = new SortedSet<int>();
                if (inputs.TryGetValue(tagId, out var deps))
                    foreach (var input in deps)
                        foreach (var area in Resolve(input, depth + 1)) set.Add(area);
                visiting.Remove(tagId);
                areas = set.Count == 0 ? DefaultAreas : set.ToArray();
            }

            resolved[tagId] = areas;
            return areas;
        }

        foreach (var id in tagList.Keys)
        {
            visiting.Clear();
            Resolve(id, 0);
        }

        var byUser = new Dictionary<int, List<(Permission Permissions, int? AreaId)>>();
        foreach (var item in assignments)
        {
            if (!byUser.TryGetValue(item.UserId, out var list))
                byUser[item.UserId] = list = [];
            list.Add((item.Permissions, item.AreaId));
        }
        var grants = new Dictionary<int, IReadOnlyList<AccessGrant>>();
        foreach (var user in users)
        {
            if (!user.Enabled) continue;
            var list = new List<AccessGrant>();
            var builtIn = Permissions.ForBuiltIn(user.Role);
            if (builtIn != Permission.None) list.Add(new AccessGrant(builtIn, null));
            if (byUser.TryGetValue(user.Id, out var own))
                foreach (var item in own)
                    if (item.Permissions != Permission.None)
                        list.Add(new AccessGrant(item.Permissions, item.AreaId));
            grants[user.Id] = list;
        }

        return new AccessModel(deviceAreas, resolved, grants, builtAt);
    }

    public int[] AreasOfTag(int tagId) => TagAreas.TryGetValue(tagId, out var areas) ? areas : DefaultAreas;
}

public sealed class AccessContext(int? userId, IReadOnlyList<AccessGrant> grants, AccessModel model)
{
    public int? UserId { get; } = userId;
    public IReadOnlyList<AccessGrant> Grants { get; } = grants;
    public AccessModel Model { get; } = model;

    public bool HasAny(Permission permission) => Grants.Any(g => (g.Permissions & permission) == permission);

    public bool HasGlobal(Permission permission) => Grants.Any(g => g.AreaId is null && (g.Permissions & permission) == permission);

    public bool Has(Permission permission, int areaId) =>
        Grants.Any(g => (g.Permissions & permission) == permission && (g.AreaId is null || g.AreaId == areaId));

    public bool HasAll(Permission permission, IEnumerable<int> areaIds) => areaIds.All(a => Has(permission, a));

    // 模型中尚不存在的对象（刚创建、或已删除）只有全局授权可访问，其余一律拒绝。
    public bool CanTag(Permission permission, int tagId) =>
        Model.TagAreas.TryGetValue(tagId, out var areas) ? HasAll(permission, areas) : HasGlobal(permission);

    public bool CanDevice(Permission permission, int deviceId) =>
        Model.DeviceAreas.TryGetValue(deviceId, out var area) ? Has(permission, area) : HasGlobal(permission);

    // 统一权限矩阵入口：区域、资源、动作三元组 → 是否允许。
    // areaId 为 null 时只判断“在某个/全部区域是否具备该动作权限”，用于列表/导出等可再按对象过滤的场景。
    public bool Allows(AccessResource resource, AccessAction action, int? areaId = null)
    {
        var cell = PermissionMatrix.Require(resource, action);
        // Global 资源无论是否携带具体区域，都必须持有全局授权；区域授权不得放大成全局资源权限。
        if (cell.Scope == AccessScope.Global) return HasGlobal(cell.Permission);
        return areaId is int area ? Has(cell.Permission, area) : HasAny(cell.Permission);
    }

    // 按测点依赖链所在区域细判（计算测点需要覆盖全部输入区域）。
    public bool AllowsTag(AccessResource resource, AccessAction action, int tagId)
    {
        var cell = PermissionMatrix.Require(resource, action);
        return cell.Scope == AccessScope.Global ? HasGlobal(cell.Permission) : CanTag(cell.Permission, tagId);
    }

    public bool AllowsDevice(AccessResource resource, AccessAction action, int deviceId)
    {
        var cell = PermissionMatrix.Require(resource, action);
        return cell.Scope == AccessScope.Global ? HasGlobal(cell.Permission) : CanDevice(cell.Permission, deviceId);
    }

    // 授权指纹：角色/区域授权变化后指纹随之变化，供实时连接回收器识别“权限被改但角色没变”的连接。
    public string Signature => AccessSignature.Of(Grants);

    // 返回具有该权限的区域；null 表示全部区域。
    public IReadOnlySet<int>? AreasWith(Permission permission)
    {
        if (HasGlobal(permission)) return null;
        return Grants.Where(g => g.AreaId is int && (g.Permissions & permission) == permission).Select(g => g.AreaId!.Value).ToHashSet();
    }

    /// <summary>可查看的区域集合；null 表示全部区域，用于把权限过滤下推到数据库。</summary>
    public IReadOnlySet<int>? AreaIds => AreasWith(Permission.View);

    /// <summary>按权限矩阵中指定资源/动作对应的权限返回可访问区域；null 表示全部区域。</summary>
    public IReadOnlySet<int>? AreasWith(AccessResource resource, AccessAction action) =>
        AreasWith(PermissionMatrix.Require(resource, action).Permission);

    public Permission GlobalPermissions => Grants.Where(g => g.AreaId is null).Aggregate(Permission.None, (acc, g) => acc | g.Permissions);

    public IReadOnlyDictionary<int, Permission> AreaPermissions => Grants.Where(g => g.AreaId is int)
        .GroupBy(g => g.AreaId!.Value).ToDictionary(g => g.Key, g => g.Aggregate(Permission.None, (acc, x) => acc | x.Permissions));
}

/// <summary>授权集合的稳定指纹（排序后哈希），用于判断权限是否发生变化。</summary>
public static class AccessSignature
{
    public static string Of(IEnumerable<AccessGrant> grants)
    {
        var text = string.Join("|", grants
            .Select(g => $"{(int)g.Permissions}:{g.AreaId?.ToString(CultureInfo.InvariantCulture) ?? "*"}")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }
}
