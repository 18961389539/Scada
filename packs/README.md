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

## 静态校验与兼容性检查

打包前必须通过静态验证器；`build.py` 的 `build` / `build_all` 会自动调用同一套规则，错误模板会被拒绝打包且不会改动既有 `manifest.json` 等产物。

```powershell
python tools/industry-pack/validate.py packs/<template-id>   # 校验单个模板（逐项报告 + 完整错误列表）
python tools/industry-pack/validate.py packs/vacuum-cleaner-test
python tools/industry-pack/validate.py --all                 # 校验全部内置模板
python tools/industry-pack/validate.py --all --check-built   # 同时核对 manifest/payload/.scadapack 与 builtin-index（CI 使用）
python tools/industry-pack/validate.py --all --json          # 机器可读结果，失败退出码为 1
python -m unittest discover -s tools/industry-pack -p "test_*.py" -v
```

检查项共 11 类（校验器始终完整执行并汇总全部错误，而不是遇到首个错误就停止）：

1. `schema`：模板元数据、分区与清单结构的 JSON Schema；
2. `tag-ids`：设备内测点 ID 在模板内不得重复引用同一设备同一测点；
3. `alarm-bindings`：报警规则的测点绑定必须存在；
4. `screen-bindings`：画面草稿/发布版本中的测点、画面、文件夹、区域引用必须存在；
5. `report-references`：报表列引用的测点必须存在；
6. `recipe-fields`：配方参数与配方取值键必须已定义且在范围内；
7. `simulation-coverage`：`simulation-points` 模拟点表覆盖所有必需测点（地址、范围等一致）；
8. `placeholders`：`{{key}}` 参数占位符必须有定义且不得存在未闭合/非法占位符；
9. `version`：包版本为严格 `x.y.z`，`source` 版本与包版本一致，`minProductVersion` 为 `YYYY.MM`；
10. `attachments`：附件文件与内联内容的 SHA-256 一致，构建产物与模板源同步；
11. `uninstall-restore`：对象引用闭包可完整卸载/恢复（不得引用外部环境对象、写死内部编号或形成循环依赖）。

服务端同样执行完整静态校验与兼容性差异检查：

- `POST /api/industry-packs/validate`、`POST /api/industry-packs/templates/{packId}/validate` 返回 `{valid, errors, warnings, checks}`；
- `POST /api/industry-packs/compatibility`、`GET /api/industry-packs/templates/{packId}/upgrade-diff` 返回安装类型（`new/upgrade/reinstall/downgrade`）、阻断项、参数变化、对象新增/删除/修改与依赖变化；
- 预览/安装前服务端会先执行完整校验，失败返回 HTTP 400 与完整 `errors` 数组；存在阻断项时禁止安装；
- 「行业模板」页在打开模板或导入 `.scadapack` 后立即展示完整错误列表、逐项检查结果和升级兼容性差异（参数、对象、依赖与阻断项）。

## 模板生命周期

7 个内置模板的 `template.json` 均带 `lifecycle` 节点，声明升级迁移脚本、字段变更预览、现场覆盖项保护、升级后自动验收、批量升级进度/单台失败继续与一键回滚；`build.py` 将其固化到 `manifest.json` / `.scadapack` / `builtin-index.json`，详规见 [行业模板生命周期治理](../docs/quality/industry-pack-lifecycle.md)。
