# 行业工程模板（packs）

每个行业模板统一采用以下目录结构，`template.json` 是唯一源文件，`manifest.json` / `payload.json` 由打包工具生成：

```
packs/<template-id>/
  template.json          # 模板元数据、参数定义、分区文件映射、附件
  devices/devices.json   # 设备（默认启用模拟，支持替换设备 IP / PLC 站号）
  tags/tags.json         # 测点（支持测点前缀与 PLC 起始寄存器偏移）
  alarms/alarms.json     # 报警规则
  screens/screens.json   # 画面（draft + published，安装后即可查看）
  reports/...            # 报表模板
  recipes/...            # 配方模板与配方
  simulation/            # 模拟点表与模拟说明
  acceptance/            # 验收说明与检查清单
  README.md
  manifest.json          # 生成：含附件内容、校验和与 payload
  payload.json           # 生成：工程包
```

## 内置行业模板

| 模板 ID | 名称 | 行业 | 主要功能 |
| --- | --- | --- | --- |
| `test-bench` | 测试台非标设备（非标测试设备） | 非标测试设备 | 测试流程、曲线、判定、报告（含 30 分钟演示配置） |
| `vacuum-cleaner-test` | 吸尘器性能测试 | 家电性能测试 | 真空度、流量、功率、效率 |
| `assembly-line` | 自动装配线 | 装配制造 | 工站状态、节拍、OEE 数据基础、追溯 |
| `vision-inspection` | 视觉检测设备 | 机器视觉 | 检测结果、缺陷图片区、缺陷统计 |
| `tightening` | 拧紧设备 | 装配工艺 | 扭矩、角度、曲线、追溯 |
| `leak-test` | 气密性测试 | 质量检测 | 压力、泄漏量、测试报告 |
| `burn-in-test` | 老化测试设备 | 可靠性测试 | 多通道采集、温度、异常 |

`pump-station` 保留为泵站示例资源包（无 `template.json`，走旧的 manifest/payload 打包方式）。

## 项目交付验收材料模板

`packs/delivery-acceptance/` 为项目交付验收中心配套的非安装型参考资料（无 `template.json`，不参与打包）：
- `README.md`：11 类 35 项自动化验收检查范围、七类客户交付材料与验收规则；
- `fat-checklist.json` / `sat-checklist.json`：FAT/SAT 客户验收签认清单（含设备动作独立授权与现场条件确认项）；
- `delivery-reports.md`：七类交付材料内容说明及命令行导出约定。

各行业模板 `acceptance/acceptance.md` 中的模板验收项，可在「项目交付验收」页一键执行只读检查后，通过交付材料导出接口生成 FAT/SAT、测点检查清单、报警测试记录、设备通信报告、系统性能报告与未解决问题清单。

## 模板参数

所有模板均支持替换以下参数（payload 中使用 `{{key}}` 占位符，地址偏移写作 `{{plcBaseAddress+N}}`）：

| 参数键 | 含义 |
| --- | --- |
| `stationName` | 工站名称：设备、画面、报表、配方名称前缀 |
| `productModel` | 产品型号：画面标题与验收信息 |
| `tagPrefix` | 测点前缀：测点名称前缀 |
| `deviceIp` | 设备 IP：设备 `host` |
| `plcAddress` | PLC 站号：Modbus 从站地址 |
| `plcBaseAddress` | PLC 起始寄存器：测点地址基址 |

## 打包与内置目录

```powershell
python tools/industry-pack/build.py packs/<template-id>   # 生成 manifest.json / payload.json / .scadapack
python tools/industry-pack/build.py --all                 # 重建全部模板与 packs/builtin-index.json（嵌入服务端）
python tools/industry-pack/build.py --verify packs/<id>   # 只校验不写文件
```

`packs/builtin-index.json` 会被编译进服务端程序集，因此另一台电脑不需要携带 `packs` 目录，也能在「行业模板」页直接选择模板新建项目；已安装的资源包可在页面导出为 `.scadapack` 再导入另一台电脑。
