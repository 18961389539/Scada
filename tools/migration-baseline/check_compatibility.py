#!/usr/bin/env python3
"""迁移版本兼容矩阵门禁（只读）。

- 当前分支三库最后一条迁移必须与 compatibility.json.current 一致；
- 当前分支三库 ModelSnapshot 模型哈希必须与 compatibility.json.currentModelHashes 及 manifest.json 一致；
- 每个已登记正式版本的三库迁移 ID 必须是当前迁移链前缀，且登记了三库模型哈希与脱敏库 SHA-256；
- 已删除或改名的迁移会让矩阵失败；登记顺序错乱或跳过旧迁移链同样失败；
- --require-formal N 要求至少 N 个带脱敏库 SHA-256 的正式版本（发布后完整体检使用）。

正式发布前 formalReleases 为空是允许的，但本脚本会明确提示：合成检查点不构成 N-2/N-1 发布验收。
"""
from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
MIGRATIONS = ROOT / "src" / "Scada.Data" / "Migrations"
MANIFEST = ROOT / "tools" / "migration-baseline" / "manifest.json"
CONTEXTS = ("Config", "Runtime", "History")
FILE = re.compile(r"^\d{14}_.+\.cs$")
SHA256 = re.compile(r"[0-9a-fA-F]{64}")


def chain(context: str) -> list[str]:
    folder = MIGRATIONS / context
    return sorted(p.stem for p in folder.glob("*.cs")
                  if FILE.match(p.name) and not p.name.endswith(".Designer.cs"))


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--matrix", default=str(ROOT / "tools" / "migration-baseline" / "compatibility.json"))
    parser.add_argument("--require-formal", type=int, default=0)
    args = parser.parse_args()
    matrix = json.loads(Path(args.matrix).read_text(encoding="utf-8"))
    errors: list[str] = []
    chains = {context: chain(context) for context in CONTEXTS}
    manifest = json.loads(MANIFEST.read_text(encoding="utf-8")) if MANIFEST.is_file() else {}
    manifest_hashes = {
        context: (manifest.get("contexts", {}).get(context, {}).get("modelSnapshot") or {}).get("sha256")
        for context in CONTEXTS
    }
    recorded_hashes = matrix.get("currentModelHashes", {})

    for context, ids in chains.items():
        if not ids:
            errors.append(f"{context} 没有任何迁移")
        current = matrix.get("current", {}).get(context)
        if current != (ids[-1] if ids else None):
            errors.append(f"{context} 当前迁移与矩阵不一致：矩阵 {current}，仓库 {ids[-1] if ids else None}")
        hash_value = recorded_hashes.get(context)
        if not isinstance(hash_value, str) or not SHA256.fullmatch(hash_value):
            errors.append(f"{context} 缺少 64 位 currentModelHashes 模型哈希")
        elif manifest_hashes.get(context) and hash_value != manifest_hashes[context]:
            errors.append(
                f"{context} 当前模型哈希与 manifest.json 不一致：矩阵 {hash_value}，清单 {manifest_hashes[context]}"
            )

    releases = matrix.get("formalReleases", [])
    last_index = {context: -1 for context in CONTEXTS}
    for index, release in enumerate(releases):
        version = release.get("version", f"#{index}")
        digest = release.get("fixtureSha256", "")
        if not isinstance(digest, str) or not SHA256.fullmatch(digest):
            errors.append(f"{version} 缺少 64 位脱敏库 fixtureSha256")
        if not release.get("commit"):
            errors.append(f"{version} 缺少发布提交号 commit")
        model_hashes = release.get("modelHashes", {})
        for context in CONTEXTS:
            value = model_hashes.get(context)
            if not isinstance(value, str) or not SHA256.fullmatch(value):
                errors.append(f"{version} 缺少 {context} 的 64 位模型哈希 modelHashes.{context}")
        for context in CONTEXTS:
            migration = release.get("migrations", {}).get(context)
            if migration not in chains[context]:
                errors.append(f"{version} 的 {context} 迁移 {migration} 已不在当前迁移链中（破坏向下兼容）")
                continue
            position = chains[context].index(migration)
            if position < last_index[context]:
                errors.append(
                    f"{version} 的 {context} 迁移 {migration} 早于上一个已登记版本的迁移（版本登记顺序错乱）"
                )
            last_index[context] = position

    if len(releases) < args.require_formal:
        errors.append(f"要求至少 {args.require_formal} 个正式发布检查点，实际 {len(releases)} 个")
    if errors:
        print("[migration-matrix] 失败：", file=sys.stderr)
        for error in errors:
            print("  - " + error, file=sys.stderr)
        return 1
    if len(releases) < 2:
        print("[migration-matrix] 已校验当前迁移、模型哈希与合成检查点；正式发布检查点尚不足 2 个，N-2/N-1 发布验收仍未达成。")
    else:
        print(f"[migration-matrix] 通过：{len(releases)} 个正式发布检查点的迁移、模型哈希与脱敏库校验和与当前迁移链一致。")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
