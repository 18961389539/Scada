# 组态复用与升级证据（2026-12-13）

本文记录“图库版本化 → 设备接口 → 批量复用 → 版本升级 → 行业资源包”这条链路的交付证据。验证命令均可重复执行。

## 证据索引

| 编号 | 能力 | 证据 |
|---|---|---|
| E-LIB-01 | 图库项有不可变发布版本，已有项迁移为 v1 | `tests/Scada.Server.Tests/HmiLibraryTests.LibraryVersionsAreImmutableAndScreenPublicationRecordsPinnedVersion` |
| E-LIB-02 | 发布/版本列表/恢复草稿 API，发布内容相同不重复建版本 | 同上；服务端 `HmiLibraryEndpoints` 的 `versions` / `publish` / `restore` |
| E-LIB-03 | 画面发布固化实际图库版本（`sourceVersions`），旧发布文档不变 | `ScreenPublication.PrepareAsync` 写入 `SourceVersions`；`HmiLibraryTests` 断言锁定版本为 1 |
| E-IF-01 | 设备接口契约校验：方向、必填、读写、别名 | `tests/Scada.Engine.Tests/ObjectTemplateTests.SignalContractRejectsWriteOnReadonlyAndMissingRequiredFeedback` |
| E-IF-02 | 按设备一次匹配整组信号，复用已有测点而不重复创建 | `ObjectTemplateTests.BindDeviceReusesExistingTagsInsteadOfCreatingDuplicates`；`PreviewBindDeviceAsync` |
| E-IF-03 | 批量创建与批量升级（已有能力保持） | `ObjectTemplateTests.BatchCreatesTagsAlarmsAndIndependentDraftPanelsWithResolvedIds`、`UpgradePreservesLocalOverrideAndAppliesIndependentTemplateChanges`、`MaximumObjectBatchCreatesOneHundredIndependentlyBoundPanels` |
| E-UP-01 | 升级预览、冲突选择、`ExpectedState` 并发保护 | `ObjectTemplateTests.DivergentFieldsRequireResolutionAndStalePreviewCannotApply` |
| E-UP-02 | 批量升级保持单实例失败不影响其他实例 | `ObjectTemplateTests.BatchUpgradeWithOneConflictLeavesAllInstancesUnchanged` |
| E-RSP-01 | 共享样式类 | `ScreenDocument.styleClasses` + 节点 `styleClass`；前端 `ScreenPropertiesPanel` 维护，`ScreenCanvas` 解析颜色/字号 |
| E-RSP-02 | 断点隐藏（桌面/平板/手机） | `ScreenNode.hideOn`；`ScreenCanvas` 按视口宽度过滤节点 |
| E-PACK-01 | 资源包 manifest、依赖、校验和 | `tests/Scada.Server.Tests/IndustryPackTests.InstallRejectsMissingPreviewAndChecksumMismatch` |
| E-PACK-02 | 泵站包安装到空白工程 | `IndustryPackTests.PreviewAndInstallAValidatedIndustryPack`；示例包 `packs/pump-station/` |
| E-PACK-03 | 安装记录与重复安装幂等 | `InstalledIndustryPack` 唯一键 `(PackId, Version)`；`IndustryPackService.InstallAsync` |
| E-REG-01 | 构建与回归 | `dotnet build Scada.sln -c Release` 0 警告 0 错误；前端 `npm run build`、`npm run i18n:check` |

## 验证命令

```bash
dotnet build Scada.sln -c Release
dotnet test tests/Scada.Engine.Tests/Scada.Engine.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~ObjectTemplateTests"
dotnet test tests/Scada.Server.Tests/Scada.Server.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~HmiLibraryTests|FullyQualifiedName~IndustryPackTests"
cd web && npm run build && npm run i18n:check
python tools/industry-pack/build.py packs/pump-station -o .local/pump-station-1.0.0.scadapack
```

## 本次验证结果（2026-12-13）

- `dotnet build Scada.sln -c Release`：0 警告、0 错误。
- Core 203/203、Data 35/35、Engine 591/591。
- Server 全量最后连续两轮 795/795 通过（`xunit.runner.json` 固定 `maxParallelThreads: 1`、`parallelizeTestCollections: false`；`ProtocolDeviceApiTests` 同时固定为禁并行集合）；`LocalizationTests` 5/5 通过。
- `npm run build`、`npm run i18n:check` 通过；前端画面模型 Vitest 22/22。
- `npm run api:types:check`：契约一致，响应覆盖 92/473，46 个手写 DTO 已登记漂移检查。
- `python tools/migration-baseline/analyze.py`：Config 3、Runtime 1、History 1，`--warn 80` 退出码 0。

## 边界与未闭环项

> 2026-12-13 用户已确认将 P1-A2 完整 Flex 容器、P2 远程市场/签名分发、现场 PLC 真机验证登记为条件/外部项，本轮按当前范围收口。

- `P1-A2 Flex/断点容器`：当前交付的是“共享样式类 + 断点隐藏”。完整的 Flex 容器重排需要新的画布容器模型和运行端布局引擎，按计划属于条件升级项；在没有真实大屏/平板共用画面需求前不提前实施。
- `P2 远程资源市场/签名分发`：当前只做本地 `.scadapack` 文件安装，未做远程分发平台。
- 行业包的 `checksum` 由 `tools/industry-pack/build.py` 生成；服务端对空 checksum 仅用于本地开发，生产包应填写非空值。
- 安装/升级的现场 PLC 真机验证属于外部依赖，本证据包只覆盖本机 API 与自动化测试。