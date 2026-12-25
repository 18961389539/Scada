# 统一构建信息与基线核对

## 单一事实源

仓库根目录 `build-info.json` 是当前项目基线的统一构建信息，包含：

- `product`：统一产品名 `Scada`
- `version`：版本号
- `commit`：7 位基线提交号（与 git 提交前缀一致）
- `buildTime`：ISO 8601 构建时间
- `schema`：Config / Runtime / History 三库迁移条数（当前 `31 / 31 / 1`）

`tools/migration-baseline/manifest.json` 是迁移链事实源；`tools/ci/check-baseline.py` 校验 `build-info.json` 的 schema 条数与迁移清单一致，并扫描当前基线文档，发现过期基线提交即失败。历史验收记录须在文档头部显式标注“历史验收时点基线”，不会被误判为当前版本。

## CI 自动生成与发布包

每次 CI 构建通过 `tools/ci/generate-build-info.mjs` 生成带本次提交号和构建时间的 `build-info.json` 并上传为构建产物；发行流水线把同一份文件注入全部发布包。每个发布包固定保存：

```text
build-info.json
release-notes.md
checksums.txt
sbom.spdx.json
migration-report.json
```

同时保留既有 `release-manifest.json`、`release-manifest.sig`、`SHA256SUMS.txt`、`dependencies.json` 与 `sbom.cdx.json`。`checksums.txt` 与 `SHA256SUMS.txt` 内容一致，`migration-report.json` 记录三库迁移条数、首末迁移 ID 与清单摘要。

## 现场独立核对

1. 解压发布包后查看 `build-info.json`，核对版本、7 位提交号、构建时间与三库 schema。
2. 执行 `node verify-release-package.mjs <包.zip> --public-key release-public.pem --product <产品> --version <版本> --commit <完整提交号>`；校验器同时验证构建信息、迁移报告、SPDX/CycloneDX SBOM 与两份摘要清单。
3. 服务启动后访问匿名接口：

```bash
curl -fsS http://127.0.0.1:5080/api/system/build-info
```

接口返回值应与包内 `build-info.json` 一致；前端“关于”页读取同一接口并显示版本、提交号、构建时间与数据库结构版本。
4. 数据库实际迁移状态以服务启动迁移后的 `__EFMigrationsHistory` 为准，与 `migration-report.json` 和 `/api/system/build-info` 的 `schema` 对照。

## 更新基线

变更迁移或切换当前基线时，先执行 `python tools/migration-baseline/manifest.py --update`，同步 `build-info.json` 与当前基线文档，再运行：

```bash
bash tools/check-baseline.sh
```

Windows 可使用 `pwsh ./tools/check-baseline.ps1`，两个入口执行同一套门禁逻辑。
