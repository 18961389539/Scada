#!/usr/bin/env python3
"""正式发布检查点登记器（写入 compatibility.json.formalReleases）。

每个正式发布必须登记：
  - version         版本号
  - commit          发布提交号（必须在 git 历史中存在）
  - migrations      三库在该版本时的末迁移 ID（必须属于当前迁移链，默认取当前链末迁移）
  - fixtureSha256   脱敏库归档（包含三库）的 SHA-256

严禁为尚未发布的版本伪造检查点；本工具只做登记与校验，不生成脱敏库。
用法：
  python tools/migration-baseline/register-release.py --version 1.0.0 --commit <sha> \
      --fixture docs/quality/fixtures/v1.0.0-sanitized.zip [--dry-run]
  python tools/migration-baseline/register-release.py --version 1.0.0 --commit <sha> \
      --fixture <zip> --migration Config=<id> --migration Runtime=<id> --migration History=<id>
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import subprocess
import sys
from pathlib import Path

BASELINE = Path(__file__).resolve().parent
MATRIX_FILE = BASELINE / "compatibility.json"
MANIFEST_SCRIPT = BASELINE / "manifest.py"
ROOT = BASELINE.parents[1]
CONTEXTS = ("Config", "Runtime", "History")


def load_manifest_module():
    spec = importlib.util.spec_from_file_location("migration_manifest", MANIFEST_SCRIPT)
    module = importlib.util.module_from_spec(spec)
    assert spec.loader is not None
    spec.loader.exec_module(module)
    return module


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def git_commit_exists(commit: str) -> bool:
    try:
        result = subprocess.run(
            ["git", "cat-file", "-e", f"{commit}^{{commit}}"],
            cwd=ROOT, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False,
        )
        return result.returncode == 0
    except OSError:
        return False


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", required=True)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--fixture", required=True, help="脱敏三库归档文件路径（计算 SHA-256）")
    parser.add_argument("--migration", action="append", default=[], metavar="Context=MigrationId")
    parser.add_argument("--note", default="")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()

    errors: list[str] = []
    fixture = Path(args.fixture)
    if not fixture.is_file():
        errors.append(f"脱敏库归档不存在：{fixture}")
    if not git_commit_exists(args.commit):
        errors.append(f"git 提交不存在：{args.commit}")

    matrix = json.loads(MATRIX_FILE.read_text(encoding="utf-8"))
    if any(item.get("version") == args.version for item in matrix.get("formalReleases", [])):
        errors.append(f"版本已登记：{args.version}")

    manifest = load_manifest_module().build_manifest()
    chains = {
        context: [m["id"] for m in manifest["contexts"][context]["migrations"]]
        for context in CONTEXTS
    }
    overrides: dict[str, str] = {}
    for item in args.migration:
        if "=" not in item:
            errors.append(f"--migration 格式应为 Context=MigrationId：{item}")
            continue
        context, migration_id = item.split("=", 1)
        if context not in CONTEXTS:
            errors.append(f"未知上下文：{context}")
            continue
        overrides[context] = migration_id

    migrations = {}
    for context in CONTEXTS:
        chosen = overrides.get(context) or (chains[context][-1] if chains[context] else None)
        if chosen is None or chosen not in chains[context]:
            errors.append(f"{context} 迁移 {chosen} 不在当前迁移链中（禁止登记已删除/改名的迁移）")
        migrations[context] = chosen

    if errors:
        print("[register-release] 失败：", file=sys.stderr)
        for error in errors:
            print("  - " + error, file=sys.stderr)
        return 1

    entry = {
        "version": args.version,
        "commit": args.commit,
        "migrations": migrations,
        "fixtureSha256": sha256_file(fixture),
    }
    if args.note:
        entry["note"] = args.note

    matrix.setdefault("formalReleases", []).append(entry)
    text = json.dumps(matrix, ensure_ascii=False, indent=2) + "\n"
    if args.dry_run:
        print("[register-release] dry-run，新增条目：")
        print(json.dumps(entry, ensure_ascii=False, indent=2))
        return 0

    MATRIX_FILE.write_text(text, encoding="utf-8")
    print(f"[register-release] 已登记 {args.version} @ {args.commit} 到 {MATRIX_FILE.relative_to(ROOT).as_posix()}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
