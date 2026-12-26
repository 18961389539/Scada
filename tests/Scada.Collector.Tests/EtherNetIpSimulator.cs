using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Scada.Collector.Tests;

/// <summary>
/// EtherNet/IP 进程内真实对端：实现封装层 RegisterSession/ListIdentity/SendRRData/SendUnitData、
/// CIP Connection Manager ForwardOpen/ForwardClose、ControlLogix 命名标签 Read/Write Tag(Fragmented)，
/// 以及 SLC 500/MicroLogix 的 Execute PCCC（SLC Read/Write）。libplctag 作为真实客户端直连本模拟器。
/// </summary>
internal sealed class EtherNetIpSimulator : IAsyncDisposable
{
    internal enum CipDataType : byte
    {
        Bool = 0xC1,
        Int16 = 0xC3,
        Int32 = 0xC4,
        Float = 0xCA
    }

    internal sealed class CipTag(byte[] data, CipDataType type)
    {
        public byte[] Data { get; } = data;
        public CipDataType Type { get; } = type;
    }

    private sealed class ConnectionState
    {
        public uint Session;
        public readonly Dictionary<uint, uint> Connections = new();
        public uint LastServerConnection;
    }

    private sealed class ClientConnection : IDisposable
    {
        public required TcpClient Client;
        public required NetworkStream Stream;
        public readonly ConnectionState State = new();
        public void Dispose() { try { Stream.Dispose(); } catch { } try { Client.Dispose(); } catch { } }
    }

    private const ushort RegisterSession = 0x0065;
    private const ushort UnregisterSession = 0x0066;
    private const ushort ListIdentityCommand = 0x0063;
    private const ushort SendRRData = 0x006F;
    private const ushort SendUnitData = 0x0070;
    private const ushort CpfNullAddress = 0x0000;
    private const ushort CpfConnectedAddress = 0x00A1;
    private const ushort CpfConnectedData = 0x00B1;
    private const ushort CpfUnconnectedData = 0x00B2;
    private const ushort CipIdentityClass = 0x01;
    private const ushort CipConnectionManagerClass = 0x06;
    private const ushort CipSymbolClass = 0x6B;
    private const ushort CipPcccClass = 0x67;
    private const byte ServiceForwardOpen = 0x54;
    private const byte ServiceLargeForwardOpen = 0x5B;
    private const byte ServiceForwardClose = 0x4E;
    private const byte ServiceReadTag = 0x4C;
    private const byte ServiceWriteTag = 0x4D;
    private const byte ServiceReadTagFragmented = 0x52;
    private const byte ServiceWriteTagFragmented = 0x53;
    private const byte ServiceExecutePccc = 0x4B;
    private const byte ServiceGetAttributesAll = 0x01;
    private const byte CipOk = 0x00;
    private const byte CipErrorInvalidParameter = 0x03;
    private const byte CipErrorPathDestinationUnknown = 0x05;
    private const byte CipErrorFragmented = 0x06;
    private const byte CipErrorUnsupported = 0x08;
    private const byte CipErrorTooMuchData = 0x15;
    private const byte PcccExecute = 0x0F;
    private const byte PcccExecuteReply = 0x4F;
    private const byte PcccSlcRead = 0xA2;
    private const byte PcccSlcWrite = 0xAA;
    private const byte PcccReplyStatusOk = 0x00;
    private const byte PcccReplyStatusExtended = 0xF0;
    private const byte PcccErrorAddressNotUsable = 0x06;
    private const byte PcccErrorFileWrongSize = 0x07;
    private const byte PcccErrorUnsupported = 0x0E;
    private const int MaxCipFragment = 480;

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accept;
    private readonly ConcurrentDictionary<string, CipTag> _cip = new(StringComparer.Ordinal);
    private readonly Dictionary<(int File, int Element), byte[]> _slc = new();
    private readonly ConcurrentBag<ClientConnection> _clients = [];
    private readonly ConcurrentQueue<string> _requests = new();
    private readonly ConcurrentQueue<string> _responses = new();
    private uint _nextConnection = 0x55660000;
    private int _forwardOpenCount;
    private int _cipReadCount;
    private int _cipWriteCount;
    private int _pcccReadCount;
    private int _pcccWriteCount;

