#!/usr/bin/env python3
"""正式发布检查点登记器（写入 compatibility.json.formalReleases）。

每个正式发布必须登记：
  - version         版本号
  - commit          发布提交号（必须在 git 历史中存在）
  - migrations      三库在该版本时的末迁移 ID（默认从该 commit 的迁移链还原，必须属于当前迁移链）
  - modelHashes     三库在该版本时的 ModelSnapshot.cs SHA-256（默认从该 commit 还原）
  - fixtureSha256   脱敏库归档（包含三库）的 SHA-256

严禁为尚未发布的版本伪造检查点；本工具只做登记与校验，不生成脱敏库。
用法：
  python tools/migration-baseline/register-release.py --version 1.0.0 --commit <sha> \
      --fixture docs/quality/fixtures/v1.0.0-sanitized.zip [--dry-run]
  python tools/migration-baseline/register-release.py --version 1.0.0 --commit <sha> \
      --fixture <zip> --migration Config=<id> --model-hash Config=<sha256>
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import re
import subprocess
import sys
from pathlib import Path

BASELINE = Path(__file__).resolve().parent
MATRIX_FILE = BASELINE / "compatibility.json"
MANIFEST_SCRIPT = BASELINE / "manifest.py"
ROOT = BASELINE.parents[1]
CONTEXTS = ("Config", "Runtime", "History")
MIGRATION_FILE = re.compile(r"^\d{14}_.+\.cs$")
SHA256 = re.compile(r"[0-9a-fA-F]{64}")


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


def git_output(args: list[str]) -> str | None:
    try:
        result = subprocess.run(
            ["git", *args], cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, check=False,
        )
        return result.stdout.decode("utf-8", errors="replace") if result.returncode == 0 else None
    except OSError:
        return None


def git_commit_exists(commit: str) -> bool:
    return git_output(["cat-file", "-e", f"{commit}^{{commit}}"]) is not None


def commit_chain_and_hash(commit: str, context: str) -> tuple[str | None, str | None]:
    """从指定提交还原该上下文的末迁移 ID 与 ModelSnapshot 模型哈希。"""
    tree = git_output(["ls-tree", "-r", "--name-only", commit, f"src/Scada.Data/Migrations/{context}/"])
    ids = sorted(
        Path(line).stem
        for line in (tree or "").splitlines()
        if MIGRATION_FILE.match(Path(line).name) and not Path(line).name.endswith(".Designer.cs")
    )
    snapshot = git_output([
        "show", f"{commit}:src/Scada.Data/Migrations/{context}/{context}DbContextModelSnapshot.cs"
    ])
    model_hash = hashlib.sha256(snapshot.encode("utf-8")).hexdigest() if snapshot is not None else None
    return (ids[-1] if ids else None), model_hash


def parse_pairs(items: list[str], label: str) -> tuple[dict[str, str], list[str]]:
    result: dict[str, str] = {}
    errors: list[str] = []
    for item in items:
        if "=" not in item:
            errors.append(f"--{label} 格式应为 Context=Value：{item}")
            continue
        context, value = item.split("=", 1)
        if context not in CONTEXTS:
            errors.append(f"未知上下文：{context}")
            continue
        result[context] = value
    return result, errors


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", required=True)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--fixture", required=True, help="脱敏三库归档文件路径（计算 SHA-256）")
    parser.add_argument("--migration", action="append", default=[], metavar="Context=MigrationId")
    parser.add_argument("--model-hash", action="append", default=[], metavar="Context=SHA256")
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
    releases = matrix.setdefault("formalReleases", [])
    if any(item.get("version") == args.version for item in releases):
        errors.append(f"版本已登记：{args.version}")

    manifest = load_manifest_module().build_manifest()
    chains = {
        context: [m["id"] for m in manifest["contexts"][context]["migrations"]]
        for context in CONTEXTS
    }
    overrides, pair_errors = parse_pairs(args.migration, "migration")
    errors.extend(pair_errors)
    hash_overrides, hash_errors = parse_pairs(args.model_hash, "model-hash")
    errors.extend(hash_errors)

    migrations: dict[str, str | None] = {}
    model_hashes: dict[str, str | None] = {}
    for context in CONTEXTS:
        commit_migration, commit_hash = commit_chain_and_hash(args.commit, context)
        chosen = overrides.get(context) or commit_migration
        if chosen is None or chosen not in chains[context]:
            errors.append(f"{context} 迁移 {chosen} 不在当前迁移链中（禁止登记已删除/改名的迁移）")
        migrations[context] = chosen

        chosen_hash = hash_overrides.get(context) or commit_hash
        if not isinstance(chosen_hash, str) or not SHA256.fullmatch(chosen_hash):
            errors.append(f"{context} 无法从提交 {args.commit} 还原 64 位 ModelSnapshot 模型哈希，请通过 --model-hash 显式提供")
        model_hashes[context] = chosen_hash

    previous = releases[-1] if releases else None
    if previous:
        for context in CONTEXTS:
            prev_pos = chains[context].index(previous["migrations"][context])
            pos = chains[context].index(migrations[context]) if migrations[context] in chains[context] else -1
            if pos < prev_pos:
                errors.append(f"{context} 迁移早于上一个已登记版本 {previous['version']}（版本登记顺序错乱）")

    if errors:
        print("[register-release] 失败：", file=sys.stderr)
        for error in errors:
            print("  - " + error, file=sys.stderr)
        return 1

    entry = {
        "version": args.version,
        "commit": args.commit,
        "migrations": migrations,
        "modelHashes": model_hashes,
        "fixtureSha256": sha256_file(fixture),
    }
    if args.note:
        entry["note"] = args.note

    if args.dry_run:
        print("[register-release] dry-run，新增条目：")
        print(json.dumps(entry, ensure_ascii=False, indent=2))
        return 0

    releases.append(entry)
    text = json.dumps(matrix, ensure_ascii=False, indent=2) + "\n"
    MATRIX_FILE.write_text(text, encoding="utf-8")
    print(f"[register-release] 已登记 {args.version} @ {args.commit} 到 {MATRIX_FILE.relative_to(ROOT).as_posix()}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
