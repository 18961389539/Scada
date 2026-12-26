# 协议真实矩阵验收记录（2026-12-26）

> 对应评审项 06 / 任务「5. 完成真实协议矩阵验收」与 `docs/quality/protocol-acceptance-matrix.md`。
> 本记录只登记**可复现的自动化证据**；没有真实设备、真实 COM 环境或现场抓包支撑的项目明确标为「待现场」，不以模拟器或假客户端冒充实物验收。

## 1. 结论摘要

| 协议/链路 | 本轮补齐内容 | 自动化结果 | 真实设备/现场边界 |
|---|---|---|---|
| EtherNet/IP CIP（ControlLogix/CompactLogix 命名标签） | 修正 ListIdentity ODVA item type（`0x000C`，兼容旧 `0x0001`）；新增进程内线级 `EtherNetIpSimulator`；真实 `libplctag` 客户端直连验证冷启动/读写/批量/坏点/断线/超时/重连；驱动把 `ErrorRead/ErrorWrite/ErrorClose/ErrorAbort/Pending` 归为设备级故障，避免百点计划逐点等超时 | `EtherNetIpWireTests` 4/4；`EtherNetIp*` 回归 23/23 | 对端为进程内真实 EtherNet/IP 封装 + CIP 线级模拟器，不是 Rockwell 实物 PLC；现场日志待采集 |
| EtherNet/IP PCCC（SLC 500 / MicroLogix） | 模拟器实现 Execute PCCC `0xA2/0xAA`（含宽地址 `0xFF+u16`）；真实 `libplctag` 读写 `N7:0/N7:255/F8:0/F8:255`、坏点仅坏该点、断线超时与重连 | 同上（2 个 PLC 类型 Theory 均通过） | 同上 |
| OPC UA 服务端重启/重连 | 新增真实 OPC Foundation 测试服务器大 fixture：153 节点（跨 100 节点分块）批量读取、写回读、真实 `StopAsync` 断线、同端点新建 Host 重启后重连恢复 | `OpcUaIntegrationTests` 2/2 | 真实 OPC UA 协议栈与服务端进程内宿主，不是现场 DCS/PLC OPC UA Server；现场日志待采集 |
| OPC DA 真实 COM 环境 | 假客户端补 200 点批量、512 字符最大 ItemID、COM/RPC 读故障后断开重连重新 `AddItems` 并恢复读写 | `OpcDaTests` 6/6（假客户端） | **未完成真实 COM 验收**：本机无 `OPC.Automation.1` ProgID、无 `OPCDAAuto.dll`/OPC Core Components、无 OPC DA Server，见 §4 现场步骤 |
| Modbus RTU / ASCII 虚拟串口 | `SerialModbusDriver` 增测试注入入口（生产默认仍走 `SerialPort`）；新增双向虚拟串口 `IStreamResource` 对端，NModbus 真实 RTU CRC / ASCII LRC 传输栈；覆盖冷启动、读写、跨 125 寄存器单帧上限的 200 点批量、最大地址 65535、无响应超时断开、恢复重连 | `ModbusVirtualSerialTests` 2/2（RTU + ASCII） | 虚拟串口为进程内 `IStreamResource`，不是 com0com/物理 COM；物理串口与 USB-RS485 波形留现场复验 |
| S7 断线恢复 | 新增 170+ 点位跨块批量（DB100 120 字 + DB200 40 位 + DB300 10 实数 + M 区）、最大 DB 65535 的 DBW65532/DBX65534.7 读写、位写不破坏邻位、丢帧超时断开与重连恢复 | `S7IntegrationTests` 3/3 | S7 线级 TCP/TPKT/COTP/S7 fixture，不是 Siemens 实物 CPU；已知 S7.Net 0.20.0 对字节 65535 的位写地址上万进位缺陷，最大位地址取 PLC 实际支持的最后一字节 65534；现场日志待采集 |
| DNP3 / IEC 104 长连接恢复 | DNP3：`Dnp3Codec.Response` 对点号 >255 使用限定词 `0x28`（2 字节数量 + 2 字节索引）、超出单应用报文 249 字节明确拒绝并提示拆帧；新增 200 点 + `AI/BI:65535` 最大点号批量、质量/源时标、断线后完整性轮询失败断开、子站重启重连重新总召刷新缓存；新增静默子站超时断开后恢复。IEC 104：新增 260 点批量 + 最大 24 位 IOA 16777215 遥测/遥信/遥控、SQ=1 顺序信息体、CP56 源时标、链路断开与重连重新总召整体刷新 | `Dnp3DriverTests` + `Dnp3LongConnectionTests` 9/9；`Iec104Tests` 8/8；`Dnp3CodecTests` 11/11 | 均为真实 TCP 线级对端（DNP3 TCP 主站/子站帧、IEC 104 APCI/ASDU），不是现场 RTU/网关；现场日志待采集 |
| MQTT / Sparkplug 重复与乱序 | 复用既有真实 MQTT broker（MQTTnet 测试服务）用例：重复/乱序不刷新新鲜度、保留消息回放保留旧源时标、Broker 重启重连、Sparkplug 旧序号/重复数据不覆盖新值、重连必须重新 BIRTH、跨 bdSeq 的 NDEATH 忽略、DCMD 写确认；新增 300 主题批量 + 512 字符最大主题一次订阅读取 | `MqttTests` 16/16（含 Theory 用例）、`SparkplugTests` 5/5（本轮回归） | 真实 MQTT broker 进程内；现场 broker 与现场主题载荷样本待采集 |
| IEC 61850 SCL 解析与异常报文 | `Iec61850Scl` 增加 XML 预扫描（深度 >128、元素数 >200000 拒绝）、重复 IED 名称（忽略大小写）拒绝、显式栈遍历与模板递归深度上限；新增 DTD/外部实体、截断、标签不匹配、超深、元素轰炸拒绝用例；SCL HTTP 端点异常返回 400 `scl.parse.failed` | `Iec61850SclTests` 7/7；`Iec61850SclEndpointTests` 2/2；`Iec61850Tests` 3/3 | **MMS 实时通信未内置**（libiec61850 GPL/商业双许可），仅 SCL 解析、引用解析、质量映射与适配器 fake 用例；真实 IED/GOOSE/MMS 报文待商业插件现场验收 |

