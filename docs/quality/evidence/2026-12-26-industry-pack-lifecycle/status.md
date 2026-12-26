# 行业模板生命周期完善：落地与验证记录（2026-12-26）

> 结论：**7 个内置行业模板已统一声明并固化生命周期能力，八项建议全部落地并通过静态校验、Python 单测与 .NET 单测；7 个模板当前均为 1.0.0，`migrations` 为空数组（无历史版本可迁移），迁移脚本执行器已通过合成迁移链单测验证。**

## 1. 八项建议落地对照

| 建议 | 落地 | 证据（file:line） |
|---|---|---|
| 模板依赖关系 | 既有能力保留：`IndustryPackDependency` + `CheckDependenciesAsync` + 依赖变更与阻断 | `IndustryPack.cs:31,113-124`、`IndustryPackCompatibility.cs:116-122` |
| 模板升级迁移脚本 | `template.json` 新增 `lifecycle.migrations`；连续迁移链规划与声明式步骤执行（`copyField`/`renameField`/`setDefault`/`preserveOverride`/`validate`） | `template.schema.json:60-133`、`IndustryPackLifecycle.cs:111-152,158-225` |
| 模板字段变更预览 | 复用兼容性差异并叠加保护标记；新增字段预览接口 | `IndustryPackLifecycle.cs:269-301`、`IndustryPackEndpoints.cs:151-171` |
| 现场覆盖项保护 | `lifecycle.overrides` 白名单 + 覆盖检测/回填，迁移与渲染均不覆盖白名单字段 | `IndustryPackLifecycle.cs:227-267`、`packs/*/template.json` |
| 批量升级进度 | `IndustryPackBatchRunner` 逐台上报进度（总数/完成/成功/失败/百分比/当前目标），作业可查询 | `IndustryPackLifecycle.cs:355-409`、`IndustryPackEndpoints.cs:173-230` |
| 单台失败后继续处理其他设备 | `continueOnFailure=true` 失败隔离；失败目标自动从升级前快照回滚后继续 | `IndustryPackLifecycle.cs:364-409` |
| 升级后自动验收 | `lifecycle.acceptance.checks` 逐项核对完整性/校验和/依赖/测点/报警/画面引用 | `IndustryPackLifecycle.cs:303-341` |
| 一键回滚 | 升级前快照包含旧版本 manifest 与现场覆盖项；`POST /batch-upgrade/{jobId}/rollback` 逐台恢复旧清单 | `IndustryPackLifecycle.cs:411-420`、`IndustryPackEndpoints.cs:232-254` |

## 2. 三层证据

### 2.1 代码审查（file:line）

- `packs/*/template.json` + `tools/industry-pack/template.schema.json:60-133` + `tools/industry-pack/build.py:127-128` + `tools/industry-pack/validate.py:1459-1460`：7 个模板的 `lifecycle` 声明（迁移/字段预览/覆盖保护/自动验收/回滚/批量）经 schema 校验后固化到 `manifest.json`、`.scadapack` 与 `builtin-index.json`。
- `src/Scada.Server/Projects/IndustryPackLifecycle.cs`：策略解析、迁移链连续性规划、声明式步骤执行、覆盖检测与回填、字段预览、自动验收、批量编排与一键回滚。
- `src/Scada.Server/Endpoints/IndustryPackEndpoints.cs:125-254`：5 个生命周期端点；`IndustryPack.cs:146-153` 新增 `GetInstalledManifestAsync` 支撑已安装版本查询。

### 2.2 独立 probe 回放（单测）

`tests/Scada.Server.Tests/IndustryPackLifecycleTests.cs`（13 个用例）：
- 7 个内置模板逐一核对 lifecycle 声明完整性；
- 连续迁移链选择与断链拒绝；
- 声明式迁移步骤执行与现场覆盖字段保护；
- 现场覆盖项检测与回填；
- 字段变更预览的保护标记；
- 自动验收通过与坏引用失败；
- 批量升级 3 台中 1 台失败：2 成功 / 1 失败、进度 100%、失败台自动回滚、后续台继续、一键回滚成功目标。

### 2.3 回归

| 命令 | 结果 |
|---|---|
| `python tools/industry-pack/build.py --all` | 通过（7 个模板与 `builtin-index.json` 重建） |
| `python tools/industry-pack/validate.py --all --check-built` | 通过（7 个模板 0 失败 / 0 错误 / 0 警告，内置目录一致） |
| `python -m unittest discover -s tools/industry-pack -p "test_*.py"` | 7/7 通过 |
| `dotnet test tests/Scada.Server.Tests -c Release --filter "FullyQualifiedName~IndustryPack"` | **30/30 通过**（基线 17 + 新增 13） |
| `python tools/ci/check-workflows.py` | 通过（4 个工作流文件） |

## 3. 边界与后续条件

1. **真实迁移步骤**：7 个模板当前均为 `1.0.0`，`migrations: []`；发布 1.1.0 等新版本时按 `fromVersion -> toVersion` 追加声明式步骤，规划器会自动校验链条连续性。
2. **批量升级作用域**：进程内作业表适用于同配置库下按工站/设备参数逐台预览与安装；跨物理站点分发与回滚应走 `ProjectSyncService` 的站点基线链路。
3. **一键回滚前提**：仅对保存了升级前 manifest 快照的成功目标可回滚；全新安装无旧版本时不可回滚。
