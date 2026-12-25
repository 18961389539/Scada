#!/usr/bin/env python3
"""迁移清单生成器与一致性门禁（默认只读）。

按 Config / Runtime / History 三个上下文输出：
  - 有序迁移 ID（按时间戳排序）
  - 每个迁移主文件与 Designer 文件的 SHA-256
  - 每个上下文 ModelSnapshot.cs 的 SHA-256

并交叉校验三处事实源是否一致：
  1. tools/migration-baseline/manifest.json（清单基线）
  2. docs/quality/migration-baseline.md（文档声明的每库条数）
  3. tools/migration-baseline/compatibility.json（current 末迁移 ID）

用法：
  python tools/migration-baseline/manifest.py            # 打印清单并执行 --check 等价校验
  python tools/migration-baseline/manifest.py --check    # CI 门禁，不一致时退出码 1
  python tools/migration-baseline/manifest.py --update   # 重新生成 manifest.json 基线
  python tools/migration-baseline/manifest.py --out x.json
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
MIGRATIONS = ROOT / "src" / "Scada.Data" / "Migrations"
BASELINE = Path(__file__).resolve().parent
MANIFEST_FILE = BASELINE / "manifest.json"
MATRIX_FILE = BASELINE / "compatibility.json"
DOC_FILE = ROOT / "docs" / "quality" / "migration-baseline.md"
CONTEXTS = ("Config", "Runtime", "History")
MIGRATION_FILE = re.compile(r"^\d{14}_.+\.cs$")
DOC_COUNT_ROW = re.compile(r"^\|\s*(Config|Runtime|History)\s*\|\s*(\d+)\s*\|", re.MULTILINE)


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def rel(path: Path) -> str:
    return path.relative_to(ROOT).as_posix()


def build_manifest() -> dict:
    contexts: dict[str, dict] = {}
    for context in CONTEXTS:
        folder = MIGRATIONS / context
        files = sorted(
            p for p in folder.glob("*.cs")
            if MIGRATION_FILE.match(p.name) and not p.name.endswith(".Designer.cs")
        )
        migrations = []
        for p in files:
            designer = p.with_name(p.stem + ".Designer.cs")
            entry = {
                "id": p.stem,
                "file": rel(p),
                "sha256": sha256(p),
            }
            if designer.is_file():
                entry["designerFile"] = rel(designer)
                entry["designerSha256"] = sha256(designer)
            migrations.append(entry)

        snapshot = folder / (context + "DbContextModelSnapshot.cs")
        if not snapshot.is_file():
            candidates = list(folder.glob("*ModelSnapshot.cs"))
            snapshot = candidates[0] if candidates else None
        contexts[context] = {
            "count": len(migrations),
            "first": migrations[0]["id"] if migrations else None,
            "last": migrations[-1]["id"] if migrations else None,
            "migrations": migrations,
            "modelSnapshot": (
                {"file": rel(snapshot), "sha256": sha256(snapshot)}
                if snapshot and snapshot.is_file() else None
            ),
        }
    return {"schemaVersion": 1, "contexts": contexts}


def doc_declared_counts() -> dict[str, int]:
    if not DOC_FILE.is_file():
        return {}
    return {name: int(count) for name, count in DOC_COUNT_ROW.findall(DOC_FILE.read_text(encoding="utf-8"))}


def check(current: dict, baseline: dict) -> list[str]:
    errors: list[str] = []
    declared = doc_declared_counts()
    if len(declared) != len(CONTEXTS):
        errors.append(
            f"文档 {rel(DOC_FILE)} 的迁移条数表需声明 {', '.join(CONTEXTS)}，实际解析到 {sorted(declared)}"
        )
    matrix = json.loads(MATRIX_FILE.read_text(encoding="utf-8")) if MATRIX_FILE.is_file() else {}
    matrix_current = matrix.get("current", {})

    base_contexts = baseline.get("contexts", {})
    for context in CONTEXTS:
        actual = current["contexts"][context]
        base = base_contexts.get(context)
        tag = f"[{context}]"

        if not actual["migrations"]:
            errors.append(f"{tag} 没有任何迁移")
        ids = [m["id"] for m in actual["migrations"]]
        if ids != sorted(ids):
            errors.append(f"{tag} 迁移顺序与时间前缀不一致")

        if base is None:
            errors.append(f"{tag} manifest.json 缺少该上下文")
        else:
            base_ids = [m["id"] for m in base.get("migrations", [])]
            if ids != base_ids:
                added = sorted(set(ids) - set(base_ids))
                removed = sorted(set(base_ids) - set(ids))
                errors.append(
                    f"{tag} 迁移清单与 manifest.json 不一致：新增 {added or '无'}，缺失 {removed or '无'}"
                )
            else:
                for a, b in zip(actual["migrations"], base["migrations"]):
                    for key in ("sha256", "designerSha256"):
                        if a.get(key) != b.get(key):
                            errors.append(f"{tag} {a['id']} 的 {key} 与清单基线不一致（迁移文件被修改）")
                snap_a = (actual["modelSnapshot"] or {}).get("sha256")
                snap_b = (base.get("modelSnapshot") or {}).get("sha256")
                if snap_a != snap_b:
                    errors.append(f"{tag} ModelSnapshot 哈希与清单基线不一致")

        if context in declared and declared[context] != actual["count"]:
            errors.append(
                f"{tag} 文档声明 {declared[context]} 条迁移，源码实际 {actual['count']} 条"
            )
        if matrix_current.get(context) != actual["last"]:
            errors.append(
                f"{tag} compatibility.json.current 为 {matrix_current.get(context)}，源码末迁移为 {actual['last']}"
            )
    return errors


def print_summary(manifest: dict) -> None:
    print("Scada 迁移清单（有序迁移 + 文件/快照哈希）")
    print("=" * 68)
    for context in CONTEXTS:
        item = manifest["contexts"][context]
        snap = item["modelSnapshot"]
        print(f"[{context}] {item['count']} 条，首/末：{item['first']} → {item['last']}")
        print(f"  ModelSnapshot: {snap['file'] if snap else '缺失'} sha256={snap['sha256'] if snap else '-'}")
        for m in item["migrations"]:
            print(f"  {m['id']}  {m['sha256'][:16]}…  designer={m.get('designerSha256', '-')[:16]}…")
    print("=" * 68)
    print(f"共 {sum(manifest['contexts'][c]['count'] for c in CONTEXTS)} 条迁移。")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--update", action="store_true", help="刷新 manifest.json 基线")
    parser.add_argument("--check", action="store_true", help="与清单/文档/矩阵做一致性门禁")
    parser.add_argument("--out", help="将当前清单写到指定 JSON 文件")
    args = parser.parse_args()

    current = build_manifest()
    if args.out:
        Path(args.out).write_text(json.dumps(current, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    if args.update:
        MANIFEST_FILE.write_text(json.dumps(current, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(f"[migration-manifest] 已更新 {rel(MANIFEST_FILE)}")
        baseline = current
    else:
        baseline = (
            json.loads(MANIFEST_FILE.read_text(encoding="utf-8"))
            if MANIFEST_FILE.is_file()
            else {"contexts": {}}
        )
    if args.check or not args.update:
        errors = check(current, baseline)
        if errors:
            print("[migration-manifest] 失败：", file=sys.stderr)
            for error in errors:
                print("  - " + error, file=sys.stderr)
            print("  如为有意的迁移变更，请评审后执行 python tools/migration-baseline/manifest.py --update", file=sys.stderr)
            return 1
        print("[migration-manifest] 通过：迁移顺序、文件哈希、模型快照哈希、文档条数与兼容矩阵一致。")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
