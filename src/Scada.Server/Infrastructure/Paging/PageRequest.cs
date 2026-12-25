namespace Scada.Server.Infrastructure.Paging;

/// <summary>
/// 统一分页请求契约。端点仍可保留各自的业务筛选参数，但页大小、游标和关键字统一从这里取值。
/// </summary>
public sealed record PageRequest(
    int PageSize = 50,
    string? Cursor = null,
    string? Keyword = null);
