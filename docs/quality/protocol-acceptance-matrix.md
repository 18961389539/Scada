# 协议编解码与设备适配验收矩阵（评审项 06 · P1）

> 对应 `docs/roadmap.md` §0「评审项 06」。本文件记录脱敏报文样本库、编解码回归、驱动四路径测试的现状与缺口，随每次补测更新。

## 1. 判定口径

| 项 | 定义 | 证据位置 |
|---|---|---|
| 样本回归 | 每条脱敏样本有请求/应答原始报文、预期解析值与工程量（或预期错误），接入自动测试 | `tests/fixtures/protocol-samples/*.json` → `tests/Scada.Protocols.Tests/ProtocolSampleTests.cs`、`tests/Scada.Collector.Tests/ProtocolSampleTests.cs` |
| 正常 | 连接、读/写、回读值与工程量、字节序/软元件映射符合预期 | `tests/Scada.Collector.Tests/*Tests.cs` |
| 断线 | 对端关闭、超时或丢包后，本次读写失败且 `IsConnected=false`、`LastError` 有值；不会误报成功或污染其它测点 | 同上 |
| 重连 | 断线后重新 `ConnectAsync`（或引擎重连流程）可恢复采集 | 同上；引擎级重连见 `CollectorCommandTests.TransportFailureShowsRetryAndManualReconnectRestoresAcquisition` |
| 异常质量 | 从站异常码、设备错误码（如 MC 的 C056、基恩士 E0）、非有限值、坏质量码等只使对应块/测点 `Bad`/`Uncertain`，链路保持或按协议语义处理 | 同上；质量码映射同时由 `opc.json` / `iec104.json` / `iec61850.json` / `bacnet.json` 样本回归 |

> 样本均为**脱敏样本**（站号、地址为合成数据，不对应现场设备），用于锁定编解码行为；现场在用协议的真实脱敏报文需在现场采集后按相同 JSON 结构追加。

## 2. 样本库清单（`tests/fixtures/protocol-samples/`）

| 文件 | 样本数 | 覆盖协议/主题 | 消费测试 |
|---|---:|---|---|
| `modbus.json` | 11 | Modbus TCP / RTU / ASCII / RTU over TCP（功能码、字节序、拼接偏移、CRC/LRC、异常码） | `Scada.Protocols.Tests` |
| `s7.json` | 6 | S7（区域/DB、位、字符串、字节序） | `Scada.Protocols.Tests` |
| `iec104.json` | 6 | IEC 60870-5-104（APDU/ASDU、CP56Time2a、品质） | `Scada.Protocols.Tests` |
| `dnp3.json` | 4 | DNP3（链路帧 CRC、应用层、标志位、时间戳） | `Scada.Protocols.Tests` |
| `mitsubishi-mc.json` | 5 | 三菱 MC（二进制/ASCII、3E/4E、批量与位） | `Scada.Collector.Tests` |
| `omron-fins.json` | 4 | 欧姆龙 FINS（UDP/TCP 握手与封装、内存区） | `Scada.Collector.Tests` |
| `keyence.json` | 6 | 基恩士 KV 上位链路（RD/RDS/WR/WRS、错误码） | `Scada.Collector.Tests` |
| `soft-elements.json` | 41 | 汇川/信捷/台达各系列软元件到 Modbus 地址映射与越界拒绝 | `Scada.Collector.Tests` |
| `mqtt-sparkplug.json` | 7 | MQTT JSON 载荷/写入编码、Sparkplug B 载荷与度量类型 | `Scada.Collector.Tests` |
| `bacnet.json` | 9 | BACnet/IP 对象标识、状态标志位、值类型 | `Scada.Collector.Tests` |
| `opc.json` | 9 | OPC UA / OPC DA 质量码与时间戳映射、错误样本 | `Scada.Collector.Tests` |
| `iec61850.json` | 11 | IEC 61850 引用解析（MMS 项）、质量映射与错误样本 | `Scada.Collector.Tests` |
| **合计** | **119** | | `ProtocolSampleTests`（Protocols 11 个用例、Collector 8 个用例） |

