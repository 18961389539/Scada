# 驱动插件生命周期验收（2026-12-26）

## 实现摘要

| 能力 | 实现 |
| --- | --- |
| 安装前兼容性预检 | `DriverPluginCatalog.PrecheckPackage` + `DriverPluginPackageInspector`：在独立 collectible 上下文中检查包大小/文件数、全部 DLL 的 SHA-256 允许列表与 RSA-SHA256 `.sig`、入口唯一/无参构造器、SDK/协议/最低运行时/能力矩阵、平台、内置协议覆盖规则、依赖完整性与宿主依赖版本；预检结束后卸载上下文，不修改活动目录 |
| 插件依赖冲突检查 | 解析主程序集引用与包内依赖文件和 SHA-256；缺失依赖 `driver.dependency_missing`、宿主依赖版本过高 `driver.dependency_version_conflict`、已加载插件间同名依赖版本不同 `driver.dependency_conflict`；协议占用与重复插件 ID 继续拒绝 |
| 插件运行资源配额 | `DriverPluginRuntimeGuard` 为每插件共享：并发上限取 `MaxConcurrency` 与 `DriverPluginMaxConcurrentOperations` 较小值；每秒令牌桶 `DriverPluginMaxOperationsPerSecond`（0 不限制）；超限返回 `driver.quota_exceeded`，控制写入按 `NotSent` 处理 |
| 插件热加载与安全卸载 | `packages/<pluginId>/<version>` 版本库 + `plugin-lifecycle.json` 原子状态；安装/升级/回滚后热加载，`Changed` 事件通知 `CollectorEngine.RequestReload`；`UnloadPlugin` 立即停止为新设备创建实例，旧实例通过适配器租约继续运行，最后一个实例释放后卸载 collectible 上下文；`PendingUnloadContexts` 可观测 |
| 插件异常自动隔离 | 连续非取消/非超时异常达到 `DriverPluginFailureThreshold` 后进入 `DriverPluginQuarantineMs` 冷却隔离，期间快速失败 `driver.plugin_quarantined`；冷却后单飞探测，成功解除，失败重新隔离 |
| 插件版本回滚 | `UpgradePackage` 保留 `PreviousVersion`；`RollbackPlugin` 互换活动/上一版本并热加载；加载失败自动恢复原状态；`ActivatePlugin` 可指定版本恢复或切换 |
| 插件诊断与能力矩阵 | `DriverRegistration` 追加 `Dependencies` 与 `Runtime`；`DriverPluginCatalogSnapshot` 追加 `Lifecycle` 与 `PendingUnloadContexts`；快照包含能力矩阵、依赖、配额/隔离/调用计数、安装版本与加载失败原因 |
| 插件包签名验证 | 预检和加载均要求包内每个第三方 DLL 旁有 `<Dll>.sig`（RSA-SHA256 PKCS#1 v1.5 对原始 DLL 字节，Base64），并命中 SHA-256 允许列表；依赖 DLL 同样验签；签名失败 `driver.signature_invalid` |
| 生命周期配置 | 新增 `DriverPluginMaxConcurrentOperations`（32）、`DriverPluginMaxOperationsPerSecond`（200）、`DriverPluginFailureThreshold`（3）、`DriverPluginQuarantineMs`（60000）、`DriverPluginMaxPackageFiles`（512）、`DriverPluginMaxPackageBytes`（256 MiB），并纳入启动配置范围校验 |

## 验收对照

| 建议能力 | 验证用例 |
| --- | --- |
| 安装前兼容性预检查 | `DriverSdkLifecycleTests.PrecheckReportsCompatibilityHashSignatureAndMissingDependency` |
| 插件依赖冲突检查 | `DriverSdkLifecycleTests.DependencyVersionConflictIsRejectedBeforeInstallingSecondPlugin` |
| 插件运行资源配额 | `DriverSdkLifecycleTests.RuntimeGuardEnforcesQuotaAndQuarantinesRepeatedPluginExceptions` |
| 插件热加载和安全卸载 | `DriverSdkLifecycleTests.InstallUpgradeRollbackHotUnloadAndDiagnosticsKeepVersionAndCapabilityMatrix` |
| 插件异常自动隔离 | 同上 `RuntimeGuardEnforcesQuotaAndQuarantinesRepeatedPluginExceptions` |
| 插件版本回滚 | 同上 `InstallUpgradeRollbackHotUnloadAndDiagnosticsKeepVersionAndCapabilityMatrix` |
| 插件诊断信息和能力矩阵 | 同上生命周期快照断言与既有 `DriverSdkPluginTests`/`DriverPluginCatalogTests` |
| 插件包签名验证 | `DriverSdkLifecycleTests.PrecheckReportsCompatibilityHashSignatureAndMissingDependency` 与 `DriverSdkPluginTests.CatalogLoadsSdkPluginAndVerifiesSha256AndRsaSignature` |

## 测试与边界

- `DriverSdkLifecycleTests`：**4/4 通过**（含多版本/依赖测试插件现场编译）。
- 既有 SDK/插件回归 `DriverSdkConformanceTests`、`DriverSdkPluginTests`、`DriverPluginCatalogTests` 与新用例合并定向执行：**24/24 通过**（其中既有 20 例、新增 4 例；多版本与依赖测试插件现场编译）。
- `ScadaSettingsValidationTests`：**27/27 通过**（新增插件配额/隔离/包大小配置范围校验）。
- 插件隔离为进程内 collectible `AssemblyLoadContext` + 调用配额/异常隔离/租约安全卸载，不是操作系统进程级沙箱；不提供不可信插件的硬 CPU/内存上限，生产环境仍应只安装签名并列入允许列表的受信插件，按需通过外部进程/权限隔离进一步加固。
- 扁平目录 `<DriverPluginRoot>/*.dll` 的旧加载方式继续兼容；版本化 `packages/` 目录、`plugin-lifecycle.json` 与新增快照字段均为向后兼容增量。
- 未修改现有 `/api/protocols/capabilities` 契约：它继续从有效驱动声明输出能力矩阵；新增生命周期/运行诊断通过 `DriverPluginCatalog.Snapshot`（供 `DeviceDriverFactory.Snapshot()` 与服务器协议端点调用链使用）提供。
