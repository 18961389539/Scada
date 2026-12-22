using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Data.Tests;

/// <summary>
/// 配置损坏故障注入：配置库文件损坏导致重载失败时，ConfigSnapshot 必须拒绝本次加载
/// 并继续提供上一份可用版本（设备/测点/版本号保持不变），不能把在线快照清空或替换成半成品；
/// 恢复有效配置后重载照常成功。
/// </summary>
public sealed class ConfigSnapshotCorruptionTests
{
    [Fact]
    public async Task CorruptedConfigReloadIsRejectedAndKeepsLastUsableSnapshot()
    {
        using var root = new TempRoot();
        var dbPath = root.Path("config.db");
        var services = new ServiceCollection();
        services.AddDbContextFactory<ConfigDbContext>(options => options
            .UseSqlite($"Data Source={dbPath};Pooling=False"));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ConfigDbContext>>();

        int deviceId, tagId;
        await using (var seed = await factory.CreateDbContextAsync())
        {
            await seed.Database.EnsureCreatedAsync();
            var area = new Area { Name = "A车间" };
            seed.Areas.Add(area);
            await seed.SaveChangesAsync();

            var device = new Device
            {
                Name = "PLC-1",
                Protocol = ProtocolType.ModbusTcp,
                Host = "127.0.0.1",
                Port = 1502,
                StationNumber = 1,
                ByteOrder = ByteOrder.ABCD,
                PollIntervalMs = 1000,
                TimeoutMs = 500,
                Enabled = true,
                AreaId = area.Id
            };
            seed.Devices.Add(device);
            await seed.SaveChangesAsync();

            var tag = new Tag
            {
                DeviceId = device.Id,
                Name = "A温度",
                Area = TagArea.HoldingRegister,
                Address = 0,
                DataType = TagDataType.Float,
                Scale = 1.0,
                Offset = 0.0,
                Writable = false,
                ArchiveMode = ArchiveMode.None,
                Deadband = 0.0,
                ArchivePeriodSec = 600
            };
            seed.Tags.Add(tag);
            await seed.SaveChangesAsync();
            deviceId = device.Id;
            tagId = tag.Id;
        }

        var snapshot = new ConfigSnapshot(factory);
        await snapshot.ReloadAsync();
        var version = snapshot.Version;
        var collectionVersion = snapshot.CollectionVersion;
        var loadedAt = snapshot.LoadedAt;
        Assert.Single(snapshot.Devices);
        Assert.Single(snapshot.Tags);
        Assert.True(snapshot.TryGetTag(tagId, out var loadedTag) && loadedTag.Name == "A温度");
        Assert.True(snapshot.TryGetDevice(deviceId, out _));

        // 备份可用版本后把配置库文件写成垃圾数据，模拟磁盘损坏/写坏文件。
        var backupPath = root.Path("config.valid.db");
        File.Copy(dbPath, backupPath);
        await File.WriteAllBytesAsync(dbPath, Enumerable.Repeat((byte)0x5A, 8192).ToArray());

        await Assert.ThrowsAnyAsync<Exception>(() => snapshot.ReloadAsync());

        // 拒绝加载：上一份可用版本必须原样保留。
        Assert.Equal(version, snapshot.Version);
        Assert.Equal(collectionVersion, snapshot.CollectionVersion);
        Assert.Equal(loadedAt, snapshot.LoadedAt);
        Assert.Single(snapshot.Devices);
        Assert.Single(snapshot.Tags);
        Assert.True(snapshot.TryGetTag(tagId, out loadedTag) && loadedTag.Name == "A温度");
        Assert.True(snapshot.TryGetDevice(deviceId, out var keptDevice) && keptDevice.Name == "PLC-1");

        // 恢复有效配置后重载成功，版本与内容保持可用。
        File.Copy(backupPath, dbPath, overwrite: true);
        await snapshot.ReloadAsync();
        Assert.Single(snapshot.Devices);
        Assert.Single(snapshot.Tags);
        Assert.Equal(version, snapshot.Version);
        Assert.True(snapshot.TryGetTag(tagId, out loadedTag) && loadedTag.Name == "A温度");
    }
}