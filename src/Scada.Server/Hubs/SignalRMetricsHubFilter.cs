using Microsoft.AspNetCore.SignalR;
using Scada.Core.Observability;

namespace Scada.Server.Hubs;

/// <summary>统计所有 SignalR Hub 入站调用；出站消息在 RealtimeOutboundDispatcher 实际发送成功后计数。</summary>
public sealed class SignalRMetricsHubFilter : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocationContext,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        ScadaMetrics.SignalRMessage(inbound: true);
        return await next(invocationContext);
    }
}
