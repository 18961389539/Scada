# 评审项 13：HMI 组件 SDK 验收（2026-12-26）

> 目标：在不修改平台核心源码的前提下，客户或集成商能够完成一个自定义仪表盘组件的开发、签名、预检、安装、画面配置、发布、升级与回滚。

## 1. 验收结论

**通过（工程实现与定向自动化验证）**。仓库新增 HMI 组件 SDK v1、组件包签名与版本库、画面设计器集成、扩展组件管理界面、示例自定义仪表盘（1.0.0 / 1.1.0），并以真实 REST 流程验证“安装 → 配置并发布 → 升级 → 回滚”，已发布画面按发布时固定版本渲染。

## 2. 建议能力对照

| 能力 | 实现 | 主要位置 |
| --- | --- | --- |
| 组件元数据 | `schemaVersion/packageKind/id/version/sdkVersion/host 范围/name/description/category/kind/size` | `src/Scada.Core/Models/HmiComponentModels.cs`、`web/src/screens/hmiComponents.ts` |
| 参数定义和校验 | string/number/boolean/color/enum；required/default/min/max/length/pattern/options；客户端与服务端双重校验 | `HmiComponentManifestValidator`、`HmiComponentCatalog.ValidateNodeParams`、`ScreenPropertiesPanel.vue`、`validateHmiComponentNode` |
| 测点绑定 | 声明 `bindings`、`dataTypes`；设计器 TagSelect；节点保存 `componentBindings`；纳入测点收集/区域规则/替换/用量统计 | `ScreenModels.cs`、`ScreenTagCollector.cs`、`ScreenAreaRules.cs`、`TagUsageService.cs`、`ScreenRuntime.vue` |
| 权限声明 | 仅允许 `view`、`realtime.read`；有绑定必须声明 `realtime.read`；写接口全局 `Configure` | `HmiComponentSdk.AllowedPermissions`、`HmiComponentEndpoints.cs` |
| 实时订阅 | 组件绑定进入运行端 `boundIds` 批量订阅；渲染器消费实时值、单位、质量，坏质量显示 `--`；生命周期发出 `subscription-start/release` | `ScreenRuntime.vue`、`HmiComponentRenderer.ts` |
| 控件生命周期 | 清单声明 `mount/update/unmount/pauseWhenHidden`；运行时事件 `mounted/updated/unmounted/locale-changed/theme-changed` | `HmiComponentLifecycleDefinition`、`HmiComponentRenderer.ts`、`hmiComponents.ts` |
| 国际化 | 清单按语言声明文案；渲染标题、标签、视图文本和设计器面板支持中英文切换/回退 | `manifest.i18n`、`hmiComponentText`、`interpolateHmiText`、`zh-CN.json` / `en-US.json` 的 `hmiComponent` 命名空间 |
| 主题配置 | 清单声明多套颜色 token；支持跟随宿主 `light/dark`、固定主题与自定义主题；宿主主题切换即时发出事件重绘 | `resolveHmiTheme`、`resolveHmiColor`、`HmiComponentRenderer.ts` |
| 版本兼容 | SDK v1 精确校验；`minimumHostVersion`/`maximumHostVersion`；版本号数字段与预发布比较；发布时固定活动版本；保留已安装版本 | `HmiComponentManifestValidator`、`HmiComponentVersions`、`HmiComponentCatalog.PinVersions` |
| 组件包签名 | RSA-SHA256 PKCS#1 v1.5；对原始 `manifest.json` 字节签名；Base64 `manifest.sig`；RSA ≥2048；可信公钥配置；签名打包工具 | `HmiComponentSignature`、`HmiComponentCatalog`、`tools/hmi-components/sign-component-package.mjs` |

## 3. 验收场景：新增自定义仪表盘组件

示例不修改任何核心源码：

- 1.0.0：`samples/hmi-components/custom-dashboard/manifest.json`
- 1.1.0（新增副标题参数）：`samples/hmi-components/custom-dashboard-v1.1.0/manifest.json`

流程与验证点：

1. **签名打包**：运行签名工具生成 `manifest.sig` 和 ZIP。工具自检验证 ZIP 头、仅包含允许条目、RSA 签名可被导出公钥验证。
2. **预检/安装**：在“HMI 图库 → 扩展组件”上传 ZIP，先预检，再安装。API 测试验证预检结果为 `signatureVerified=true`，安装后 `activeVersion=1.0.0`。
3. **权限与签名边界**：同一 API 测试验证普通查看账号可读取组件目录，但预检/生命周期/回滚返回 403；未签名包、错误密钥签名包、篡改清单、SDK v2、ZIP 路径穿越均被拒绝。
4. **画面配置**：创建 `component` 图点，设置 `componentKey=example.custom-dashboard`、参数（标题、精度、阈值、颜色、质量说明、密度）与主/参考测点绑定；设计器参数面板按 manifest 动态生成控件。服务端发布校验拒绝缺失必填绑定、越界参数和未知参数。
5. **发布固定版本**：草稿中 `componentVersion` 可为空；发布校验调用 `PinVersions`，已发布文档固定到 `1.0.0`，草稿保持未固定。
6. **升级**：上传 1.1.0 包并升级，活动版本变为 `1.1.0`、上一版本为 `1.0.0`；已发布画面仍固定并解析 `1.0.0`。
7. **回滚**：管理界面/API 回滚后活动版本回到 `1.0.0`，上一版本变为 `1.1.0`；`1.1.0` 仍可通过版本接口读取，固定 `1.1.0` 的既有画面不会因回滚失效。
8. **配置变更审计**：安装、升级、回滚均写 `OperationLog`，`TargetType=HmiComponent`、`TargetId=example.custom-dashboard`，API 测试核对三条成功审计记录。

