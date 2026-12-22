using Scada.Core.Acquisition;

namespace Scada.Core.Models;

/// <summary>采集负载预测的等级：按预计通信占用率划分。</summary>
public enum AcquisitionLoadGrade
{
    Normal = 0,
    Warning = 1,
    Saturated = 2,
}

/// <summary>单个采集档位的负载预测。周期单位毫秒，占用率为“预计通信耗时 / 目标周期”。</summary>
public sealed record AcquisitionLoadLaneForecast(
    int TargetIntervalMs,
    AcquisitionLevel Level,
    int TagCount,
    int BlockCount,
    double PollsPerSecond,
    double EstimatedPollMs,
    double LoadPercent,
    int RecommendedIntervalMs);

/// <summary>
/// 单台设备的采集负载预测：根据有效采集路径、各档位周期、读块数量与最近实测通信耗时估算。
/// 它用于回答两个问题：当前配置下设备通信占用率是否接近饱和，以及哪些档位最该先放宽周期。
/// </summary>
public sealed record AcquisitionLoadForecast(
    int DeviceId,
    string DeviceName,
    string Protocol,
    int? ChannelId,
    int? GatewayId,
    bool BatchReadEnabled,
    AcquisitionLevel Level,
    double PollsPerSecond,
    double TransactionsPerSecond,
    double EstimatedPollMs,
    double UtilizationPercent,
    AcquisitionLoadGrade Grade,
    double MeasuredCommP95Ms,
    IReadOnlyList<AcquisitionLoadLaneForecast> Lanes,
    IReadOnlyList<string> Recommendations);

/// <summary>共享通道的负载预测：成员设备预计通信占用之和（单总线同一时刻只有一个事务）。</summary>
public sealed record ChannelLoadForecast(
    int ChannelId,
    int DeviceCount,
    double TransactionsPerSecond,
    double UtilizationPercent,
    AcquisitionLoadGrade Grade,
    IReadOnlyList<int> SaturatedDeviceIds);

/// <summary>站点级采集负载预测总览，供接口与诊断包一次取回。</summary>
public sealed record AcquisitionLoadForecastOverview(
    long CapturedTs,
    int DeviceCount,
    int SaturatedCount,
    int WarningCount,
    double TransactionsPerSecond,
    IReadOnlyList<AcquisitionLoadForecast> Devices,
    IReadOnlyList<ChannelLoadForecast> Channels);