## 2. 逐协议验收标准对照

图例：✅ 自动化通过；△ 仅假客户端/部分验证；— 不适用或未内置；「现场待采」表示现有脱敏/合成样本回归已通过，但真实现场日志尚未采集。

### 2.1 EtherNet/IP（CIP ControlLogix + PCCC SLC500/MicroLogix）

| 验收项 | 状态 | 证据 |
|---|---|---|
| 冷启动 | ✅ | `EtherNetIpWireTests.ControlLogixCipCoversColdStartIdentityBatchReadWriteBadQualityDropAndRecovery`：`ConnectAsync` 探测 TCP + ListIdentity（ODVA `0x000C`），断言 ProductName/VendorId；`PcccReadsWritesMaximumAddressAndRecoversAfterDrop` 两 PLC 类型握手；`ListIdentityAcceptsRealOdvaItemTypeAndRejectsMalformedPayload` 校验坏载荷拒绝 |
| 读 | ✅ | ControlLogix Int32/Float/Bool + 96 个 `Batch*` Int16；PCCC `N7:0/N7:255`、`F8:0/F8:255` |
| 写 | ✅ | `WriteAsync` 写 MyDint=1234、MyReal=25.25、MyBool=1 并回读；PCCC `N7:0=4321`、`F8:0=25.25` 后回读与模拟器内存断言 |
| 超时 | ✅ | 模拟器 `Silent=true`（不回应答）读取在 `TimeoutMs=1200` 内失败、`IsConnected=false`、`LastError` 有值；恢复后轮询重连读回原值 |
| 断线 | ✅ | `DropClients()` 主动断开后首点即报设备级错误并断开（不再 99 点逐个等超时） |
| 恢复 | ✅ | 断线与静默超时两条路径均通过轮询重试（`PollUntilRecoveredAsync`，20s 上限）重新 `ConnectAsync` 并全量回读一致；libplctag 会话退避约 5s 后自动恢复 |
| 质量码 | ✅ | 单点 `NoSuchTag` → `Bad` 且其余 98 点 `Good`、`IsConnected=true`；PCCC 不存在元素 `N7:200/F8:200` 只坏该点 |
| 时间戳 | ✅ 适配器语义 | 驱动 `RawTagValue.SourceTs=null`（EtherNet/IP 显式报文不带源时标），由采集层打本地时间戳；测试断言未伪造源时标 |
| 大批量点位 | ✅ | 99 点（3 类型 + 96 批量）单次 `ReadAsync` 完整读取，全 Good |
| 最大地址范围 | ✅ | ControlLogix 命名标签按名称无地址上限；PCCC 最大元素 `N7:255`、`F8:255`（宽地址 `0xFF+u16` 编码）读+写回读 |
| 现场日志样本 | 现场待采 | `tests/ProtocolFixtures/ethernet-ip.json` 五类黄金样本（normal/abnormal/boundary/truncated/sticky）回归通过；`tests/fixtures/protocol-samples/` 尚无 EIP 现场脱敏报文，真实 PLC 抓包待采集 |

### 2.2 OPC UA

