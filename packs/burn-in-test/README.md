# 老化测试设备

多通道老化测试柜模板：4 路温度/电流采集、电源电压、老化时间与异常通道统计，带高温/异常报警与老化报表。

## 模板内容

- 行业：可靠性测试
- 版本：1.0.0（来源 `scada-samples/burn-in-test@1.0.0`）
- 主要功能：多通道温度采集、多通道电流采集、异常通道报警、老化趋势、老化报表、老化配方
- 统一目录：`template.json`、`devices/`、`tags/`、`alarms/`、`screens/`、`reports/`、`recipes/`、`simulation/`、`acceptance/`、`README.md`

## 可替换参数

| 参数键 | 含义 | 默认值 |
| --- | --- | --- |
| `stationName` | 工站名称（设备/画面/报表/配方名称前缀） | 1#老化测试柜 |
| `productModel` | 产品型号（画面标题与验收记录） | BI-16CH |
| `tagPrefix` | 测点前缀 | BI1- |
| `deviceIp` | 设备 IP | 127.0.0.1 |
| `plcAddress` | PLC 站号（Modbus 从站地址） | 1 |
| `plcBaseAddress` | PLC 起始寄存器（测点地址基址） | 0 |

## 离线演示

1. 打开「行业模板」页，选择「老化测试设备」。
2. 按现场情况修改参数（多工站请使用不同的工站名称、测点前缀、PLC 站号与起始寄存器）。
3. 点击「预览」确认无错误后点击「安装」。
4. 打开主画面查看实时值、仪表与趋势；设备为仿真设备，无需真实 PLC。

模拟点表见 `simulation/simulation-points.csv`，验收步骤见 `acceptance/acceptance.md`。

## 构建

```powershell
python tools/industry-pack/build.py packs/burn-in-test
```
