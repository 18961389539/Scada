# 行业模板生命周期治理（7 个内置模板）

> 适用模板：`assembly-line`、`burn-in-test`、`leak-test`、`test-bench`、`tightening`、`vacuum-cleaner-test`、`vision-inspection`。
> 单一事实源为各模板 `template.json` 的 `lifecycle` 节点，`build.py` 固化到 `manifest.json` / `.scadapack` / `builtin-index.json`，由 `validate.py --all --check-built` 守门。

## 1. 八项建议落地对照

| 建议 | 现状 / 落地 | 证据（file:line） |
|---|---|---|
| 模板依赖关系 | 既有：`IndustryPackDependency` + `CheckDependenciesAsync` + `DependencyChanges` 差异与阻断 | `IndustryPack.cs:31,113-124`、`IndustryPackCompatibility.cs:116-122` |
| 模板升级迁移脚本 | 新增 `lifecycle.migrations`（`fromVersion`/`toVersion`/`steps`，支持 `copyField`/`renameField`/`setDefault`/`preserveOverride`/`validate`）+ 连续迁移链规划与执行器 | `IndustryPackLifecycle.cs:8-14,111-152,158-225`、`template.schema.json:60-133` |
| 模板字段变更预览 | 复用 `IndustryPackCompatibility.Compare` 的参数/对象逐字段差异，叠加保护标记 | `IndustryPackLifecycle.cs:269-301`、`IndustryPackEndpoints.cs:151-171` |
| 现场覆盖项保护 | `lifecycle.overrides` 白名单 + `DetectOverrides` / `RestoreOverrides`，迁移与渲染均不覆盖白名单字段 | `IndustryPackLifecycle.cs:227-267`、`packs/*/template.json` |
| 批量升级进度 | `IndustryPackBatchRunner` 逐台上报 `IndustryPackBatchProgress`（总数/完成/成功/失败/百分比/当前目标），作业可查询 | `IndustryPackLifecycle.cs:355-409`、`IndustryPackEndpoints.cs:173-230` |
| 单台失败后继续处理其他设备 | `continueOnFailure=true` 失败隔离；失败目标自动从升级前快照回滚，后续目标继续 | `IndustryPackLifecycle.cs:364-409` |
| 升级后自动验收 | `lifecycle.acceptance.checks` 逐项核对完整性/校验和/依赖/测点/报警/画面引用 | `IndustryPackLifecycle.cs:303-341` |
| 一键回滚 | 升级前快照含旧版本 manifest 与现场覆盖项；`POST /batch-upgrade/{jobId}/rollback` 逐台恢复旧清单 | `IndustryPackLifecycle.cs:411-420`、`IndustryPackEndpoints.cs:232-254` |

## 2. 生命周期声明示例

```json
{
  "lifecycle": {
    "migrations": [],
    "fieldPreview": { "enabled": true, "includeFields": ["name", "label", "default", "required"] },
    "overrides": {
      "protectedParameters": ["stationName", "productModel", "tagPrefix", "deviceIp", "plcAddress", "plcBaseAddress"],
      "protectedFields": ["devices.host", "devices.port", "tags.address", "alarmRules.threshold"]
    },
    "acceptance": {
      "checks": ["integrity", "dependencies", "tag-bindings", "alarm-bindings", "screen-bindings", "checksum"],
      "requireAll": true
    },
    "rollback": { "snapshotBeforeUpgrade": true, "preserveOverrides": true, "maxSnapshots": 5 },
    "batch": { "continueOnFailure": true, "maxConcurrency": 1, "progressEvery": 1 }
  }
}
```

7 个内置模板当前均为 `1.0.0`，`migrations` 为空数组（无历史版本迁移脚本，不伪造迁移记录）；从下一版本起按 `fromVersion -> toVersion` 追加声明式步骤，规划器要求迁移链连续，断链即拒绝升级。

## 3. 服务端接口

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/api/industry-packs/templates/{packId}/lifecycle` | 返回生命周期策略、已安装版本与迁移计划 |
| POST | `/api/industry-packs/templates/{packId}/field-preview` | 字段级变更预览与受保护现场覆盖项 |
| POST | `/api/industry-packs/batch-upgrade` | 批量升级作业（快照 → 预览/安装 → 自动验收，失败隔离并继续） |
| GET | `/api/industry-packs/batch-upgrade/{jobId}` | 查询批量升级进度 |
| POST | `/api/industry-packs/batch-upgrade/{jobId}/rollback` | 对成功目标一键回滚到升级前清单 |

批量升级适用于同一配置库下按工站/设备参数逐台预览与安装的场景；跨物理站点的批量分发与回滚应走 `ProjectSyncService` 的站点基线/发布/确认应用链路。

## 4. 打包与校验命令

```bash
python tools/industry-pack/build.py --all
python tools/industry-pack/validate.py --all --check-built
python -m unittest discover -s tools/industry-pack -p "test_*.py"
dotnet test tests/Scada.Server.Tests -c Release --filter "FullyQualifiedName~IndustryPack"
```