| 验收项 | 状态 | 证据 |
|---|---|---|
| 冷启动 | ✅ | `RealOpcServerSupportsLargeBatchAndRecoversAfterServerRestart`：启动真实 OPC Foundation 测试服务器，连接重试直至服务端就绪（无安全策略，`TimeoutMs=8000`） |
| 读 | ✅ | 153 节点（150 `Reg0..Reg149` UInt16 + Real + Run + unknown）单次 `ReadAsync`，按 100 节点分 2 块（100 + 53）完整返回 |
| 写 | ✅ | `WriteAsync(real, 25.25)`、`WriteAsync(run, 1)` 后回读；重启后再写 `Real=33.5` 回读 |
| 超时 | ✅ | `OpcUaDriver` 每次读/写有 `Deadline(device.TimeoutMs)`；既有用例验证节点级错误/坏质量不拆链，服务端停机后读取抛异常并断开（`RealOpcServer...Restart` 中断言） |
| 断线 | ✅ | `StopAndDisposeAsync(server1)` 停掉真实服务端后下一次 `ReadAsync` 抛异常且 `driver.IsConnected == false` |
| 恢复 | ✅ | 同端点 `CreateServer(2)` 新建 Host（同一 PKI 目录）启动，重连后 153 节点值全部刷新为 `i+1000`、Real=20.5、Run=1，写 33.5 回读成功 |
| 质量码 | ✅ | `unknown` 节点 → `Bad` 且驱动保持连接；`RealOpcServerSupportsNumericAndBitReadsWritesAndPerNodeBadQuality` 验证单节点坏质量不拆链 |
| 时间戳 | ✅ | 151 个有效节点断言 `SourceTs != null` 且落在本次读取时间窗（服务端 SourceTimestamp，`TimestampsToReturn.Both`）；解码逻辑见 `OpcUaDriver.Decode` |
| 大批量点位 | ✅ | 153 节点 >100 分块阈值，对应 `OpcUaDriver.ReadAsync` 的 `plan.Tags.Chunk(100)` |
| 最大地址范围 | ✅ 节点地址 | 使用 ExpandedNodeId（`nsu=...;s=...`）真实命名空间解析；错误命名空间/缺失节点返回 Bad；数值地址边界由配置校验 |
| 现场日志样本 | 现场待采 | `tests/fixtures/protocol-samples/opc.json` 9 条质量/时间戳/错误样本回归；`OpcUaIntegrationTests` 为真实 OPC UA 服务端进程内联调，现场 PLC/DCS 日志待采 |

### 2.3 OPC DA

| 验收项 | 状态 | 证据 / 缺口 |
|---|---|---|
| 冷启动 | △ 假客户端 | `OpcDaTests.ReadsWritesAndDisconnectsWithFake`：`ConnectAsync` 传 ProgID/node/updateRate；非 Windows `PlatformNotSupportedException`；非管理员本机无 `OPC.Automation.1`（`[type]::GetTypeFromProgID` 为 null）、`OPCDAAuto.dll`、OPC Core Components、DA Server → **真实 COM 冷启动未验收** |
| 读 | △ 假客户端 | 200 点批量 + 512 字符 ItemID（`FakeClientBatchReRegistrationAfterComFailureAndMaximumItemId`）；坏 ItemID `0xC0040007` → Bad；质量字 `0x18` 通信故障；`MapQuality` 8 类子状态 |
| 写 | △ 假客户端 | 写值 VARIANT 类型转换、服务器拒绝 `0xC004000B` → 未执行 `NotSent`、COM 写异常 → 结果未知 `Unknown`；真实 DA 写未验收 |
| 超时 | △ 假客户端 | COM 写异常映射 `TimeoutException(结果未知)`；驱动用 `Task.Run + WaitAsync(max(TimeoutMs,5000))` 防 DCOM 阻塞线程；真实 DCOM 超时未验收 |
| 断线 | ✅ 假客户端 | `ThrowOnRead` → `IOException`、`IsConnected=false`、`LastError` 含「OPC DA 读取失败」 |
| 恢复 | △ 假客户端 | 重连后清空 `_itemErrors`、重新 `AddItems`（`AddCalls` 1→2），200+1 点全部 Good，写恢复 |
| 质量码 | ✅ | `QualityTimestampAndValueMapping` + `opc.json` 样本：Good/Uncertain(0xD8/0x44)/Bad(0x00/0x18) 与子状态中文明细 |
| 时间戳 | ✅ | `Map`：UTC/本地标志、`DateTime.MinValue`→null；样本断言 Unix ms |
| 大批量点位 | ✅ 假客户端 | 200 点批量一次 `ReadAsync`，值/质量/时标逐点断言 |
| 最大地址范围 | ✅ 假客户端 | ItemID 512 字符上限校验（`ConfigurationValidator.Tag`：512 通过、513 拒绝）；真实服务器 ItemID 命名待现场 |
| 现场日志样本 | 现场待采 | `opc.json` 中 DA 质量映射样本回归；真实 OPC DA Server 报文/ItemID/质量码日志须在现场 Windows COM 环境采集 |

### 2.4 Modbus RTU / ASCII（虚拟串口）

