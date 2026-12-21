using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;

namespace Scada.Data.Auditing;

/// <summary>
/// 手工审计的发件箱入口。配置实体没实现 <see cref="Scada.Core.Entities.IAuditedEntity"/>、
/// 或需要业务化文案时，由调用方构造 <see cref="OperationLog"/> 后通过这里入队。
///
/// 关键约束：发件箱行必须和业务写入走同一个 <see cref="ConfigDbContext"/> 的 SaveChanges，
/// 这样"配置改了、审计没写"的窗口才不存在。调用方不要再另开运行库上下文写 OperationLogs。
/// </summary>
public static class AuditOutbox
{
    // 中文直接落库（不转 \uXXXX）：发件箱里的 JSON 要能被人直接读，也省一半体积。
    internal static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// 把一条审计加入配置库发件箱，随调用方下一次 SaveChanges 提交。
    /// </summary>
    /// <param name="lateTargetId">
    /// 新增实体的主键保存后才有值；传入取值委托后，拦截器会在 SavedChanges 里回填 TargetId。
    /// 更新/删除场景目标已存在，直接传 null。
    /// </param>
    public static AuditOutboxEntry Enqueue(ConfigDbContext db, OperationLog log, Func<object?>? lateTargetId = null)
    {
        var now = log.Ts == 0 ? ScadaTime.NowMs() : log.Ts;
        var row = new AuditOutboxEntry
        {
            CreatedTs = now,
            Payload = JsonSerializer.Serialize(log, PayloadJson),
            NextAttemptTs = now
        };
        db.Set<AuditOutboxEntry>().Add(row);
        // 端点可能自己开了事务：拦截器不能在事务提交前读配置库，由请求结束前的过滤器补投。
        AuditContext.MarkPendingFlush();
        // 即使没有主键要回填也登记一次：拦截器据此在保存后触发一次内联投递，
        // 保持与自动审计相同的"保存后很快就能在审计页看到"的时效。
        if (lateTargetId is null) AuditInterceptor.TrackManual(db, row, log);
        else AuditInterceptor.TrackLateTargetId(db, row, log, lateTargetId);
        return row;
    }

    /// <summary>
    /// 事务提交后的即时投递。供不经过 HTTP 请求过滤器的直接调用方（导入工具、后台任务）使用：
    /// 成功后审计立即可见，失败也不影响业务结果，发件箱行仍由后台服务重试。
    /// </summary>
    public static async Task TryDeliverAsync(RuntimeDbContext runtime, IReadOnlyCollection<AuditOutboxEntry> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        try
        {
            var ids = rows.Select(x => x.Id).Where(id => id > 0).ToArray();
            var seen = ids.Length == 0
                ? []
                : await runtime.OperationLogs.AsNoTracking()
                    .Where(x => x.SourceId != null && ids.Contains(x.SourceId.Value))
                    .Select(x => x.SourceId!.Value)
                    .ToListAsync(ct);
            foreach (var row in rows)
            {
                // 只投已落库的行：Id 为 0 说明调用方在提交前就调用了本方法，交给后台投递。
                if (row.Id <= 0 || seen.Contains(row.Id)) continue;
                // 损坏行跳过并留在发件箱，由后台投递器移入隔离区；不能让一条坏载荷中断整批的直接投递。
                if (!AuditOutboxDrainer.TryDeserialize(row.Payload, out var log, out _)) continue;
                // 与后台投递器使用同一个幂等键：即便两边同时投递，也只会落一条。
                log.SourceId = row.Id;
                runtime.OperationLogs.Add(log);
            }
            await runtime.SaveChangesAsync(ct);
        }
        catch (Exception)
        {
            // 审计是旁路：发件箱行已提交，后台服务会继续重试。
        }
    }
}
