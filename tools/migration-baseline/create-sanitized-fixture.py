#!/usr/bin/env python3
"""从真实历史版本数据目录生成脱敏三库样本，供 N-1 / N-2 升级验证使用。

约束：
  - 只接受真实含 __EFMigrationsHistory 与业务数据的库，拒绝空库/合成库；
  - 脱敏只替换敏感文本列，保留表结构、索引、默认值、触发器、记录数量与关键业务关系（ID/外键不动）；
  - 输出 zip 与 fixture-manifest.json，包含三库迁移编号、ModelSnapshot 模型哈希、各库 SHA-256、
    表行数、索引/默认值/触发器基线与整包 SHA-256。

用法：
  python tools/migration-baseline/create-sanitized-fixture.py \
      --source <真实版本数据目录> --version 1.0.0 --commit <sha> \
      --out docs/quality/fixtures/v1.0.0-sanitized.zip
"""
from __future__ import annotations

import argparse
import datetime
import hashlib
import json
import re
import sqlite3
import sys
import tempfile
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CONTEXTS = ("Config", "Runtime", "History")
SHA256 = re.compile(r"[0-9a-fA-F]{64}")

# 敏感字段脱敏映射：仅替换值，不改列名/类型/空值性/外键/ID。
SENSITIVE_COLUMNS = {
    "PasswordHash": "sanitized-password-hash",
    "PasswordHistory": "[]",
    "Token": "sanitized-token",
    "TokenHash": "sanitized-token-hash",
    "Secret": "sanitized-secret",
    "SecretHash": "sanitized-secret-hash",
    "ApiKeyHash": "sanitized-api-key-hash",
    "UserName": "sanitized_user",
    "DisplayName": "脱敏用户",
    "RequestedBy": "sanitized_operator",
    "UpdatedBy": "sanitized_operator",
    "PublishedBy": "sanitized_operator",
    "CreatedBy": "sanitized_operator",
    "Email": "sanitized@example.invalid",
    "Phone": "00000000000",
    "Description": "脱敏说明",
    "Note": "脱敏备注",
    "Message": "脱敏消息",
}
TEXT_COLUMNS = {"TEXT", "VARCHAR", "NVARCHAR", "CHAR"}


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def git_model_hash(commit: str, context: str) -> str | None:
    rel = f"src/Scada.Data/Migrations/{context}/{context}DbContextModelSnapshot.cs"
    try:
        blob = subprocess_check(["git", "show", f"{commit}:{rel}"])
    except Exception:
        return None
    return hashlib.sha256(blob).hexdigest() if blob is not None else None


def subprocess_check(cmd: list[str]) -> bytes | None:
    import subprocess
    result = subprocess.run(cmd, cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, check=False)
    return result.stdout if result.returncode == 0 else None


def read_schema(conn: sqlite3.Connection) -> dict:
    rows = conn.execute(
        "SELECT type, name, tbl_name, sql FROM sqlite_master "
        "WHERE type IN ('index','trigger') AND sql IS NOT NULL ORDER BY type, name"
    ).fetchall()
    indexes, triggers = [], []
    for typ, name, tbl, sql in rows:
        item = {"name": name, "table": tbl, "sql": sql}
        (indexes if typ == "index" else triggers).append(item)
    defaults: list[dict] = []
    for (tbl,) in conn.execute("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name").fetchall():
        if tbl.startswith("sqlite_") or tbl == "__EFMigrationsHistory":
            continue
        for cid, name, ctype, notnull, dflt, pk in conn.execute(f'PRAGMA table_info("{tbl}")').fetchall():
            if dflt is not None:
                defaults.append({"table": tbl, "column": name, "default": dflt, "notNull": bool(notnull)})
    return {"indexes": indexes, "triggers": triggers, "defaults": defaults}


def read_row_counts(conn: sqlite3.Connection) -> dict[str, int]:
    tables = [
        r[0] for r in conn.execute(
            "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name"
        ).fetchall()
        if not r[0].startswith("sqlite_")
    ]
    return {t: int(conn.execute(f'SELECT COUNT(*) FROM "{t}"').fetchone()[0]) for t in tables}


def read_applied_migrations(conn: sqlite3.Connection) -> list[str]:
    exists = conn.execute(
        "SELECT 1 FROM sqlite_master WHERE type='table' AND name='__EFMigrationsHistory'"
    ).fetchone()
    if not exists:
        return []
    return [r[0] for r in conn.execute("SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId").fetchall()]


