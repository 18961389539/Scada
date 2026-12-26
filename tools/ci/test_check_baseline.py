#!/usr/bin/env python3
"""check-baseline.py 的正负向自测。"""
from __future__ import annotations

import json
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "tools/ci/check-baseline.py"
REQUIRED = [
    "docs/architecture.md",
    "docs/roadmap.md",
    "docs/quality/landing-plan-2026-12-25.md",
    "docs/quality/migration-baseline.md",
    "docs/quality/b2-frontend-build-acceptance-2026-12-25.md",
    "docs/quality/b5-endurance-acceptance-2026-12-25.md",
]


def write(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def fixture(root: Path, commit: str = "d8379bd") -> None:
    write(
        root / "global.json",
        json.dumps({"sdk": {"version": "10.0.302", "rollForward": "latestPatch"}}),
    )
    write(
        root / "build-info.json",
        json.dumps(
            {
                "product": "Scada",
                "version": "0.1.0",
                "commit": commit,
                "buildTime": "2026-12-25T23:18:00+08:00",
                "sdk": "10.0.302",
                "schema": {"config": "31", "runtime": "31", "history": "1"},
            }
        ),
    )
    write(
        root / "tools/migration-baseline/manifest.json",
        json.dumps(
            {
                "contexts": {
                    "Config": {"count": 31},
                    "Runtime": {"count": 31},
                    "History": {"count": 1},
                }
            }
        ),
    )
    for relative in REQUIRED:
        write(root / relative, f"# 基线文档\n\n> 当前基线：`main@{commit}`\n")


def run(root: Path) -> subprocess.CompletedProcess[str]:
    import os

    return subprocess.run(
        [sys.executable, str(SCRIPT), "--root", str(root)],
        text=True,
        encoding="utf-8",
        errors="replace",
        capture_output=True,
        check=False,
        env={**os.environ, "PYTHONUTF8": "1", "PYTHONIOENCODING": "utf-8"},
    )


def main() -> int:
    with tempfile.TemporaryDirectory(prefix="scada-baseline-test-") as directory:
        root = Path(directory)
        fixture(root)
        passed = run(root)
        assert passed.returncode == 0, passed.stderr

        write(root / "docs/quality/gate.md", "> 基线：`main@631332e`。\n")
        failed = run(root)
        assert failed.returncode != 0, "过期基线提交必须被拒绝"
        assert "631332e" in failed.stderr and "d8379bd" in failed.stderr, failed.stderr

        write(
            root / "docs/quality/old-acceptance.md",
            "> 历史验收时点基线：`main@631332e`。\n\n本记录为历史证据，不代表当前基线。\n",
        )
        write(root / "docs/quality/gate.md", "> 当前基线：`main@d8379bd`。\n")
        historical = run(root)
        assert historical.returncode == 0, historical.stderr

        info = json.loads((root / "build-info.json").read_text(encoding="utf-8"))
        info["schema"]["runtime"] = "30"
        write(root / "build-info.json", json.dumps(info))
        schema_failed = run(root)
        assert schema_failed.returncode != 0 and "schema.runtime" in schema_failed.stderr, schema_failed.stderr

        info["schema"]["runtime"] = "31"
        info["sdk"] = "10.0.999"
        write(root / "build-info.json", json.dumps(info))
        sdk_failed = run(root)
        assert sdk_failed.returncode != 0 and "sdk=10.0.999" in sdk_failed.stderr, sdk_failed.stderr

    print("[baseline-test] 通过：当前基线通过、过期提交被拒绝、历史记录不误报、schema 漂移与 SDK 漂移被拒绝。")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
