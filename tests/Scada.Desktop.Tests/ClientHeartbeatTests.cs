using Scada.Desktop.Api;
using Scada.Desktop.Runtime;

namespace Scada.Desktop.Tests;

public sealed class ClientHeartbeatTests
{
    private static readonly SessionData Session = new("token", "2099-01-01", "{}", null, false);

    [Fact]
    public async Task ReturnsNullWithoutApiOrSession()
    {
        using var withoutApi = new ClientHeartbeat(() => null, () => Session, Payload);
        Assert.Null(await withoutApi.SendNowAsync());

        var api = new FakeApi();
        using var withoutSession = new ClientHeartbeat(() => api, () => null, Payload);
        Assert.Null(await withoutSession.SendNowAsync());
        Assert.Equal(0, api.Calls);
    }

    [Theory]
    [InlineData(1, 10)]
    [InlineData(45, 45)]
    [InlineData(9999, 600)]
    public void StartClampsToSupportedRange(int requested, int expected)
    {
        using var heartbeat = new ClientHeartbeat(() => new FakeApi(), () => Session, Payload);
        heartbeat.Start(requested);
        Assert.Equal(expected, heartbeat.IntervalSeconds);
    }

    /// <summary>服务端把周期改成 60 秒后，客户端下一次心跳要按新值重排，而不是继续 30 秒。</summary>
    [Fact]
    public async Task ServerIntervalRearmsTimer()
    {
        var api = new FakeApi { Result = new HeartbeatResult(true, 0, "n", "Primary", null, 60) };
        using var heartbeat = new ClientHeartbeat(() => api, () => Session, Payload);
        heartbeat.Start(30);

        var result = await heartbeat.SendNowAsync();

        Assert.NotNull(result);
        Assert.Equal(60, heartbeat.IntervalSeconds);
    }

    [Fact]
    public async Task OutOfRangeServerIntervalIsIgnored()
    {
        var api = new FakeApi { Result = new HeartbeatResult(true, 0, "n", "Primary", null, 5) };
        using var heartbeat = new ClientHeartbeat(() => api, () => Session, Payload);
        heartbeat.Start(30);

        await heartbeat.SendNowAsync();

        Assert.Equal(30, heartbeat.IntervalSeconds);
    }

    /// <summary>心跳失败只能记日志，不能把异常抛给画面线程。</summary>
    [Fact]
    public async Task FailuresAreSwallowed()
    {
        var api = new FakeApi { Error = new ApiException("离线") };
        using var heartbeat = new ClientHeartbeat(() => api, () => Session, Payload);

        Assert.Null(await heartbeat.SendNowAsync());
    }

    /// <summary>心跳成功/失败通知诊断状态，订阅方异常不能影响心跳本身。</summary>
    [Fact]
    public async Task ReportsSuccessAndFailureToObservers()
    {
        var okApi = new FakeApi { Result = new HeartbeatResult(true, 0, "node-a", "Primary", null, 45) };
        using var ok = new ClientHeartbeat(() => okApi, () => Session, Payload);
        HeartbeatResult? succeeded = null;
        string? failed = null;
        ok.Succeeded += result => succeeded = result;
        ok.Failed += error => failed = error;
        await ok.SendNowAsync();
        Assert.NotNull(succeeded);
        Assert.Equal("node-a", succeeded!.Node);
        Assert.Equal("Primary", succeeded.HaRole);
        Assert.Null(failed);

        var failingApi = new FakeApi { Error = new ApiException("离线") };
        using var failing = new ClientHeartbeat(() => failingApi, () => Session, Payload);
        failing.Failed += error => failed = error;
        Assert.Null(await failing.SendNowAsync());
        Assert.Equal("离线", failed);
    }

    private static HeartbeatPayload Payload() => new(
        Guid.NewGuid().ToString("D"), "PC", "operator", "1.0.0", "131.0", "boot", "screen", 1, "总览", "user", null);

    private sealed class FakeApi : IHeartbeatClient
    {
        public HeartbeatResult? Result { get; init; }
        public Exception? Error { get; init; }
        public int Calls { get; private set; }

        public Task<HeartbeatResult> HeartbeatAsync(string token, HeartbeatPayload payload, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Error is not null
                ? Task.FromException<HeartbeatResult>(Error)
                : Task.FromResult(Result ?? new HeartbeatResult(true, 0, "n", "Primary", null, 30));
        }
    }
}
