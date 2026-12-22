# 气密性测试

气密性测试台模板：测试压力、泄漏量、测试/保压时间与温度采集，压力曲线、泄漏报警与气密测试报告。

## 模板内容

- 行业：质量检测
- 版本：1.0.0（来源 `scada-samples/leak-test@1.0.0`）
- 主要功能：压力、泄漏量、压力曲线、泄漏报警、测试报告、气密配方
- 统一目录：`template.json`、`devices/`、`tags/`、`alarms/`、`screens/`、`reports/`、`recipes/`、`simulation/`、`acceptance/`、`README.md`

## 可替换参数

| 参数键 | 含义 | 默认值 |
| --- | --- | --- |
| `stationName` | 工站名称（设备/画面/报表/配方名称前缀） | 1#气密测试台 |
| `productModel` | 产品型号（画面标题与验收记录） | LEAK-200 |
| `tagPrefix` | 测点前缀 | LK1- |
| `deviceIp` | 设备 IP | 127.0.0.1 |
| `plcAddress` | PLC 站号（Modbus 从站地址） | 1 |
| `plcBaseAddress` | PLC 起始寄存器（测点地址基址） | 0 |

## 离线演示

1. 打开「行业模板」页，选择「气密性测试」。
2. 按现场情况修改参数（多工站请使用不同的工站名称、测点前缀、PLC 站号与起始寄存器）。
3. 点击「预览」确认无错误后点击「安装」。
4. 打开主画面查看实时值、仪表与趋势；设备为仿真设备，无需真实 PLC。

模拟点表见 `simulation/simulation-points.csv`，验收步骤见 `acceptance/acceptance.md`。

## 构建

```powershell
python tools/industry-pack/build.py packs/leak-test
```
