# HMI 组件 SDK v1

本文档面向客户和系统集成商，说明如何在不修改平台核心源码的情况下开发、签名、安装、配置、升级和回滚 HMI 扩展组件。

## 1. 设计边界

HMI 组件 SDK v1 采用**声明式组件包**，不是任意代码插件：

- 组件包只能包含 `manifest.json`、`manifest.sig` 和可选的 `README.md` / `LICENSE`。
- 宿主不会执行包内 JavaScript，也不会把包内内容作为 HTML 注入页面。
- 视图只允许使用 `stack`、`row`、`text`、`value`、`bar`、`badge`、`divider` 七种受控图元。
- 文本插值仅允许 `{{params.*}}`、`{{binding.*}}`、`{{i18n.*}}`、`{{theme.*}}` 白名单引用。
- 颜色只接受 `#RRGGBB` / `#RRGGBBAA` 或受控主题 token。

因此组件可以覆盖仪表盘、KPI 卡片和轻量监控面板等扩展场景，但不能绕过宿主权限模型访问网络、文件系统、浏览器存储或控制写接口。

## 2. 组件包格式与签名

### 2.1 包结构

```text
custom-dashboard/
├── manifest.json       # 必需，组件清单
├── manifest.sig        # 必需（启用签名策略时），Base64 文本
├── README.md           # 可选
└── LICENSE             # 可选
```

服务端限制：

- 上传 ZIP 上限约 640 KB，`manifest.json` 不超过 512 KB，`manifest.sig` 不超过 16 KB。
- ZIP 最多 8 个条目；拒绝路径穿越、重复条目、非法名称（含 `:`）和不在允许列表内的文件。
- 安装目录只写固定文件，不按 ZIP 内路径解压。

### 2.2 签名算法

- 算法：RSA-SHA256，PKCS#1 v1.5。
- 签名对象：`manifest.json` 的**原始字节**，不是重新序列化后的 JSON。
- 签名文件：`manifest.sig`，内容为签名字节的 Base64 文本（可带末尾换行）。
- 密钥要求：RSA ≥ 2048 位；推荐 3072 位。
- 信任配置：

```json
{
  "Scada": {
    "HmiComponentRoot": "/var/lib/scada/hmi-components",
    "HmiComponentRequireSignature": true,
    "HmiComponentTrustedPublicKeys": [
      "-----BEGIN PUBLIC KEY-----\n...\n-----END PUBLIC KEY-----"
    ]
  }
}
```

`HmiComponentRequireSignature` 默认 `true`。开发环境可显式设为 `false`，此时未签名包可安装，但界面和 API 会保留 `signatureVerified=false` 状态，生产环境不建议关闭。

### 2.3 打包工具

仓库提供无第三方依赖的签名打包脚本：

```powershell
# 生成开发/发布密钥（RSA 3072）
node tools/hmi-components/sign-component-package.mjs --generate-key `
  --private-key .tmp/hmi-private.pem --public-key .tmp/hmi-public.pem

# 签名并打包
node tools/hmi-components/sign-component-package.mjs `
  --dir samples/hmi-components/custom-dashboard `
  --private-key .tmp/hmi-private.pem `
  --output .tmp/custom-dashboard-1.0.0.zip
```

脚本会写入 `manifest.sig`，自校验签名，只打包允许文件，并输出 ZIP 路径与清单 SHA-256。
工具自检：

```powershell
node tools/hmi-components/test-sign-component-package.mjs
```

## 3. `manifest.json` 契约

### 3.1 顶层字段

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `schemaVersion` | 是 | 当前固定为 `1` |
| `packageKind` | 是 | 固定为 `hmi-component` |
| `id` | 是 | 小写字母开头，2～64 位：小写字母、数字、`.`、`_`、`-` |
| `version` | 是 | 2～4 段数字版本，可带预发布后缀，如 `1.2.0`、`1.2.0-rc.1` |
| `sdkVersion` | 是 | 必须等于宿主当前 SDK 版本（`1`） |
| `minimumHostVersion` | 是 | 组件要求的最低宿主产品版本，例如 `2026.1` |
| `maximumHostVersion` | 否 | 可选最高宿主版本；当前宿主高于该值时拒绝 |
| `name` | 是 | 1～100 字符默认名称 |
| `description` | 否 | 最多 500 字符 |
| `category` | 是 | 1～40 字符分类 |
| `kind` | 是 | 1～40 位字母、数字、`_`、`-`，如 `dashboard` |
| `size` | 是 | `defaultWidth/defaultHeight`（32～4096），`minWidth/minHeight`（16～默认尺寸） |
| `params` | 否 | 参数定义，最多 32 个 |
| `bindings` | 否 | 测点绑定定义，最多 12 个 |
| `permissions` | 是 | 只能声明 `view`、`realtime.read`；至少包含 `view`；声明绑定必须包含 `realtime.read` |
| `subscription` | 是 | `{ "mode": "realtime", "throttleMs": 0..60000 }` |
| `lifecycle` | 是 | `mount: subscribe|none`、`update: reactive`、`unmount: release|none`、`pauseWhenHidden` |
| `view` | 是 | 声明式视图根节点 |
| `i18n` | 否 | 最多 16 个语言、每语言最多 256 个键 |
| `themes` | 否 | 最多 8 套主题；token 只能为合法颜色 |

