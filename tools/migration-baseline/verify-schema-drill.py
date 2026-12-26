#!/usr/bin/env python3
"""N-1 / N-2 升级演练的 schema、数据量、关键业务关系与 RPO/回滚耗时门禁。

对比升级前后三库，核对：
  - 索引、默认值、触发器：升级前定义必须全部保留（允许新增，不允许丢失或改写）；
  - 记录数量：升级后业务表行数不少于升级前；
  - 关键业务关系：外键指向的父记录全部存在（孤儿数 = 0）；
  - 升级日志：Completed、RPO=0、迁移前备份 Verified 且 SHA-256 与磁盘一致；
  - 自动回滚耗时：失败回滚演练报告中的 rollbackDurationSeconds ≤ 300 秒（5 分钟）；
  - 恢复后再次启动：restart-report 中 status=completed 且 pendingMigrations/appliedMigrations=0。

不提供失败回滚报告或恢复后启动报告时，对应项标记未验证，整体不通过，绝不伪造证据。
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

RELATIONS = [
    ("config", "Device", "AreaId", "Area", "Id"),
    ("config", "Tag", "DeviceId", "Device", "Id"),
    ("config", "Tag", "AreaId", "Area", "Id"),
    ("config", "AlarmRule", "TagId", "Tag", "Id"),
    ("config", "UserRoleAssignment", "UserId", "User", "Id"),
    ("config", "UserRoleAssignment", "RoleId", "AccessRole", "Id"),
    ("config", "UserRoleAssignment", "AreaId", "Area", "Id"),
    ("config", "ProcessScreenVersion", "ScreenId", "ProcessScreen", "Id"),
    ("config", "HmiLayoutVersion", "LayoutId", "HmiLayout", "Id"),
    ("runtime", "ControlRequests", "TagId", None, None),  # 跨库 TagId，仅校验非空
    ("runtime", "LocalControlCommand", "DeviceId", None, None),
]


def norm_sql(sql: str) -> str:
    return re.sub(r"\s+", " ", sql.strip().rstrip(";")).lower()


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def read_schema(conn: sqlite3.Connection) -> dict:
    rows = conn.execute(
        "SELECT type, name, tbl_name, sql FROM sqlite_master "
        "WHERE type IN ('index','trigger') AND sql IS NOT NULL ORDER BY type, name"
    ).fetchall()
    result = {"indexes": {}, "triggers": {}, "defaults": {}}
    for typ, name, tbl, sql in rows:
        key = f"{tbl}.{name}" if typ == "index" else name
        result["indexes" if typ == "index" else "triggers"][key] = norm_sql(sql)
    for (tbl,) in conn.execute("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name").fetchall():
        if tbl.startswith("sqlite_") or tbl == "__EFMigrationsHistory":
            continue
        for _cid, col, _ctype, _notnull, dflt, _pk in conn.execute(f'PRAGMA table_info("{tbl}")').fetchall():
            if dflt is not None:
                result["defaults"][f"{tbl}.{col}"] = str(dflt)
    return result


def read_counts(conn: sqlite3.Connection) -> dict[str, int]:
    tables = [
        r[0] for r in conn.execute("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name").fetchall()
        if not r[0].startswith("sqlite_")
    ]
    return {t: int(conn.execute(f'SELECT COUNT(*) FROM "{t}"').fetchone()[0]) for t in tables}


def has_table(conn: sqlite3.Connection, name: str) -> bool:
    return conn.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name=?", (name,)).fetchone() is not None


def table_columns(conn: sqlite3.Connection, name: str) -> set[str]:
    return {r[1] for r in conn.execute(f'PRAGMA table_info("{name}")').fetchall()}


def collect_dir(root: Path) -> dict[str, dict]:
    """按角色收集三库；返回 role -> {path: schema, counts, lastMigration}。"""
    candidates = {
        "config": [root / "scada.db", root / "config.db", root / "config" / "scada.db", root / "config" / "config.db"],
        "runtime": [root / "runtime.db", root / "runtime" / "runtime.db"],
    }
    history = sorted((root / "history").glob("*.db")) if (root / "history").is_dir() else []
    result: dict[str, dict] = {}
    for role, paths in candidates.items():
        for p in paths:
            if p.is_file():
                result[role] = inspect_db(p)
                break
    for p in history:
        result[f"history/{p.name}"] = inspect_db(p)
    return result


def inspect_db(path: Path) -> dict:
    conn = sqlite3.connect(f"file:{path}?mode=ro", uri=True)
    try:
        integrity = conn.execute("PRAGMA integrity_check").fetchone()[0]
        migrations = []
        if has_table(conn, "__EFMigrationsHistory"):
            migrations = [r[0] for r in conn.execute(
                "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId"
            ).fetchall()]
        return {
            "path": str(path),
            "integrityCheck": integrity,
            "lastMigration": migrations[-1] if migrations else None,
            "migrations": migrations,
            "schema": read_schema(conn),
            "counts": read_counts(conn),
        }
    finally:
        conn.close()


def load_before(source: Path) -> dict[str, dict]:
    if source.is_dir():
        return collect_dir(source)
    if source.is_file() and zipfile.is_zipfile(source):
        with tempfile.TemporaryDirectory() as tmp:
            tmpdir = Path(tmp)
            with zipfile.ZipFile(source) as zf:
                for name in zf.namelist():
                    if name.endswith(".db"):
                        target = tmpdir / name
                        target.parent.mkdir(parents=True, exist_ok=True)
                        target.write_bytes(zf.read(name))
            return collect_dir(tmpdir)
    raise ValueError(f"升级前样本必须是目录或 zip：{source}")


def check_relations(after: dict[str, dict]) -> list[dict]:
    problems: list[dict] = []
    conns = {}
    try:
        for role, info in after.items():
            if role.startswith("history/"):
                continue
            conns[role] = sqlite3.connect(f"file:{info['path']}?mode=ro", uri=True)
        for role, child, col, parent, parent_col in RELATIONS:
            conn = conns.get(role)
            if conn is None or not has_table(conn, child):
                continue
            if col not in table_columns(conn, child):
                continue
            if parent is None:
                orphans = conn.execute(
                    f'SELECT COUNT(*) FROM "{child}" WHERE "{col}" IS NULL OR "{col}" = 0'
                ).fetchone()[0]
            else:
                if not has_table(conn, parent) or parent_col not in table_columns(conn, parent):
                    problems.append({"relation": f"{role}.{child}.{col}->{parent}.{parent_col}", "reason": "父表或父列缺失"})
                    continue
                orphans = conn.execute(
                    f'SELECT COUNT(*) FROM "{child}" c LEFT JOIN "{parent}" p ON c."{col}" = p."{parent_col}" '
                    f'WHERE c."{col}" IS NOT NULL AND p."{parent_col}" IS NULL'
                ).fetchone()[0]
            if orphans:
                problems.append({"relation": f"{role}.{child}.{col}->{parent or '非空'}", "orphans": int(orphans)})
    finally:
        for conn in conns.values():
            conn.close()
    return problems


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--before", required=True, help="升级前真实版本脱敏样本（目录或 zip）")
    parser.add_argument("--after", required=True, help="升级后/恢复后的三库目录")
    parser.add_argument("--journal", required=True, help="upgrade-journal.json")
    parser.add_argument("--backup-root", default="", help="备份根目录（默认取 journal 所在目录）")
    parser.add_argument("--rollback-report", default="", help="失败回滚演练报告 JSON（含 rollbackDurationSeconds）")
    parser.add_argument("--restart-report", default="", help="恢复后再次启动报告 JSON")
    parser.add_argument("--max-rollback-seconds", type=int, default=300)
    parser.add_argument("--out", default="", help="输出结构化报告路径")
    args = parser.parse_args()

    errors: list[str] = []
    before = load_before(Path(args.before))
    after = collect_dir(Path(args.after))
    journal_path = Path(args.journal)
    journal = json.loads(journal_path.read_text(encoding="utf-8"))

    if journal.get("Status") != "Completed" and journal.get("status") != "completed":
        errors.append("升级日志状态不是 Completed")
    rpo = journal.get("RpoSeconds", journal.get("rpoSeconds"))
    if rpo != 0:
        errors.append(f"升级 RPO 不是 0：{rpo}")

    backup_root = Path(args.backup_root) if args.backup_root else journal_path.parent
    backups = journal.get("Backups", journal.get("backups", []))
    if not backups:
        errors.append("升级日志缺少迁移前备份记录")
    for backup in backups:
        if not backup.get("Verified", backup.get("verified")):
            errors.append(f"迁移前备份未通过完整性校验：{backup.get('BackupPath', backup.get('backupPath'))}")
            continue
        bp = Path(backup.get("BackupPath", backup.get("backupPath", "")))
        if not bp.is_absolute():
            bp = backup_root / bp.name
        if not bp.is_file():
            errors.append(f"迁移前备份文件不存在：{bp}")
            continue
        expected = backup.get("Sha256", backup.get("sha256"))
        if expected and sha256_file(bp) != expected:
            errors.append(f"迁移前备份 SHA-256 不一致：{bp}")

    schema_findings = []
    for role, b in before.items():
        a = after.get(role)
        if a is None:
            errors.append(f"升级后缺少库：{role}")
            continue
        if a["integrityCheck"] != "ok":
            errors.append(f"升级后库完整性检查失败：{a['path']}")
        if not a["lastMigration"] or (b["lastMigration"] and a["lastMigration"] < b["lastMigration"]):
            errors.append(f"{role} 升级后末迁移未前进：{b['lastMigration']} -> {a['lastMigration']}")
        for kind in ("indexes", "triggers", "defaults"):
            for key, sql in b["schema"][kind].items():
                if key not in a["schema"][kind]:
                    schema_findings.append({"role": role, "kind": kind, "name": key, "issue": "升级后丢失"})
                elif a["schema"][kind][key] != sql:
                    schema_findings.append({"role": role, "kind": kind, "name": key, "issue": "升级后定义被改写"})
        for table, count in b["counts"].items():
            if table == "__EFMigrationsHistory":
                continue
            after_count = a["counts"].get(table)
            if after_count is None:
                schema_findings.append({"role": role, "kind": "table", "name": table, "issue": "升级后表丢失"})
            elif after_count < count:
                schema_findings.append({"role": role, "kind": "rowCount", "name": table,
                                        "issue": f"记录数减少 {count} -> {after_count}"})
    errors.extend(f"{f['role']} {f['kind']} {f['name']}：{f['issue']}" for f in schema_findings)

    relation_problems = check_relations(after)
    errors.extend(f"关键业务关系异常 {p['relation']}：{p.get('orphans', p.get('reason'))}" for p in relation_problems)

    rollback_verified = False
    rollback_seconds = None
    if args.rollback_report:
        rb = json.loads(Path(args.rollback_report).read_text(encoding="utf-8"))
        rollback_seconds = rb.get("rollbackDurationSeconds", rb.get("rollbackSeconds"))
        if rb.get("restored") is not True:
            errors.append("失败回滚报告未确认 restored=true")
        if not isinstance(rollback_seconds, (int, float)) or rollback_seconds > args.max_rollback_seconds:
            errors.append(f"自动回滚耗时未满足 ≤{args.max_rollback_seconds} 秒：{rollback_seconds}")
        else:
            rollback_verified = True
    else:
        errors.append("缺少升级失败自动回滚演练报告（--rollback-report），无法验证回滚耗时 ≤5 分钟")

    restart_verified = False
    if args.restart_report:
        rs = json.loads(Path(args.restart_report).read_text(encoding="utf-8"))
        status = rs.get("Status", rs.get("status"))
        pending = rs.get("PendingMigrations", rs.get("pendingMigrations"))
        applied = rs.get("AppliedMigrations", rs.get("appliedMigrations"))
        if status != "completed" or pending != 0 or applied != 0:
            errors.append(f"恢复后再次启动不满足幂等：status={status}, pending={pending}, applied={applied}")
        else:
            restart_verified = True
    else:
        errors.append("缺少恢复后再次启动报告（--restart-report）")

    report = {
        "schemaVersion": 1,
        "generatedAtUtc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "before": {k: {"lastMigration": v["lastMigration"], "counts": v["counts"]} for k, v in before.items()},
        "after": {k: {"lastMigration": v["lastMigration"], "counts": v["counts"]} for k, v in after.items()},
        "rpoSeconds": rpo,
        "rollbackDurationSeconds": rollback_seconds,
        "rollbackVerified": rollback_verified,
        "restartVerified": restart_verified,
        "schemaFindings": schema_findings,
        "relationProblems": relation_problems,
        "passed": len(errors) == 0,
        "errors": errors,
    }
    if args.out:
        out = Path(args.out)
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    if errors:
        print("[schema-drill] 失败：", file=sys.stderr)
        for e in errors:
            print("  - " + e, file=sys.stderr)
        return 1
    print(f"[schema-drill] 通过：{len(before)} 个库索引/默认值/触发器/记录数/关键业务关系齐全，RPO=0，自动回滚 {rollback_seconds}s ≤ {args.max_rollback_seconds}s，恢复后再次启动幂等。")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