| 验收项 | 状态 | 证据 |
|---|---|---|
| 冷启动 | ✅ | `ModbusVirtualSerialTests.RtuAndAsciiVirtualSerialCoverReadWriteBatchMaxAddressTimeoutAndReconnect(false/true)`：NModbus 真实 RTU/ASCII 传输栈经 `IStreamResource` 注入虚拟串口，`ConnectAsync` 成功且 `IsConnected=true`；生产路径仍用 `SerialPort`（`ModbusRtuDriverTests` 三个打开守卫回归通过） |
| 读 | ✅ | 保持寄存器地址 10=0x1234、65535=0xABCD；值/Good 质量断言 |
| 写 | ✅ | `WriteAsync(0x4321)` 后模拟器内存与回读一致 |
| 超时 | ✅ | 对端断开（`Drop()`）读取抛异常、`IsConnected=false`、`LastError` 非空 |
| 断线 | ✅ | 同上，虚拟串口断开即驱动判离线 |
| 恢复 | ✅ | `RestartSlaveAsync()` 重建从站网络并 `Reconnect()` 后重新 `ConnectAsync`，原寄存器值保留、读回 0x4321 |
| 质量码 | ✅ | 全点 Good；从站异常码只坏单块由共用 `ModbusMasterDriver` 的 `ModbusRtuOverTcpDriverTests.SlaveRejectionMarksOnlyThatBlockBadAndKeepsTheLinkUp` 覆盖（RTU/ASCII 共用 `ReadCore` 解码与 `IsSlaveRejection`） |
| 时间戳 | ✅ 适配器语义 | `SourceTs == null`：Modbus 无源时标，由采集层打本地时间戳 |
| 大批量点位 | ✅ | 200 个连续保持寄存器地址 100–299，跨越单帧 125 寄存器上限，经读计划拆块完整读取，逐点值/Good 质量断言 |
| 最大地址范围 | ✅ | 保持寄存器地址 65535 读回 0xABCD |
| 现场日志样本 | 脱敏样本 ✅ / 现场待采 | `tests/fixtures/protocol-samples/modbus.json` 11 条覆盖 TCP/RTU/ASCII/RTU over TCP 功能码、CRC/LRC、异常码；物理串口（com0com/socat/RS485）与现场抓包待采 |

### 2.5 S7（Siemens S7 TCP）

| 验收项 | 状态 | 证据 |
|---|---|---|
| 冷启动 | ✅ | `S7IntegrationTests.S7WireHandshakeGroupedReadsAndNativeBitWritesPreserveNeighbours`：真实 TCP TPKT/COTP 握手、TSAP（rack*32+slot）校验 |
| 读 | ✅ | 分组读、Float/Bool/Int16/M 区；`S7LargeBatch...` 170+ 点批量 |
| 写 | ✅ | 原生位写 `LastWriteTransport=1` 且邻位保持（`10101010`→`10101110`）；Float 写；最大 DB 字写 0x1234、位写 0x7F→0xFF |
| 超时 | ✅ | `S7RejectsPlcErrorsAndTimedOutReadsCanReconnect`：`DropNextRead` 丢帧后 500ms 读超时抛异常并 `IsConnected=false`（耗时 <3s）；`S7LargeBatch...` 再次覆盖 700ms 超时 |
| 断线 | ✅ | 同上 `DropNextRead` → 超时 → 断开；PLC 错误 `0x0a Object does not exist` → 抛 `IOException` 且断开 |
| 恢复 | ✅ | 重连后 `ReadAsync` 恢复；批量用例重连后 170+ 点全部 Good 且保持已写入的最大地址值 |
| 质量码 | ✅ | PLC 拒绝错误按块/连接处理：既有用例验证异常与断开重连；驱动 `PlcException` 分支按块写 `TagQuality.Bad`（`SiemensS7Driver.ReadAsync` inner catch） |
| 时间戳 | ✅ 适配器语义 | 断言所有 `SourceTs == null`：S7 报文不带源时标，由采集层打本地时间戳 |
| 大批量点位 | ✅ | 170+ 标签：DB100 120 个 UInt16（240 字节，超单 PDU 载荷拆块）、DB200 40 位（5 字节 40 个位点）、DB300 10 个 REAL、M 区 1 点、DB65535 最大地址 2 点 |
| 最大地址范围 | ✅ | DB 号 65535；`DBW65532`（字节 65532–65533）与 `DBX65534.7`（最后一字节 65534 最高位）。注：S7-300/400 DB 最大 65534 字节；S7.Net 0.20.0 `BuildWriteBitPackage` 的 `overflow = startByteAdr*8/0xffffU` 对字节 65535 给出 0x08FFFF，属上游库缺陷，未纳入验收地址并记录在矩阵 |
| 现场日志样本 | 脱敏样本 ✅ / 现场待采 | `tests/fixtures/protocol-samples/s7.json` 6 条（区域/DB/位/字符串/字节序）；真实 CPU 抓包待采 |

### 2.6 DNP3（TCP 主站）

