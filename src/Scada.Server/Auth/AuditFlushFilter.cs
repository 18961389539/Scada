using Scada.Core.Security;
using Scada.Data.Auditing;

namespace Scada.Server.Auth;

/// <summary>
/// 审计发件箱的请求级补投。端点自己开了事务时，拦截器在 SavedChanges 阶段不能另开配置库连接
/// （会等写锁），只能等事务提交。这个过滤器在结果写出前检查本次请求是否产生过审计行，
/// 有则补一次内联投递，保证「保存成功即可在审计页看到」的时效；投不动仍由后台服务重试。
/// </summary>
public sealed class AuditFlushFilter(AuditOutboxDrainer drainer) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var result = await next(context);
        if (!AuditContext.ConsumePendingFlush()) return result;

        try
        {
            // 事务已提交，可以等待其他 drain 完成；这样不会因为后台任务正持闸而漏掉本次补投。
            await drainer.DrainAsync(AuditOutboxDrainer.BatchSize, AuditOutboxDrainer.InlineTimeoutSeconds, context.HttpContext.RequestAborted);
        }
        catch (OperationCanceledException) when (context.HttpContext.RequestAborted.IsCancellationRequested)
        {
            // 客户端断开：行已在发件箱，后台会补投。
        }
        return result;
    }
}