### 3.2 参数定义

```json
{
  "key": "warningThreshold",
  "type": "number",
  "label": "预警阈值",
  "description": "可选的参数说明",
  "required": false,
  "default": 80,
  "min": 0,
  "max": 100
}
```

支持类型：

| `type` | 取值与约束 |
| --- | --- |
| `string` | `default` 为字符串；可选 `minLength`、`maxLength`、`pattern`（正则 ≤200 字符） |
| `number` | 有限数字；可选 `min`、`max`，`min <= max` |
| `boolean` | 仅 `true` / `false` |
| `color` | `#RRGGBB` 或 `#RRGGBBAA` |
| `enum` | 必须提供 1～64 个唯一非空 `options`，`default` 必须在其中 |

未在清单声明的参数、类型错误、越界值、缺失必填项都会在预检和画面发布校验时被拒绝。

### 3.3 测点绑定

```json
{
  "key": "primary",
  "type": "tag",
  "label": "主测点",
  "required": true,
  "dataTypes": ["Float", "Double", "Int32", "Int16"]
}
```

`type` 只支持 `tag`。`dataTypes` 使用平台 `TagDataType` 枚举名；绑定时只检查列表声明的类型。画面节点以 `componentBindings: [{ key, tagId }]` 保存绑定。

### 3.4 声明式视图

渲染图元：

| `type` | 用途 | 关键字段 |
| --- | --- | --- |
| `stack` / `row` | 纵向/横向容器 | `gap`、`padding`、`align`、`justify`、`background`、`border`、`radius`、`children` |
| `text` | 静态或插值文本 | `text`、`variant`、`tone`、`color`、`align` |
| `value` | 绑定数值 | `binding`（必填）、`precisionParam`、`decimals`、`showUnit`、`showQuality`、`variant` |
| `bar` | 0～100 进度条 | `binding`（必填）、`min`、`max`、`tone`、`color` |
| `badge` | 轻量徽标 | `text`、`tone`、`border` |
| `divider` | 分割线 | `color`、`background` |

限制：

- 嵌套深度最多 6 层；节点总数最多 128；单个容器最多 32 个子节点。
- 只有 `stack` / `row` 可以有 `children`。
- 单段文本最多 300 字符；`gap/padding/radius` 0～64；`decimals` 0～6。
- `tone` 仅允许 `accent/success/warning/danger/muted/neutral/text`。
- `variant` 仅允许 `caption/body/title/metric/small`。
- 文本插值：`{{params.key}}`、`{{binding.key.value|unit|quality|text|ts}}`、`{{i18n.key}}`、`{{theme.token}}`。
- 插值目标必须在清单中声明，未声明 token 会在清单校验阶段被拒绝。

### 3.5 国际化与主题

`i18n` 使用语言代码 → 键值映射；渲染器先匹配完整语言代码，再匹配主语言，最后回退到 `zh-CN` / `en-US`。

```json
{
  "i18n": {
    "zh-CN": { "name": "自定义仪表盘", "metric": "主指标" },
    "en-US": { "name": "Custom dashboard", "metric": "Primary metric" }
  },
  "themes": {
    "dark": { "surface": "#0f172a", "accent": "#63e6be" },
    "light": { "surface": "#ffffff", "accent": "#2563eb" }
  }
}
```

宿主内置主题 token：`surface`、`surfaceAlt`、`border`、`text`、`muted`、`accent`、`success`、`warning`、`danger`。
节点未指定 `componentTheme` 时跟随宿主明暗主题；指定 `light`/`dark` 或自定义主题名时使用对应基础主题并叠加清单 `themes` 覆盖值。

