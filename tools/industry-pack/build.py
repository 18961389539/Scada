#!/usr/bin/env python3
"""Build a .scadapack from manifest.json + payload.json.

The checksum is SHA-256 over the canonical payload text written by this tool.
The server also accepts packs with an empty checksum for local development.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import sys
from pathlib import Path

REQUIRED = ("format", "packId", "name", "version", "schemaVersion", "payload")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path)
    parser.add_argument("-o", "--out", type=Path)
    args = parser.parse_args()
    manifest_path = args.folder / "manifest.json"
    payload_path = args.folder / "payload.json"
    if not manifest_path.exists() or not payload_path.exists():
        print("manifest.json 或 payload.json 不存在", file=sys.stderr)
        return 1
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    payload = json.loads(payload_path.read_text(encoding="utf-8"))
    missing = [key for key in REQUIRED if key not in manifest and key != "payload"]
    if missing:
        print("缺少字段：" + ", ".join(missing), file=sys.stderr)
        return 1
    if not str(manifest["packId"]).replace("-", "").isalnum() or not str(manifest["packId"]).islower():
        print("packId 须为小写字母、数字或连字符", file=sys.stderr)
        return 1
    if len(str(manifest["version"]).split(".")) != 3:
        print("version 须为 x.y.z", file=sys.stderr)
        return 1
    canonical = json.dumps(payload, ensure_ascii=False, separators=(",", ":"), sort_keys=True)
    manifest["checksum"] = hashlib.sha256(canonical.encode("utf-8")).hexdigest().upper()
    manifest["payload"] = payload
    out = args.out or (args.folder / f"{manifest['packId']}-{manifest['version']}.scadapack")
    out.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"写出 {out}（{out.stat().st_size} bytes，checksum={manifest['checksum'][:16]}…）")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())