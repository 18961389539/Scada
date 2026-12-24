using Scada.Core.Models;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

/// <summary>
/// 六类显式状态机的统一目录：设备连接、报警、控制命令、网关命令、工程发布、脚本任务
/// 共用同一结构返回状态、事件、转换表与完整拒绝码，便于界面、诊断与契约测试核对。
/// </summary>
public static class StateMachineEndpoints
{
    public static void MapStateMachineEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/state-machines").RequireAuthorization(AccessPolicies.View);
        group.MapGet("", () => Results.Ok(StateMachineCatalog.All));
        group.MapGet("/{name}", (string name) =>
        {
            var item = StateMachineCatalog.All.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            return item is null ? Results.NotFound() : Results.Ok(item);
        });
    }
}
