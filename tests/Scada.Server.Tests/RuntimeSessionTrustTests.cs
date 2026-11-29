using Scada.Server.Ha;

namespace Scada.Server.Tests;

public class RuntimeSessionTrustTests
{
    [Fact]
    public void LegacyStateWithoutPersistedFlagIsTrusted()
    {
        Assert.True(RuntimeSessionTrust.Initial(null));
        Assert.True(RuntimeSessionTrust.Initial(true));
        Assert.False(RuntimeSessionTrust.Initial(false));
    }

    [Fact]
    public void PromoteWithRuntimeGapClearsTrust()
    {
        Assert.False(RuntimeSessionTrust.AfterPromote(3, true));
        Assert.False(RuntimeSessionTrust.AfterPromote(1, false));
    }

    [Fact]
    public void PromoteWithZeroLagDoesNotRestorePreviouslyUntrustedNode()
    {
        // 新主重启后落后计数会从 0 开始，不能据此恢复信任。
        Assert.False(RuntimeSessionTrust.AfterPromote(0, false));
        Assert.True(RuntimeSessionTrust.AfterPromote(0, true));
    }

    [Fact]
    public void CatchUpRequiresAnObservedSync()
    {
        Assert.False(RuntimeSessionTrust.AfterReplicationCatchUp(0, false, observedSync: false));
        Assert.True(RuntimeSessionTrust.AfterReplicationCatchUp(0, false, observedSync: true));
        Assert.False(RuntimeSessionTrust.AfterReplicationCatchUp(4, false, observedSync: true));
        Assert.True(RuntimeSessionTrust.AfterReplicationCatchUp(4, true, observedSync: false));
    }
}
