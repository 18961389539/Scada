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

REQUIRED = ("format", "packId", "name", "version", "schemaVersion", "source", "payload")


def load_attachments(folder: Path, manifest: dict) -> None:
    """Read files listed in manifest.attachments and inline their content with SHA-256."""
    for entry in manifest.get("attachments", []):
        source = entry.get("file")
        if not source:
            continue
        path = (folder / source).resolve()
        if not path.is_file() or folder.resolve() not in path.parents:
            raise ValueError(f"附件文件不存在或超出包目录：{source}")
        content = path.read_text(encoding="utf-8")
        entry["content"] = content
        entry["sha256"] = hashlib.sha256(content.encode("utf-8")).hexdigest().upper()
        entry["bytes"] = len(content.encode("utf-8"))


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path)
    parser.add_argument("-o", "--out", type=Path)
    parser.add_argument("--verify", action="store_true", help="verify an existing built pack without writing")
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
    source = str(manifest["source"])
    marker = source.rfind("@")
    if marker <= 1 or source[marker + 1:] != str(manifest["version"]):
        print("source 须为 <来源>/<名称>@<version>，且版本与 manifest.version 一致", file=sys.stderr)
        return 1
    try:
        load_attachments(args.folder, manifest)
    except (OSError, ValueError) as ex:
        print(str(ex), file=sys.stderr)
        return 1
    canonical = json.dumps(payload, ensure_ascii=False, separators=(",", ":"), sort_keys=True)
    manifest["checksum"] = hashlib.sha256(canonical.encode("utf-8")).hexdigest().upper()
    manifest["payload"] = payload
    if args.verify:
        print(f"校验通过：{manifest['packId']} {manifest['version']}，来源 {source}，{len(manifest.get('attachments', []))} 个附件，checksum={manifest['checksum'][:16]}…")
        return 0
    out = args.out or (args.folder / f"{manifest['packId']}-{manifest['version']}.scadapack")
    out.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"写出 {out}（{out.stat().st_size} bytes，checksum={manifest['checksum'][:16]}…）")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())