using System.Text.Json.Serialization;
using Scada.Core.Security;

namespace Scada.Core.Entities;

public sealed class GatewayControlCommand
{
    public Guid Id { get; set; }
    public int GatewayId { get; set; }
    public Guid StreamId { get; set; }
    [JsonIgnore] public Guid SessionId { get; set; }
    public int DeviceId { get; set; }
    public int TagId { get; set; }
    public double Value { get; set; }
    public string? Text { get; set; }
    public string Revision { get; set; } = "";
    public long CreatedTs { get; set; }
    public long ExpiresTs { get; set; }
    public string State { get; set; } = "Queued";
    public int UserId { get; set; }
    public string UserName { get; set; } = "";
    public string? IdempotencyKey { get; set; }
    public long RequestedAt { get; set; }
    public string? ExpectedDeviceState { get; set; }
    public string? InterlockSnapshot { get; set; }
    [Sensitive]
    [JsonIgnore] public string? ProtectedExecutionToken { get; set; }
    [Sensitive]
    [JsonIgnore] public string? ExecutionTokenHash { get; set; }
    public string? ResultJson { get; set; }
    public string? ErrorCode { get; set; }
    public string? ResultCode { get; set; }
    public string? CorrelationId { get; set; }
    [JsonIgnore] public string? ReceiptHash { get; set; }
    public long? ExecutedAt { get; set; }
    public long? CompletedTs { get; set; }
}
