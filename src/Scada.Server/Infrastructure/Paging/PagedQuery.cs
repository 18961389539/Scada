using System.Diagnostics;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace Scada.Server.Infrastructure.Paging;

/// <summary>
/// 统一的 SQL 侧限流读取：永远带 Take，最多多取一条判断是否还有下一页，杜绝无上限 ToListAsync。
/// </summary>
public static class PagedQuery
{
    public static async Task<PageResult<T>> ReadAsync<T>(IQueryable<T> ordered, int pageSize, CancellationToken ct)
    {
        var size = Math.Clamp(pageSize, 1, PageLimits.AdminMaxPageSize);
        var rows = await ordered.Take(size + 1).ToListAsync(ct);
        var hasMore = rows.Count > size;
        if (hasMore) rows.RemoveAt(rows.Count - 1);
        return new PageResult<T>(rows, null, hasMore);
    }

    public static Task<PageResult<TProjection>> ReadAsync<TEntity, TProjection>(
        IQueryable<TEntity> ordered,
        Expression<Func<TEntity, TProjection>> selector,
        int pageSize,
        CancellationToken ct) => ReadAsync(ordered.Select(selector), pageSize, ct);

    /// <summary>执行查询、计时并写入统一响应头。查询只取一页 + 1 条。</summary>
    public static async Task<PageResult<T>> ExecuteAsync<T>(
        HttpContext http,
        int pageSize,
        Func<CancellationToken, Task<PageResult<T>>> fetch,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var result = await fetch(ct);
        sw.Stop();
        PageGovernance.Apply(http, pageSize, result, sw.Elapsed.TotalMilliseconds);
        return result;
    }

    public static async Task<PageResult<T>> ExecuteAsync<T>(
        HttpContext http, IQueryable<T> ordered, int pageSize, CancellationToken ct) =>
        await ExecuteAsync(http, pageSize, token => ReadAsync(ordered, pageSize, token), ct);

    public static async Task<PageResult<TProjection>> ExecuteAsync<TEntity, TProjection>(
        HttpContext http, IQueryable<TEntity> ordered,
        Expression<Func<TEntity, TProjection>> selector, int pageSize, CancellationToken ct) =>
        await ExecuteAsync(http, pageSize, token => ReadAsync(ordered, selector, pageSize, token), ct);

    /// <summary>(Ts, Id) 降序键集条件，供所有时间序列列表复用。</summary>
    public static IQueryable<T> AfterDescending<T>(IQueryable<T> query, long? ts, long? id,
        Expression<Func<T, long>> tsSelector, Expression<Func<T, long>> idSelector)
    {
        if (ts is not long cursorTs || id is not long cursorId) return query;
        var tsExpr = tsSelector.Body;
        var idExpr = new ParameterRebinder(idSelector.Parameters[0], tsSelector.Parameters[0]).Visit(idSelector.Body)!;
        var param = tsSelector.Parameters[0];
        var predicate = Expression.Lambda<Func<T, bool>>(
            Expression.OrElse(
                Expression.LessThan(tsExpr, Expression.Constant(cursorTs)),
                Expression.AndAlso(
                    Expression.Equal(tsExpr, Expression.Constant(cursorTs)),
                    Expression.LessThan(idExpr, Expression.Constant(cursorId)))),
            param);
        return query.Where(predicate);
    }

    /// <summary>用最后一页元素的 (Ts, Id) 生成下一页游标；HasMore 为 false 时返回 null。</summary>
    public static string? NextCursor<T>(bool hasMore, T? last, Func<T, (long Ts, long Id)> key) =>
        hasMore && last is not null ? CursorCodec.Encode(key(last).Ts, key(last).Id) : null;

    private sealed class ParameterRebinder(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
