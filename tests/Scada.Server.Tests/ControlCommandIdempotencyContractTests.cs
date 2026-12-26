using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Data;
using Scada.Engine.Control;

namespace Scada.Server.Tests;

/// <summary>
/// P1-23 控制命令幂等契约：服务层并发同幂等键只执行一次；重放返回首次命令号；
/// 同键不同载荷必须冲突；账本最终收敛为一条 Completed 且释放执行槽。
/// </summary>
public sealed class ControlCommandIdempotencyContractTests
    : IClassFixture<ControlFinalExecutionGuardTests.FinalGuardSite>
{
    private readonly ControlFinalExecutionGuardTests.FinalGuardSite _site;
    public ControlCommandIdempotencyContractTests(ControlFinalExecutionGuardTests.FinalGuardSite site) => _site = site;

    [Fact]
    public async Task ConcurrentSameIdempotencyKeyExecutesOnceReplaysAndRejectsChangedPayload()
    {
        var admin = await _site.ClientAsync("admin");
        var created = await admin.PostAsJsonAsync("/api/tags",
            _site.TagBody(_site.DeviceA, "幂等契约-" + Guid.NewGuid().ToString("N")[..6]));
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var tagId = body.RootElement.GetProperty("id").GetInt32();
        _site.Services.GetRequiredService<IRealtimeCache>()
            .Set(new TagValue(tagId, 0, TagQuality.Good, ScadaTime.NowMs()));

        var collector = _site.Services.GetRequiredService<ControlFinalExecutionGuardTests.GuardLocalCollector>();
        var commands = _site.Services.GetRequiredService<ControlCommandService>();
        var runtime = _site.Services.GetRequiredService<IDbContextFactory<RuntimeDbContext>>();
        var key = "contract-" + Guid.NewGuid().ToString("N");
        var actor = new ControlActor(_site.RevokeUserId, "revokeA");

        var submissions = Enumerable.Range(0, 12).Select(_ => commands.SubmitAsync(
            new ControlSubmission(tagId, 7, actor, ControlOrigin.Operator, "幂等契约",
                Confirmed: true, RequestId: Guid.NewGuid(), IdempotencyKey: key), default)).ToArray();
        var results = await Task.WhenAll(submissions).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, collector.Count(tagId));
        var completed = results.Where(r => r.Success && r.Outcome == GatewayCommandOutcome.Confirmed).ToArray();
        Assert.NotEmpty(completed);
        var commandId = completed[0].CommandId;
        Assert.NotNull(commandId);
        Assert.All(results, result => Assert.Equal(commandId, result.CommandId));
        Assert.Equal(1, results.Count(r => r.Success && !r.IdempotentReplay));
        Assert.All(results.Where(r => !r.Success), result =>
            Assert.Equal(ControlResultCodes.CommandInProgress, result.ErrorCode));

        var replay = await commands.SubmitAsync(new ControlSubmission(tagId, 7, actor, ControlOrigin.Operator,
            "幂等契约", Confirmed: true, RequestId: Guid.NewGuid(), IdempotencyKey: key), default);
        Assert.True(replay.Success, replay.Message);
        Assert.True(replay.IdempotentReplay);
        Assert.Equal(commandId, replay.CommandId);
        Assert.Equal(7, replay.ReadBack);
        Assert.Equal(1, collector.Count(tagId));

        var conflict = await commands.SubmitAsync(new ControlSubmission(tagId, 8, actor, ControlOrigin.Operator,
            "幂等契约", Confirmed: true, RequestId: Guid.NewGuid(), IdempotencyKey: key), default);
        Assert.False(conflict.Success);
        Assert.Equal(ControlResultCodes.PayloadConflict, conflict.ErrorCode);
        Assert.Equal(1, collector.Count(tagId));

        await using var db = await runtime.CreateDbContextAsync();
        var rows = await db.ControlCommands.AsNoTracking().Where(x => x.IdempotencyKey == key).ToListAsync();
        var row = Assert.Single(rows);
        Assert.Equal(commandId, row.Id);
        Assert.Equal(ControlCommandStatus.Completed, row.Status);
        Assert.Null(row.ExecutionSlot);
        Assert.NotNull(row.ResultJson);
    }
}
