using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>网关命令在真正授权下发（生成执行令牌）前再次执行同一套最终校验。</summary>
public partial class GatewayCenterTests
{
    [Fact]
    public async Task GatewayAuthorizationRechecksModeLockoutAndInterlockAfterReservation()
    {
        foreach (var change in new[] { "mode", "lockout", "interlock" })
        {
            await using var rig = await Rig.CreateAsync();
            await rig.EnableCommandsAsync();
            if (change == "interlock")
            {
                await using var db = rig.Factory.CreateDbContext();
                db.ControlPoints.Add(new ControlPoint { TagId = rig.TagId, PermitExpression = $"#{rig.TagId} > 0" });
                await db.SaveChangesAsync();
                rig.Cache.Set(new TagValue(rig.TagId, 1, TagQuality.Good, rig.Clock.Now));
            }
            var id = Guid.NewGuid();
            var pending = rig.Service.ExecuteCommandAsync(rig.DeviceId, rig.TagId, 7,
                new(id, rig.OperatorId, "operator"), default);
            var offer = await rig.Service.CommandOffersAsync(rig.Caller, rig.Session.SessionId, default);
            Assert.Equal(id, Assert.Single(offer.Commands).Id);

            await using (var runtime = await rig.Runtime.CreateDbContextAsync())
            {
                if (change == "mode")
                    runtime.DeviceControlStates.Add(new DeviceControlState
                    {
                        DeviceId = rig.DeviceId, Mode = DeviceControlMode.Local, Reason = "现场接管",
                        ChangedBy = "operator", ChangedTs = rig.Clock.Now
                    });
                if (change == "lockout")
                    runtime.ControlLockouts.Add(new ControlLockout
                    {
                        DeviceId = rig.DeviceId, Kind = ControlLockoutKind.NoOperate, Reason = "检修挂牌",
                        PlacedBy = "operator", PlacedByUserId = rig.OperatorId, PlacedTs = rig.Clock.Now
                    });
                await runtime.SaveChangesAsync();
            }
            if (change == "interlock")
                rig.Cache.Set(new TagValue(rig.TagId, 0, TagQuality.Good, rig.Clock.Now));

            var denied = await Assert.ThrowsAsync<GatewayRequestException>(() =>
                rig.Service.AuthorizeCommandAsync(rig.Caller, rig.Session.SessionId, id, default));
            Assert.Equal("command_not_executable", denied.Code);
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(result.Success);
            Assert.Equal(GatewayCommandOutcome.NotSent, result.Outcome);
            var expected = change switch
            {
                "mode" => ControlResultCodes.DeviceLocal,
                "lockout" => ControlResultCodes.LockoutNoOperate,
                _ => ControlResultCodes.InterlockUnmet
            };
            Assert.True(result.ErrorCode == expected, $"{change}: {result.Message}");
            await using (var verify = await rig.Runtime.CreateDbContextAsync())
            {
                var row = await verify.GatewayCommands.AsNoTracking().SingleAsync(x => x.Id == id);
                Assert.Equal(expected, row.ErrorCode);
                Assert.Equal(expected, row.ResultCode);
            }
        }
    }
}
