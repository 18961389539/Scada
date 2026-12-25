namespace Scada.Server.Infrastructure.Paging;

/// <summary>统一分页结果：游标为不透明字符串，调用方只需回传 NextCursor。</summary>
public sealed record PageResult<T>(
    IReadOnlyList<T> Items,
    string? NextCursor,
    bool HasMore)
{
    public static PageResult<T> Empty { get; } = new([], null, false);
}
