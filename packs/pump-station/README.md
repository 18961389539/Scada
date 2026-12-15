# 泵站标准资源包

用途：演示行业资源包的版本化安装与依赖治理。包含离心泵符号和一张泵站示例画面，安装后可在图库与画面列表中直接使用。

## 构建与安装

```bash
python tools/industry-pack/build.py packs/pump-station
```

把生成的 `.scadapack` 通过 `POST /api/industry-packs/preview` 预览，确认 `baseSha` 后调用
`POST /api/industry-packs/install` 安装。安装会走工程包事务，只新增缺失项，不覆盖本地同名定制。

## 版本约定

- `packId` 与 `version` 是唯一键；同版本重复安装会被记录但不会重复写业务数据。
- `dependencies` 列出依赖包及最低版本；缺失或版本过低时预览会直接拒绝。
- 生产包应填写非空 `checksum`；构建工具会按 payload 计算 SHA-256。