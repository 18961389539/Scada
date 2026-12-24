# 确定性仿真与现场问题回放

本能力把模拟器、报警/计算引擎和现场录制串成“问题复现工具”：相同输入包和配置在开发机重放，结果可重复、可对比、可收编回归。

## 1. 确定性规则

- 场景由运行级种子控制；设备种子由 `场景种子 + 设备编号 + 设备配置种子` 派生，`0` 是合法固定种子。
- 仿真噪声是“种子、测点、逻辑时刻”的纯函数，读取、快照和诊断查询不会推进随机状态。
- `SimulationRuntime(Func<long>? clock)` 可注入虚拟时钟；批处理场景按 `虚拟时间 + 优先级 + 事件序号` 处理。
- 规范化清单记录产品版本、配置版本/摘要、报警规则摘要、计算公式摘要、工厂日历版本、时区和全部注入事件。
- 同一版本、同一清单、同一种子重复运行，`ContentSha256` 与规范化 JSON 一致；更换种子产生不同样本。

## 2. 支持的场景注入

| 注入 | 语义 |
|---|---|
| `Disconnect` | 指定设备在时间窗内停止出数，记录离线/在线设备事件与显式数据缺口 |
| `Latency` | 延迟样本到达时间 `ArrivalTs`，保留原始采样时间、来源时间与序号 |
| `BadQuality` | 对指定设备或测点覆盖质量码为 `Bad`，恢复后回到原质量 |
| `GatewayRestart` | 重启窗口内样本进入持久缓存，窗口结束按原采样时间续传并记录恢复事件 |
| `HaSwitch` | 主节点失联，备节点接管窗口无数据并写入显式缺口；接管后样本来源标记 `@standby` |
| `ForceValue` / `ReleaseValue` | 在虚拟时间强制/释放测点值，用于可重复触发阈值和延时报警 |

注入时刻和持续时间必须落在虚拟步长边界上，保证不同机器和调度下的事件顺序一致。

> `GatewayRestart` 与 `HaSwitch` 在确定性场景里是隔离内存中的**语义模拟**。真实杀进程、断电和双机接管仍属于实机演练，只承诺恢复不变量，不承诺逐毫秒一致。

## 3. 现场采集录制与脱敏

服务端单例 `ReplayTraceRecorder` 只订阅历史只读通道，并通过 `IReplayEventSink` 旁路记录：

- 规范化输入样本：值、质量码、采样/来源/到达时间、序号、来源、文本与错误（文本仅本地保留）；
- 报警生命周期：`raise / recover / change`（报警落库成功后旁路记录，录制失败不影响报警）；
- 计算测点与计算任务输出：值、质量、错误、仿真标记。

录制器有界：达到容量时淘汰最旧样本并写入 `recorder-buffer-evicted` 缺口；历史订阅拒收写入 `realtime-history-rejected`。回放和对比不会补齐或隐藏缺口。

现场短片段导出（需要配置权限）：

```powershell
POST /api/replay/captures
{
  "fromTs": 1767225600000,
  "toTs": 1767225610000,
  "timeShiftMs": 3600000,
  "sensitiveTerms": ["客户名", "站点名", "设备名"]
}
```

返回脱敏后的 `.scadareplay` 文件。导出阶段统一处理：

- 站点/设备/测点/场景名称替换为稳定顺序代号；
- 主机、来源替换为代号；OPC 用户名、凭据字段、协议扩展参数、描述、报警自定义文案清空；
- 样本自由文本与错误详情清空；
- 时间整体平移但采样间隔和先后关系不变；
- 导出后逐项扫描 `sensitiveTerms`，命中即拒绝生成；
- 原始还原映射不随包返回，避免二次泄露。

## 4. 开发机离线重放与对比

工具位于 `tools/Scada.ReplayTool`（程序集名 `scada-replay`），只引用 Core/Collector/Engine，不启动 Web 服务、数据库、现场驱动或控制接口。

```powershell
# 无需配置文件，直接生成带断线/坏质量/延迟/网关重启/主备切换的演示包
dotnet run --project tools/Scada.ReplayTool -- demo --seed 42 --output demo.scadareplay

# 再次生成并核对摘要，应完全一致
dotnet run --project tools/Scada.ReplayTool -- demo --seed 42 --output demo-2.scadareplay

# 脱敏并隐藏真实日期；映射文件只留现场本机
dotnet run --project tools/Scada.ReplayTool -- sanitize --input demo.scadareplay --output safe.scadareplay `
  --time-shift-ms 3600000 --sensitive "演示仿真设备;温度" --map local-map.json

# 用包内配置重算：一致退出 0，差异退出 1，参数/文件/版本错误退出 2
dotnet run --project tools/Scada.ReplayTool -- replay --package safe.scadareplay --output report.md

# 换候选配置重算并对比现场基线
dotnet run --project tools/Scada.ReplayTool -- replay --package safe.scadareplay --config candidate.json --output diff.json
```

`candidate.json` 是 `ReplayConfiguration` 结构（设备、测点、报警规则及版本字段），可由开发人员从修复后的配置快照中脱敏取得。计算不依赖回放包里的现场配置生成方式：样本始终来自包，报警和计算结果由候选配置在当前引擎中重算。

## 5. 对比口径

- 报警按 `规则编号 + 事件类型（raise/recover/change）` 顺序配对；支持时间容差，默认 0ms。报告漏报、多报、时间偏差和等级变化。
- 计算输出按测点和时间容差配对；先比较质量码，再比较数值。默认绝对容差 `1e-9`、相对容差 `1e-6`，可按测点覆盖。
- 空值与非空值分开比较；坏质量/缺失不转成 0 参与数值比较。
- 报告输出基线/候选包编号、证据数量、输入缺口数、差异列表及可读 Markdown/JSON。
- 报警与计算重算复用生产 `AlarmEvaluator`、`CalculationGraph`、`CalculationEvaluator`，避免两套规则解释。

## 6. 验收证据

- `tests/Scada.Collector.Tests/DeterministicReplayTests.cs`
  - 同种子重复运行的包摘要和序列化字节完全一致；换种子不同；
  - 快照穿插、改变虚拟时刻、种子 0 均保持确定性；
  - 断线、延迟、质量码、网关续传、主备接管具有显式事件/缺口；
  - 延时报警由虚拟定时队列触发与恢复，不读取墙钟；
  - 公式修改产生 `calc-value` 差异；
  - 脱敏后不含指定敏感词，平移后仍与基线一致；
  - 篡改包摘要被拒绝；录制器淘汰产生显式缺口。
- `tests/Scada.Server.Tests/ReplayApiTests.cs`：录制导出接口权限、实时总线旁路录制、脱敏包下载与摘要验证。
- `tests/Scada.Engine.Tests/ReplaySinkTests.cs`：真实 `AlarmEngine` 落库后向回放旁路写入 `raise/recover`，不改变报警状态机与通知。
- `tests/Scada.Engine.Tests` 与 `Scada.Collector.Tests` 定向测试通过后方可发布。