共享读取器：`tests/shared/ProtocolSamples.cs`（路径来自 csproj 的 `AssemblyMetadata RepoRoot`，测试在仓库外目录运行也可定位）。元测试 `SampleLibrary_HasUniqueIdsAndWellFormedHex` 校验样本 id 唯一、必填字段与 hex 结构。

## 3. 驱动四路径验收矩阵

图例：✅ 已自动化验证；△ 仅部分/桩级验证；❌ 未覆盖；— 不适用或环境不具备。

| 协议（驱动） | 样本回归 | 正常 | 断线 | 重连 | 异常质量 | 主要证据 / 缺口说明 |
|---|---|---|---|---|---|---|
| Modbus TCP | ✅ | ✅ | ✅ | ❌ | ✅ | 正常/非有限值/从站拒绝/畸形报文/服务端关闭见 `ModbusTcpDriverTests`；驱动级重连未单独补测（引擎级重连由 `CollectorCommandTests` 用桩驱动覆盖） |
| Modbus RTU | ✅ 编解码 | — | — | — | — | 仅串口打开守卫（`ModbusRtuDriverTests`）；无真实/虚拟串口环境，待现场串口回环验证 |
| Modbus ASCII | ✅ 编解码 | — | — | — | — | 同上（`ModbusRtuDriverTests.AsciiDriverUsesTheSameOpenGuard`） |
| Modbus RTU over TCP | ✅ | ✅ | ✅ | ✅ | ✅ | `ModbusRtuOverTcpDriverTests`：正常读写（站号+BADC）、`SlaveRejectionMarksOnlyThatBlockBadAndKeepsTheLinkUp`、`DisconnectFailsReadAndReconnectRecovers` |
| S7 | ✅ | ✅ | ✅ | ✅ | ✅ | `S7IntegrationTests`：握手/分组读/位写、PLC 错误拒绝、超时断线后重连 |
| 三菱 MC | ✅ | ✅ | ✅ | ✅ | ✅ | `MitsubishiMcTests`：多引擎多传输读写；`EndCodeMarksOnlyThatSpanBadAndTimeoutDisconnects`（C056 只坏该段、丢包超时断开并重连） |
| 欧姆龙 FINS | ✅ | ✅ | ❌ | ❌ | ✅ | `OmronFinsTests`：UDP/TCP 读写、结束码与 SID 校验；断线/重连缺测 |
| 基恩士 KV | ✅ | ✅ | ✅ | ✅ | ✅ | `KeyenceDriverTests`：正常读写/字位写、E0 只影响单点；`DisconnectAndReconnectRecoverWhileDeviceErrorIsPointScoped` |
| 汇川 Inovance | ✅ | ✅ | ✅ | ✅ | ✅ | `InovanceTests`：H3U/AM 读写、从站拒绝只坏该块；`DisconnectFailsReadThenReconnectRecoversAcquisition` |
| 信捷 Xinje | ✅ | ✅ | ✅ | ✅ | ✅ | `XinjeTests`：XC 映射读写；`RejectedPointIsBadWhileLinkStaysUpAndReconnectRecoversAfterDisconnect` |
| 台达 Delta | ✅ | ✅ | ✅ | ✅ | ✅ | `DeltaTests`：DVP/AS 映射与读写；`RejectedPointIsBadWhileLinkStaysUpAndReconnectRecoversAfterDisconnect` |
| EtherNet/IP | — | ❌ | ❌ | ❌ | ❌ | 仅连接参数/PLC 类型校验、ListIdentity 解析、未连接拒绝（`EtherNetIpDriverTests`/`EtherNetIpTests`）；无 CIP/PCCC 设备模拟器，读写/断线/重连/质量需真实 PLC 或补模拟器 |
| OPC UA | ✅ 质量映射 | ✅ | △ | △ | ✅ | `OpcUaIntegrationTests.RealOpcServerSupportsNumericAndBitReadsWritesAndPerNodeBadQuality`（真 OPC Foundation 测试服务器，读/写/单节点坏质量）；服务器重启类断线/重连未覆盖 |
| OPC DA | ✅ 质量映射 | △ | ✅ | ❌ | ✅ | `OpcDaTests`：假客户端读写与 Disconnect、质量/时间戳映射、非 Windows 明确报错；真 COM Server 与重连需 Windows 现场环境 |
| MQTT | ✅ | ✅ | ✅ | ✅ | ✅ | `MqttTests`：保留消息读写确认、Broker 重启重连、`StaleValuesBecomeUncertain`、`RetainedReplayAfterReconnectKeepsOldSourceTimeAndDoesNotLookFresh`、`DuplicateAndOutOfOrderMessagesDoNotRefreshFreshness` |
| Sparkplug B | ✅ | ✅ | ✅ | ✅ | ✅ | `SparkplugTests`：BIRTH/NDATA/NDEATH/DCMD、`OldAndDuplicateDataDoNotOverrideNewerValuesAndReconnectRequiresNewBirth`、`StaleNdeathWithOtherBdSeqIsIgnored` |
| BACnet/IP | ✅ | ✅ | ✅ | ❌ | ✅ | `BacnetTests`：WhoIs/RPM/COV 与状态标志质量、无响应断开；重连未覆盖 |
| IEC 104 | ✅ | ✅ | ✅ | ✅ | ✅ | `Iec104Tests`：总召唤/时钟同步/质量与源时间、链路测试帧断开、`SequenceErrorClosesConnectionAndReconnectRestartsInterrogation` |
| DNP3 | ✅ | ✅ | ✅ | ❌ | ✅ | `Dnp3DriverTests`：完整性轮询质量/源时间、CROB 写入、噪声超限断开；重连未单独覆盖 |
| IEC 61850 | ✅ | △ | — | — | △ | `Iec61850Tests`：引用解析/质量映射（fake 适配器）；MMS 实时通信依赖另装插件，默认未安装，详见 §4 |

