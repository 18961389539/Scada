using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Core.Protocols;

/// <summary>
/// 内置驱动能力声明表。每个内置协议都必须在这里声明读取上限、文本能力、即时读取、
/// 回读延迟和支持平台；配置校验、读取计划分块、追溯即时读取和诊断目录统一从这里取。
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
            SupportsText = true, SupportsImmediateRead = true, ReadBackDelayMs = 100
        },
        [ProtocolType.OpcUa] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = true, SupportsImmediateRead = false, ReadBackDelayMs = 0
        },
        [ProtocolType.Mqtt] = Push(),
        [ProtocolType.SparkplugB] = Push(),
        [ProtocolType.MitsubishiMc] = new()
        {
            MaxReadRegisters = 480, MaxReadBits = 1792, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = true, ReadBackDelayMs = 100
        },
        [ProtocolType.OmronFins] = new()
        {
            MaxReadRegisters = 499, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = true, ReadBackDelayMs = 100
        },
        [ProtocolType.Iec104] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0
        },
        [ProtocolType.BacnetIp] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0
        },
        [ProtocolType.OpcDa] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0,
            SupportedPlatforms = ["windows"]
        },
        // IEC 61850 由插件提供能力声明；未安装插件时的兜底保持只读、无即时读取。
        [ProtocolType.Iec61850] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0
        },
        [ProtocolType.EtherNetIp] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = true, ReadBackDelayMs = 100
        },
        [ProtocolType.Inovance] = ModbusLike(),
        [ProtocolType.Xinje] = ModbusLike(),
        [ProtocolType.Delta] = ModbusLike(),
        [ProtocolType.Dnp3] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0
        },
        [ProtocolType.Keyence] = new()
        {
            MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
            MaxReadTags = 256,
            SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 100
        }
    };

    private static DriverCapabilities Modbus() => new()
    {
        MaxReadRegisters = 125, MaxReadBits = 2000, MaxReadBytes = 0, SupportsBatchRead = true,
        SupportsText = true, SupportsImmediateRead = true, ReadBackDelayMs = 100
    };

    private static DriverCapabilities ModbusLike() => new()
    {
        MaxReadRegisters = 125, MaxReadBits = 2000, MaxReadBytes = 0,
        SupportsText = false, SupportsImmediateRead = true, ReadBackDelayMs = 100
    };

    private static DriverCapabilities Push() => new()
    {
        MaxReadRegisters = 0, MaxReadBits = 0, MaxReadBytes = 0,
        SupportsText = false, SupportsImmediateRead = false, ReadBackDelayMs = 0
    };

    /// <summary>已声明的内置协议能力；未在表中声明的协议返回保守默认。</summary>
    public static IReadOnlyDictionary<ProtocolType, DriverCapabilities> BuiltIn => Declared;

    public static DriverCapabilities For(ProtocolType protocol) =>
        Declared.TryGetValue(protocol, out var capabilities) ? capabilities : DriverCapabilities.Default;
}