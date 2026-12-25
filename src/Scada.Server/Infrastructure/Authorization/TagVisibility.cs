using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Scada.Core.Security;

namespace Scada.Server.Infrastructure.Authorization;

/// <summary>
/// 测点/设备级权限下推：从 AccessModel 解析出可见测点与设备集合，再在 SQL 中表达为 IN 谓词。
/// 计算测点按其依赖链的全部区域判定，避免借计算测点越权跨区查询。
/// </summary>
public static class TagVisibility
{
    private static readonly ConditionalWeakTable<AccessModel, ConcurrentDictionary<Permission, int[]>> Cache = new();

    public static int[] AllowedTagIds(AccessContext access, Permission permission)
    {
        var allowedAreas = AreaVisibility.AllowedAreas(access, permission);
        if (allowedAreas is null) return []; // null 表示全局权限，调用方不需要 IN 过滤
        if (allowedAreas.Count == 0) return [];
        var cache = Cache.GetValue(access.Model, _ => new ConcurrentDictionary<Permission, int[]>());
        return cache.GetOrAdd(permission, _ => access.Model.TagAreas
            .Where(pair => pair.Value.All(allowedAreas.Contains))
            .Select(pair => pair.Key)
            .ToArray());
    }

    public static int[] AllowedDeviceIds(AccessContext access, Permission permission)
    {
        var allowedAreas = AreaVisibility.AllowedAreas(access, permission);
        if (allowedAreas is null || allowedAreas.Count == 0) return [];
        return access.Model.DeviceAreas
            .Where(pair => allowedAreas.Contains(pair.Value))
            .Select(pair => pair.Key)
            .ToArray();
    }

    public static IQueryable<T> WhereTagVisible<T>(this IQueryable<T> query, AccessContext access,
        Expression<Func<T, int>> tagSelector, Permission permission)
    {
        if (AreaVisibility.AllowedAreas(access, permission) is null) return query;
        var ids = AllowedTagIds(access, permission);
        return ids.Length == 0 ? query.Where(_ => false) : query.Where(In(tagSelector, ids));
    }

    public static IQueryable<T> WhereDeviceVisible<T>(this IQueryable<T> query, AccessContext access,
        Expression<Func<T, int>> deviceSelector, Permission permission)
    {
        if (AreaVisibility.AllowedAreas(access, permission) is null) return query;
        var ids = AllowedDeviceIds(access, permission);
        return ids.Length == 0 ? query.Where(_ => false) : query.Where(In(deviceSelector, ids));
    }

    public static IQueryable<T> WhereNullableTagVisible<T>(this IQueryable<T> query, AccessContext access,
        Expression<Func<T, int?>> tagSelector, Permission permission)
    {
        if (AreaVisibility.AllowedAreas(access, permission) is null) return query;
        var ids = AllowedTagIds(access, permission);
        if (ids.Length == 0) return query.Where(_ => false);
        var tag = tagSelector.Body;
        return query.Where(Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(
                Expression.NotEqual(tag, Expression.Constant(null, typeof(int?))),
                CallContains(ids, Expression.Property(tag, "Value"))),
            tagSelector.Parameters[0]));
    }

    /// <summary>
    /// 权限归属先取设备、无设备再取测点；设备与测点都为空的记录只有全局权限可见。
    /// 与 EndpointHelpers.CanAlarm 的语义保持一致。
    /// </summary>
    public static IQueryable<T> WhereDeviceOrTagVisible<T>(this IQueryable<T> query, AccessContext access,
        Expression<Func<T, int?>> deviceSelector, Expression<Func<T, int?>> tagSelector, Permission permission)
    {
        if (AreaVisibility.AllowedAreas(access, permission) is null) return query;
        var deviceIds = AllowedDeviceIds(access, permission);
        var tagIds = AllowedTagIds(access, permission);
        if (deviceIds.Length == 0 && tagIds.Length == 0) return query.Where(_ => false);

        var param = deviceSelector.Parameters[0];
        var device = deviceSelector.Body;
        var tag = new ParameterRebinder(tagSelector.Parameters[0], param).Visit(tagSelector.Body)!;
        Expression predicate = Expression.OrElse(
            Expression.AndAlso(
                Expression.NotEqual(device, Expression.Constant(null, typeof(int?))),
                CallContains(deviceIds, Expression.Property(device, "Value"))),
            Expression.AndAlso(
                Expression.AndAlso(
                    Expression.Equal(device, Expression.Constant(null, typeof(int?))),
                    Expression.NotEqual(tag, Expression.Constant(null, typeof(int?)))),
                CallContains(tagIds, Expression.Property(tag, "Value"))));
        return query.Where(Expression.Lambda<Func<T, bool>>(predicate, param));
    }

    private static Expression<Func<T, bool>> In<T>(Expression<Func<T, int>> selector, int[] ids) =>
        Expression.Lambda<Func<T, bool>>(CallContains(ids, selector.Body), selector.Parameters[0]);

    private static MethodCallExpression CallContains(int[] ids, Expression value) =>
        Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(int)],
            Expression.Constant(ids), value);

    private sealed class ParameterRebinder(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
