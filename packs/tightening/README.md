# 拧紧设备

拧紧工位模板：扭矩、角度、转速与拧紧时间实时监控，扭矩/角度曲线与判定结果，带拧紧追溯报表与工艺配方。

## 模板内容

- 行业：装配工艺
- 版本：1.0.0（来源 `scada-samples/tightening@1.0.0`）
- 主要功能：扭矩、角度、曲线、拧紧追溯、拧紧报表、工艺配方
- 统一目录：`template.json`、`devices/`、`tags/`、`alarms/`、`screens/`、`reports/`、`recipes/`、`simulation/`、`acceptance/`、`README.md`

## 可替换参数

| 参数键 | 含义 | 默认值 |
| --- | --- | --- |
| `stationName` | 工站名称（设备/画面/报表/配方名称前缀） | 1#拧紧工位 |
| `productModel` | 产品型号（画面标题与验收记录） | M8-8.8 |
| `tagPrefix` | 测点前缀 | TN1- |
| `deviceIp` | 设备 IP | 127.0.0.1 |
| `plcAddress` | PLC 站号（Modbus 从站地址） | 1 |
| `plcBaseAddress` | PLC 起始寄存器（测点地址基址） | 0 |

## 离线演示

1. 打开「行业模板」页，选择「拧紧设备」。
2. 按现场情况修改参数（多工站请使用不同的工站名称、测点前缀、PLC 站号与起始寄存器）。
3. 点击「预览」确认无错误后点击「安装」。
4. 打开主画面查看实时值、仪表与趋势；设备为仿真设备，无需真实 PLC。

模拟点表见 `simulation/simulation-points.csv`，验收步骤见 `acceptance/acceptance.md`。

## 构建

```powershell
python tools/industry-pack/build.py packs/tightening
```
