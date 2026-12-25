using System.Linq.Expressions;
using Scada.Core.Security;

namespace Scada.Server.Infrastructure.Authorization;

/// <summary>
/// 把区域权限直接下推成 SQL WHERE 谓词，避免"先 ToListAsync 再 Where(access.Has(...))"的内存过滤与越权窗口。
/// </summary>
public static class AreaVisibility
{
    /// <summary>返回有权限的区域；null 表示全局权限（不做过滤），空集合表示任何区域都无权。</summary>
    public static IReadOnlySet<int>? AllowedAreas(AccessContext access, Permission permission) =>
        access.AreasWith(permission);

    public static IQueryable<T> WhereAreaVisible<T>(this IQueryable<T> query, AccessContext access,
        Expression<Func<T, int>> areaSelector, Permission permission)
    {
        var allowed = AllowedAreas(access, permission);
        if (allowed is null) return query;
        var ids = allowed.ToArray();
        return ids.Length == 0 ? query.Where(_ => false) : query.Where(Contains(areaSelector, ids));
    }

    /// <summary>AreaId 可空时按"空 = 全局共享对象"处理。</summary>
    public static IQueryable<T> WhereAreaVisibleOrGlobal<T>(this IQueryable<T> query, AccessContext access,
        Expression<Func<T, int?>> areaSelector, Permission permission)
    {
        var allowed = AllowedAreas(access, permission);
        if (allowed is null) return query;
        var ids = allowed.ToArray();
        if (ids.Length == 0) return query.Where(Expression.Lambda<Func<T, bool>>(
            Expression.Equal(areaSelector.Body, Expression.Constant(null, typeof(int?))),
            areaSelector.Parameters[0]));
        var area = areaSelector.Body;
        var predicate = Expression.Lambda<Func<T, bool>>(
            Expression.OrElse(
                Expression.Equal(area, Expression.Constant(null, typeof(int?))),
                CallContains(ids, Expression.Property(area, "Value"))),
            areaSelector.Parameters[0]);
        return query.Where(predicate);
    }

    /// <summary>
    /// 生成只含当前用户可见区域主键的 IQueryable（供另一张表的 SQL IN/Join 使用，全程不物化）。
    /// </summary>
    public static IQueryable<int> VisibleIds<T>(IQueryable<T> source, AccessContext access,
        Expression<Func<T, int>> areaSelector, Expression<Func<T, int>> idSelector, Permission permission)
    {
        var allowed = AllowedAreas(access, permission);
        if (allowed is null) return source.Select(idSelector);
        var ids = allowed.ToArray();
        return ids.Length == 0
            ? Array.Empty<int>().AsQueryable()
            : source.Where(Contains(areaSelector, ids)).Select(idSelector);
    }

    private static Expression<Func<T, bool>> Contains<T>(Expression<Func<T, int>> selector, int[] ids) =>
        Expression.Lambda<Func<T, bool>>(CallContains(ids, selector.Body), selector.Parameters[0]);

    private static MethodCallExpression CallContains(int[] ids, Expression value) =>
        Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(int)],
            Expression.Constant(ids), value);
}
