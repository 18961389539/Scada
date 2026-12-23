# 工程配置智能批量生成

面向非标设备工程的批量组态能力：导入 PLC 变量表、Excel 点位表、OPC UA 节点、设备 BOM、IO 分配表、报警清单与工艺流程表，一次生成设备、资产、测点、报警规则、诊断画面、基础 HMI、趋势曲线、维护计划与工程回归测试用例；生成前提供差异预览与冲突检查，应用后写入配置版本并支持按批次回退。

## 输入类型与模板

接口：`GET /api/project-generation/templates` 返回每类输入的推荐表头与样例行。

| 类型（kind） | 中文名 | 支持格式 | 说明 |
|---|---|---|---|
| `plcVariables` | PLC 变量表 | xlsx / csv / tsv / json | 支持 S7 地址（`DB1.DBW0`、`DB1.DBX0.0`、`MW10`、`M0.0`、`I0.0`、`Q0.0`）与普通寄存器地址；`偏移/Offset` 列在缺少地址列时可作为地址 |
| `pointTable` | Excel 点位表 | xlsx / csv / tsv / json | 兼容系统导出的测点模板表头（设备名称/测点名称/区域/地址/数据类型/…） |
| `opcNodes` | OPC UA 节点 | csv / json / xml（UANodeSet） | CSV/JSON 字段 `device/nodeId/displayName/dataType`；XML 读取 `UAVariable` 与 `UAObject` 的 `NodeId`、`DisplayName`、`DataType` |
| `bom` | 设备 BOM | xlsx / csv / json | 设备名称、编码、型号、厂家、序列号、位置、协议、IP/端口/站号、保养周期（天）、责任人 |
| `ioList` | IO 分配表 | xlsx / csv / json | `IO类型` 支持 DI/DO/AI/AO；DI/DO 生成 Bool，DO/AO 默认可写；S7 设备映射到 I/Q，Modbus 映射到离散输入/线圈/输入寄存器/保持寄存器 |
| `alarmList` | 报警清单 | xlsx / csv / json | 报警类型支持 High/HighHigh/Low/LowLow/Discrete/BadQuality/Expression，中英文别名（高报、高高报、低报、位报警等）均可识别 |
| `processFlow` | 工艺流程表 | xlsx / csv / json | 序号、工序名称、设备、关联测点（`;`/`,`/`、` 分隔）、工艺要求、是否趋势 |

表头支持中英文别名，整行空行忽略；上传参数 `kinds` 可显式指定各文件类型（与文件顺序一致，逗号分隔），缺省或 `auto` 时按文件名与表头自动识别。

## 生成规则

- **设备配置**：BOM 中的设备按指定协议/IP/端口/站号生成；没有 BOM 的测点来源设备按来源推断协议（OPC NodeId → OpcUa、S7 地址 → SiemensS7、其余 → ModbusTcp）。设备地址与区域默认值按协议补齐。
- **测点配置**：按设备协议校验区域、地址、数据类型（Bool/Int16/UInt16/Int32/UInt32/Float/Double/String），支持系数、偏移、单位、量程、死区、存储方式/周期、采集周期、文本长度与可写属性；每个生成测点都通过 `ConfigurationValidator.Tag` 结构校验。
- **报警规则**：按清单生成并校验类型/阈值/等级/延时/死区/位号；自动补全报警信息，校验测点类型与位宽约束；生成稳定规则键 `gen-<hash>`。
- **诊断画面**：为每个涉及生成测点的设备创建 `<设备> · 诊断画面`（KPI、仪表、趋势曲线、活动报警、测点明细）。
- **基础 HMI / 趋势曲线**：创建 `基础 HMI · 工艺总览`（工艺流程步骤、关键参数趋势、测点表、活动报警）与 `趋势曲线总览`（按设备分组的 `chart-line` 趋势图）。画面以草稿+发布态同时写入，图元只使用内置受支持类型。
- **维护计划**：基于 BOM 生成设备资产（编码缺省为 `BOM-<hash>`）与 `<设备> 定期保养` 计划，周期缺省 90 天。
- **工程测试用例**：写入现有业务回归场景（`ProjectBusinessScenario`）——每条生成的报警规则生成一条“触发报警”用例（按阈值上下浮动设值并等待延时后断言 `alarm-raised`）；每个涉及设备生成一条“通信中断”用例（`device-offline` 后断言测点质量为 Bad）。生成用例默认 `BlockPublish=false`，避免未经确认的自动断言阻断发布。

## 差异预览与冲突检查

`POST /api/project-generation/preview`（multipart/form-data：`files` 可多个，`kinds`、`strategy=skip|overwrite|rename`、`note`）：

- 返回 `canApply`、`planned` 生成计数、`actions` 动作计数、每个来源文件的解析摘要、按分区的差异列表（`add/update/rename/skip/unchanged`，更新项逐字段列出旧值/新值，每分区最多展示 300 条并标记 `truncated`）、冲突与警告列表。
- 冲突分为 `error`（阻断应用）与 `warning`（已按策略处理或提示）。常见错误码：`missing-name`、`missing-address`、`missing-alarm-type`、`unknown-columns`、`parse-error`、`invalid-tag`、`invalid-alarm`、`alarm-tag-missing`、`duplicate-tag`、`duplicate-address`、`duplicate-bom`、`device-protocol-conflict`。
- 同名/同键对象已存在且内容不同时按策略处理并记录 `existing-conflict` 警告：`skip` 保留现状、`overwrite` 覆盖更新、`rename` 以 `_生成` 后缀新增。
- 预览结果保存 30 分钟，应用时校验基础指纹（设备/测点/报警/画面/资产/维护计划/场景的内容哈希），期间配置变化会返回 409 并要求重新预览。

## 应用、版本与回退

- `POST /api/project-generation/apply` `{ token, reason }`：先创建 `pre-generation` 配置版本快照，再在单个事务中写入全部生成实体，提交后创建 `generation` 版本快照、重载运行时并写审计。存在 `error` 冲突或无变更时拒绝应用。
- `GET /api/project-generation/batches`、`GET /api/project-generation/batches/{id}`：查看生成批次（计数、策略、前后版本号、运行时重载状态、是否已回退）。
- `POST /api/project-generation/batches/{id}/rollback`：按批次记录的新增 ID 删除生成对象、按备份快照恢复被更新的既有对象（覆盖设备、测点、报警规则、画面、资产、维护计划、回归用例），创建 `generation-rollback` 版本快照并重载运行时；重复回退返回 409。
- 所有接口要求全局 `Configure` 权限；预览/列表为只读，应用/回退为配置写操作并写操作日志。批次与备份文件位于 `{ConfigDb 所在目录}/project-generation/batches/`。

## 研发目标与验证

- 1000 点工程（10 设备 × 100 点）的完整预览在测试环境中为秒级完成，应用后生成 1000 测点、10 个设备诊断画面与 10 条通信中断用例；相比人工逐点组态，基础配置从数天缩短到小时级。
- 集成测试：`tests/Scada.Server.Tests/ProjectGenerationTests.cs` 覆盖七类输入同批生成与回退、重复地址/重复测点冲突阻断、越权拒绝、OPC UA XML 解析、skip/overwrite/rename 策略、1000 点预览与应用回退。