补充：`ChannelBusFairnessTests` / `ChannelBusTests` / `ChannelDiagnosticsTests` 覆盖共享总线上的轮询公平性、并发串行化与超时归因；`DeviceProbeTests` 覆盖探测复用活动连接；`WriteReadbackTests` 覆盖写后回读与命令编号稳定。

## 4. 三级能力状态（界面区分）

`GET /api/protocols/capabilities`（`ProtocolCatalogEndpoints.BuildCapabilities`）按协议返回：

| 字段 | 含义 | 判定 |
|---|---|---|
| `configurable`（支持组态） | 前端/配置校验能选到该协议并给出表单 | `ProtocolCatalog.TryGet`（14 个带 `IProtocolSpec` 的协议）或 6 个经典协议（ModbusTcp/Rtu/Ascii/RtuOverTcp/SiemensS7/OpcUa） |
| `driverInstalled`（已装驱动） | 当前节点能创建该协议驱动 | `IDeviceDriverFactory.IsDriverAvailable`（内置 19 个驱动或已通过白名单加载的插件）；同时返回 `driverName`/`driverSource`(`builtin`/`plugin`)/`driverVersion` |
| `onlineVerified`（已联机验证） | 至少一台非仿真设备最近一次轮询成功 | `ICollectorControl.GetStatuses()` 中该协议存在 `LastPollTs > 0` 的非仿真设备；附带 `deviceCount`/`verifiedDeviceCount`/`lastVerifiedTs` |

界面：
- 设备表单（`DeviceFormDialog.vue`）：协议下拉后展示三枚标签（支持组态 / 已装驱动 / 已联机验证）及说明；
- 设备列表工具栏「协议能力」按钮（`DevicesView.vue`）：对话框按协议列出三级状态、驱动名/来源/版本与已验证设备数；
- 中英文文案 `devicesView.protocolCapability*` 已同步；`protocols.ts` 新增 `refreshProtocolCapabilities()`、`protocolCapability()`、`resetProtocolCapabilities()`。

> 前端验证（2026-12-20）：`npx vitest run src/protocols.test.ts` 7/7 通过（含 3 个能力状态用例）；`i18n-check` 中无 `devicesView`/`protocolCapability` 相关报错。全量 `vue-tsc` 与 `i18n-check` 仍被并发改动的 `src/api/contractDrift.ts`、`HmiLibraryView.vue` 等既有报错阻断，非本项改动。

## 5. 剩余缺口与后续动作

