using System.Linq.Expressions;
using Scada.Core.Entities;

namespace Scada.Core.Security;

/// <summary>
/// 把区域权限过滤下推到数据库（WHERE AreaId IN (...)），避免先加载全量设备/测点再在内存中筛除。
/// null 表示全局授权（不加过滤）；空集合直接返回空结果，绝不退化为“全部放行”。
/// </summary>
public static class AccessQueryFilters
{
    private static readonly System.Reflection.MethodInfo ContainsMethod = typeof(Enumerable)
        .GetMethods()
        .Single(x => x.Name == nameof(Enumerable.Contains) && x.GetParameters().Length == 2)
        .MakeGenericMethod(typeof(int));

    public static IQueryable<T> WhereAreaAllowed<T>(
        this IQueryable<T> query,
        AccessContext access,
        Expression<Func<T, int>> areaSelector,
        Permission permission = Permission.View) =>
        query.WhereAreaAllowed(access.AreasWith(permission), areaSelector);

    public static IQueryable<T> WhereAreaAllowed<T>(
        this IQueryable<T> query,
        IReadOnlySet<int>? allowedAreas,
        Expression<Func<T, int>> areaSelector)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(areaSelector);
        if (allowedAreas is null) return query;
        if (allowedAreas.Count == 0) return query.Where(_ => false);

        var allowed = new AreaIdSet(allowedAreas.OrderBy(x => x).ToArray());
        var body = Expression.Call(ContainsMethod, Expression.Property(Expression.Constant(allowed), nameof(AreaIdSet.Ids)), areaSelector.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(body, areaSelector.Parameters[0]));
    }

    /// <summary>
    /// 按关联设备所在区域过滤（例如测点自身没有 AreaId，需经 DeviceId 关联 Device.AreaId）。
    /// 使用 EXISTS 子查询，不在内存中预先拉取设备表。
    /// </summary>
    public static IQueryable<T> WhereDeviceAreaAllowed<T>(
        this IQueryable<T> query,
        IQueryable<Device> devices,
        Expression<Func<T, int?>> deviceIdSelector,
        IReadOnlySet<int>? allowedAreas)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(deviceIdSelector);
        if (allowedAreas is null) return query;
        if (allowedAreas.Count == 0) return query.Where(_ => false);

        var outer = deviceIdSelector.Parameters[0];
        var device = Expression.Parameter(typeof(Device), "areaDevice");
        var deviceId = deviceIdSelector.Body.Type == typeof(int)
            ? Expression.Convert(deviceIdSelector.Body, typeof(int?))
            : deviceIdSelector.Body;
        var idMatches = Expression.Equal(
            Expression.Convert(Expression.Property(device, nameof(Device.Id)), typeof(int?)),
            deviceId);
        var allowed = new AreaIdSet(allowedAreas.OrderBy(x => x).ToArray());
        var inArea = Expression.Call(ContainsMethod, Expression.Property(Expression.Constant(allowed), nameof(AreaIdSet.Ids)), Expression.Property(device, nameof(Device.AreaId)));
        var inner = Expression.Lambda<Func<Device, bool>>(Expression.AndAlso(idMatches, inArea), device);
        var any = Expression.Call(
            typeof(Queryable), nameof(Queryable.Any), [typeof(Device)],
            devices.Expression, Expression.Quote(inner));
        return query.Where(Expression.Lambda<Func<T, bool>>(any, outer));
    }

    // 用闭包字段承载区域数组，EF Core 会把它识别为可参数化的 IN (...) 集合，
    // 而不是把 Contains 留在客户端求值。
    private sealed class AreaIdSet(int[] ids)
    {
        public int[] Ids { get; } = ids;
    }
}