核心验收测试位于：

- `tests/Scada.Server.Tests/HmiComponentApiTests.cs`
- `tests/Scada.Server.Tests/HmiComponentCatalogTests.cs`
- `tests/Scada.Core.Tests/HmiComponentManifestTests.cs`
- `web/src/screens/hmiComponents.test.ts`
- `web/src/components/HmiComponentRenderer.test.ts`
- `tools/hmi-components/test-sign-component-package.mjs`

## 4. 实际执行结果

执行环境：Windows、.NET 10.0、系统 Node v25.2.0；前端测试为规避 Node 25 全局 Web Storage 与 jsdom 的冲突，使用工作区 Node v24.24.0 执行同一套 vitest/Node 脚本。

| 检查 | 命令 | 实际结果 |
| --- | --- | --- |
| 签名打包工具自检 | `node tools\hmi-components\test-sign-component-package.mjs` | **通过**：`hmi component signer ok` |
| Core 清单/签名/视图 + 配置校验 | `dotnet test tests\Scada.Core.Tests\Scada.Core.Tests.csproj -c Release --filter "FullyQualifiedName~HmiComponentManifestTests|FullyQualifiedName~ScadaSettingsValidationTests"` | **37/37 通过**（含 HMI 契约 9 例与设置校验 28 例） |
| Server 组件版本库/API 验收 | `dotnet test tests\Scada.Server.Tests\Scada.Server.Tests.csproj -c Release --filter "FullyQualifiedName~HmiComponentCatalogTests|FullyQualifiedName~HmiComponentApiTests"` | **7/7 通过** |
| 前端 SDK/渲染器/图元注册 | `npx vitest run src/screens/hmiComponents.test.ts src/components/HmiComponentRenderer.test.ts src/screens/nodeSpecs.test.ts` | **17/17 通过** |
| 前端全量单测与覆盖率 | `node node_modules/vitest/vitest.mjs run --coverage`（Node 24） | **103 个文件、514/514 通过**；覆盖率 78.2% statements / 73.21% branches / 71.97% functions / 78.2% lines |
| 前端脚本测试 | `node --test scripts/access-check.test.mjs scripts/draft-backup.test.mjs scripts/api-contract-generator.test.mjs && node scripts/check-mock-contract.mjs` | **18/18 通过**，713 处 e2e mock 路由全部存在 |
| 前端 i18n 门禁 | `cd web && node scripts/i18n-check.mjs` | **通过**：8802 个键、574 个文件 |
| OpenAPI 契约漂移与响应覆盖 | `cd web && node scripts/check-api-contract.mjs` | **通过**：59 个拆分契约一致；响应覆盖 517/927；334 个同名手写 DTO 已登记；兼容策略/变更日志一致 |
| 前端类型检查 + 生产构建 + 包体门禁 | `cd web && npm run build` | **通过**：`vue-tsc -b`、vite build（1m 8s）、`check:bundle` 全部成功 |

## 5. 构建说明

- 扩展组件管理面板使用 `defineAsyncComponent` 懒加载，并加入 `deferredFeatureChunks` 从 PWA 预缓存排除、访问时按需缓存；不增加图库首屏闭包。
- HMI 组件 SDK 运行时与渲染器进入共享运行块，PWA 预缓存总量由 `6353162` 增至 `6384742` 字节（约 +30.8 KB）。`web/bundle-budget.json` 已按本次实际构建更新基线并注明原因；`check:bundle` 通过（396 条目，业务大块 370743 B 低于预算）。
- 完整 `npm run build` 已在本轮最终代码上通过，包体门禁实测值 `6384742 / 6384742` 字节。

## 6. 设计边界与未执行项

- **不是任意代码沙箱**：组件包只包含声明式 manifest 与签名，不执行 JavaScript、不注入 HTML/CSS；扩展能力通过新增受控图元/白名单字段扩展，而不是放开脚本执行。
- **模板限制**：SDK 组件暂不能嵌入设备模板或保存为模板；模板内已有 `templateDocument` 校验明确拒绝。
- **主题/订阅的当前实现范围**：主题与国际化由渲染器实时响应；实时订阅复用画面级批订阅与帧合并刷新，`subscription.throttleMs` 作为契约声明已校验，当前不单独为每个组件建立节流定时器。
- **共享脏工作树说明**：
  - 全量 `Scada.Core.Tests` 另有两个并行改动导致的无关失败：`CalcScriptReleaseTests.PublicationCarriesEveryHistoryPayloadField` 与 `AuditSensitivityTests.EverySecretNamedPropertyIsMarkedSensitive`；本项 HMI 测试全部通过。
  - 组合回归中 `EndpointWriteClassificationTests` 仅因并行新增的 `POST /api/alarms/{id}/suppress|unsuppress|escalate` 未在旧现场写清单中失败，与本项端点无关；本项新增端点的写入分类测试通过。
  - `LocalizationTests.EveryUserFacingBackendMessageHasAnEnglishTranslation` 仍受共享工作树内大量并行新增中文提示未翻译及 3 条旧基线过期项阻断。本项新增的 148 条 HMI 组件后端中文提示均已补充英文对照到 `src/Scada.Server/Localization/messages.en-US.json`。
- **浏览器端到端**：未运行 Playwright 全流程 UI 自动化；REST API 已覆盖完整安装/配置/发布/升级/回滚闭环，前端由 vitest 覆盖运行时、渲染器与设计器图元注册，且生产构建通过。