    public int Port => 44818;
    public bool Silent { get; set; }
    public int RequestCount => _requests.Count;
    public string TraceText => string.Join(Environment.NewLine, _requests) + Environment.NewLine + "--- replies ---" + Environment.NewLine + string.Join(Environment.NewLine, _responses);
    public int ForwardOpenCount => Volatile.Read(ref _forwardOpenCount);
    public int PcccReadCount => Volatile.Read(ref _pcccReadCount);
    public int PcccWriteCount => Volatile.Read(ref _pcccWriteCount);
    public int CipReadCount => Volatile.Read(ref _cipReadCount);
    public int CipWriteCount => Volatile.Read(ref _cipWriteCount);
    public string ProductName { get; init; } = "TestPLC";
    public ushort VendorId { get; init; } = 1;
    public ushort DeviceType { get; init; } = 14;
    public ushort ProductCode { get; init; } = 100;
    public byte RevisionMajor { get; init; } = 3;
    public byte RevisionMinor { get; init; } = 2;

    public EtherNetIpSimulator()
    {
        _listener = new TcpListener(IPAddress.Loopback, Port);
        _listener.Start();
        _accept = Task.Run(AcceptLoopAsync);
    }

    public void AddCipTag(string name, CipDataType type, double value)
    {
        var size = type switch { CipDataType.Bool => 1, CipDataType.Int16 => 2, CipDataType.Int32 or CipDataType.Float => 4, _ => 4 };
        var bytes = new byte[size];
        switch (type)
        {
            case CipDataType.Bool: bytes[0] = value != 0 ? (byte)1 : (byte)0; break;
            case CipDataType.Int16: BinaryPrimitives.WriteInt16LittleEndian(bytes, checked((short)value)); break;
            case CipDataType.Int32: BinaryPrimitives.WriteInt32LittleEndian(bytes, checked((int)value)); break;
            case CipDataType.Float: BinaryPrimitives.WriteSingleLittleEndian(bytes, (float)value); break;
        }
        _cip[name] = new CipTag(bytes, type);
    }

    public double ReadCipNumber(string name)
    {
        var tag = _cip[name];
        return tag.Type switch
        {
            CipDataType.Bool => tag.Data[0] != 0 ? 1 : 0,
            CipDataType.Int16 => BinaryPrimitives.ReadInt16LittleEndian(tag.Data),
            CipDataType.Int32 => BinaryPrimitives.ReadInt32LittleEndian(tag.Data),
            _ => BinaryPrimitives.ReadSingleLittleEndian(tag.Data)
        };
    }

    public bool HasCipTag(string name) => _cip.ContainsKey(name);

    public void SetSlcWord(int file, int element, short value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(bytes, value);
        _slc[(file, element)] = bytes;
    }

    public void SetSlcFloat(int file, int element, float value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
        _slc[(file, element)] = bytes;
    }

    public short GetSlcWord(int file, int element) => BinaryPrimitives.ReadInt16LittleEndian(_slc[(file, element)]);
    public float GetSlcFloat(int file, int element) => BinaryPrimitives.ReadSingleLittleEndian(_slc[(file, element)]);

