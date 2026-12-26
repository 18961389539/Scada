#!/usr/bin/env python3
"""统一构建信息与文档基线门禁。

1. 校验根目录 build-info.json 与迁移清单的三库 schema 条数一致、sdk 与 global.json 一致；
2. 扫描文档中的当前基线提交号，与 build-info.json 的 commit 不一致即失败；
3. 明确标注为历史验收时点/历史记录的文档可保留旧提交号，但不会被当成当前基线。
"""
from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
from pathlib import Path

for stream in (sys.stdout, sys.stderr):
    if hasattr(stream, "reconfigure"):
        stream.reconfigure(encoding="utf-8", errors="replace")

ROOT = Path(__file__).resolve().parents[2]
COMMIT_RE = r"[0-9a-fA-F]{7,40}"
MAIN_REF = re.compile(rf"`?main`?\s*@\s*`?({COMMIT_RE})`?", re.IGNORECASE)
COMMIT_CONTEXT = [
    re.compile(rf"基线[^\n]{{0,36}}?`?({COMMIT_RE})`?"),
    re.compile(rf"(?:提交号|commit)\s*(?:[:=：]|为|指向)?\s*`?({COMMIT_RE})`?", re.IGNORECASE),
    re.compile(rf"源码基线[^\n]{{0,24}}?`?({COMMIT_RE})`?"),
]
HISTORICAL_FILE_MARKERS = ("历史验收时点基线", "历史记录（不参与当前基线）", "baseline-history")
HISTORICAL_CONTEXT = ("历史", "当时", "验收时点", "评估时点", "测量时", "原始记录")
REQUIRED_BASELINE_DOCS = (
    "docs/architecture.md",
    "docs/roadmap.md",
    "docs/quality/landing-plan-2026-12-25.md",
    "docs/quality/migration-baseline.md",
    "docs/quality/b2-frontend-build-acceptance-2026-12-25.md",
    "docs/quality/b5-endurance-acceptance-2026-12-25.md",
)


def is_commit_token(value: str) -> bool:
    return 7 <= len(value) <= 40 and all(ch in "0123456789abcdefABCDEF" for ch in value) and any(
        ch in "abcdefABCDEF" for ch in value
    )