## 4. 画面节点与实时生命周期

画面中的组件节点示例：

```json
{
  "id": "dash-1",
  "type": "component",
  "x": 20,
  "y": 20,
  "width": 420,
  "height": 280,
  "text": "{{i18n.name}}",
  "componentKey": "example.custom-dashboard",
  "componentVersion": null,
  "componentBindings": [
    { "key": "primary", "tagId": 101 },
    { "key": "reference", "tagId": 102 }
  ],
  "componentParams": {
    "title": "锅炉 A",
    "decimals": 1
  },
  "componentTheme": "dark"
}
```

- `componentVersion` 为 `null` 表示草稿跟随活动版本；**发布画面时会固定为当时活动版本**并写入已发布文档。
- 已发布画面固定版本后，组件升级或全局回滚不会改变其渲染版本；固定版本文件会保留在版本库中。
- `componentBindings` 会进入画面测点收集、区域权限检查、标签替换和运行端实时订阅。
- 前端渲染器在挂载时发出 `mounted` 与 `subscription-start`，参数/绑定/语言/主题变化时发出 `updated`/`locale-changed`/`theme-changed`，卸载时发出 `unmounted` 与 `subscription-release`。
- 实时值显示质量；`Good` 且有限数值才显示，否则显示 `--`。`showQuality: true` 时在数值末尾显示质量码。

组件节点不能保存为设备模板；模板内暂不支持 SDK 组件。

## 5. 版本库、安装、升级与回滚

安装根目录结构：

```text
<HmiComponentRoot>/
├── packages/<componentId>/<version>/
│   ├── manifest.json
│   └── manifest.sig
└── component-lifecycle.json
```

生命周期状态包含活动版本、上一版本、启停状态、已安装版本列表、每个版本的清单 SHA-256、签名状态与时间戳。重启后从 `component-lifecycle.json` 恢复，并重新读取固定版本清单。

### 5.1 REST API

| 方法 | 路径 | 权限 | 说明 |
| --- | --- | --- | --- |
| `GET` | `/api/hmi/components` | 已登录 | 返回所有组件/版本清单，`active` 标识活动版本 |
| `GET` | `/api/hmi/components/lifecycle` | 全局 `Configure` | 返回生命周期快照与信任策略状态 |
| `GET` | `/api/hmi/components/{key}/versions/{version}` | 已登录 | 解析指定已安装版本 |
| `POST` | `/api/hmi/components/precheck` | 全局 `Configure` | 预检上传包，不写磁盘、不改变活动版本 |
| `POST` | `/api/hmi/components/install` | 全局 `Configure` | 安装首个版本 |
| `POST` | `/api/hmi/components/upgrade` | 全局 `Configure` | 升级到更高版本，记录上一版本 |
| `POST` | `/api/hmi/components/{key}/rollback` | 全局 `Configure` | 交换活动版本与上一版本 |

上传支持 `multipart/form-data` 的 `file` 字段或 `application/zip` 原始请求体。
操作结果中的 `ok`、`issues[].code`、`message` 是权威结果；失败时 `activeVersion` 不变。
安装、升级、回滚及失败尝试都会写入 `OperationLog`（`TargetType=HmiComponent`、`TargetId=<componentKey>`）。

### 5.2 管理界面

打开 **HMI 图库 → 扩展组件**：

1. 点击“选择组件包”，上传 ZIP，先查看预检结果、签名状态、参数/绑定摘要与问题列表；
2. 预检通过后点击“安装”或“升级”；
3. 表格展示活动版本、已安装版本、上一版本与签名校验状态；
4. 有上一版本时可点击“回滚到 vX”，确认后切换活动版本；
5. 无全局配置权限的账号只读查看，不能上传或回滚。

该管理面板按页签懒加载，不进入图库首屏包。

### 5.3 画面设计器

1. 组件面板出现“扩展组件”分组，显示本地化名称、版本、签名状态与说明；
2. 点击或拖拽添加 `component` 图元；
3. 属性面板“组件配置”选择固定版本（留空表示发布时固定活动版本）、组件主题；
4. 按清单类型渲染参数表单（字符串、数字、布尔、颜色、枚举），并校验必填、范围、长度、正则；
5. 按清单渲染测点绑定选择，校验必填、测点存在性和数据类型；
6. 保存/发布时服务端再次执行完整校验，并将未固定的组件版本固定到当前活动版本。

