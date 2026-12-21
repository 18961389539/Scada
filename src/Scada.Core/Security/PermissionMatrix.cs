namespace Scada.Core.Security;

/// <summary>受控资源类别，与界面/接口里的资源域一一对应。</summary>
public enum AccessResource
{
    Device,
    Tag,
    Alarm,
    History,
    Report,
    Realtime,
    Control,
    Recipe,
    Screen,
    Configuration,
    User,
    Access,
    Audit,
    System
}

/// <summary>对资源执行的动作类别，覆盖列表、读取、导出、实时订阅、历史回放、写入与控制。</summary>
public enum AccessAction
{
    List,
    Read,
    Export,
    Subscribe,
    Playback,
    Write,
    Control,
    Ack,
    Configure,
    Manage
}

public enum AccessScope
{
    /// <summary>区域级：至少在一个区域拥有该权限，具体对象按所在区域细判。</summary>
    Area,
    /// <summary>全局级：必须持有全部区域（Global）授权。</summary>
    Global
}

/// <summary>权限矩阵中的一个格子：资源 × 动作 → 需要的权限位 + 作用域。</summary>
public sealed record PermissionCell(AccessResource Resource, AccessAction Action, Permission Permission, AccessScope Scope);

/// <summary>
/// 统一的“区域 × 资源 × 动作”权限矩阵。所有端点（列表、导出、实时订阅、历史回放、写入）
/// 都通过这张表把业务动作换算成 <see cref="Permission"/> 与作用域，避免各端点各自硬编码权限位。
/// </summary>
public static class PermissionMatrix
{
    public static readonly PermissionCell[] Cells = Build();

    private static readonly Dictionary<(AccessResource, AccessAction), PermissionCell> Index =
        Cells.ToDictionary(x => (x.Resource, x.Action));

    public static PermissionCell Require(AccessResource resource, AccessAction action) =>
        Index.TryGetValue((resource, action), out var cell)
            ? cell
            : throw new ArgumentOutOfRangeException(nameof(action), $"权限矩阵缺少 {resource}.{action}");

    public static bool TryGet(AccessResource resource, AccessAction action, out PermissionCell cell) =>
        Index.TryGetValue((resource, action), out cell!);

    public static Permission RequiredPermission(AccessResource resource, AccessAction action) => Require(resource, action).Permission;

    public static AccessScope ScopeOf(AccessResource resource, AccessAction action) => Require(resource, action).Scope;

    private static PermissionCell[] Build()
    {
        var cells = new List<PermissionCell>(Enum.GetValues<AccessResource>().Length * Enum.GetValues<AccessAction>().Length);
        // 每一行给默认读动作（列表/读取/导出/订阅/回放/确认）和默认写动作（写入/控制/配置/管理），
        // 个别动作与默认值不同的资源再单独覆盖（例如测点导出的配置权限、报警确认的 AckAlarm）。
        void Row(AccessResource resource, Permission read, AccessScope readScope, Permission write, AccessScope writeScope,
            params (AccessAction Action, Permission Permission, AccessScope Scope)[] overrides)
        {
            var map = new Dictionary<AccessAction, (Permission, AccessScope)>
            {
                [AccessAction.List] = (read, readScope),
                [AccessAction.Read] = (read, readScope),
                [AccessAction.Export] = (read, readScope),
                [AccessAction.Subscribe] = (read, readScope),
                [AccessAction.Playback] = (read, readScope),
                [AccessAction.Ack] = (read, readScope),
                [AccessAction.Write] = (write, writeScope),
                [AccessAction.Control] = (write, writeScope),
                [AccessAction.Configure] = (write, writeScope),
                [AccessAction.Manage] = (write, writeScope)
            };
            foreach (var o in overrides) map[o.Action] = (o.Permission, o.Scope);
            foreach (var action in Enum.GetValues<AccessAction>())
            {
                var (permission, scope) = map[action];
                cells.Add(new PermissionCell(resource, action, permission, scope));
            }
        }

        Row(AccessResource.Device, Permission.View, AccessScope.Area, Permission.Configure, AccessScope.Area,
            (AccessAction.Control, Permission.Control, AccessScope.Area));
        Row(AccessResource.Tag, Permission.View, AccessScope.Area, Permission.Configure, AccessScope.Area,
            (AccessAction.Write, Permission.Control, AccessScope.Area),
            (AccessAction.Control, Permission.Control, AccessScope.Area),
            (AccessAction.Export, Permission.Configure, AccessScope.Area));
        Row(AccessResource.Alarm, Permission.View, AccessScope.Area, Permission.Configure, AccessScope.Area,
            (AccessAction.Ack, Permission.AckAlarm, AccessScope.Area));
        Row(AccessResource.History, Permission.View, AccessScope.Area, Permission.Configure, AccessScope.Area);
        Row(AccessResource.Report, Permission.View, AccessScope.Area, Permission.Configure, AccessScope.Area);
        Row(AccessResource.Realtime, Permission.View, AccessScope.Area, Permission.Configure, AccessScope.Area,
            (AccessAction.Subscribe, Permission.View, AccessScope.Area),
            (AccessAction.Read, Permission.View, AccessScope.Area));
        Row(AccessResource.Control, Permission.View, AccessScope.Area, Permission.Control, AccessScope.Area,
            (AccessAction.Write, Permission.Control, AccessScope.Area),
            (AccessAction.Control, Permission.Control, AccessScope.Area),
            (AccessAction.Configure, Permission.Configure, AccessScope.Area));
        Row(AccessResource.Recipe, Permission.View, AccessScope.Area, Permission.Configure, AccessScope.Area,
            (AccessAction.Write, Permission.Control, AccessScope.Area),
            (AccessAction.Control, Permission.Control, AccessScope.Area));
        Row(AccessResource.Screen, Permission.View, AccessScope.Area, Permission.Configure, AccessScope.Area);
        Row(AccessResource.Configuration, Permission.Configure, AccessScope.Area, Permission.Configure, AccessScope.Area);
        Row(AccessResource.User, Permission.ManageUsers, AccessScope.Global, Permission.ManageUsers, AccessScope.Global);
        Row(AccessResource.Access, Permission.ManageUsers, AccessScope.Global, Permission.ManageUsers, AccessScope.Global);
        Row(AccessResource.Audit, Permission.System, AccessScope.Global, Permission.System, AccessScope.Global);
        Row(AccessResource.System, Permission.System, AccessScope.Global, Permission.System, AccessScope.Global);
        return cells.ToArray();
    }
}