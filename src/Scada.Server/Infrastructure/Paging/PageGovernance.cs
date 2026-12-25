using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Scada.Server.Endpoints;

namespace Scada.Server.Infrastructure.Paging;

/// <summary>单次请求的分页与耗时观测，供响应中间件和端点共享。</summary>
public sealed class PageGovernanceState
{
    public int PageSize { get; set; }
    public bool HasMore { get; set; }
    public string? NextCursor { get; set; }
    public double? QueryTimeMs { get; set; }
    public bool RecordedByEndpoint { get; set; }
}

/// <summary>
/// 统一分页响应头与计时。端点不需要关心中间件的存在，直接调用 <see cref="Apply"/> 即可带上全部治理头。
/// </summary>
public static class PageGovernance
{
    public static PageGovernanceState State(HttpContext http)
    {
        var state = http.Features.Get<PageGovernanceState>();
        if (state is null) http.Features.Set(state = new PageGovernanceState());
        return state;
    }

    public static void Apply<T>(
        HttpContext http,
        int pageSize,
        PageResult<T> result,
        double? queryTimeMs = null,
        bool setLegacyHeaders = true)
    {
        var state = State(http);
        state.PageSize = pageSize;
        state.HasMore = result.HasMore;
        state.NextCursor = result.NextCursor;
        state.QueryTimeMs = queryTimeMs ?? state.QueryTimeMs;
        state.RecordedByEndpoint = true;

        var headers = http.Response.Headers;
        headers[PageLimits.HeaderPageSize] = pageSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
        headers[PageLimits.HeaderHasMore] = result.HasMore ? "1" : "0";
        if (state.QueryTimeMs is double ms) headers[PageLimits.HeaderQueryTimeMs] = PageLimits.FormatMs(ms);
        if (setLegacyHeaders)
        {
            headers[PageLimits.HeaderMore] = result.HasMore ? "1" : "0";
            if (result.HasMore && !string.IsNullOrEmpty(result.NextCursor))
                headers[PageLimits.HeaderNext] = result.NextCursor;
        }
    }

    public static void Apply<T>(HttpContext http, int pageSize, IReadOnlyList<T> items, bool hasMore,
        string? nextCursor = null, double? queryTimeMs = null, bool setLegacyHeaders = true) =>
        Apply(http, pageSize, new PageResult<T>(items, nextCursor, hasMore), queryTimeMs, setLegacyHeaders);

    public static IResult InvalidCursor() => ApiProblem.BadRequest("分页游标无效，请从第一页重新查询", code: "invalid_cursor");
}