| 验收项 | 状态 | 证据 |
|---|---|---|
| 冷启动 | ✅ | `Dnp3LongConnectionTests.LargeBatchAtMaximumIndexRefreshesAfterLinkLossAndStationRestart`：连接后链路复位 + 完整性召唤；`Dnp3DriverTests.IntegrityPollMapsQualityAndSourceTimestampThenWritesCrob` 冷启动总召 |
| 读 | ✅ | 200 个模拟量 `AI:0..199`（g32v4，分 10 个非请求上送 APDU，每帧 20 点 × 9 字节 + 5 字节头 = 185 ≤ 249）、`AI:65535`、`BI:65535` |
| 写 | ✅ | `BO:1;cmd=CROB` 成功（既有用例与重启后用例）；负控制状态拒绝（既有用例）；AO 命令编码有编解码测试 |
| 超时 | ✅ | `SilentStationTimesOutConnectThenRecoversWhenItStartsAnswering`：静默第一个连接，`ConnectAsync` 在 600ms 级抛 `TimeoutException`、`IsConnected=false`、`LastError` 含「超时」，并在 0.45–5s 窗口内结束 |
| 断线 | ✅ | 子站发送完第 1 代完整性应答后主动断链；到期完整性轮询（`integrityIntervalSec=1`，等待 1.2s）`ReadAsync` 抛异常、`IsConnected=false`、`LastError` 非空；`Dnp3Driver.ReadAsync/WriteAsync` 捕获传输异常后 `Close()` 并重抛 |
| 恢复 | ✅ | 子站第 2 代重新应答：`ConnectAsync` 重新完整性召唤，200 点值全部刷新（+1000）、`AI:150` 由 Uncertain 恢复 Good、`AI:65535=3210`、`BI:65535=0`、源时标更新为 Ts2；恢复后 CROB 写成功；静默子站恢复应答后重连读回 777/1 |
| 质量码 | ✅ | `Online|Restart` → `Uncertain/装置重启`；`CommLost` 等映射见 `Dnp3Quality.FromFlags` 与样本；未上送点 → Bad「子站未上送该点」 |
| 时间戳 | ✅ | g32v4 带 48 位 DNP3 时标，断言 `SourceTs == Ts1/Ts2` 的 Unix ms；`BI:65535`（g1v2 无时标）断言 `SourceTs == null`，由采集层打本地时间 |
| 大批量点位 | ✅ | 200 个模拟量 + 2 个最大点号 = 202 点；每 APDU 均 ≤249 字节；另 `Dnp3CodecTests.ResponseUsesTwoOctetIndexQualifierWhenIndexExceedsOneOctet` 验证跨 255 点号编码与解析 |
| 最大地址范围 | ✅ | `AI:65535`、`BI:65535`：`Dnp3Codec.Response` 使用限定词 `0x28`（2 字节数量 + 2 字节 LE 索引）；>65535 或 <0 抛 `ArgumentOutOfRangeException`；单应用报文 >249 字节拒绝并提示拆分 |
| 现场日志样本 | 脱敏样本 ✅ / 现场待采 | `tests/fixtures/protocol-samples/dnp3.json` 4 条 + `protocol-exceptions.json` 异常样本；真实 RTU 抓包待采 |

### 2.7 IEC 60870-5-104（TCP 主站）

| 验收项 | 状态 | 证据 |
|---|---|---|
| 冷启动 | ✅ | `Iec104Tests.StartupInterrogatesSyncsClockAndMapsQualityAndTimestamps`：STARTDT、对时 C_CS_NA、总召唤 C_IC_NA、电度量召唤、ACTTERM 完成；`LargeBatch...` 260 点冷启动总召 |
| 读 | ✅ | 遥信/双点/归一化/标度化/短浮点/累计量；260 个 `M_SP_NA` + `M_ME_NC:16777215` + `M_SP:16777215` |
| 写 | ✅ | SBO 选择/执行 C_SC_NA、直接执行 C_SE_NC、C_DC_NA、C_RC_NA 步调节；`LargeBatch...` 最大 IOA 16777215 的 SBO 选择/执行各一帧；拒绝/无 ACTCON/无 ACTTERM 语义 |
| 超时 | ✅ | 选择无 ACTCON → IOException「已发送撤销」并收到 DEACT；执行无 ACTCON → TimeoutException；无 ACTTERM → 结果未知；TESTFR 无确认按 t3 判死链 |
| 断线 | ✅ | `SequenceErrorClosesConnectionAndReconnectRestartsInterrogation`：接收序号错误 → 断链；`AcknowledgesWithSFramesAndDetectsDeadLinkViaTestFrame`：TESTFR 超时 → `IsConnected=false`；`LargeBatch...`：`rtu.Drop()` 后接收循环判离线，读 `IOException` |
| 恢复 | ✅ | 既有重连重新总召（断言 C_IC_NA 计数增加）；`LargeBatch...` 重连后重新总召并把 260 点刷为新一代值（1/…）、最大 IOA `9.5`/`0`，`GeneralInterrogationComplete` 后缓存整体刷新 |
| 质量码 | ✅ | 既有：IV→Bad、NT→Uncertain、DPI 中间态 Bad；`LargeBatch...` 源时标点 Good + 无时标点本地接收时间 |
| 时间戳 | ✅ | CP56Time2a 源时标断言（M_ME_TF）；无时标 M_SP_NA 断言驱动/采集层打本地时间且在连接时间窗内 |
| 大批量点位 | ✅ | 260 个遥信 + 2 个最大 IOA 点 = 262 点；另 SQ=1 顺序信息体一次刷新 50 个遥信 |
| 最大地址范围 | ✅ | IOA 上限 24 位 16777215：解析成功、`16777216` 拒绝并提示 1–16777215；最大 IOA 遥测/遥信/遥控（C_SC:16777215）全部验证 |
| 现场日志样本 | 脱敏样本 ✅ / 现场待采 | `tests/fixtures/protocol-samples/iec104.json` 6 条 + 异常样本；真实子站抓包待采 |

