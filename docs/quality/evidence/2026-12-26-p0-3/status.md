# P0-3 所有运行时包信任链：落地与缺口记录（2026-12-26）

> 结论先行：**统一信任声明、安装前验证、公钥轮换/旧证书吊销、失败/断电自动恢复与三类统一审计已在工具链与发布流水线层落地，六项验收标准全部通过独立探针；运行时进程内建解码 `runtime-package-trust.json` 的收口已于 2026-12-26 完成，Node ↔ C# 双向签名兼容探针通过。**

## 1. 改动位置逐项核对

| 用户指定位置 | 既有基础 | 本次落地 | 证据（file:line） |
|---|---|---|---|
| `tools/release/finalize-package.mjs` | build-info/SBOM/依赖清单/release-manifest/RSA 签名/ZIP 回放 | 带私钥时生成统一 `runtime-package-trust.json` + `.sig`（签发者、版本、最低运行时、依赖摘要、有效期、keyId、逐文件哈希），纳入清单与校验和；回放支持 `--trust-policy` | `finalize-package.mjs:41-53,72-93,118-126,132-140` |
| `tools/release/verify-release-package.mjs` | R01～R08 完整性/签名/校验和校验 | 新增 R09 统一信任声明校验（有效期、最低运行时、禁止降级、公钥吊销、依赖摘要）与统一审计输出 | `verify-release-package.mjs:16-17,203-243` |
| `src/Scada.Collector/Drivers/` | 已有 SHA-256 允许列表 + RSA 分离签名 + 版本/运行时/能力校验 | 新增 `DriverPluginPolicy.VerifyRuntimeTrust`，把受信任公钥映射到统一策略并校验声明/有效期/吊销/降级 | `DriverPluginPolicy.cs:177-209`、`docs/protocols/driver-plugin-sdk.md:8-19` |
| `src/Scada.Server/Projects/IndustryPack*.cs` | 已有降级禁止与兼容性阻断 | `IndustryPackManifest` 增加 `RuntimeTrust` / `RuntimeTrustPublicKey`，`InstallAsync` 安装前执行统一声明校验 | `IndustryPack.cs:31-37,180-209`、`IndustryPackCompatibility.cs:103-108` |
| `docs/protocols/driver-plugin-sdk.md` | 插件 SDK v1 与签名配置说明 | 新增第 7 节统一运行时包信任链、公钥轮换/吊销、断电恢复与统一审计格式 | `driver-plugin-sdk.md:183-231` |

同步新增：`tools/release/runtime-trust.mjs`、`sign-runtime-package.mjs`、`verify-runtime-package.mjs`、`install-runtime-package.mjs`、`runtime-trust-policy.template.json`。

## 2. 验收标准与三层证据

### 2.1 代码审查（file:line）

- `runtime-trust.mjs:1-40,92-200`：统一声明 schema、语义化版本比较、SPKI 指纹、策略加载（activeKeys/revokedKeys/revokedFingerprints/rotationGraceDays）、签名与验签、有效期/最低运行时/禁止降级/依赖摘要校验、统一审计条目。
- `install-runtime-package.mjs:1-40,45-137`：安装前验证 → 备份 `.rollback` → `install-state.json`（`staging → switching → committed`）→ 原子切换 → 切换后哈希复核；中断恢复只拦截 `staging/switching`，恢复后写 `phase=recovered`，允许后续安装。
- `verify-release-package.mjs:203-243`：R09 对 ZIP 与目录统一校验声明，并输出统一审计。

### 2.2 独立 probe 回放（`TestResults/p0-3-probe/probe.mjs`）

| 验收标准 | 探针结果 |
|---|---|
| 修改一个文件后安装失败 | 通过：篡改 `payload.json` → 退出码 1，报 `SHA-256 不匹配` |
| 错误公钥安装失败 | 通过：使用未登记公钥 `key-2027.pub.pem` 覆盖 → 退出码 1，报 `签名验证失败` |
| 过期包安装失败 | 通过：`validTo=2025-12-31` → 退出码 1，报 `包已过期` |
| 低版本包无法覆盖高版本包 | 通过：已装 2.0.0 时安装 1.0.0 → 退出码 1，报 `禁止降级安装` |
| 安装中途断电可以恢复 | 通过：`--simulate-interrupt-after switching` 后再次调用 → 退出码 2，从 `.rollback` 恢复到 2.0.0，审计 `action=recover,result=restored` |
| 驱动、行业包和脚本包使用统一审计格式 | 通过：三类包 8 条审计记录字段完全一致（16 个固定字段） |
| 公钥轮换与旧证书吊销（附加） | 通过：新增 `key-2027` 签发 2.4.0 成功；吊销 `key-2026` 后旧密钥包拒绝、新密钥包仍通过 |
| 发布包 R09（附加） | 通过：`finalize-package.mjs` 带私钥生成声明，ZIP 回放 `[PASS] R09` |

探针还暴露并修复了事务状态缺陷：断电恢复后 `install-state.json` 曾停在 `failed`，导致下一次安装重复触发恢复；现改为 `recovered` 且仅拦截 `staging/switching`。

### 2.3 回归

| 命令 | 结果 |
|---|---|
| `node --check tools/release/*.mjs` | 全部通过 |
| `node tools/release/test-release-metadata.mjs` | 通过（向后兼容，未带私钥时行为不变） |
| `node tools/ci/check-workflows.py` | 通过（4 个工作流文件） |

### 2.4 运行时内建统一声明校验（2026-12-26 收口）

- `src/Scada.Core/Security/RuntimePackageTrust.cs`（266 行）：与 `runtime-trust.mjs` 的 canonical JSON、SPKI 指纹、RSA-SHA256 PKCS#1 v1.5 签名及策略语义完全兼容；校验签发者、版本、最低运行时、依赖摘要、有效期、吊销 keyId/指纹、禁止降级与逐文件 SHA-256。
- 三处运行时接入：`DriverPluginPolicy.VerifyRuntimeTrust`（`DriverPluginPolicy.cs:182-209`）、`IndustryPackService.InstallAsync`（`IndustryPack.cs:182-209`，`RuntimeTrust`/`RuntimeTrustPublicKey`）、`ScriptPublicationSignature.VerifyWithTrustDeclaration`（`ScriptPublicationSignature.cs:107-115`）。
- `tests/Scada.Core.Tests/RuntimePackageTrustTests.cs`（11 用例）：签名/完整性/错误公钥/过期/降级/吊销/公钥轮换/三类包统一格式全通过；其中 `CrossLanguageProbeAcceptsNodeSignedDeclarations` 读取 `TestResults/p0-3-runtime-probe/cross-language.json`（由 Node 对 driver/industry-pack/script-pack 签名），验证 Node ↔ C# 双向兼容。
- `dotnet test tests/Scada.Core.Tests --filter RuntimePackageTrustTests`：**11/11 通过**；`dotnet build src/Scada.Server -c Release`：**0 错误**。

## 3. 剩余缺口与下一批条件

1. **策略密钥落盘**：`runtime-trust-policy.template.json` 为安全默认空 `activeKeys`；正式环境须由发布管理员登记真实公钥指纹并托管吊销列表，禁止空占位公钥。
2. **脚本包打包形态**：脚本包当前以数据库发布审批签名（`ScriptPublicationSignature.cs`）为主，需确定独立脚本包 ZIP 的打包规范后再统一走 `sign-runtime-package.mjs` / `install-runtime-package.mjs`。