    public void DropClients()
    {
        while (_clients.TryTake(out var client)) client.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                client.NoDelay = true;
                var connection = new ClientConnection { Client = client, Stream = client.GetStream() };
                _clients.Add(connection);
                _ = Task.Run(() => ServeAsync(connection));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    private async Task ServeAsync(ClientConnection connection)
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var header = new byte[24];
                await connection.Stream.ReadExactlyAsync(header, _stop.Token);
                var command = BinaryPrimitives.ReadUInt16LittleEndian(header);
                var length = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
                if (length > 16_384) return;
                var payload = new byte[length];
                if (length > 0) await connection.Stream.ReadExactlyAsync(payload, _stop.Token);
                _requests.Enqueue($"0x{command:X4}:{Convert.ToHexString(payload)}");
                if (command == UnregisterSession) return;
                if (Silent) continue;
                var reply = command switch
                {
                    RegisterSession => HandleRegisterSession(connection, header, payload),
                    ListIdentityCommand => BuildListIdentity(),
                    SendRRData => HandleSendRRData(connection, payload),
                    SendUnitData => HandleSendUnitData(connection, payload),
                    _ => []
                };
                var replyHeader = new byte[24];
                BinaryPrimitives.WriteUInt16LittleEndian(replyHeader, command);
                BinaryPrimitives.WriteUInt16LittleEndian(replyHeader.AsSpan(2), checked((ushort)reply.Length));
                BinaryPrimitives.WriteUInt32LittleEndian(replyHeader.AsSpan(4), connection.State.Session);
                header.AsSpan(12, 8).CopyTo(replyHeader.AsSpan(12));
                _responses.Enqueue($"0x{command:X4}:{Convert.ToHexString(reply)}");
                await connection.Stream.WriteAsync(replyHeader, _stop.Token);
                if (reply.Length > 0) await connection.Stream.WriteAsync(reply, _stop.Token);
                await connection.Stream.FlushAsync(_stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private static byte[] HandleRegisterSession(ClientConnection connection, byte[] header, byte[] payload)
    {
        if (payload.Length != 4) return [];
        connection.State.Session = 0x11223300u + (uint)Environment.CurrentManagedThreadId;
        return payload.ToArray();
    }

    private byte[] BuildListIdentity()
    {
        var name = Encoding.ASCII.GetBytes(ProductName);
        var itemLength = 2 + 16 + 2 + 2 + 2 + 2 + 2 + 4 + 1 + name.Length + 1;
        var payload = new byte[6 + itemLength];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), 0x000C);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4), (ushort)itemLength);
        var item = payload.AsSpan(6);
        BinaryPrimitives.WriteUInt16LittleEndian(item, 1); // encapsulation protocol version
        // sockaddr_in: family/port/address are network byte order, 8 bytes sin_zero.
        BinaryPrimitives.WriteUInt16BigEndian(item[2..], 2);
        BinaryPrimitives.WriteUInt16BigEndian(item[4..], (ushort)Port);
        item[8] = 127; item[11] = 1;
        var pos = 18;
        BinaryPrimitives.WriteUInt16LittleEndian(item[pos..], VendorId); pos += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(item[pos..], DeviceType); pos += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(item[pos..], ProductCode); pos += 2;
        item[pos++] = RevisionMajor;
        item[pos++] = RevisionMinor;
        BinaryPrimitives.WriteUInt16LittleEndian(item[pos..], 0); pos += 2;
        BinaryPrimitives.WriteUInt32LittleEndian(item[pos..], 0x12345678); pos += 4;
        item[pos++] = (byte)name.Length;
        name.CopyTo(item[pos..]); pos += name.Length;
        item[pos] = 3; // operational
        return payload;
    }

    private byte[] HandleSendRRData(ClientConnection connection, byte[] payload)
    {
        if (payload.Length < 16) return [];
        var itemCount = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(6));
        if (itemCount != 2 || BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(8)) != CpfNullAddress
            || BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(10)) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(12)) != CpfUnconnectedData)
            return [];
        var cipLength = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(14));
        if (cipLength == 0 || 16 + cipLength > payload.Length) return [];
        var cipReply = ProcessCipRequest(payload.AsSpan(16, cipLength), connection, out var unwrappedService);
        return BuildUnconnectedCpf(cipReply);
    }

    private static byte[] BuildUnconnectedCpf(byte[] cipReply)
    {
        var result = new byte[16 + cipReply.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(12), CpfUnconnectedData);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14), (ushort)cipReply.Length);
        cipReply.CopyTo(result, 16);
        return result;
    }

    private byte[] HandleSendUnitData(ClientConnection connection, byte[] payload)
    {
        if (payload.Length < 22 || BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(6)) != 2
            || BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(8)) != CpfConnectedAddress
            || BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(10)) != 4
            || BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(16)) != CpfConnectedData)
            return [];
        var serverConnectionId = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(12));
        var distance = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(18));
        if (distance < 3 || 20 + distance > payload.Length) return [];
        var sequence = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(20));
        var cip = payload.AsSpan(22, distance - 2);
        var cipReply = ProcessCipRequest(cip, connection, out _);
        if (!connection.State.Connections.TryGetValue(serverConnectionId, out var clientConnectionId))
            clientConnectionId = 0;
        var result = new byte[22 + cipReply.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8), CpfConnectedAddress);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(10), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), clientConnectionId);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(16), CpfConnectedData);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(18), (ushort)(2 + cipReply.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(20), sequence);
        cipReply.CopyTo(result, 22);
        return result;
    }

    private byte[] ProcessCipRequest(ReadOnlySpan<byte> cip, ClientConnection connection, out bool unwrapped)
    {
        unwrapped = false;
        if (cip.Length < 2) return [];
        var service = cip[0];
        var pathWords = cip[1];
        var pathLength = pathWords * 2;
        if (pathLength == 0 || 2 + pathLength > cip.Length) return CipReply(service, CipErrorInvalidParameter);
        var path = cip.Slice(2, pathLength);
        var data = cip[(2 + pathLength)..];

        if (path[0] == 0x91) return ProcessSymbolicRequest(service, path, data, connection);
        if (path[0] != 0x20 || path.Length < 4) return CipReply(service, CipErrorPathDestinationUnknown);
        var classId = path[1];
        var instance = path.Length >= 4 && path[2] == 0x24 ? path[3] : (byte)0;
        if (classId == CipConnectionManagerClass && instance == 1)
        {
            if (service is ServiceForwardOpen or ServiceLargeForwardOpen) return HandleForwardOpen(service, data, connection);
            if (service == ServiceForwardClose) return HandleForwardClose(service, data, connection);
        }
        if (classId == CipPcccClass && instance == 1 && service == ServiceExecutePccc)
            return HandlePccc(data);
        if (classId == CipIdentityClass && instance == 1 && service == ServiceGetAttributesAll)
            return CipReply(service, CipOk, BuildIdentityAttributes());
        return CipReply(service, CipErrorUnsupported);
    }

    private static byte[] BuildIdentityAttributes()
    {
        var result = new byte[2 + 2 + 2 + 1 + 1 + 2 + 4 + 1 + 7 + 1];
        // kept minimal; ListIdentity is the primary identity path used by the driver.
        return result;
    }

    private byte[] HandleForwardOpen(byte service, ReadOnlySpan<byte> payload, ClientConnection connection)
    {
        var large = service == ServiceLargeForwardOpen;
        var parameterBytes = large ? 4 : 2;
        var minimum = 6 + 4 + 2 + 2 + 4 + 4 + 4 + parameterBytes + 4 + parameterBytes + 1 + 1;
        if (payload.Length < minimum) return CipReply(service, CipErrorInvalidParameter);
        var pos = 6;
        var clientConnectionId = BinaryPrimitives.ReadUInt32LittleEndian(payload[pos..]); pos += 4;
        var serialNumber = BinaryPrimitives.ReadUInt16LittleEndian(payload[pos..]); pos += 2;
        var vendorId = BinaryPrimitives.ReadUInt16LittleEndian(payload[pos..]); pos += 2;
        var originatorSerial = BinaryPrimitives.ReadUInt32LittleEndian(payload[pos..]); pos += 4;
        pos += 4; // timeout multiplier + reserved
        var otRpi = BinaryPrimitives.ReadUInt32LittleEndian(payload[pos..]); pos += 4;
        pos += parameterBytes;
        var toRpi = BinaryPrimitives.ReadUInt32LittleEndian(payload[pos..]); pos += 4;
        pos += parameterBytes;
        pos += 1; // transport class/trigger
        var pathWords = payload[pos++];
        if (pathWords == 0 || pos + pathWords * 2 > payload.Length) return CipReply(service, CipErrorInvalidParameter);
        var serverConnectionId = Interlocked.Add(ref _nextConnection, 1);
        connection.State.Connections[serverConnectionId] = clientConnectionId;
        connection.State.LastServerConnection = serverConnectionId;
        Interlocked.Increment(ref _forwardOpenCount);
        var reply = new byte[30];
        var offset = 0;
        reply[offset++] = (byte)(service | 0x80);
        offset += 3;
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(offset), serverConnectionId); offset += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(offset), clientConnectionId); offset += 4;
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(offset), serialNumber); offset += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(offset), vendorId); offset += 2;
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(offset), originatorSerial); offset += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(offset), otRpi); offset += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(offset), toRpi);
        return reply;
    }

    private byte[] HandleForwardClose(byte service, ReadOnlySpan<byte> payload, ClientConnection connection)
    {
        if (payload.Length < 12) return CipReply(service, CipErrorInvalidParameter);
        var pos = 2;
        var serial = BinaryPrimitives.ReadUInt16LittleEndian(payload[pos..]); pos += 2;
        var vendor = BinaryPrimitives.ReadUInt16LittleEndian(payload[pos..]); pos += 2;
        var originator = BinaryPrimitives.ReadUInt32LittleEndian(payload[pos..]); pos += 4;
        if (connection.State.Connections.Count > 0) connection.State.Connections.Remove(connection.State.LastServerConnection);
        var reply = new byte[14];
        reply[0] = (byte)(service | 0x80);
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(4), serial);
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(6), vendor);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(8), originator);
        return reply;
    }

    private byte[] ProcessSymbolicRequest(byte service, ReadOnlySpan<byte> path, ReadOnlySpan<byte> payload, ClientConnection connection)
    {
        if (!TryParseSymbol(path, out var name, out _) || !_cip.TryGetValue(name, out var tag))
            return CipReply(service, CipErrorPathDestinationUnknown);
        if (service is ServiceReadTag or ServiceReadTagFragmented)
        {
            Interlocked.Increment(ref _cipReadCount);
            if (payload.Length < 2) return CipReply(service, CipErrorInvalidParameter);
            var count = BinaryPrimitives.ReadUInt16LittleEndian(payload);
            var offset = 0;
            if (service == ServiceReadTagFragmented)
            {
                if (payload.Length < 6) return CipReply(service, CipErrorInvalidParameter);
                offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(payload[2..]);
            }
            var total = Math.Min(tag.Data.Length * Math.Max(1, (int)count), tag.Data.Length);
            if (offset < 0 || offset > total) return CipReply(service, CipErrorInvalidParameter);
            var remaining = total - offset;
            var copy = Math.Min(remaining, MaxCipFragment);
            var status = copy < remaining ? CipErrorFragmented : CipOk;
            var reply = new byte[6 + copy];
            reply[0] = (byte)(service | 0x80);
            reply[4] = (byte)tag.Type;
            tag.Data.AsSpan(offset, copy).CopyTo(reply.AsSpan(6));
            // update status byte after filling data
            reply[2] = status;
            return reply;
        }
        if (service is ServiceWriteTag or ServiceWriteTagFragmented)
        {
            Interlocked.Increment(ref _cipWriteCount);
            var typeInfo = payload.Length >= 4 ? BinaryPrimitives.ReadUInt16LittleEndian(payload) : (ushort)0xFFFF;
            if ((typeInfo & 0xFF) != (byte)tag.Type) return CipReply(service, CipErrorInvalidParameter);
            var count = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
            var pos = 4;
            var offset = 0;
            if (service == ServiceWriteTagFragmented)
            {
                if (payload.Length < 8) return CipReply(service, CipErrorInvalidParameter);
                offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
                pos = 8;
            }
            var data = payload[pos..];
            if (offset < 0 || data.Length == 0)
                return CipReply(service, CipErrorInvalidParameter);
            if (tag.Type == CipDataType.Bool)
            {
                if (offset != 0) return CipReply(service, CipErrorInvalidParameter);
                tag.Data[0] = data[0] != 0 ? (byte)1 : (byte)0;
            }
            else
            {
                if (offset + data.Length > tag.Data.Length) return CipReply(service, CipErrorInvalidParameter);
                data.CopyTo(tag.Data.AsSpan(offset));
            }
            return CipReply(service, CipOk);
        }
        return CipReply(service, CipErrorUnsupported);
    }

    private static bool TryParseSymbol(ReadOnlySpan<byte> path, out string name, out int consumed)
    {
        name = "";
        consumed = 0;
        if (path.Length < 3 || path[0] != 0x91) return false;
        var length = path[1];
        if (2 + length > path.Length) return false;
        name = Encoding.ASCII.GetString(path.Slice(2, length));
        consumed = 2 + length + (length & 1);
        return consumed <= path.Length;
    }

    private byte[] HandlePccc(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 11) return CipReply(ServiceExecutePccc, CipErrorInvalidParameter);
        // requester id: size byte 7 + 6 bytes vendor/serial; echoed verbatim.
        var requestorSize = payload[0];
        if (requestorSize != 7 || payload.Length < 7 + 5) return CipReply(ServiceExecutePccc, CipErrorInvalidParameter);
        var requestor = payload[..7];
        var command = payload[7];
        var status = payload[8];
        var tns = payload.Slice(9, 2);
        var function = payload[11];
        var body = payload[12..];
        if (command != PcccExecute || status != 0)
            return BuildPcccReply(requestor, tns, PcccReplyStatusExtended, PcccErrorUnsupported, []);

        if (function is PcccSlcRead or PcccSlcWrite)
        {
            if (body.Length < 5) return BuildPcccReply(requestor, tns, PcccReplyStatusExtended, PcccErrorFileWrongSize, []);
            var transferSize = body[0];
            var pos = 1;
            var file = ReadPcccAddress(body, ref pos);
            var fileType = ReadPcccAddress(body, ref pos);
            var element = ReadPcccAddress(body, ref pos);
            var subElement = ReadPcccAddress(body, ref pos);
            if (pos > body.Length) return BuildPcccReply(requestor, tns, PcccReplyStatusExtended, PcccErrorFileWrongSize, []);
            if (fileType is not (0x89 or 0x8A) || subElement != 0)
                return BuildPcccReply(requestor, tns, PcccReplyStatusExtended, PcccErrorAddressNotUsable, []);
            if (!_slc.TryGetValue(((int)file, (int)element), out var stored))
                return BuildPcccReply(requestor, tns, PcccReplyStatusExtended, PcccErrorAddressNotUsable, []);
            var expectedType = stored.Length == 2 ? (byte)0x89 : (byte)0x8A;
            if (fileType != expectedType)
                return BuildPcccReply(requestor, tns, PcccReplyStatusExtended, PcccErrorAddressNotUsable, []);
            if (function == PcccSlcRead)
            {
                Interlocked.Increment(ref _pcccReadCount);
                if (transferSize > stored.Length)
                    return BuildPcccReply(requestor, tns, PcccReplyStatusExtended, PcccErrorFileWrongSize, []);
                return BuildPcccReply(requestor, tns, PcccReplyStatusOk, 0, stored.AsSpan(0, transferSize));
            }
            Interlocked.Increment(ref _pcccWriteCount);
            if (body.Length < pos + transferSize || transferSize > stored.Length)
                return BuildPcccReply(requestor, tns, PcccReplyStatusExtended, PcccErrorFileWrongSize, []);
            body.Slice(pos, transferSize).CopyTo(stored);
            return BuildPcccReply(requestor, tns, PcccReplyStatusOk, 0, []);
        }
        return BuildPcccReply(requestor, tns, PcccReplyStatusExtended, PcccErrorUnsupported, []);
    }

    private static uint ReadPcccAddress(ReadOnlySpan<byte> body, ref int pos)
    {
        if (pos >= body.Length) return uint.MaxValue;
        var narrow = body[pos++];
        if (narrow != 0xFF) return narrow;
        if (pos + 2 > body.Length) { pos = body.Length + 1; return uint.MaxValue; }
        var wide = BinaryPrimitives.ReadUInt16LittleEndian(body[pos..]);
        pos += 2;
        return wide;
    }

    private static byte[] BuildPcccReply(ReadOnlySpan<byte> requestor, ReadOnlySpan<byte> tns, byte pcccStatus, byte extended, ReadOnlySpan<byte> data)
    {
        var extendedLength = pcccStatus == PcccReplyStatusExtended ? 1 : 0;
        var cip = new byte[4 + requestor.Length + 4 + extendedLength + data.Length];
        var pos = 0;
        cip[pos++] = (byte)(ServiceExecutePccc | 0x80);
        pos += 3; // reserved, general status 0, status size 0
        requestor.CopyTo(cip.AsSpan(pos)); pos += requestor.Length;
        cip[pos++] = PcccExecuteReply;
        cip[pos++] = pcccStatus;
        tns.CopyTo(cip.AsSpan(pos)); pos += 2;
        if (extendedLength > 0) cip[pos++] = extended;
        data.CopyTo(cip.AsSpan(pos));
        return cip;
    }

    private static byte[] CipReply(byte service, byte status, ReadOnlySpan<byte> payload = default)
    {
        var reply = new byte[4 + payload.Length];
        reply[0] = (byte)(service | 0x80);
        reply[2] = status;
        payload.CopyTo(reply.AsSpan(4));
        return reply;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        DropClients();
        _listener.Stop();
        try { await _accept; } catch { }
        _stop.Dispose();
    }
}