### 2.8 MQTT / Sparkplug B

| 验收项 | 状态 | 证据 |
|---|---|---|
| 冷启动 / 读 / 写 | ✅ | `MqttTests.ReadsRetainedJsonWritesWithConfirmationAndReportsUnknownWithoutEcho`、`SparkplugTests.HostTracksBirthAliasesSeqDeathAndWritesThroughDcmd` |
| 超时 / 断线 / 恢复 | ✅ | `MqttTests.AuthenticationAndReconnectAfterBrokerRestart`（真实 Broker 重启重连 + 认证）；`RetainedReplayAfterReconnectKeepsOldSourceTimeAndDoesNotLookFresh` |
| 质量码 | ✅ | `MqttTests.StaleValuesBecomeUncertain`；`SparkplugTests.StaleNdeathWithOtherBdSeqIsIgnored`；`OldAndDuplicateDataDoNotOverrideNewerValuesAndReconnectRequiresNewBirth` |
| 时间戳 | ✅ | 重复与乱序消息不刷新新鲜度（`DuplicateAndOutOfOrderMessagesDoNotRefreshFreshness`）；保留回放保留旧源时标且不显新鲜 |
| 大批量点位 / 最大地址范围 | ✅ | 新增 `MqttTests.LargeTopicBatchAndMaximumTopicLengthAreReadCompletely`：300 个主题批量 + 512 字符最大主题一次 `ReadAsync` 全部订阅解码值/质量断言；513 字符被地址解析拒绝（`ProtocolLimits.MaxMqttTopicLength=512`）；Sparkplug 载荷类型由 `PayloadRoundTripsAllScalarTypes` 覆盖，样本 `mqtt-sparkplug.json` 7 条 |
| 现场日志样本 | 脱敏样本 ✅ / 现场待采 | `tests/fixtures/protocol-samples/mqtt-sparkplug.json` 7 条；现场 Broker 保留/乱序抓包待采 |

### 2.9 IEC 61850（SCL 解析与异常报文）

| 验收项 | 状态 | 证据 |
|---|---|---|
| SCL 正常解析 / 冷启动 | ✅ SCL 离线解析 | `Iec61850SclTests.ParsesIedAndGeneratesExistingNodeIdRules`、`AttributeCapIsReportedInsteadOfSilentlyStopping`、`RecursiveTemplateExpansionStopsAtTheLeafBudget`；SCD/ICD/CID 入口 `POST /api/protocols/iec61850/scl/parse`（`Iec61850SclEndpointTests`） |
| 异常报文拒绝 | ✅ | `RejectsInvalidOrEmptyDocuments`（空/非 SCL/缺 IED/坏 XML）；新增 `RejectsDtdExternalEntitiesAndMalformedXml`（DTD、外部实体 XXE、截断、标签不匹配、重复 IED 名称忽略大小写）；新增 `RejectsExcessiveNestingDepthAndElementCount`（深度 >128、元素数 >200000、边界深度通过）；端点异常 HTTP 400 `scl.parse.failed` |
| 读 / 写 / 质量码 / 时间戳（MMS 层） | △ 适配器 fake | `Iec61850Tests.AdapterMappingWithFake` 覆盖引用解析、质量 `MapQuality`、时间戳与写语义；`iec61850.json` 11 条样本；真实 MMS 栈未内置（需插件） |
| 超时 / 断线 / 恢复 / 批量 / 最大地址（MMS 层） | — 未内置 | 依赖商业/自研 `IIec61850Client` 插件；本轮未提供 MMS 实时客户端，不将 SCL 解析结果冒充 MMS 联机验收；需在接入真实 IED 或商业库后按同一矩阵补测 |
| 现场日志样本 | 脱敏样本 ✅ / 现场待采 | `iec61850.json` 11 条为引用解析/质量映射样本，无真实 SCD 文件或 MMS/GOOSE 报文抓包 |

## 3. 本轮代码改动清单（属于协议验收任务）

