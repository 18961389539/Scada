namespace Scada.Core.Entities;

/// <summary>HTTP 写操作的幂等键记录：与业务写入同事务提交，重试/重启后直接重放首次响应。</summary>
public sealed class IdempotencyRecord
{
    public int Id { get; set; }
    /// <summary>作用域：用户 + 方法 + 路径；与 Key 组成唯一索引。</summary>
    public string Scope { get; set; } = "";
    public string Key { get; set; } = "";
    /// <summary>请求指纹（方法、路径、查询串与请求体的 SHA-256）。</summary>
    public string RequestHash { get; set; } = "";
    public int StatusCode { get; set; }
    public string ContentType { get; set; } = "";
    public string? Location { get; set; }
    public string? Body { get; set; }
    public long CreatedTs { get; set; }
    public long ExpiresTs { get; set; }
}