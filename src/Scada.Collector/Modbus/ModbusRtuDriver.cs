using System.IO.Ports;
using NModbus;
using NModbus.IO;
using NModbus.Serial;
using Scada.Collector.Common;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Protocols;

namespace Scada.Collector.Modbus;

// 串口类 Modbus 的公共部分。
// NModbus 的 SerialPortAdapter 只包装已打开的 SerialPort，不会替调用方 Open；
// 不显式打开时 Connect 会“假成功”，首次读写才抛 “The port is closed.”。
public abstract class SerialModbusDriver : ModbusMasterDriver
{
    private SerialPort? _port;
    private readonly Func<Device, IModbusMaster>? _transportFactory;

    protected SerialModbusDriver() { }
    // 测试或部署注入的虚拟串口/自定义传输使用此入口；缺省仍走系统 SerialPort。
    protected SerialModbusDriver(Func<Device, IModbusMaster> transportFactory) => _transportFactory = transportFactory;

    protected abstract IModbusMaster CreateMaster(SerialPort port);

    protected override Task<IModbusMaster> CreateAsync(Device device, CancellationToken cancellationToken)
        => Task.Run(() => _transportFactory is null ? OpenSerial(device) : _transportFactory(device), cancellationToken);

    private IModbusMaster OpenSerial(Device device)
    {
        var link = DeviceLink.From(device);
        var portName = link.SerialPort.Trim();
        if (portName.Length == 0) throw new IOException("未配置串口名称（SerialPort），请在设备配置中填写 COM 口");
        var port = new SerialPort(portName, link.BaudRate, (Parity)link.Parity, link.DataBits, (StopBits)link.StopBits)
        {
            ReadTimeout = Math.Max(100, link.TimeoutMs),
            WriteTimeout = Math.Max(100, link.TimeoutMs)
        };
        try
        {
            port.Open();
        }
        catch (Exception ex)
        {
            port.Dispose();
            throw new IOException($"打开串口 {portName} 失败：{ex.Message}。请检查 COM 口号、端口是否被其他程序占用、USB 转 RS485 驱动是否正常。", ex);
        }
        _port = port;
        try { return CreateMaster(port); }
        catch
        {
            Interlocked.Exchange(ref _port, null);
            try { port.Dispose(); } catch (Exception) { }
            throw;
        }
    }

    public override void Disconnect()
    {
        // 先让 NModbus 释放主站，再兜底关闭本驱动持有的端口，避免换口/重连后端口泄漏。
        var port = Interlocked.Exchange(ref _port, null);
        try { base.Disconnect(); }
        finally
        {
            try { if (port?.IsOpen == true) port.Close(); } catch (Exception) { }
            try { port?.Dispose(); } catch (Exception) { }
        }
    }
}

// Modbus RTU（RS232/RS485 串口）。
public sealed class ModbusRtuDriver : SerialModbusDriver
{
    public ModbusRtuDriver() { }
    internal ModbusRtuDriver(Func<Device, IModbusMaster> transportFactory) : base(transportFactory) { }
    protected override IModbusMaster CreateMaster(SerialPort port) => Factory.CreateRtuMaster(new SerialPortAdapter(port));
}

// Modbus ASCII（串口，帧以 ':' 起、CRLF 止，LRC 校验）。
public sealed class ModbusAsciiDriver : SerialModbusDriver
{
    public ModbusAsciiDriver() { }
    internal ModbusAsciiDriver(Func<Device, IModbusMaster> transportFactory) : base(transportFactory) { }
    protected override IModbusMaster CreateMaster(SerialPort port) => Factory.CreateAsciiMaster(new SerialPortAdapter(port));
}

// Modbus RTU over TCP：RTU 帧直接跑在 TCP 上，不带 MBAP 头（常见于串口服务器的透明传输）。
public sealed class ModbusRtuOverTcpDriver : ModbusMasterDriver
{
    protected override async Task<IModbusMaster> CreateAsync(Device device, CancellationToken cancellationToken)
    {
        var link = DeviceLink.From(device);
        try
        {
            var client = await TcpConnect.ConnectAsync(link.Host, link.Port, device.TimeoutMs, cancellationToken);
            return Factory.CreateRtuMaster(new TcpClientAdapter(client));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { throw new IOException($"Modbus RTU over TCP 连接失败 {link.Host}:{link.Port}：{ex.Message}", ex); }
    }
}
