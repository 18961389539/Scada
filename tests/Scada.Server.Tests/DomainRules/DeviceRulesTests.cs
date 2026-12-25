using Scada.Core.Entities;
using Scada.Server.Devices.Validators;

namespace Scada.Server.Tests.DomainRules;

public sealed class DeviceRulesTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("all", true)]
    [InlineData("online", false)]
    public void IsAll_MatchesAllSelector(string? value, bool expected) =>
        Assert.Equal(expected, DeviceRules.IsAll(value));

    [Fact]
    public void BusChannelsIncludePrimaryAndStandbyPaths()
    {
        var device = new Device
        {
            ChannelId = 5,
            AcquisitionPaths =
            [
                new DeviceAcquisitionPath { ChannelId = 6 },
                new DeviceAcquisitionPath { ChannelId = 5 },
                new DeviceAcquisitionPath { ChannelId = null }
            ]
        };
        Assert.Equal(new[] { 5, 6 }, DeviceRules.BusChannelIds(device).OrderBy(x => x));
    }

    [Fact]
    public void OrderDevicesSupportsStableServerSideSort()
    {
        var devices = new[]
        {
            new Device { Id = 1, Name = "B", StationNumber = 3 },
            new Device { Id = 2, Name = "A", StationNumber = 2 },
            new Device { Id = 3, Name = "A", StationNumber = 1 }
        }.AsQueryable();

        Assert.Equal(new[] { 2, 3, 1 }, DeviceRules.OrderDevices(devices, "name", "ascending").Select(x => x.Id));
        Assert.Equal(new[] { 1, 2, 3 }, DeviceRules.OrderDevices(devices, "stationNumber", "descending").Select(x => x.Id));
    }

    [Fact]
    public void UnknownHealthFilterOnlyMatchesMissingStatus()
    {
        Assert.True(DeviceRules.MatchesHealthFilter(null, "unknown"));
        Assert.False(DeviceRules.MatchesHealthFilter(null, "online"));
        Assert.False(DeviceRules.MatchesHealthFilter(null, "fault"));
        Assert.True(DeviceRules.MatchesHealthFilter(null, "all"));
    }
}
