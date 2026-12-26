#!/usr/bin/env python3
"""Build industry template packs from the unified template source layout.

Each template folder may contain:
  template.json      metadata, parameter definitions, section file map and attachments
  devices/, tags/, alarms/, screens/, reports/, recipes/, simulation/, acceptance/
  README.md

`template.json` is the single source of truth. Running this tool loads every section
file into payload.json, inlines attachments, computes the checksum with the same
serialization the server uses, and writes manifest.json + <packId>-<version>.scadapack.
Legacy packs without template.json (manifest.json + payload.json only) still build.

Before anything is written, every template folder is checked by `validate.py`
(JSON Schema, duplicate IDs, bindings, references, placeholders, versions, attachments,
uninstall/restore closure). A template with validation errors is never packaged and the
complete error list is printed. `--all` validates all templates first, so one bad template
blocks the whole build and leaves existing artifacts untouched.

Usage:
  python tools/industry-pack/build.py packs/test-bench
  python tools/industry-pack/build.py --all [packs]
  python tools/industry-pack/build.py --verify packs/test-bench
"""
from __future__ import annotations

import argparse
import hashlib
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import validate as template_validator  # noqa: E402  (same-folder static validator)

REQUIRED = ("format", "packId", "name", "version", "schemaVersion", "source")


class TemplateValidationError(ValueError):
    """Raised when one or more template sources fail static validation."""

    def __init__(self, reports: list):
        self.reports = reports
        lines: list[str] = []
        for report in reports:
            lines.append(f"模板校验失败，拒绝打包：{template_validator._display_path(report.folder)}")
            for message in report.errors:
                lines.append(f"  - {message}")
        super().__init__("\n".join(lines))

TEMPLATE_DIRS = ("devices", "tags", "alarms", "screens", "reports", "recipes", "simulation", "acceptance")
PREFERRED_ORDER = (
    "test-bench", "vacuum-cleaner-test", "assembly-line", "vision-inspection",
    "tightening", "leak-test", "burn-in-test", "pump-station",
)


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8"))


def write_json(path: Path, value) -> None:
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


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


def load_template(folder: Path) -> tuple[dict, dict]:
    """Build (manifest, payload) from template.json + section files."""
    template = read_json(folder / "template.json")
    problems = [key for key in REQUIRED if key not in template]
    if problems:
        raise ValueError("template.json 缺少字段：" + ", ".join(problems))
    sections: dict[str, list] = {}
    for section, source in (template.get("sections") or {}).items():
        files = source if isinstance(source, list) else [source]
        items: list = []
        for relative in files:
            path = (folder / relative).resolve()
            if not path.is_file() or folder.resolve() not in path.parents:
                raise ValueError(f"分区文件不存在或超出模板目录：{relative}")
            loaded = read_json(path)
            if isinstance(loaded, dict) and "items" in loaded:
                loaded = loaded["items"]
            if not isinstance(loaded, list):
                raise ValueError(f"分区文件须为 JSON 数组：{relative}")
            items.extend(loaded)
        if items:
            sections[section] = items
    # Keep the exact property order of the server's ProjectPackage so the checksum matches.
    payload = {
        "format": 1,
        "product": "Scada",
        "exportedTs": 0,
        "exportedBy": "",
        "partial": False,
        "sections": sections,
    }
    manifest = {
        "format": template.get("format", 1),
        "packId": template["packId"],
        "name": template["name"],
        "version": template["version"],
        "schemaVersion": template.get("schemaVersion", 1),
        "minProductVersion": template.get("minProductVersion", "2026.12"),
        "source": template["source"],
        "industry": template.get("industry", ""),
        "description": template.get("description", ""),
        "parameters": template.get("parameters", []),
        "dependencies": template.get("dependencies", []),
        "attachments": template.get("attachments", []),
        "checksum": "",
    }
    if "lifecycle" in template:
        manifest["lifecycle"] = template["lifecycle"]
    return manifest, payload


def checksum(payload: dict) -> str:
    """SHA-256 over the compact JSON text System.Text.Json writes for ProjectPackage."""
    ordered = {
        "format": payload.get("format", 1),
        "product": payload.get("product", "Scada"),
        "exportedTs": payload.get("exportedTs", 0),
        "exportedBy": payload.get("exportedBy", ""),
        "partial": payload.get("partial", False),
        "sections": payload.get("sections", {}),
    }
    text = json.dumps(ordered, ensure_ascii=False, separators=(",", ":"))
    return hashlib.sha256(text.encode("utf-8")).hexdigest().upper()