## 6. 示例：自定义仪表盘

仓库提供同一组件 `example.custom-dashboard` 的两个版本：

- `samples/hmi-components/custom-dashboard/manifest.json`：`1.0.0`
- `samples/hmi-components/custom-dashboard-v1.1.0/manifest.json`：`1.1.0`（新增 `subtitle` 参数）

示例覆盖：

- 6 个参数：字符串、数字、颜色、布尔、枚举；
- 2 个测点绑定：必填主测点与可选参考测点；
- 实时订阅/挂载/卸载生命周期声明；
- 中英文文案；
- `dark`、`light`、`highContrast` 三套主题；
- `stack/row/text/value/bar/badge/divider` 全部受控图元。

完整验收流程：

```powershell
# 1. 生成密钥并打包两个版本（不修改任何核心源码）
node tools/hmi-components/sign-component-package.mjs --generate-key `
  --private-key .tmp/hmi-private.pem --public-key .tmp/hmi-public.pem
node tools/hmi-components/sign-component-package.mjs `
  --dir samples/hmi-components/custom-dashboard `
  --private-key .tmp/hmi-private.pem --output .tmp/custom-dashboard-1.0.0.zip
node tools/hmi-components/sign-component-package.mjs `
  --dir samples/hmi-components/custom-dashboard-v1.1.0 `
  --private-key .tmp/hmi-private.pem --output .tmp/custom-dashboard-1.1.0.zip
```

2. 把 `.tmp/hmi-public.pem` 加入 `Scada:HmiComponentTrustedPublicKeys`，重启/重载配置；
3. 在 **HMI 图库 → 扩展组件** 上传 `1.0.0` ZIP → 预检 → 安装；
4. 新建设计器画面，添加“自定义仪表盘”，配置标题、精度、预警阈值、强调色、密度与主/参考测点，保存并发布；
5. 上传 `1.1.0` ZIP → 预检 → 升级；
6. 在管理面板回滚到 `1.0.0`；
7. 打开已发布画面：仍按发布时固定的 `1.0.0` 渲染；新画面发布时默认固定当前活动版本。

## 7. 兼容性与错误码

版本比较按数字段比较，忽略构建元数据，预发布后缀低于同版本正式发布。
不兼容 SDK/宿主版本、无效视图、非法权限、损坏签名和格式错误都会在预检阶段拒绝，不覆盖现有版本。

常用问题代码：

| 代码 | 含义 |
| --- | --- |
| `hmi.sdk_incompatible` | `sdkVersion` 与宿主 SDK 不一致 |
| `hmi.host_too_old` / `hmi.host_too_new` | 宿主版本不在 `[minimumHostVersion, maximumHostVersion]` |
| `hmi.signature_invalid` | 签名缺失、无效、密钥不受信任或清单被篡改 |
| `hmi.package_path_invalid` / `hmi.package_unexpected_file` | ZIP 路径越界或含不允许条目 |
| `hmi.view_type_invalid` / `hmi.view_token_invalid` | 视图使用非白名单图元或插值 |
| `hmi.param_*` / `hmi.binding_*` | 参数/绑定定义或节点配置无效 |
| `hmi.component_version_missing` | 固定版本未安装或版本不存在 |
| `component-package-invalid` | 画面发布前检查中归类的组件包错误规则 |

## 8. 验证入口

```powershell
# 清单、签名、版本与视图契约
dotnet test tests\Scada.Core.Tests\Scada.Core.Tests.csproj -c Release `
  --filter "FullyQualifiedName~HmiComponentManifestTests|FullyQualifiedName~ScadaSettingsValidationTests"

# 版本库生命周期、ZIP 边界、节点校验与 REST 验收
dotnet test tests\Scada.Server.Tests\Scada.Server.Tests.csproj -c Release `
  --filter "FullyQualifiedName~HmiComponentCatalogTests|FullyQualifiedName~HmiComponentApiTests"

# 签名工具自检
node tools\hmi-components\test-sign-component-package.mjs

# 前端 SDK 运行时与渲染器
cd web
npx vitest run src/screens/hmiComponents.test.ts src/components/HmiComponentRenderer.test.ts
```

验收证据与限制见 [`docs/quality/item-13-hmi-component-sdk-acceptance-2026-12-26.md`](quality/item-13-hmi-component-sdk-acceptance-2026-12-26.md)。