1. **协议模拟器缺口**：EtherNet/IP（CIP/PCCC 读写）、OPC UA 服务器重启重连、OPC DA 真 COM Server、Modbus RTU/ASCII 虚拟串口；优先补 EtherNet/IP 最小 CIP 模拟器与串口回环（如 com0com）。
2. **重连补测**：Modbus TCP、欧姆龙 FINS、BACnet/IP、DNP3 的驱动级断线重连用例。
3. **现场样本替换**：到现场对在用协议抓取脱敏报文（含时间戳、质量码、异常码、写入回执），按现有 JSON 结构追加到 `tests/fixtures/protocol-samples/`，同步更新 `ProtocolSampleTests` 的预期解析值与工程量。
4. **联机验证**：接入真实设备/网关后，通过设备页「协议能力」核对 `onlineVerified` 由 false 变为 true，并记录 `lastVerifiedTs` 作为验收证据。

## 6. 协议异常样本与模糊测试（`Scada.Protocols`）

- **固定异常样本**：`tests/fixtures/protocol-samples/protocol-exceptions.json`，共 42 条，覆盖 CRC/LRC 错误、粘包、拆包、空报文、长度错误、地址越界、非法功能码、字节序异常、极端数值、重复响应、迟到响应、超大报文 12 类 `kind`，由 `ProtocolExceptionSampleTests` 驱动。
- **错误分类**：`ProtocolErrorCategory` 区分 `Protocol`（报文不合规）/ `Communication`（超时、迟到、重复响应等链路事务错误）/ `DataQuality`（NaN/Infinity、无效时标等结构合法但值不可信）；`ProtocolFormatException` 携带稳定错误码 `ProtocolErrorCode`，`ModbusTransactionTracker` 与 `ProtocolErrorClassifier` 分别处理事务状态与数据质量分类。
- **长度上限**：`ProtocolLimits` 统一 IEC104（APDU 255 / ASDU 249）、DNP3（用户数据 250 / 链路帧 292 / 应用层 249）、Modbus（TCP 260 / RTU 256 / ASCII 515 / PDU 253）及 S7 STRING 254 字节上限；各解析器与流式扫描器均强制校验。
- **随机样本（模糊测试）**：`tests/Scada.Protocols.Tests/ProtocolFuzzTests.cs` 使用固定种子的确定性 SplitMix64 生成随机字节、变异正常帧、随机参数调用编解码/扫描/事务跟踪器；默认每目标 1500 轮，不依赖系统时钟，可在 CI 重复运行。需要加压时可设置 `SCADA_PROTOCOL_FUZZ_ITERATIONS=20000`。
- **验收命令**：`dotnet test tests/Scada.Protocols.Tests/Scada.Protocols.Tests.csproj -c Release`。

## 7. 统一样本库与百万级模糊测试（P1-03）

- **统一目录**：`tests/ProtocolFixtures/`（15 个协议、五类黄金样本）、`tests/ProtocolCorpus/`（确定性语料种子）与 `tests/ProtocolFuzz/`（xUnit 模糊测试项目），详见 `docs/quality/protocol-corpus.md`。
- **覆盖约束**：`ProtocolFixtureTests` 强制校验 Modbus TCP/RTU、S7、OPC UA、MQTT/Sparkplug、DNP3、IEC 104、BACnet/IP、EtherNet/IP、欧姆龙 FINS、三菱 MC、基恩士、汇川、信捷均具备 `normal / abnormal / boundary / truncated / sticky` 样本，并调用真实解析器执行。
- **上限与分类**：`ProtocolLimits` 统一收口报文、地址、字符串与载荷上限；CRC/LRC、字节序、站号不匹配分别返回 `CrcMismatch / LrcMismatch / InvalidByteOrder / StationMismatch`。
- **百万级验收**：`Fuzz_MillionRandomMalformedPackets_NeverThrowUnexpectedly` 默认执行 1,000,000 次随机异常报文（含语料变异），随机种子、耗时、目标计数写入 `SCADA_PROTOCOL_FUZZ_REPORT` 指定的 JSON；CI 报告路径为 `TestResults/Scada.ProtocolFuzz.Tests/protocol-fuzz-report.json`。
- **验收命令**：`dotnet test tests/ProtocolFuzz/Scada.ProtocolFuzz.Tests.csproj -c Release`。