| 文件 | 改动 |
|---|---|
| `src/Scada.Collector/EtherNetIp/EtherNetIpIdentity.cs` | ListIdentity 兼容真实 ODVA Identity item type `0x000C` 与旧 `0x0001`；畸形长度/载荷拒绝 |
| `src/Scada.Collector/EtherNetIp/EtherNetIpDriver.cs` | `IsDeviceLevel` 增加 `ErrorRead/ErrorWrite/ErrorClose/ErrorAbort/Pending`，断线/超时立刻截断整份读取计划并断开，避免 N 个测点逐点等 Timeout |
| `tests/Scada.Collector.Tests/EtherNetIpSimulator.cs`（新） | 进程内 EtherNet/IP 线级对端：RegisterSession/UnregisterSession/ListIdentity/SendRRData/SendUnitData、ForwardOpen(0x54/0x5B)/ForwardClose、CIP Read/Write Tag(Fragmented)、SLC/MicroLogix Execute PCCC（读/写、宽地址、Bool/Int16/Int32/Float） |
| `tests/Scada.Collector.Tests/EtherNetIpWireTests.cs`（新） | 真实 libplctag 客户端的 CIP/PCCC 冷启动、批量、读写、坏点、断线/超时、轮询重连恢复、ListIdentity 扩展性测试 |
| `src/Scada.Collector/Modbus/ModbusRtuDriver.cs` | `SerialModbusDriver` 内部注入 `Func<Device, IModbusMaster>` 构造函数（生产默认不变）；RTU/ASCII driver internal 构造入口 |
| `tests/Scada.Collector.Tests/ModbusVirtualSerialTests.cs`（新） | 双向虚拟串口 `IStreamResource` + NModbus RTU/ASCII 从站网络：冷启动、读写、200 点跨帧、最大地址 65535、超时断开、重连 |
| `src/Scada.Protocols/Dnp3/Dnp3Codec.cs` | `Response` 对点号 >255/数量 >255 使用限定词 `0x28`（u16 数量 + u16 LE 索引）；点号越界、数量越界、超 249 字节拒绝并提示拆帧 |
| `tests/Scada.Protocols.Tests/Dnp3CodecTests.cs` | 0x28 宽索引编解码往返、紧凑 0x17 保持、越界与超长拒绝 |
| `src/Scada.Collector/Dnp3/Dnp3Driver.cs` | `ReadAsync/WriteAsync` 传输异常（IOException/SocketException/TimeoutException/ObjectDisposedException）→ `Close()` 后重抛，确保超时/对端关闭后 `IsConnected=false` 可触发重连 |
| `tests/Scada.Collector.Tests/Dnp3LongConnectionTests.cs`（新） | 200 点 + 最大点号批量、质量/源时标、断线、子站重启重连刷新缓存、静默超时与恢复 |
| `tests/Scada.Collector.Tests/Iec104Tests.cs` | 新增大批量/最大 IOA/断线重连缓存刷新用例 |
| `tests/Scada.Collector.Tests/OpcUaIntegrationTests.cs` | 新增真实 OPC UA 服务端 153 节点批量 + Stop/新 Host 重启重连读写恢复用例 |
| `tests/Scada.Collector.Tests/OpcDaTests.cs` | 新增假客户端 200 点批量、512 字符 ItemID、COM 故障重连重新注册恢复读写用例 |
| `tests/Scada.Collector.Tests/S7IntegrationTests.cs` | 新增 170+ 点批量、最大 DB/地址读写、位邻位保持、丢帧超时断开与恢复用例 |
| `src/Scada.Core/Protocols/Iec61850Scl.cs` | XML 预扫描（`MaxXmlDepth=128`、`MaxXmlElements=200_000`）、重复 IED 名称拒绝、显式栈遍历 `Descendants`、`WalkInstantiated` 深度上限 |
| `tests/Scada.Core.Tests/Iec61850SclTests.cs`、`tests/Scada.Server.Tests/Iec61850SclEndpointTests.cs` | DTD/XXE、畸形 XML、重复 IED、超深、元素轰炸、边界深度、端点 400 测试 |
| `docs/quality/protocol-acceptance-matrix.md`、本文件 | 矩阵状态更新与验收记录 |

## 4. 待现场验收项与操作步骤

### 4.1 OPC DA 真实 COM 环境（未完成）

本机（2026-12-26，Windows，非管理员）检查结果：

- `[type]::GetTypeFromProgID('OPC.Automation.1')` 返回 `$null`；
- 未安装 OPC Core Components（`OPCDAAuto.dll` / `opcproxy.dll` 均不存在）；
- 未发现 Matrikon/Kepware 等 OPC DA Server。

现场 Windows 专用机验收步骤：

