using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Server.Auth;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

public sealed record DeviceStateHistoryPage(
    int DeviceId,
    DeviceState? CurrentState,
    string? StateReason,
    long? StateChangedTs,
    string? RecoveryAction,
    string? Operator,
    string? Error,
    IReadOnlyList<DeviceStateChange> Items);

public sealed record DeviceStateOption(string State, string Label);

public sealed record DeviceStateMachineInfo(
    IReadOnlyList<DeviceStateOption> States,
    IReadOnlyList<DeviceTransitionRow> Transitions,
    IReadOnlyList<string> Events,
    IReadOnlyList<StateMachineRejectReason> Rejects);

/// <summary>
/// 统一设备状态机（评审项 05）：设备状态变更历史、全局最近变更与状态转换表。
/// 所有页面读取同一个 DeviceState（/api/health 的 devices[].state 或设备详情的 state），历史只从这里查。
/// </summary>
public static class DeviceStateEndpoints
{
    public static void MapDeviceStateEndpoints(this IEndpointRouteBuilder root)
    {
        var group = root.MapGroup("/api/devices").RequireAuthorization(AccessPolicies.View);

        group.MapGet("/{id:int}/state-history", async (int id, int? limit, ICollectorControl collector, DeviceStateHistoryService history, HttpContext http, CancellationToken ct) =>
        {
            var access = await http.GetAccessAsync();
            if (!access.CanDevice(Permission.View, id)) return Results.NotFound();
            var status = collector.GetStatuses().FirstOrDefault(x => x.DeviceId == id);
            var items = await history.GetHistoryAsync(id, limit ?? 100, ct);
            var state = status is null ? (DeviceState?)null : DeviceStateProjection.Resolve(status);
            return Results.Ok(new DeviceStateHistoryPage(id, state, status?.StateReason, status?.StateChangedTs,
                status?.RecoveryAction, status?.Operator, status?.Error, items));
        }).Produces<DeviceStateHistoryPage>(StatusCodes.Status200OK);

        group.MapGet("/state-changes", async (int? deviceId, int? limit, DeviceStateHistoryService history, CancellationToken ct) =>
            Results.Ok(await history.GetHistoryAsync(deviceId, limit ?? 100, ct)))
            .Produces<IReadOnlyList<DeviceStateChange>>(StatusCodes.Status200OK);

        group.MapGet("/state-machine", () => Results.Ok(new DeviceStateMachineInfo(
            Enum.GetValues<DeviceState>().Select(state => new DeviceStateOption(state.ToString(), DeviceStateMachine.Label(state))).ToList(),
            DeviceStateMachine.Table, DeviceStateMachine.Events, DeviceStateMachine.Rejects)))
            .Produces<DeviceStateMachineInfo>(StatusCodes.Status200OK);
    }
}