def load_json(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8"))


def load_migration_manifest(root: Path, baseline_commit: str) -> dict:
    """优先读取基线提交自身的迁移清单，避免把未提交的新迁移误判为旧基线漂移。"""
    if re.fullmatch(COMMIT_RE, baseline_commit) and (root / ".git").exists():
        try:
            raw = subprocess.check_output(
                ["git", "-C", str(root), "show", f"{baseline_commit}:tools/migration-baseline/manifest.json"],
                stderr=subprocess.DEVNULL,
                text=True,
                encoding="utf-8",
            )
            return json.loads(raw)
        except Exception:  # noqa: BLE001 - 浅克隆/单提交检出时回退到工作树清单
            pass
    return load_json(root / "tools/migration-baseline/manifest.json")


def validate_build_info(root: Path, errors: list[str]) -> dict | None:
    path = root / "build-info.json"
    if not path.is_file():
        errors.append("缺少 build-info.json（统一构建信息）")
        return None
    try:
        info = load_json(path)
    except Exception as exc:  # noqa: BLE001 - 命令行门禁需要汇总可读错误
        errors.append(f"build-info.json 无法解析：{exc}")
        return None

    for field in ("product", "version", "commit", "buildTime"):
        if not isinstance(info.get(field), str) or not info[field].strip():
            errors.append(f"build-info.json 缺少 {field}")
    commit = info.get("commit", "")
    if not isinstance(commit, str) or not re.fullmatch(COMMIT_RE, commit):
        errors.append("build-info.json 的 commit 必须是 7-40 位十六进制提交号")
    try:
        from datetime import datetime
        datetime.fromisoformat(info.get("buildTime", "").replace("Z", "+00:00"))
    except Exception:  # noqa: BLE001
        errors.append("build-info.json 的 buildTime 必须是 ISO 8601 时间")

    sdk_path = root / "global.json"
    if not sdk_path.is_file():
        errors.append("缺少 global.json（无法校验 build-info.json 的 sdk）")
    else:
        try:
            expected_sdk = str(load_json(sdk_path).get("sdk", {}).get("version", "")).strip()
            if not expected_sdk:
                errors.append("global.json 缺少 sdk.version")
            elif info.get("sdk") != expected_sdk:
                errors.append(
                    f"build-info.json sdk={info.get('sdk') or '(缺失)'} 与 global.json ({expected_sdk}) 不一致"
                )
        except Exception as exc:  # noqa: BLE001
            errors.append(f"global.json 无法解析：{exc}")

    manifest_path = root / "tools/migration-baseline/manifest.json"
    if not manifest_path.is_file():
        errors.append("缺少 tools/migration-baseline/manifest.json")
        return info
    try:
        # 以当前工作树迁移清单为准；CI 检出提交后工作树与该提交一致，本地未提交迁移需先同步 build-info。
        manifest = load_json(manifest_path)
        schema = info.get("schema") or {}
        for key, context in (("config", "Config"), ("runtime", "Runtime"), ("history", "History")):
            declared = str(schema.get(key, ""))
            actual = str(manifest["contexts"][context]["count"])
            if declared != actual:
                errors.append(
                    f"build-info.json schema.{key}={declared or '(空)'} 与迁移清单 {actual} 不一致"
                )
    except Exception as exc:  # noqa: BLE001
        errors.append(f"无法校验迁移清单 schema：{exc}")
    return info


def mark_historical_file(text: str) -> bool:
    head = "\n".join(text.splitlines()[:20])
    return any(marker in head for marker in HISTORICAL_FILE_MARKERS)


def context_is_historical(line: str, start: int, end: int) -> bool:
    window = line[max(0, start - 48) : min(len(line), end + 48)]
    return any(marker in window for marker in HISTORICAL_CONTEXT)


def collect_baseline_tokens(line: str) -> list[re.Match[str]]:
    found: list[re.Match[str]] = []
    seen: set[tuple[int, int]] = set()
    patterns = [MAIN_REF, *COMMIT_CONTEXT] if "基线" in line or "main" in line.lower() else [*COMMIT_CONTEXT]
    for pattern in patterns:
        for match in pattern.finditer(line):
            token = match.group(1)
            if not is_commit_token(token):
                continue
            span = match.span(1)
            if span not in seen:
                seen.add(span)
                found.append(match)
    return sorted(found, key=lambda match: match.start(1))


def scan_docs(root: Path, canonical: str, errors: list[str]) -> list[str]:
    docs_root = root / "docs"
    scanned: list[str] = []
    if not docs_root.is_dir():
        errors.append("缺少 docs 目录")
        return scanned
    canonical_lower = canonical.lower()
    for path in sorted(docs_root.rglob("*.md")):
        relative = path.relative_to(root).as_posix()
        if "/drills/" in f"/{relative}" or relative.endswith("ci-failure-triage.md"):
            # 归档演练与历史故障分诊报告不是当前基线声明。
            continue
        scanned.append(relative)
        text = path.read_text(encoding="utf-8")
        if mark_historical_file(text):
            continue
        for line_number, line in enumerate(text.splitlines(), start=1):
            for match in collect_baseline_tokens(line):
                token = match.group(1)
                if token.lower().startswith(canonical_lower):
                    continue
                if context_is_historical(line, *match.span(1)):
                    continue
                errors.append(
                    f"{relative}:{line_number} 引用了过期基线提交 {token}（当前统一基线为 {canonical}）"
                )

    for relative in REQUIRED_BASELINE_DOCS:
        path = root / relative
        if not path.is_file():
            errors.append(f"缺少基线文档：{relative}")
            continue
        if canonical_lower not in path.read_text(encoding="utf-8").lower():
            errors.append(f"{relative} 未声明当前统一基线提交 {canonical}")
    return scanned


def scan_baseline_json(root: Path, canonical: str, errors: list[str]) -> None:
    path = root / "docs/quality/endurance/baseline-freeze.json"
    if not path.is_file():
        return
    try:
        commit = str(load_json(path).get("commit", ""))
        if not commit.lower().startswith(canonical.lower()):
            errors.append(
                f"docs/quality/endurance/baseline-freeze.json 的 commit={commit or '(空)'} 与统一基线 {canonical} 不一致"
            )
    except Exception as exc:  # noqa: BLE001
        errors.append(f"baseline-freeze.json 无法解析：{exc}")


def check(root: Path) -> tuple[list[str], dict | None, list[str]]:
    errors: list[str] = []
    info = validate_build_info(root, errors)
    scanned: list[str] = []
    if info and isinstance(info.get("commit"), str):
        canonical = info["commit"]
        scanned = scan_docs(root, canonical, errors)
        scan_baseline_json(root, canonical, errors)
    return errors, info, scanned


def main() -> int:
    parser = argparse.ArgumentParser(description="校验统一构建信息、迁移 schema 与文档基线提交")
    parser.add_argument("--root", type=Path, default=ROOT, help="仓库根目录（默认自动定位）")
    args = parser.parse_args()
    root = args.root.resolve()
    errors, info, scanned = check(root)
    if errors:
        print("[baseline] 失败：", file=sys.stderr)
        for error in errors:
            print(f"  - {error}", file=sys.stderr)
        print("  修复：更新文档当前基线指向 build-info.json 的 commit；历史记录须明确标注“历史验收时点基线”或“历史记录”。", file=sys.stderr)
        return 1
    assert info is not None
    print(
        f"[baseline] 通过：{info['product']} {info['version']} @ {info['commit']}，"
        f"schema {info['schema']['config']}/{info['schema']['runtime']}/{info['schema']['history']}，"
        f"扫描 {len(scanned)} 份文档"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
