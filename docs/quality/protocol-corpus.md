# 协议报文样本库、语料与模糊测试（P1-03）

本文档定义统一协议报文样本、确定性随机语料和模糊测试的目录约定、覆盖要求、
硬性上限与错误分类。样本全部为脱敏合成数据，不包含现场地址、站名或凭据。

## 1. 目录与职责

| 目录 | 内容 | 入口校验 |
|---|---|---|
| `tests/ProtocolFixtures/` | 每个协议的 `normal / abnormal / boundary / truncated / sticky` 黄金样本及 `manifest.json` | `ProtocolFixtureTests` 调用真实解析器并断言预期 |
| `tests/ProtocolCorpus/` | `seeds.txt` 确定性随机语料种子与 `manifest.json` | `ProtocolFixtureTests` 校验协议/分类覆盖，模糊测试按概率变异语料 |
| `tests/ProtocolFuzz/` | xUnit 模糊测试与有界线缆切帧辅助，项目文件为 `Scada.ProtocolFuzz.Tests.csproj` | `Fuzz_MillionRandomMalformedPackets_NeverThrowUnexpectedly` |

## 2. 协议覆盖

`tests/ProtocolFixtures/manifest.json` 的 `requiredProtocols` 固定要求以下 15 个协议，
每个协议必须同时具备五类样本（不要求每类只有一条）：

| 协议族 | 样本文件 | 协议项 |
|---|---|---|
| Modbus | `modbus.json` | `ModbusTcp`、`ModbusRtu` |
| S7 | `s7.json` | `S7` |
| OPC UA | `opcua.json` | `OpcUa` |
| MQTT / Sparkplug | `mqtt-sparkplug.json` | `Mqtt`、`SparkplugB` |
| DNP3 | `dnp3.json` | `Dnp3` |
| IEC 104 | `iec104.json` | `Iec104` |
| BACnet/IP | `bacnet.json` | `BacnetIp` |
| EtherNet/IP | `ethernet-ip.json` | `EtherNetIp` |
| 欧姆龙 FINS | `omron-fins.json` | `OmronFins` |
| 三菱 MC | `mitsubishi-mc.json` | `MitsubishiMc` |
| 基恩士 KV | `keyence.json` | `Keyence` |
| 汇川 | `inovance.json` | `Inovance` |
| 信捷 | `xinje.json` | `Xinje` |

分类固定为 `normal`（正常）、`abnormal`（协议异常）、`boundary`（边界值）、
`truncated`（截断）与 `sticky`（粘包/连续帧）。`ProtocolCorpus/seeds.txt` 同样要求
每个协议覆盖这五类，格式为 `protocol|category|id|hex`。

## 3. 新驱动接入规则

新增驱动或协议解析器时，必须随实现一并提交：

1. 在 `tests/ProtocolFixtures/<protocol>.json` 提交五类脱敏样本，把文件名与协议名登记到
   `tests/ProtocolFixtures/manifest.json`。
2. 在 `tests/ProtocolCorpus/seeds.txt` 追加至少一条对应语料种子，并同步
   `tests/ProtocolCorpus/manifest.json` 的 `entryCount`。
3. 在 `ProtocolFixtureTests.RunSample` 接入真实解析器；在
   `ProtocolCorpusFuzzTests` 增加该协议的随机异常输入目标。
4. 若引入新的长度、地址或载荷上限，先加入 `Scada.Core.Protocols.ProtocolLimits`
   （`Scada.Protocols.ProtocolLimits` 为兼容转发层），再在解析入口校验并补测试。

样本执行器遇到未接入的协议名会直接失败，避免只登记清单却未真正调用解析器。

## 4. 长度、地址与字符串上限

公共上限集中在 `src/Scada.Core/Protocols/ProtocolLimits.cs`：

| 对象 | 上限 |
|---|---|
| IEC 104 APDU / ASDU / 地址文本 | 255 / 249 字节 / 64 字符 |
| DNP3 用户数据 / 链路帧 / 应用层 / 地址文本 | 250 / 292 / 249 字节 / 64 字符 |
| Modbus TCP / RTU / ASCII / PDU / 寄存器字符串 | 260 / 256 / 515 / 253 / 250 字节 |
| S7 STRING（含 2 字节头） | 声明长度 254 字节 |
| OPC UA NodeId | 2048 字符 |
| MQTT 地址文本 / 主题 / JSON 路径 / 载荷 | 2048 / 512 / 256 字符 / 1 MiB |
| Sparkplug 度量名 / 载荷 | 256 字符 / 1 MiB |
| BACnet 地址文本 / 对象实例号 | 64 字符 / 0～4194302 |
| EtherNet/IP 标签名 / 背板路由 / Identity 载荷 | 1024 / 64 字符 / 16 KiB |
| FINS、MC、基恩士、汇川、信捷地址文本 | 32 字符 |

## 5. 错误分类

协议解析失败使用稳定的 `ProtocolErrorCode` 与 `ProtocolErrorCategory.Protocol`，不以可读文案作为断言依据：

- CRC 错误：`CrcMismatch`（Modbus RTU、DNP3）
- ASCII LRC 错误：`LrcMismatch`（Modbus ASCII）
- 字节序错误：`InvalidByteOrder`
- 站号/单元号不匹配：`StationMismatch`（Modbus TCP/RTU/ASCII）
- 超长报文：`OversizedFrame`；长度字段冲突：`LengthMismatch`；截断：`ShortFrame`

Modbus `TryParseTcp / TryParseRtu / TryParseAscii` 可在解析时传入期望单元号/站号，
不匹配时返回 `StationMismatch`，而不是把错误归为一般通信失败。

## 6. 模糊测试与报告

默认测试命令会运行 1,000,000 次确定性随机异常报文（27 个解析/切帧目标，约每 7 次从
`ProtocolCorpus` 种子变异），并写入包含种子与耗时的 JSON 报告：

```powershell
dotnet test tests/ProtocolFuzz/Scada.ProtocolFuzz.Tests.csproj -c Release --nologo --filter "FullyQualifiedName~Fuzz_MillionRandomMalformedPackets_NeverThrowUnexpectedly"
```

可用环境变量：

- `SCADA_PROTOCOL_FUZZ_ITERATIONS`：迭代次数（默认 `1000000`，最高 `10000000`）
- `SCADA_PROTOCOL_FUZZ_SEED`：随机种子（十进制或 `0x` 十六进制，默认 `0x5CA1AB1E20261224`）
- `SCADA_PROTOCOL_FUZZ_REPORT`：报告输出路径（默认 `%TEMP%/scada-protocol-fuzz/latest.json`）

报告包含 `randomSeed`、`iterations`、`durationMs`、`startedAtUtc`、`corpusSeeds`、`targets` 与
`status`。CI 的 `backend-fast` 分片与 Linux 后端测试会执行该测试项目，并把报告保存在
`TestResults/Scada.ProtocolFuzz.Tests/protocol-fuzz-report.json` 后随测试结果上传。
