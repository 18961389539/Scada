using Scada.Core.Acquisition;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Server.Devices.Dtos;

public sealed record DeviceRequest(
    string Name,
    ProtocolType Protocol,
    string Host,
    int Port,
    byte StationNumber,
    ByteOrder ByteOrder,
    int PollIntervalMs,
    int TimeoutMs,
    bool Enabled,

    string SerialPort = "COM1", int BaudRate = 9600, int DataBits = 8,
    SerialParity Parity = SerialParity.None, SerialStopBits StopBits = SerialStopBits.One,
    S7Cpu Cpu = S7Cpu.S71200, short Rack = 0, short Slot = 1,
    string OpcEndpointUrl = "opc.tcp://localhost:4840", OpcSecurityMode OpcSecurityMode = OpcSecurityMode.SignAndEncrypt,
    OpcSecurityPolicy OpcSecurityPolicy = OpcSecurityPolicy.Basic256Sha256, string OpcUserName = "", string? OpcPassword = null, bool ClearOpcPassword = false, int? AreaId = null, string? ProtocolOptions = null,
    bool SimulationEnabled = false, string? SimulationOptions = null, int? ChannelId = null,
    int FailoverHoldMs = 10_000, int SwitchbackHoldMs = 30_000,
    IReadOnlyList<DevicePathDraft>? AcquisitionPaths = null, long? Revision = null, bool Critical = false);

// 未保存设备的试连：沿用保存时的设备校验，但不落库；网关设备必须保存后由网关执行。
public sealed record DeviceDraftTestRequest(int? Id, DeviceRequest Device, DeviceProbeRequest? Probe = null);
public sealed record DevicePathDraft(
    int Id = 0, int SortOrder = 1, bool Enabled = true,
    int? GatewayId = null, int? ChannelId = null, string? Host = null, int? Port = null,
    string? SerialPort = null, int? BaudRate = null, int? DataBits = null,
    SerialParity? Parity = null, SerialStopBits? StopBits = null, int? TimeoutMs = null);
public sealed record DeviceAcquisitionPathRequest(AcquisitionPathKind? Path = null, int? PathId = null, string? Reason = null);
public sealed record DeviceAcquisitionPathInfo(int PathId, int SortOrder, bool Enabled, bool Active, bool IsLocal,
    int? GatewayId, int? ChannelId, string? Host, int? Port, string? SerialPort);
public sealed record DeviceAcquisitionInfo(int DeviceId, string Name, int AreaId, AcquisitionPathKind ActivePath,
    int? ActiveGatewayId, int? ActiveChannelId, string? ActiveHost, int? ActivePort, bool HasStandby, bool ManualLock, string? Reason, string? ChangedBy, long ChangedTs,
    string? ActiveSerialPort = null, int ActivePathId = 0, IReadOnlyList<DeviceAcquisitionPathInfo>? Paths = null,
    AcquisitionSwitchEvidence? LastSwitch = null, AcquisitionSwitchbackCondition? Switchback = null);
public sealed record DeviceEnabledRequest(bool Enabled, long? Revision = null);
public sealed record DeviceBusPeerInfo(int DeviceId, string Name);