def sanitize_database(src: Path, dst: Path) -> dict:
    """以在线备份复制结构，再对敏感列做原地替换，保持 schema 与行数不变。"""
    source = sqlite3.connect(f"file:{src}?mode=ro", uri=True)
    target = sqlite3.connect(dst)
    try:
        integrity = source.execute("PRAGMA integrity_check").fetchone()[0]
        if integrity != "ok":
            raise ValueError(f"源库完整性检查失败：{src}（{integrity}）")
        source.backup(target)
        schema = read_schema(target)
        counts_before = read_row_counts(target)
        migrations = read_applied_migrations(target)
        if not migrations:
            raise ValueError(f"源库缺少 __EFMigrationsHistory，不是真实迁移版本库：{src}")
        business_rows = sum(n for t, n in counts_before.items() if t != "__EFMigrationsHistory")
        if business_rows == 0:
            raise ValueError(f"源库无任何业务数据，拒绝当作真实版本样本：{src}")

        updated_columns: list[str] = []
        for (tbl,) in target.execute(
            "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name"
        ).fetchall():
            if tbl.startswith("sqlite_") or tbl == "__EFMigrationsHistory":
                continue
            columns = target.execute(f'PRAGMA table_info("{tbl}")').fetchall()
            for _cid, col, ctype, *_ in columns:
                replacement = SENSITIVE_COLUMNS.get(col)
                if replacement is None or not any(ctype.upper().startswith(t) for t in TEXT_COLUMNS):
                    continue
                # 保留 NULL 语义，仅替换非空敏感值；不动主键/外键/枚举/时间戳。
                cur = target.execute(
                    f'UPDATE "{tbl}" SET "{col}" = ? WHERE "{col}" IS NOT NULL AND "{col}" <> ?',
                    (replacement, replacement),
                )
                if cur.rowcount:
                    updated_columns.append(f"{tbl}.{col}")
        target.commit()
        target.execute("VACUUM")
        counts_after = read_row_counts(target)
        if counts_after != counts_before:
            raise ValueError(f"脱敏改变了记录数量：{src}")
        return {
            "file": src.name,
            "sha256": sha256_file(dst),
            "integrityCheck": "ok",
            "migrations": migrations,
            "lastMigration": migrations[-1],
            "rowCounts": counts_after,
            "schema": schema,
            "sanitizedColumns": sorted(set(updated_columns)),
        }
    finally:
        target.close()
        source.close()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", required=True, help="真实版本数据目录")
    parser.add_argument("--version", required=True)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--out", required=True, help="输出脱敏 zip 路径")
    parser.add_argument("--manifest", default="", help="额外输出 fixture-manifest.json 路径")
    args = parser.parse_args()

    source = Path(args.source)
    if not source.is_dir():
        print(f"[fixture] 源目录不存在：{source}", file=sys.stderr)
        return 1
    if not re.fullmatch(r"[0-9a-fA-F]{40,64}", args.commit):
        print("[fixture] --commit 必须是完整 git 提交号", file=sys.stderr)
        return 1
    import subprocess
    if subprocess.run(["git", "cat-file", "-e", f"{args.commit}^{{commit}}"], cwd=ROOT,
                      stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False).returncode != 0:
        print(f"[fixture] git 提交不存在：{args.commit}", file=sys.stderr)
        return 1

    mapping = [
        ("config", source / "scada.db"),
        ("config", source / "config.db"),
        ("runtime", source / "runtime.db"),
    ]
    history_files = sorted((source / "history").glob("*.db")) if (source / "history").is_dir() else []
    mapping += [("history", p) for p in history_files]
    existing = [(role, p) for role, p in mapping if p.is_file()]
    if not any(role == "config" for role, _ in existing) or not any(role == "runtime" for role, _ in existing):
        print("[fixture] 源目录必须包含配置库(scada.db/config.db)与运行库(runtime.db)", file=sys.stderr)
        return 1

    manifest = {
        "schemaVersion": 1,
        "createdAtUtc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "version": args.version,
        "commit": args.commit,
        "sanitizationPolicy": "仅替换敏感文本列；保留结构、索引、默认值、触发器、记录数量、ID 与关键业务关系",
        "databases": {},
        "modelHashes": {c: git_model_hash(args.commit, c) for c in CONTEXTS},
    }
    with tempfile.TemporaryDirectory() as tmp:
        tmpdir = Path(tmp)
        entries: list[Path] = []
        for role, src in existing:
            arc = f"config/{src.name}" if role == "config" else (
                f"runtime/{src.name}" if role == "runtime" else f"history/{src.name}"
            )
            dst = tmpdir / arc
            dst.parent.mkdir(parents=True, exist_ok=True)
            info = sanitize_database(src, dst)
            info["role"] = role
            info["archivePath"] = arc
            manifest["databases"][arc] = info
            entries.append(dst)
        manifest_bytes = (json.dumps(manifest, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
        (tmpdir / "fixture-manifest.json").write_bytes(manifest_bytes)
        out = Path(args.out)
        out.parent.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(out, "w", compression=zipfile.ZIP_DEFLATED) as zf:
            for p in entries:
                zf.write(p, p.relative_to(tmpdir).as_posix())
            zf.writestr("fixture-manifest.json", manifest_bytes)
    print(f"[fixture] 已生成脱敏样本：{out}（{len(existing)} 个库，sha256={sha256_file(out)}）")
    if args.manifest:
        mp = Path(args.manifest)
        mp.parent.mkdir(parents=True, exist_ok=True)
        mp.write_bytes(manifest_bytes)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
