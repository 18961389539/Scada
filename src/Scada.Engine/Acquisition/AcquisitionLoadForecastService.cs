using Microsoft.Extensions.Options;
using Scada.Core.Acquisition;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Protocols;

namespace Scada.Engine.Acquisition;

/// <summary>
/// 站点级采集负载预测服务：按每台设备当前生效的采集路径（主/备/网关）聚合档位周期、读块数量与实测通信耗时，
/// 输出设备级与共享通道级的预计利用率及周期调整建议。
/// 纯只读计算，不连接现场设备；采集诊断缺失（如本机不采集或网关采集）时退回按协议能力与配置估算。
/// 之所以放在 Engine/Acquisition 并与 <see cref="IDeviceAcquisitionPaths"/> 对齐，是因为同一台设备切到备路径或
/// 网关路径后所属通道与协议能力会变化，负载预测必须按“当前生效路径”而不是静态主配置来算。
/// </summary>
public sealed class AcquisitionLoadForecastService(
    IConfigSnapshot config,
    IOptions<ScadaSettings> settings,
    IReadPlanBuilder? plans = null,
    IDeviceDriverFactory? drivers = null,
    ICollectorDiagnostics? collector = null,
    IDeviceAcquisitionPaths? paths = null)
{
    private readonly IDeviceAcquisitionPaths _paths = paths ?? PrimaryDeviceAcquisitionPaths.Instance;

    public AcquisitionLoadForecastOverview GetOverview()
    {
        var value = settings.Value;
        var devices = config.Devices.Where(x => x.Enabled).OrderBy(x => x.Id).Select(device => ForecastDevice(device, value)).ToList();
        var channels = devices.Select(x => x.ChannelId).OfType<int>().Distinct().OrderBy(x => x)
            .Select(channelId => AcquisitionLoadForecaster.ForecastChannel(channelId, devices, value))
            .ToList();
        return new AcquisitionLoadForecastOverview(
            ScadaTime.NowMs(),
            devices.Count,
            devices.Count(x => x.Grade == AcquisitionLoadGrade.Saturated),
            devices.Count(x => x.Grade == AcquisitionLoadGrade.Warning),
            devices.Sum(x => x.TransactionsPerSecond),
            devices,
            channels);
    }

    public AcquisitionLoadForecast? GetDevice(int deviceId)
    {
        var device = config.TryGetDevice(deviceId, out var found) ? found : null;
        return device is null ? null : ForecastDevice(device, settings.Value);
    }

    public ChannelLoadForecast? GetChannel(int channelId)
    {
        var value = settings.Value;
        var devices = config.Devices.Where(x => x.Enabled).OrderBy(x => x.Id).Select(device => ForecastDevice(device, value)).ToList();
        return devices.Any(x => x.ChannelId == channelId)
            ? AcquisitionLoadForecaster.ForecastChannel(channelId, devices, value)
            : null;
    }

    private AcquisitionLoadForecast ForecastDevice(Device device, ScadaSettings value)
    {
        var tags = config.TagsOfDevice(device.Id).Where(x => x.Kind == TagKind.Physical).ToList();
        var route = _paths.Resolve(device);
        var effective = DeviceAcquisitionRules.Apply(device, route);
        var capabilities = drivers?.GetCapabilities(effective) ?? DriverCapabilityCatalog.For(effective.Protocol);
        IReadOnlyList<CollectorScanLaneStats>? measured = null;
        if (route.GatewayId is null && device.Enabled && collector is not null)
            measured = collector.GetDiagnostics(device.Id)?.ScanLanes;
        return AcquisitionLoadForecaster.Forecast(
            effective,
            tags,
            route,
            capabilities,
            value,
            plans is null ? null : (d, laneTags) => plans.Build(d, laneTags).Blocks.Count,
            measured);
    }
}