def validate_manifest(manifest: dict) -> None:
    missing = [key for key in REQUIRED if key not in manifest]
    if missing:
        raise ValueError("缺少字段：" + ", ".join(missing))
    if not str(manifest["packId"]).replace("-", "").isalnum() or not str(manifest["packId"]).islower():
        raise ValueError("packId 须为小写字母、数字或连字符")
    if len(str(manifest["version"]).split(".")) != 3:
        raise ValueError("version 须为 x.y.z")
    source = str(manifest["source"])
    marker = source.rfind("@")
    if marker <= 1 or source[marker + 1:] != str(manifest["version"]):
        raise ValueError("source 须为 <来源>/<名称>@<version>，且版本与 manifest.version 一致")


def validate_template_layout(folder: Path, template: dict) -> None:
    missing = [name for name in TEMPLATE_DIRS if not (folder / name).is_dir()]
    if missing:
        raise ValueError("模板缺少统一目录：" + ", ".join(missing) + "；另需 README.md")
    if not (folder / "README.md").is_file():
        raise ValueError("模板缺少 README.md")
    keys = {p.get("key") for p in template.get("parameters", []) if isinstance(p, dict)}
    for required in ("deviceIp", "plcAddress", "tagPrefix", "stationName", "productModel"):
        if required not in keys:
            raise ValueError(f"template.json 缺少标准参数定义：{required}")


def build(folder: Path, out: Path | None = None, verify: bool = False, *, _validation_report=None) -> dict:
    folder = folder.resolve()
    template_path = folder / "template.json"
    if template_path.exists():
        report = _validation_report or template_validator.validate_folder(folder)
        if not report.valid:
            raise TemplateValidationError([report])
        for warning in report.warnings:
            print(f"警告：{warning}", file=sys.stderr)
        template = read_json(template_path)
        manifest, payload = load_template(folder)
    else:
        manifest_path, payload_path = folder / "manifest.json", folder / "payload.json"
        if not manifest_path.exists() or not payload_path.exists():
            raise ValueError("manifest.json 或 payload.json 不存在")
        manifest = read_json(manifest_path)
        payload = read_json(payload_path)
        manifest.pop("payload", None)
    validate_manifest(manifest)
    load_attachments(folder, manifest)
    manifest["checksum"] = checksum(payload)
    manifest["payload"] = payload
    if verify:
        return manifest
    if template_path.exists():
        write_json(folder / "payload.json", payload)
        write_json(folder / "manifest.json", manifest)
    target = out or (folder / f"{manifest['packId']}-{manifest['version']}.scadapack")
    write_json(target, manifest)
    print(f"写出 {target}（{target.stat().st_size} bytes，checksum={manifest['checksum'][:16]}…）")
    return manifest


def build_all(root: Path) -> int:
    folders = sorted(p for p in root.iterdir() if p.is_dir() and (p / "template.json").exists())
    # Validate every template before writing any artifact, so a broken template cannot slip into the built-in index
    # and cannot partially rebuild the other templates.
    reports = [(folder, template_validator.validate_folder(folder)) for folder in folders]
    failures = [report for _, report in reports if not report.valid]
    if failures:
        raise TemplateValidationError(failures)
    built: list[dict] = []
    for folder, report in reports:
        for warning in report.warnings:
            print(f"警告：{warning}", file=sys.stderr)
        manifest = build(folder, _validation_report=report)
        built.append(manifest)
    def order(item: dict) -> tuple[int, str]:
        pack_id = item["packId"]
        return (PREFERRED_ORDER.index(pack_id) if pack_id in PREFERRED_ORDER else len(PREFERRED_ORDER), pack_id)
    built.sort(key=order)
    index = root / "builtin-index.json"
    write_json(index, built)
    print(f"写出 {index}（{len(built)} 个内置行业模板）")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path, nargs="?")
    parser.add_argument("-o", "--out", type=Path)
    parser.add_argument("--all", action="store_true", help="build every template folder under packs and write builtin-index.json")
    parser.add_argument("--verify", action="store_true", help="verify a pack without writing")
    args = parser.parse_args()
    try:
        if args.all:
            root = (args.folder or Path(__file__).resolve().parents[2] / "packs").resolve()
            return build_all(root)
        if not args.folder:
            parser.error("需要模板目录，或使用 --all")
        manifest = build(args.folder, args.out, args.verify)
        if args.verify:
            print(f"校验通过：{manifest['packId']} {manifest['version']}，来源 {manifest['source']}，"
                  f"{len(manifest.get('attachments', []))} 个附件，checksum={manifest['checksum'][:16]}…")
        return 0
    except (OSError, ValueError, json.JSONDecodeError) as ex:
        print(str(ex), file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())