1. 安装 OPC Core Components（Redistributable，含 `OPCDAAuto.dll` 并 regsvr32 注册）与目标 OPC DA 2.0/3.0 Server（如 Kepware/Matrikon 或厂家 DA Server）；`[type]::GetTypeFromProgID('OPC.Automation.1')` 必须非空。
2. 在设备配置 `ProtocolType.OpcDa` + `ProtocolOptions`：`{"progId":"<DA Server ProgID>","node":"<本机空或远程主机名>","updateRateMs":...,"readFromDevice":true,"timestampsUtc":...}`；先确认远程 DCOM 权限（若为远程节点）。
3. 逐项采集证据：冷启动 `ConnectAsync`；读 ItemID（含 512 字符上限实测）；写 VARIANT（Bool/Int16/UInt16/Int32/UInt32/Float/Double）；服务器停止/重启（或断网）后的 COM/RPC 异常、`IsConnected=false`、重连重新 `AddItems` 与读写恢复；质量字（Good/Uncertain/Bad/通信故障/停用）与时间戳；保存 `OpcDaAutomationClient` 日志、Server 事件日志与脱敏 ItemID 列表。
4. 将现场日志转成 `tests/fixtures/protocol-samples/opc.json` 追加样本，并更新矩阵 OPC DA 行的 △/现场待采 状态。

### 4.2 其余现场项

- **EtherNet/IP**：在真实 ControlLogix/CompactLogix（CIP）与 SLC 500/MicroLogix（PCCC）上复跑 `EtherNetIpWireTests` 对应场景（ListIdentity、批量读写、单点坏质量、网线拔插/PLC 停机恢复），保存 Wireshark 脱敏抓包与 PLC 标签清单。
- **Modbus RTU/ASCII**：用 com0com（或 socat pty）创建成对虚拟串口，或用真实 USB-RS485 回环，把 `ModbusVirtualSerialTests` 场景在 `SerialPort` 生产路径复跑（含 9600/19200 波特率、奇偶校验、ASCII LRC、帧间隔超时）；当前 `SerialModbusDriver` 测试注入入口仅验证传输层以上逻辑，`SerialPort` 打开/关闭由 `ModbusRtuDriverTests` 守卫覆盖。
- **S7**：在 S7-1200/1500（TIA Portal 启用 PUT/GET）或 S7-300/400 上复跑握手、PDU 协商、批量读、位写、最大 DB 地址、断线恢复；抓包保存 S7 读写帧脱敏样本。
- **DNP3 / IEC 104**：在真实 RTU/网关做长连接（≥30 分钟）与链路断开/恢复演练，采集 IIN/品质位/CP56 时标/总召数据并追加脱敏样本。
- **MQTT/Sparkplug**：现场 Broker（含 TLS/认证）下的重复 QoS1 投递、乱序、保留消息回放、Broker 重启/主备切换抓包与 `bdSeq` 日志。
- **IEC 61850**：接入真实 SCD/ICD/CID 与 IED 需商业/自研 MMS 插件（`IIec61850Client`）；本轮仅完成 SCL 解析/异常拒绝、引用解析、质量映射与 fake 适配器验收。
- **联机验证**：上述每协议至少一台非仿真设备轮询成功后，`GET /api/protocols/capabilities` 的 `onlineVerified` 应变为 true，记录 `lastVerifiedTs`。

## 5. 验证命令与结果（2026-12-26 本机）

```powershell
# 本轮重点协议及邻接回归（Collector）：188/188 通过
dotnet test tests/Scada.Collector.Tests/Scada.Collector.Tests.csproj -c Debug --no-build `
  --filter "FullyQualifiedName~EtherNetIp|FullyQualifiedName~Modbus|FullyQualifiedName~Dnp3|FullyQualifiedName~Iec104|FullyQualifiedName~OpcUaIntegrationTests|FullyQualifiedName~OpcDaTests|FullyQualifiedName~S7IntegrationTests|FullyQualifiedName~MqttTests|FullyQualifiedName~SparkplugTests|FullyQualifiedName~BacnetTests"

# 协议编解码全量（含 Dnp3CodecTests）：95/95 通过
dotnet test tests/Scada.Protocols.Tests/Scada.Protocols.Tests.csproj -c Debug --no-build

# SCL 异常解析：7/7 通过；SCL HTTP 端点：2/2 通过
dotnet test tests/Scada.Core.Tests/Scada.Core.Tests.csproj -c Debug --no-restore --filter "FullyQualifiedName~Iec61850SclTests"
dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Debug --no-restore --filter "FullyQualifiedName~Iec61850SclEndpointTests"
```

说明：Collector 188 项包含 EtherNet/IP（`EtherNetIpTests`/`EtherNetIpDriverTests`/`EtherNetIpWireTests` 共 23）、DNP3（`Dnp3DriverTests`/`Dnp3LongConnectionTests` 共 9）、IEC 104（8）、真实 OPC UA 集成（2）、OPC DA（6）、S7（3）、MQTT（16 个用例，含 Theory 展开）、Sparkplug（5）、Modbus 各驱动与虚拟串口、BACnet 等。全量 Server/Engine 测试受并行会话改动影响未在本记录中作为本任务门槛，本任务只记录定向通过结果。
