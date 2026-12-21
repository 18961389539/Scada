using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Collector.Drivers;
using Scada.Core.Entities;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;

namespace Scada.Gateway.Hosting;

// 配置与驱动的兼容性校验：网关运行时应用配置与升级前 --ValidateUpgrade 目标机预检共用同一套规则，
// 避免"预检说能升、真正启动却加载不了驱动"。
public static class GatewayConfigurationValidation
{
    public static void Validate(GatewayAgentOptions options, GatewayConfiguration configuration, IProtocolDriverAvailability? drivers)
    {
        if (!GatewayProtocol.IsRevision(configuration.Revision) || configuration.Devices is null || configuration.Tags is null || configuration.Devices.Count > 5000
            || configuration.Devices.Any(x => x is null || x.Device is null || x.Device.Id < 1 || x.Device.GatewayId != options.GatewayId || x.OpcPassword?.Length > 4096)
            || configuration.Devices.Select(x => x.Device.Id).Distinct().Count() != configuration.Devices.Count
            || configuration.Tags.Any(x => x is null || x.Id < 1) || configuration.Tags.Select(x => x.Id).Distinct().Count() != configuration.Tags.Count)
            throw new InvalidDataException("中心配置的标识、设备或测点无效");
        var devices = configuration.Devices.ToDictionary(x => x.Device.Id, x => x.Device);
        foreach (var device in devices.Values) if (ConfigurationValidator.Device(device, drivers: drivers) is string deviceError) throw new InvalidDataException(deviceError);
        foreach (var tag in configuration.Tags)
            if (tag.Kind != Scada.Core.Enums.TagKind.Physical || tag.DeviceId is not int deviceId || !devices.TryGetValue(deviceId, out var device) || ConfigurationValidator.Tag(tag, device) is not null) throw new InvalidDataException("中心测点地址或设备归属无效");
        if (configuration.Tags.GroupBy(x => x.DeviceId).Any(x => x.Count() > GatewayProtocol.MaxValuesPerBatch)) throw new InvalidDataException("单设备测点数超过协议批次限制");
    }

    // 只有启用了 IEC 61850 设备时才需要驱动插件目录；其余协议走内建驱动。
    // 宿主尚未启动时（含升级预检）按与运行时相同的根目录/环境变量读取 Scada 设置，确保看到的是目标机器上的同一份驱动目录。
    public static IProtocolDriverAvailability? ResolveDrivers(GatewayAgentOptions options, IEnumerable<Device> devices, IServiceProvider? hostServices, IDeviceCredentials credentials)
    {
        if (!devices.Any(x => x.Enabled && x.Protocol == Scada.Core.Enums.ProtocolType.Iec61850)) return null;
        if (hostServices is not null) return hostServices.GetService<IProtocolDriverAvailability>();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], ContentRootPath = options.DataRoot });
        var settings = builder.Configuration.GetSection("Scada").Get<ScadaSettings>() ?? new ScadaSettings();
        return new DriverPluginCatalog(Options.Create(settings), credentials, NullLogger<DriverPluginCatalog>.Instance);
    }
}

public sealed record GatewayConfirmedSnapshot(int Format, int GatewayId, string Revision, long ConfirmedTs, GatewayConfiguration Configuration);

// 最后一次被中心确认的配置快照（不含设备口令）：供升级前目标机兼容性校验读取。
// gateway.db 里的状态受服务账号的 DPAPI 保护，管理员在停服后无法解密，因此单独落一份非敏感快照。
public static class GatewayConfirmedSnapshotStore
{
    public const int CurrentFormat = 1;
    public const string FileName = "last-confirmed.json";
    private const long MaxBytes = 32L * 1024 * 1024;

    public static string PathFor(GatewayAgentOptions options) => Path.Combine(options.DataRoot, FileName);

    public static async Task WriteAsync(GatewayAgentOptions options, GatewayConfiguration configuration, long confirmedTs, CancellationToken ct)
    {
        var redacted = configuration with { Devices = configuration.Devices.Select(x => x.OpcPassword is null ? x : x with { OpcPassword = null }).ToArray() };
        var snapshot = new GatewayConfirmedSnapshot(CurrentFormat, options.GatewayId, configuration.Revision, confirmedTs, redacted);
        var path = PathFor(options); var temp = path + ".tmp";
        await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(snapshot, GatewayProtocol.Json), ct);
        File.Move(temp, path, overwrite: true);
    }

    public static GatewayConfirmedSnapshot? Read(GatewayAgentOptions options)
    {
        var path = PathFor(options);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("上次确认的配置快照过大");
        var snapshot = JsonSerializer.Deserialize<GatewayConfirmedSnapshot>(File.ReadAllBytes(path), GatewayProtocol.Json)
            ?? throw new InvalidDataException("上次确认的配置快照为空");
        if (snapshot.Format != CurrentFormat || snapshot.GatewayId != options.GatewayId || snapshot.Configuration is null
            || snapshot.Configuration.Revision != snapshot.Revision || !GatewayProtocol.IsRevision(snapshot.Revision))
            throw new InvalidDataException("上次确认的配置快照与当前网关身份不一致");
        return snapshot;
    }
}

// --ValidateUpgrade=true：在替换旧程序、停旧服务之前，用新版本程序在目标机器上加载"最后一次确认的配置"，
// 确认驱动插件与配置都兼容。不写任何文件、不占用进程租约、不启动采集。
public static class GatewayUpgradeCheck
{
    public const int ExitOk = 0, ExitIncompatible = 2;

    public static int Run(GatewayAgentOptions options)
    {
        // 部署脚本会重定向并读取这几行结论：固定按 UTF-8 输出，避免中文 Windows 代码页下读回乱码导致误判。
        try { Console.OutputEncoding = new System.Text.UTF8Encoding(false); } catch (IOException) { } catch (PlatformNotSupportedException) { }
        GatewayConfirmedSnapshot? snapshot;
        try { snapshot = GatewayConfirmedSnapshotStore.Read(options); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Console.Error.WriteLine($"升级前兼容性校验失败：无法读取上次确认的配置快照（{ex.Message}）。");
            return ExitIncompatible;
        }
        if (snapshot is null)
        {
            Console.WriteLine($"升级前兼容性校验通过：数据目录 {options.DataRoot} 尚无已确认配置，跳过驱动与配置兼容性检查。");
            return ExitOk;
        }
        var revision = snapshot.Revision[..Math.Min(12, snapshot.Revision.Length)];
        try
        {
            var drivers = GatewayConfigurationValidation.ResolveDrivers(options, snapshot.Configuration.Devices.Select(x => x.Device), null, NoCredentials.Instance);
            GatewayConfigurationValidation.Validate(options, snapshot.Configuration, drivers);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine($"升级前兼容性校验失败：上次确认的配置 {revision} 在当前机器的新版本驱动下无法加载（{ex.Message}）。");
            return ExitIncompatible;
        }
        var enabled = snapshot.Configuration.Devices.Count(x => x.Device.Enabled);
        Console.WriteLine($"升级前兼容性校验通过：网关 #{options.GatewayId} 上次确认的配置 {revision}（设备 {snapshot.Configuration.Devices.Count} 台，启用 {enabled} 台，测点 {snapshot.Configuration.Tags.Count} 个）可由当前版本的驱动加载。");
        return ExitOk;
    }

    private sealed class NoCredentials : IDeviceCredentials
    {
        public static readonly NoCredentials Instance = new();
        public string Protect(string password) => throw new NotSupportedException("升级预检不写入设备口令");
        public string Unprotect(string password) => throw new NotSupportedException("升级预检不读取设备口令");
    }
}