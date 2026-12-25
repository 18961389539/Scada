using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Core.Protocols;

/// <summary>
/// 内置驱动能力声明表。每个内置协议都必须在这里声明读取上限、批量读写、订阅、时间戳、质量码、
/// 断线重连、模拟、诊断、最大地址范围、最大批量点数、推荐扫描周期、文本能力、即时读取、
/// 回读延迟和支持平台；配置校验、读取计划分块、追溯即时读取、前端能力矩阵与诊断目录统一从这里取。
/// </summary>
public static class DriverCapabilityCatalog
{
    private static readonly IReadOnlyDictionary<ProtocolType, DriverCapabilities> Declared = new Dictionary<ProtocolType, DriverCapabilities>
    {
        [ProtocolType.ModbusTcp] = Modbus(),
        [ProtocolType.ModbusRtu] = Modbus(),
        [ProtocolType.ModbusAscii] = Modbus(),
        [ProtocolType.ModbusRtuOverTcp] = Modbus(),
        [ProtocolType.SiemensS7] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 200, SupportsBatchRead = true,
            SupportsText = true, SupportsImmediateRead = true, ReadBackDelayMs = 100,
            MaxAddressRange = 65535, MaxBatchPoints = 200, RecommendedScanPeriodMs = 500
        },
        [ProtocolType.OpcUa] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = true, SupportsImmediateRead = false, ReadBackDelayMs = 0,
            SupportsTimestamp = true, SupportsQualityCode = true,
            MaxAddressRange = 0, MaxBatchPoints = 100, RecommendedScanPeriodMs = 500
        },
        [ProtocolType.Mqtt] = Push(timestamp: true, maxBatchPoints: 256),
        [ProtocolType.SparkplugB] = Push(timestamp: true, maxBatchPoints: 256),
        [ProtocolType.MitsubishiMc] = new()
        {
            MaxReadRegisters = 480, MaxReadBits = 1792, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = true, ReadBackDelayMs = 100,
            MaxAddressRange = 65535, MaxBatchPoints = 480, RecommendedScanPeriodMs = 500
        },
        [ProtocolType.OmronFins] = new()
        {
            MaxReadRegisters = 499, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = true, ReadBackDelayMs = 100,
            MaxAddressRange = 65535, MaxBatchPoints = 499, RecommendedScanPeriodMs = 500
        },
        [ProtocolType.Iec104] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0,
            SupportsTimestamp = true, SupportsQualityCode = true,
            MaxAddressRange = 16_777_215, MaxBatchPoints = 256, RecommendedScanPeriodMs = 1000
        },
        [ProtocolType.BacnetIp] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0,
            SupportsSubscription = true, SupportsQualityCode = true,
            MaxAddressRange = 4_194_302, MaxBatchPoints = 64, RecommendedScanPeriodMs = 1000
        },
        [ProtocolType.OpcDa] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0,
            SupportsTimestamp = true, SupportsQualityCode = true,
            MaxAddressRange = 0, MaxBatchPoints = 256, RecommendedScanPeriodMs = 1000,
            SupportedPlatforms = ["windows"]
        },
        // IEC 61850 由插件提供能力声明；未安装插件时的兜底保持只读、无订阅、无即时读取。
        [ProtocolType.Iec61850] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0,
            SupportsTimestamp = true, SupportsQualityCode = true,
            MaxAddressRange = 0, MaxBatchPoints = 256, RecommendedScanPeriodMs = 1000
        },
        [ProtocolType.EtherNetIp] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = true, ReadBackDelayMs = 100,
            MaxAddressRange = 0, MaxBatchPoints = 256, RecommendedScanPeriodMs = 500
        },
        [ProtocolType.Inovance] = ModbusLike(),
        [ProtocolType.Xinje] = ModbusLike(),
        [ProtocolType.Delta] = ModbusLike(),
        [ProtocolType.Dnp3] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0,
            SupportsSubscription = true, SupportsTimestamp = true, SupportsQualityCode = true,
            MaxAddressRange = 65535, MaxBatchPoints = 256, RecommendedScanPeriodMs = 1000
        },
        [ProtocolType.Keyence] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            MaxReadTags = 256,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 100,
            MaxAddressRange = 65535, MaxBatchPoints = 256, RecommendedScanPeriodMs = 500
        }
    };

    private static DriverCapabilities Modbus() => new()
    {
        MaxReadRegisters = 125, MaxReadBits = 2000, MaxReadBytes = 0, SupportsBatchRead = true,
        SupportsText = true, SupportsImmediateRead = true, ReadBackDelayMs = 100,
        MaxAddressRange = 65535, MaxBatchPoints = 125, RecommendedScanPeriodMs = 1000
    };

    private static DriverCapabilities ModbusLike() => new()
    {
        MaxReadRegisters = 125, MaxReadBits = 2000, MaxReadBytes = 0,
        SupportsText = false, SupportsImmediateRead = true, ReadBackDelayMs = 100,
        MaxAddressRange = 65535, MaxBatchPoints = 125, RecommendedScanPeriodMs = 1000
    };

    private static DriverCapabilities Push(bool timestamp, int maxBatchPoints) => new()
    {
        MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
        SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0,
        SupportsSubscription = true, SupportsTimestamp = timestamp,
        MaxAddressRange = 0, MaxBatchPoints = maxBatchPoints, RecommendedScanPeriodMs = 1000
    };

    /// <summary>已声明的内置协议能力；未在表中声明的协议返回保守默认。</summary>
    public static IReadOnlyDictionary<ProtocolType, DriverCapabilities> BuiltIn => Declared;

    public static DriverCapabilities For(ProtocolType protocol) =>
        Declared.TryGetValue(protocol, out var capabilities) ? capabilities : DriverCapabilities.Default;

    /// <summary>校验一份驱动能力声明是否满足 SDK 约束；插件加载前与统一一致性测试共用。</summary>
    public static IReadOnlyList<DriverSdkViolation> Validate(DriverCapabilities capabilities) =>
        DriverSdkValidation.ValidateCapabilities(capabilities);
}
