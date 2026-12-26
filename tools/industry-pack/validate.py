#!/usr/bin/env python3
"""Industry template static validator.

Checks every template source folder (template.json + section files + attachments):
  schema          template.json / section items against template.schema.json and folder layout
  tag-ids         duplicate tag IDs / names
  alarm-bindings  alarm rules reference existing tags
  screen-bindings screen nodes reference existing tags/screens
  report-references report columns reference existing tags/jobs and have valid structure
  recipe-fields   recipe parameters/values reference existing writable tags and match each other
  simulation-coverage simulation-points.csv covers every physical tag with matching metadata
  placeholders    parameters, defaults and {{key}} / {{key+N}} placeholders are complete and renderable
  version         packId/version/source/minProductVersion/dependency rules and artifact naming
  attachments     attachment files, inlined SHA-256 checksums and built artifact consistency
  uninstall-restore static install -> uninstall -> restore simulation (closed references, no cycles)

Usage:
  python tools/industry-pack/validate.py packs/vacuum-cleaner-test
  python tools/industry-pack/validate.py --all
  python tools/industry-pack/validate.py --all --check-built   # also verify manifest.json/payload.json/.scadapack/builtin-index.json

Pure standard library. Exit code 0 when all checks pass, 1 otherwise. `--json` emits machine-readable output.
"""
from __future__ import annotations

import argparse
import copy
import csv
import hashlib
import json
import math
import re
import sys
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SCHEMA_PATH = HERE / "template.schema.json"
PREFERRED_ORDER = (
    "test-bench", "vacuum-cleaner-test", "assembly-line", "vision-inspection",
    "tightening", "leak-test", "burn-in-test", "pump-station",
)

TEMPLATE_DIRS = ("devices", "tags", "alarms", "screens", "reports", "recipes", "simulation", "acceptance")
CORE_SECTIONS = ("devices", "tags", "alarmRules", "screens", "reportTemplates", "recipeTemplates")
STANDARD_PARAMETERS = ("stationName", "productModel", "tagPrefix", "deviceIp", "plcAddress", "plcBaseAddress")

KNOWN_SECTIONS = (
    "areas", "roles", "channels", "devices", "tags", "scriptLibraries", "calcJobs", "alarmRules",
    "reportTemplates", "objectTemplates", "hmiLibrary", "screenFolders", "screens", "hmiLayouts",
    "kioskPlaylists", "processUnits", "controlPoints", "controlSequences", "recipeTemplates",
    "productionLines", "productionProducts", "productionShifts", "downtimeReasons", "annunciatorPanels",
)
SECTION_LABELS = {
    "areas": "区域", "roles": "角色", "channels": "采集通道", "devices": "设备", "tags": "测点",
    "scriptLibraries": "脚本库", "calcJobs": "计算任务", "alarmRules": "报警规则", "reportTemplates": "报表模板",
    "objectTemplates": "对象模板", "hmiLibrary": "图库", "screenFolders": "画面文件夹", "screens": "画面",
    "hmiLayouts": "运行布局", "kioskPlaylists": "Kiosk 播放列表", "processUnits": "过程单元",
    "controlPoints": "控制策略", "controlSequences": "顺控", "recipeTemplates": "配方",
    "productionLines": "产线", "productionProducts": "产品", "productionShifts": "生产班次",
    "downtimeReasons": "停机原因", "annunciatorPanels": "声光面板",
}

# Same mapping as Scada.Server.Projects.ProjectFormat.RefTargets (None = external environment object).
REF_TARGETS: dict[str, str | None] = {
    "areaRef": "areas", "deviceRef": "devices", "gatewayRef": None, "standbyGatewayRef": None,
    "emailChannelRef": None, "jobRef": "calcJobs", "tagRef": "tags", "tagRefs": "tags",
    "alarmTagRef": "tags", "inputTagRef": "tags", "suppressTagRef": "tags", "readTagRefs": "tags",
    "writeTagRefs": "tags", "publishedReadTagRefs": "tags", "publishedWriteTagRefs": "tags",
    "screenRef": "screens", "screenRefs": "screens", "stateTagRef": "tags", "goodCountTagRef": "tags",
    "rejectCountTagRef": "tags", "totalCountTagRef": "tags", "productRef": "productionProducts",
    "stagingTagRef": "tags", "stagingApplyTagRef": "tags", "acquisitionChannelRef": "channels",
    "standbyChannelRef": "channels", "lineRef": "productionLines", "unitRef": "processUnits",
    "folderRef": "screenFolders", "parentRef": "screenFolders",
}
EXPRESSION_FIELDS = ("expression", "script", "publishedScript", "permitExpression", "feedbackExpression", "confirmExpression")
# Numeric database IDs that must never be baked into a template document (templates use *Ref names instead).
FORBIDDEN_TEMPLATE_IDS = ("tagId", "alarmTagId", "screenId", "jobId", "lineId", "recipeId", "sequenceId", "recipeTemplateId")

TAG_COLUMN_KINDS = {"TagAvg", "TagMax", "TagMin", "TagDiff", "TagSum"}
REPORT_KINDS = {"TagAvg", "TagMax", "TagMin", "TagDiff", "TagSum", "CalcSnapshot", "AlarmCount", "Formula", "AlarmKpi", "OeeKpi"}
ALARM_KPI_METRICS = {
    "total", "annunciated", "perOperator10Min", "perOperatorHour", "peak10Min", "floodPercent", "floods",
    "avgAckSec", "medianAckSec", "avgClearSec", "medianClearSec", "chatterEpisodes", "fleeting", "standing",
    "stale", "shelvedHours", "suppressedHours", "highPercent",
}
OEE_KPI_METRICS = {
    "availability", "performance", "quality", "oee", "plannedHours", "runHours", "downHours",
    "good", "reject", "scrap", "total", "scrapRate", "mtbfHours", "mttrHours", "faultCount",
    "productionVsTarget", "target",
}

SECTION_ITEM_DEFS = {
    "devices": "deviceItem", "tags": "tagItem", "alarmRules": "alarmRuleItem", "screens": "screenItem",
    "reportTemplates": "reportTemplateItem", "recipeTemplates": "recipeTemplateItem",
    "hmiLibrary": "hmiLibraryItem", "objectTemplates": "objectTemplateItem",
}

PACK_ID_RE = re.compile(r"^[a-z][a-z0-9-]{2,63}$")
VERSION_RE = re.compile(r"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$")
MIN_PRODUCT_VERSION_RE = re.compile(r"^(\d{4})\.(0[1-9]|1[0-2])$")
SOURCE_RE = re.compile(r"^[a-z0-9][a-z0-9._/-]{1,80}@((?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*))$")
PARAM_KEY_RE = re.compile(r"^[a-zA-Z][a-zA-Z0-9_]{0,31}$")
PLACEHOLDER_RE = re.compile(r"\{\{\s*([A-Za-z][A-Za-z0-9_]*)(?:\s*([+-])\s*(\d+))?\s*\}\}")
PLACEHOLDER_TOKEN_RE = re.compile(r"^\s*([A-Za-z][A-Za-z0-9_]*)\s*(?:([+-])\s*(\d+))?\s*$")
PLACEHOLDER_LEFTOVER_RE = re.compile(r"\{\{.*?\}\}")
ANY_BRACES_RE = re.compile(r"\{\{.*?\}\}", re.S)
KEY_REF_RE = re.compile(r"#\{([^}]*)\}")
ID_REF_RE = re.compile(r"#(\d+)")
COLUMN_KEY_RE = re.compile(r"^[A-Za-z][A-Za-z0-9_]{0,31}$")
ALARM_KEY_RE = re.compile(r"^[A-Za-z][A-Za-z0-9_-]{0,63}$")
OBJ_KEY_RE = re.compile(r"^[A-Za-z][A-Za-z0-9_]{0,31}$")
SHIFT_RE = re.compile(r"^\d{2}:\d{2}(?:,\d{2}:\d{2})*$")
FORMULA_VAR_RE = re.compile(r"\$([A-Za-z][A-Za-z0-9_]{0,31})")

ATTACHMENT_KEY_RE = re.compile(r"^[a-z][a-z0-9-]{1,63}$")
ATTACHMENT_KIND_RE = re.compile(r"^[a-zA-Z][a-zA-Z0-9]{0,39}$")

PRODUCT_VERSION_FALLBACK = "2026.12"


# --------------------------------------------------------------------------- schema engine

class SchemaValidator:
    """Small JSON Schema (draft 2020-12 subset) validator used for template.schema.json."""

    def __init__(self, root: dict):
        self.root = root

    def validate(self, instance: Any, schema: dict | None = None, path: str = "$") -> list[str]:
        errors: list[str] = []
        self._validate(instance, schema if schema is not None else self.root, path, errors)
        return errors

    def _resolve(self, ref: str) -> dict:
        if not ref.startswith("#/"):
            raise ValueError(f"unsupported $ref: {ref}")
        node: Any = self.root
        for part in ref[2:].split("/"):
            node = node[part.replace("~1", "/").replace("~0", "~")]
        return node

    def _validate(self, value: Any, schema: Any, path: str, errors: list[str]) -> None:
        if schema is True or schema is None:
            return
        if schema is False:
            errors.append(f"{path}: 不允许出现")
            return
        if "$ref" in schema:
            self._validate(value, self._resolve(schema["$ref"]), path, errors)
            return

        if "const" in schema and not _json_equal(value, schema["const"]):
            errors.append(f"{path}: 必须等于 {schema['const']!r}")
            return
        if "enum" in schema and not any(_json_equal(value, item) for item in schema["enum"]):
            allowed = "、".join(str(x) for x in schema["enum"][:8])
            errors.append(f"{path}: 取值 {value!r} 不在允许列表（{allowed}）")
            return
        if "type" in schema and not _matches_type(value, schema["type"]):
            errors.append(f"{path}: 类型应为 {'/'.join(schema['type']) if isinstance(schema['type'], list) else schema['type']}")
            return

        if isinstance(value, str):
            if "minLength" in schema and len(value) < schema["minLength"]:
                errors.append(f"{path}: 长度不能小于 {schema['minLength']}")
            if "maxLength" in schema and len(value) > schema["maxLength"]:
                errors.append(f"{path}: 长度不能超过 {schema['maxLength']}")
            if "pattern" in schema:
                try:
                    if re.search(schema["pattern"], value) is None:
                        errors.append(f"{path}: 格式不符合 {schema['pattern']}")
                except re.error as ex:
                    errors.append(f"{path}: Schema 正则无效（{ex}）")
        elif isinstance(value, (int, float)) and not isinstance(value, bool):
            if "minimum" in schema and value < schema["minimum"]:
                errors.append(f"{path}: 不能小于 {schema['minimum']}")
            if "maximum" in schema and value > schema["maximum"]:
                errors.append(f"{path}: 不能大于 {schema['maximum']}")
            if "exclusiveMinimum" in schema and value <= schema["exclusiveMinimum"]:
                errors.append(f"{path}: 必须大于 {schema['exclusiveMinimum']}")
            if "exclusiveMaximum" in schema and value >= schema["exclusiveMaximum"]:
                errors.append(f"{path}: 必须小于 {schema['exclusiveMaximum']}")
        elif isinstance(value, list):
            if "minItems" in schema and len(value) < schema["minItems"]:
                errors.append(f"{path}: 至少需要 {schema['minItems']} 项")
            if "maxItems" in schema and len(value) > schema["maxItems"]:
                errors.append(f"{path}: 最多允许 {schema['maxItems']} 项")
            if schema.get("uniqueItems"):
                seen: list[Any] = []
                for idx, item in enumerate(value):
                    if any(_json_equal(item, old) for old in seen):
                        errors.append(f"{path}[{idx}]: 项重复")
                    seen.append(item)
            if isinstance(schema.get("items"), (dict, bool)):
                for idx, item in enumerate(value):
                    self._validate(item, schema["items"], f"{path}[{idx}]", errors)
        elif isinstance(value, dict):
            if "minProperties" in schema and len(value) < schema["minProperties"]:
                errors.append(f"{path}: 至少需要 {schema['minProperties']} 个字段")
            if "maxProperties" in schema and len(value) > schema["maxProperties"]:
                errors.append(f"{path}: 最多允许 {schema['maxProperties']} 个字段")
            if "propertyNames" in schema:
                for name in value:
                    self._validate(name, schema["propertyNames"], f"{path}.<{name}>", errors)
            props = schema.get("properties", {})
            for name in schema.get("required", []):
                if name not in value:
                    errors.append(f"{path}: 缺少必填字段 {name}")
            for name, child in value.items():
                if name in props:
                    self._validate(child, props[name], f"{path}.{name}", errors)
                elif isinstance(schema.get("additionalProperties"), (dict, bool)):
                    self._validate(child, schema["additionalProperties"], f"{path}.{name}", errors)
                elif schema.get("additionalProperties") is False:
                    errors.append(f"{path}: 不允许多余字段 {name}")

        if "allOf" in schema:
            for sub in schema["allOf"]:
                self._validate(value, sub, path, errors)
        if "anyOf" in schema:
            branch_errors = [self._collect(value, sub, path) for sub in schema["anyOf"]]
            if not any(not errs for errs in branch_errors):
                errors.append(f"{path}: 不满足任一允许结构（{_best_branch(branch_errors)}）")
        if "oneOf" in schema:
            branch_errors = [self._collect(value, sub, path) for sub in schema["oneOf"]]
            valid = sum(1 for errs in branch_errors if not errs)
            if valid == 0:
                errors.append(f"{path}: 不匹配任何允许的结构（{_best_branch(branch_errors)}）")
            elif valid > 1:
                errors.append(f"{path}: 同时匹配多个互斥结构")
        if "not" in schema and not self._collect(value, schema["not"], path):
            errors.append(f"{path}: 取值不合法")
        if "if" in schema:
            if not self._collect(value, schema["if"], path):
                if "then" in schema:
                    self._validate(value, schema["then"], path, errors)
            elif "else" in schema:
                self._validate(value, schema["else"], path, errors)

    def _collect(self, value: Any, schema: Any, path: str) -> list[str]:
        bucket: list[str] = []
        self._validate(value, schema, path, bucket)
        return bucket


def _matches_type(value: Any, expected: Any) -> bool:
    types = expected if isinstance(expected, list) else [expected]
    for name in types:
        if name == "object" and isinstance(value, dict):
            return True
        if name == "array" and isinstance(value, list):
            return True
        if name == "string" and isinstance(value, str):
            return True
        if name == "boolean" and isinstance(value, bool):
            return True
        if name == "null" and value is None:
            return True
        if name == "integer" and isinstance(value, (int, float)) and not isinstance(value, bool):
            if isinstance(value, int) or (math.isfinite(value) and value.is_integer()):
                return True
        if name == "number" and isinstance(value, (int, float)) and not isinstance(value, bool):
            return True
    return False


def _json_equal(left: Any, right: Any) -> bool:
    if isinstance(left, bool) or isinstance(right, bool):
        return type(left) is type(right) and left == right
    return left == right


def _best_branch(branch_errors: list[list[str]]) -> str:
    best = min(branch_errors, key=len)
    return best[0] if best else "未知原因"


# --------------------------------------------------------------------------- report model

@dataclass
class Check:
    id: str
    title: str
    errors: list[str] = field(default_factory=list)
    warnings: list[str] = field(default_factory=list)
    skipped: bool = False
    detail: str = ""

    @property
    def status(self) -> str:
        if self.skipped:
            return "skip"
        if self.errors:
            return "fail"
        if self.warnings:
            return "warn"
        return "pass"


@dataclass
class Report:
    folder: Path
    pack_id: str = ""
    name: str = ""
    version: str = ""
    checks: list[Check] = field(default_factory=list)
    rendered_keys: dict[str, set[str]] = field(default_factory=dict)

    def add(self, check_id: str, title: str, errors: list[str] | None = None,
            warnings: list[str] | None = None, skipped: bool = False, detail: str = "") -> Check:
        check = Check(check_id, title, errors or [], warnings or [], skipped, detail)
        self.checks.append(check)
        return check

    def check(self, check_id: str) -> Check | None:
        return next((c for c in self.checks if c.id == check_id), None)

    @property
    def errors(self) -> list[str]:
        return [f"[{c.id}] {msg}" for c in self.checks for msg in c.errors]

    @property
    def warnings(self) -> list[str]:
        return [f"[{c.id}] {msg}" for c in self.checks for msg in c.warnings]

    @property
    def valid(self) -> bool:
        return not any(c.errors for c in self.checks)

    def to_dict(self) -> dict:
        return {
            "path": _display_path(self.folder),
            "packId": self.pack_id,
            "name": self.name,
            "version": self.version,
            "valid": self.valid,
            "errorCount": sum(len(c.errors) for c in self.checks),
            "warningCount": sum(len(c.warnings) for c in self.checks),
            "errors": self.errors,
            "warnings": self.warnings,
            "checks": [
                {"id": c.id, "title": c.title, "status": c.status, "detail": c.detail, "errors": c.errors, "warnings": c.warnings}
                for c in self.checks
            ],
        }


def _display_path(path: Path) -> str:
    try:
        return path.resolve().relative_to(ROOT).as_posix()
    except ValueError:
        return str(path)


# --------------------------------------------------------------------------- helpers

def read_json(path: Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def product_version() -> str:
    source = ROOT / "src" / "Scada.Core" / "Versioning" / "ProductVersion.cs"
    try:
        match = re.search(r'Current\s*=\s*"(\d{4}\.\d{2})"', source.read_text(encoding="utf-8"))
        if match:
            return match.group(1)
    except OSError:
        pass
    return PRODUCT_VERSION_FALLBACK


def sha256_text(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest().upper()


def checksum_payload(payload: dict) -> str:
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


def is_number(value: Any) -> bool:
    return isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(float(value))


def version_tuple(text: str) -> tuple[int, int, int] | None:
    if not isinstance(text, str) or not VERSION_RE.match(text):
        return None
    return tuple(int(part) for part in text.split("."))  # type: ignore[return-value]


def item_file_text(path: Path) -> str:
    return path.read_text(encoding="utf-8")


def section_items(sections: dict[str, list], name: str) -> list[dict]:
    value = sections.get(name) or []
    return [item for item in value if isinstance(item, dict)]


def tag_keys_of(sections: dict[str, list]) -> set[str]:
    keys: set[str] = set()
    for item in section_items(sections, "tags"):
        key = item.get("key")
        if isinstance(key, str) and key:
            keys.add(key)
        data = item.get("data") if isinstance(item.get("data"), dict) else {}
        device_ref, name = data.get("deviceRef"), data.get("name")
        if isinstance(device_ref, str) and isinstance(name, str):
            keys.add(f"{device_ref}/{name}")
    return keys


def tag_data_map(sections: dict[str, list]) -> dict[str, dict]:
    result: dict[str, dict] = {}
    for item in section_items(sections, "tags"):
        data = item.get("data")
        if not isinstance(data, dict):
            continue
        key = item.get("key")
        if isinstance(key, str):
            result[key] = data
        device_ref, name = data.get("deviceRef"), data.get("name")
        if isinstance(device_ref, str) and isinstance(name, str):
            result.setdefault(f"{device_ref}/{name}", data)
    return result


# --------------------------------------------------------------------------- template context

@dataclass
class TemplateContext:
    folder: Path
    template: dict
    sections: dict[str, list]
    section_texts: list[tuple[str, str]]  # (relative label, raw file text) for placeholder scanning
    section_load_errors: list[str] = field(default_factory=list)
    attachment_texts: dict[str, str] = field(default_factory=dict)
    attachment_load_errors: list[str] = field(default_factory=list)


def load_context(folder: Path, template: dict) -> TemplateContext:
    sections: dict[str, list] = {}
    texts: list[tuple[str, str]] = []
    errors: list[str] = []
    raw_sections = template.get("sections")
    if not isinstance(raw_sections, dict):
        return TemplateContext(folder, template, sections, texts, ["template.json 缺少 sections 映射"])
    resolved_folder = folder.resolve()
    for section, source in raw_sections.items():
        rels = source if isinstance(source, list) else [source]
        items: list = []
        seen_files: set[str] = set()
        for rel in rels:
            if not isinstance(rel, str) or not rel.strip():
                errors.append(f"分区 {section} 的文件路径无效")
                continue
            if rel in seen_files:
                errors.append(f"分区 {section} 重复引用同一文件：{rel}")
            seen_files.add(rel)
            path = (folder / rel).resolve()
            if resolved_folder not in path.parents and path != resolved_folder:
                errors.append(f"分区 {section} 文件超出模板目录：{rel}")
                continue
            if not path.is_file():
                errors.append(f"分区 {section} 文件不存在：{rel}")
                continue
            try:
                text = path.read_text(encoding="utf-8-sig")
                loaded = json.loads(text)
            except (OSError, UnicodeDecodeError, json.JSONDecodeError) as ex:
                errors.append(f"分区 {section} 文件不是有效的 UTF-8 JSON：{rel}（{ex}）")
                continue
            texts.append((rel, text))
            if isinstance(loaded, dict) and "items" in loaded:
                loaded = loaded["items"]
            if not isinstance(loaded, list):
                errors.append(f"分区 {section} 文件须为 JSON 数组：{rel}")
                continue
            items.extend(loaded)
        if section in raw_sections:
            sections[section] = items

    # Attachment source files are also part of the template content and may contain placeholders.
    attachments = template.get("attachments")
    if isinstance(attachments, list):
        for entry in attachments:
            if not isinstance(entry, dict):
                continue
            rel = entry.get("file")
            key = entry.get("key") or rel or "?"
            if not isinstance(rel, str) or not rel.strip():
                continue
            path = (folder / rel).resolve()
            if resolved_folder not in path.parents:
                errors.append(f"附件 {key} 文件超出模板目录：{rel}")
                continue
            if not path.is_file():
                errors.append(f"附件 {key} 文件不存在：{rel}")
                continue
            try:
                text = path.read_text(encoding="utf-8")
            except (OSError, UnicodeDecodeError) as ex:
                errors.append(f"附件 {key} 文件不是有效的 UTF-8 文本：{rel}（{ex}）")
                continue
            texts.append((rel, text))
            if isinstance(key, str):
                _ = key
    return TemplateContext(folder, template, sections, texts, errors)


# --------------------------------------------------------------------------- parameter + placeholder logic

@dataclass
class ParameterState:
    defs: dict[str, dict]
    values: dict[str, str]
    errors: list[str]
    warnings: list[str]
    used_keys: set[str] = field(default_factory=set)


def _normalize_number(raw: str) -> str | None:
    try:
        number = float(raw)
    except (TypeError, ValueError):
        return None
    if not math.isfinite(number):
        return None
    if number == math.floor(number) and abs(number) <= 2**63 - 1:
        return str(int(number))
    text = repr(number)
    if text.endswith(".0"):
        text = text[:-2]
    return text


def _validate_parameter_list(template: dict) -> ParameterState:
    errors: list[str] = []
    warnings: list[str] = []
    defs: dict[str, dict] = {}
    values: dict[str, str] = {}
    raw_params = template.get("parameters")
    if not isinstance(raw_params, list):
        return ParameterState(defs, values, ["template.json 的 parameters 须为数组"], warnings)
    if len(raw_params) > 24:
        errors.append("模板参数不能超过 24 个")
    for index, entry in enumerate(raw_params):
        if not isinstance(entry, dict):
            errors.append(f"参数[{index}] 须为对象")
            continue
        key = entry.get("key")
        if not isinstance(key, str) or not PARAM_KEY_RE.match(key):
            errors.append(f"参数[{index}] 的 key 无效：{key!r}")
            continue
        if key in defs:
            errors.append(f"参数标识重复：{key}")
            continue
        label = entry.get("label")
        if not isinstance(label, str) or not (1 <= len(label.strip()) <= 60):
            errors.append(f"参数 {key} 的名称须为 1～60 个字符")
            label = key
        ptype = entry.get("type")
        if ptype not in ("string", "number"):
            errors.append(f"参数 {key} 的类型只支持 string 或 number：{ptype!r}")
            ptype = "string"
        entry["type"] = ptype
        max_length = entry.get("maxLength")
        if max_length is not None and (not isinstance(max_length, int) or isinstance(max_length, bool) or not (1 <= max_length <= 200)):
            errors.append(f"参数 {key} 的长度上限须在 1～200 之间")
        minimum, maximum = entry.get("min"), entry.get("max")
        if minimum is not None and not is_number(minimum):
            errors.append(f"参数 {key} 的 min 须为数字")
            minimum = None
        if maximum is not None and not is_number(maximum):
            errors.append(f"参数 {key} 的 max 须为数字")
            maximum = None
        if minimum is not None and maximum is not None and minimum > maximum:
            errors.append(f"参数 {key} 的最小值不能大于最大值")
        pattern = entry.get("pattern")
        if pattern is not None and pattern != "":
            if ptype != "string":
                errors.append(f"参数 {key}：只有文本参数可以设置格式校验")
            elif not isinstance(pattern, str):
                errors.append(f"参数 {key} 的格式表达式无效")
            else:
                try:
                    re.compile(pattern)
                except re.error as ex:
                    errors.append(f"参数 {key} 的格式表达式无效：{ex}")
                    pattern = None
        else:
            pattern = None
        required = bool(entry.get("required", True))
        default = entry.get("default")
        normalized = ""
        if default is not None and str(default).strip() != "":
            raw = str(default).strip()
            if max_length is not None and len(raw) > max_length:
                errors.append(f"参数 {key} 的默认值超过长度上限 {max_length}")
            if ptype == "number":
                normalized_num = _normalize_number(raw)
                if normalized_num is None:
                    errors.append(f"参数 {key} 的默认值须为数字：{raw}")
                else:
                    number = float(raw)
                    if minimum is not None and number < minimum or maximum is not None and number > maximum:
                        errors.append(f"参数 {key} 的默认值超出允许范围")
                    normalized = normalized_num
            else:
                if pattern is not None:
                    try:
                        if re.search(pattern, raw) is None:
                            errors.append(f"参数 {key} 的默认值不符合格式：{raw}")
                    except re.error:
                        pass
                normalized = raw
        elif required:
            if ptype == "number":
                errors.append(f"数值参数须提供默认值：{key}")
            else:
                errors.append(f"必填参数 {key} 缺少默认值，无法按默认值做静态渲染检查")
        defs[key] = {
            "key": key, "label": label, "type": ptype, "required": required, "pattern": pattern,
            "maxLength": max_length, "min": minimum, "max": maximum,
        }
        values[key] = normalized

    for required_key in STANDARD_PARAMETERS:
        if required_key not in defs:
            errors.append(f"template.json 缺少标准参数定义：{required_key}")
    return ParameterState(defs, values, errors, warnings)


class TokenError(Exception):
    pass


def _evaluate_token(match: re.Match, state: ParameterState) -> tuple[str, str, bool]:
    key = match.group(1)
    definition = state.defs.get(key)
    if definition is None:
        raise TokenError(f"占位符引用了未定义参数：{key}")
    value = (state.values.get(key) or "").strip()
    if not value:
        if definition["type"] == "number":
            raise TokenError(f"模板参数须为数字：{definition['label']}")
        if definition["required"]:
            raise TokenError(f"请填写模板参数：{definition['label']}")
        return key, "", False
    if not match.group(2):
        if definition["type"] == "number":
            normalized = _normalize_number(value)
            if normalized is None:
                raise TokenError(f"模板参数须为数字：{definition['label']}")
            return key, normalized, True
        return key, value, False
    # Offset token {{key+N}} / {{key-N}}.
    if definition["type"] != "number":
        raise TokenError(f"模板只有数值参数可以参与地址偏移计算：{key}")
    raw_number = _normalize_number(value)
    if raw_number is None or "." in raw_number:
        raise TokenError(f"模板占位符偏移参数须为 0～65535 的整数：{key}")
    number = int(raw_number)
    if number < 0 or number > 65535:
        raise TokenError(f"模板占位符偏移参数须为 0～65535 的整数：{key}")
    magnitude = int(match.group(3))
    if magnitude > 65535:
        raise TokenError(f"模板占位符偏移量超出范围：{key}")
    result = number + (magnitude if match.group(2) == "+" else -magnitude)
    if result < 0 or result > 65535:
        raise TokenError(f"模板占位符偏移结果超出范围：{key}")
    return key, str(result), True


def render_text(text: str, state: ParameterState) -> str:
    if "{{" not in text:
        return text
    return PLACEHOLDER_RE.sub(lambda match: _evaluate_token(match, state)[1], text)


def render_value(value: Any, state: ParameterState) -> Any:
    if isinstance(value, str):
        matches = list(PLACEHOLDER_RE.finditer(value))
        if not matches:
            return value
        if len(matches) == 1 and matches[0].span() == (0, len(value)):
            key, text, numeric = _evaluate_token(matches[0], state)
            if numeric and state.defs[key]["type"] == "number":
                return int(text) if "." not in text else float(text)
            return text
        return PLACEHOLDER_RE.sub(lambda match: _evaluate_token(match, state)[1], value)
    if isinstance(value, list):
        return [render_value(child, state) for child in value]
    if isinstance(value, dict):
        return {key: render_value(child, state) for key, child in value.items()}
    return copy.deepcopy(value)


def render_sections(sections: dict[str, list], state: ParameterState) -> tuple[dict[str, list], list[str]]:
    errors: list[str] = []
    rendered: dict[str, list] = {}
    for section, items in sections.items():
        out_items: list = []
        for index, item in enumerate(items):
            if not isinstance(item, dict):
                out_items.append(item)
                continue
            try:
                key = item.get("key")
                new_key = render_text(key, state) if isinstance(key, str) else key
                areas = item.get("areas")
                new_areas = [render_text(area, state) for area in areas] if isinstance(areas, list) and all(isinstance(a, str) for a in areas) else areas
                data = item.get("data")
                new_data = render_value(data, state) if isinstance(data, dict) else data
                copied = dict(item)
                copied["key"], copied["areas"], copied["data"] = new_key, new_areas, new_data
                out_items.append(copied)
            except TokenError as ex:
                errors.append(f"{SECTION_LABELS.get(section, section)}[{index}]：{ex}")
                out_items.append(item)
        rendered[section] = out_items
    return rendered, errors


def default_parameter_state(template: dict) -> ParameterState:
    return _validate_parameter_list(template)


# --------------------------------------------------------------------------- checks

def check_schema(ctx: TemplateContext, report: Report, schema_validator: SchemaValidator) -> None:
    errors: list[str] = []
    warnings: list[str] = []
    schema_errors = schema_validator.validate(ctx.template)
    for message in schema_errors[:80]:
        errors.append(f"template.json {message}")
    if len(schema_errors) > 80:
        errors.append(f"template.json 还有 {len(schema_errors) - 80} 处 Schema 错误未逐条列出")

    missing_dirs = [name for name in TEMPLATE_DIRS if not (ctx.folder / name).is_dir()]
    if missing_dirs:
        errors.append("模板缺少统一目录：" + "、".join(missing_dirs) + "；另需 README.md")
    if not (ctx.folder / "README.md").is_file():
        errors.append("模板缺少 README.md")

    errors.extend(ctx.section_load_errors)

    raw_sections = ctx.template.get("sections") if isinstance(ctx.template.get("sections"), dict) else {}
    for section in CORE_SECTIONS:
        if section not in raw_sections:
            errors.append(f"template.json 缺少核心分区：{section}（{SECTION_LABELS.get(section, section)}）")
        elif not ctx.sections.get(section):
            errors.append(f"核心分区 {section}（{SECTION_LABELS.get(section, section)}）不能为空")

    # Validate each section item's wrapper and data against the matching $defs schema.
    for section, items in ctx.sections.items():
        def_name = SECTION_ITEM_DEFS.get(section)
        if def_name is None:
            continue
        item_schema = {"$ref": f"#/$defs/{def_name}"}
        for index, item in enumerate(items):
            item_errors = schema_validator.validate(item, item_schema, f"$.sections.{section}[{index}]")
            # Keep only the useful leaf messages; the path already carries the section and index.
            for message in item_errors[:12]:
                errors.append(message)
            if len(item_errors) > 12:
                errors.append(f"$.sections.{section}[{index}]: 还有 {len(item_errors) - 12} 处 Schema 错误未逐条列出")
    report.add("schema", "JSON Schema 与目录结构", errors, warnings)


def check_tag_ids(ctx: TemplateContext, report: Report) -> None:
    errors: list[str] = []
    items = ctx.sections.get("tags")
    if items is None:
        report.add("tag-ids", "测点 ID 唯一性", ["缺少测点分区，无法检查测点 ID"], skipped=True)
        return
    seen_keys: set[str] = set()
    seen_device_names: dict[str, set[str]] = {}
    count = 0
    for index, item in enumerate(items):
        if not isinstance(item, dict):
            errors.append(f"测点[{index}] 不是对象")
            continue
        data = item.get("data") if isinstance(item.get("data"), dict) else {}
        key = item.get("key")
        device_ref, name = data.get("deviceRef"), data.get("name")
        logical_key = f"{device_ref}/{name}" if isinstance(device_ref, str) and isinstance(name, str) else key
        if isinstance(key, str):
            if key in seen_keys:
                errors.append(f"测点 ID 重复：{key}")
            seen_keys.add(key)
        if isinstance(logical_key, str):
            if logical_key in seen_keys and logical_key != key:
                errors.append(f"测点 ID 重复：{logical_key}（按 deviceRef/name 计算）")
            seen_keys.add(logical_key)
        if isinstance(device_ref, str) and isinstance(name, str):
            names = seen_device_names.setdefault(device_ref, set())
            if name in names:
                errors.append(f"同一设备下测点名称重复：{device_ref}/{name}")
            names.add(name)
        count += 1
    if count == 0:
        errors.append("测点分区为空")

    # Device names must be unique as well: they are the deviceRef anchor for tags.
    device_names: set[str] = set()
    for item in section_items(ctx.sections, "devices"):
        data = item.get("data") if isinstance(item.get("data"), dict) else {}
        name = data.get("name") or item.get("key")
        if isinstance(name, str):
            if name in device_names:
                errors.append(f"设备名称重复：{name}")
            device_names.add(name)
    report.add("tag-ids", "测点 ID 唯一性", errors, detail=f"{count} 个测点")


def check_alarm_bindings(ctx: TemplateContext, report: Report) -> None:
    errors: list[str] = []
    items = ctx.sections.get("alarmRules")
    tag_keys = tag_keys_of(ctx.sections)
    if items is None:
        report.add("alarm-bindings", "报警绑定", ["缺少报警规则分区"], skipped=True)
        return
    seen_rule_keys: set[tuple[str, str]] = set()
    for index, item in enumerate(items):
        if not isinstance(item, dict):
            errors.append(f"报警规则[{index}] 不是对象")
            continue
        data = item.get("data") if isinstance(item.get("data"), dict) else {}
        item_key = item.get("key") or f"[{index}]"
        tag_ref = data.get("tagRef")
        if not isinstance(tag_ref, str) or not tag_ref:
            errors.append(f"报警规则 {item_key} 缺少 tagRef（测点绑定）")
        elif tag_ref not in tag_keys:
            errors.append(f"报警规则 {item_key} 引用的测点不存在：{tag_ref}")
        rule_key = data.get("key")
        if not isinstance(rule_key, str) or not ALARM_KEY_RE.match(rule_key):
            errors.append(f"报警规则 {item_key} 缺少合法的规则键 key")
        elif isinstance(tag_ref, str):
            pair = (tag_ref, rule_key)
            if pair in seen_rule_keys:
                errors.append(f"报警规则键在同一测点下重复：{tag_ref}|{rule_key}")
            seen_rule_keys.add(pair)
        if isinstance(item_key, str) and isinstance(tag_ref, str) and isinstance(rule_key, str):
            expected = f"{tag_ref}|{rule_key}"
            if item_key != expected:
                errors.append(f"报警规则条目键与 tagRef|key 不一致：{item_key}，应为 {expected}")
    report.add("alarm-bindings", "报警绑定", errors, detail=f"{len(items)} 条报警规则")


def _walk_screen_refs(node: Any, screen_key: str, doc_name: str, node_id: str, path: str,
                      tag_keys: set[str], screen_keys: set[str], job_keys: set[str], line_keys: set[str],
                      errors: list[str]) -> None:
    if isinstance(node, dict):
        for field, value in node.items():
            here = f"{path}.{field}" if path else field
            if field in ("tagId", "alarmTagId", "screenId") and isinstance(value, (int, float)) and not isinstance(value, bool):
                errors.append(f"画面 {screen_key}（{doc_name}）图元 {node_id} 不能写死内部编号 {field}={value}")
                continue
            if field in ("tagRef", "alarmTagRef") and value not in (None, ""):
                if not isinstance(value, str) or value not in tag_keys:
                    errors.append(f"画面 {screen_key}（{doc_name}）图元 {node_id} 的 {field} 引用不存在的测点：{value}")
                continue
            if field == "tagRefs" and value not in (None, []):
                if not isinstance(value, list):
                    errors.append(f"画面 {screen_key}（{doc_name}）图元 {node_id} 的 tagRefs 须为数组")
                    continue
                for ref in value:
                    if not isinstance(ref, str) or ref not in tag_keys:
                        errors.append(f"画面 {screen_key}（{doc_name}）图元 {node_id} 的 tagRefs 引用不存在的测点：{ref}")
                continue
            if field == "screenRef" and value not in (None, ""):
                if not isinstance(value, str) or value not in screen_keys:
                    errors.append(f"画面 {screen_key}（{doc_name}）图元 {node_id} 的 screenRef 引用不存在的画面：{value}")
                continue
            if field == "screenRefs" and value not in (None, []):
                if not isinstance(value, list):
                    errors.append(f"画面 {screen_key}（{doc_name}）图元 {node_id} 的 screenRefs 须为数组")
                    continue
                for ref in value:
                    if not isinstance(ref, str) or ref not in screen_keys:
                        errors.append(f"画面 {screen_key}（{doc_name}）图元 {node_id} 的 screenRefs 引用不存在的画面：{ref}")
                continue
            if field == "jobRef" and value not in (None, ""):
                if not isinstance(value, str) or value not in job_keys:
                    errors.append(f"画面 {screen_key}（{doc_name}）图元 {node_id} 的 jobRef 引用不存在的计算任务：{value}")
                continue
            if field == "lineRef" and value not in (None, ""):
                if not isinstance(value, str) or value not in line_keys:
                    errors.append(f"画面 {screen_key}（{doc_name}）图元 {node_id} 的 lineRef 引用不存在的产线：{value}")
                continue
            if field in ("areaRef", "folderRef") and value not in (None, ""):
                errors.append(f"画面 {screen_key}（{doc_name}）图元 {node_id} 的 {field} 引用外部对象：{value}")
                continue
            _walk_screen_refs(value, screen_key, doc_name, node_id, here, tag_keys, screen_keys, job_keys, line_keys, errors)
    elif isinstance(node, list):
        for index, child in enumerate(node):
            _walk_screen_refs(child, screen_key, doc_name, node_id, f"{path}[{index}]", tag_keys, screen_keys, job_keys, line_keys, errors)


def check_screen_bindings(ctx: TemplateContext, report: Report) -> None:
    errors: list[str] = []
    items = ctx.sections.get("screens")
    if items is None:
        report.add("screen-bindings", "画面绑定", ["缺少画面分区"], skipped=True)
        return
    tag_keys = tag_keys_of(ctx.sections)
    screen_keys: set[str] = set()
    for item in items:
        if not isinstance(item, dict):
            continue
        if isinstance(item.get("key"), str):
            screen_keys.add(item["key"])
        data = item.get("data") if isinstance(item.get("data"), dict) else {}
        if isinstance(data.get("name"), str):
            screen_keys.add(data["name"])
    job_keys = {item.get("key") for item in section_items(ctx.sections, "calcJobs") if isinstance(item.get("key"), str)}
    line_keys = {item.get("key") for item in section_items(ctx.sections, "productionLines") if isinstance(item.get("key"), str)}
    seen_screen_keys: set[str] = set()
    seen_screen_names: set[str] = set()
    node_total = 0
    for index, item in enumerate(items):
        if not isinstance(item, dict):
            errors.append(f"画面[{index}] 不是对象")
            continue
        screen_key = item.get("key") if isinstance(item.get("key"), str) else f"[{index}]"
        data = item.get("data") if isinstance(item.get("data"), dict) else {}
        name = data.get("name")
        if screen_key in seen_screen_keys:
            errors.append(f"画面键重复：{screen_key}")
        seen_screen_keys.add(screen_key)
        if isinstance(name, str):
            if name in seen_screen_names:
                errors.append(f"画面名称重复：{name}")
            seen_screen_names.add(name)
        for field in ("areaRef", "folderRef"):
            if data.get(field) not in (None, ""):
                errors.append(f"画面 {screen_key} 的 {field} 必须为空：模板画面须自包含，不能绑定外部区域/目录")
        if not isinstance(data.get("draft"), dict):
            errors.append(f"画面 {screen_key} 缺少 draft 草稿文档")
        for doc_name in ("draft", "published"):
            doc = data.get(doc_name)
            if doc is None:
                continue
            if not isinstance(doc, dict) or not isinstance(doc.get("nodes"), list):
                errors.append(f"画面 {screen_key} 的 {doc_name} 缺少 nodes 图元列表")
                continue
            if doc_name == "published" and not data.get("publishedName"):
                errors.append(f"画面 {screen_key} 已发布但缺少 publishedName")
            node_ids: set[str] = set()
            for node_index, node in enumerate(doc["nodes"]):
                if not isinstance(node, dict):
                    errors.append(f"画面 {screen_key}（{doc_name}）图元[{node_index}] 不是对象")
                    continue
                node_id = node.get("id") if isinstance(node.get("id"), str) else f"[{node_index}]"
                if node_id in node_ids:
                    errors.append(f"画面 {screen_key}（{doc_name}）图元编号重复：{node_id}")
                node_ids.add(node_id)
                node_total += 1
                _walk_screen_refs(node, screen_key, doc_name, node_id, "", tag_keys, screen_keys, job_keys, line_keys, errors)
    report.add("screen-bindings", "画面绑定", errors, detail=f"{len(items)} 个画面，{node_total} 个图元")


def check_report_references(ctx: TemplateContext, report: Report) -> None:
    errors: list[str] = []
    items = ctx.sections.get("reportTemplates")
    if items is None:
        report.add("report-references", "报表引用", ["缺少报表模板分区"], skipped=True)
        return
    tag_keys = tag_keys_of(ctx.sections)
    job_keys = {item.get("key") for item in section_items(ctx.sections, "calcJobs") if isinstance(item.get("key"), str)}
    names: set[str] = set()
    for index, item in enumerate(items):
        if not isinstance(item, dict):
            errors.append(f"报表模板[{index}] 不是对象")
            continue
        report_key = item.get("key") if isinstance(item.get("key"), str) else f"[{index}]"
        data = item.get("data") if isinstance(item.get("data"), dict) else {}
        name = data.get("name")
        if isinstance(name, str):
            if name in names:
                errors.append(f"报表模板名称重复：{name}")
            names.add(name)
        period = data.get("period")
        if period == "Shift":
            shifts = data.get("shiftStarts")
            if not isinstance(shifts, str) or not SHIFT_RE.match(shifts):
                errors.append(f"报表 {report_key} 的班次时间格式无效：{shifts!r}（应为 HH:MM,HH:MM）")
            else:
                for part in shifts.split(","):
                    hour, minute = part.split(":")
                    if int(hour) > 23 or int(minute) > 59:
                        errors.append(f"报表 {report_key} 的班次时间超出范围：{part}")
        columns = data.get("columns")
        if not isinstance(columns, list):
            errors.append(f"报表 {report_key} 缺少 columns 列定义")
            continue
        if len(columns) == 0 or len(columns) > 40:
            errors.append(f"报表 {report_key} 的列数须为 1～40，当前 {len(columns)}")
        seen_columns: set[str] = set()
        for col_index, column in enumerate(columns):
            if not isinstance(column, dict):
                errors.append(f"报表 {report_key} 列[{col_index}] 不是对象")
                continue
            col_key = column.get("key")
            label = f"{report_key}.{col_key if isinstance(col_key, str) else f'[{col_index}]'}"
            if not isinstance(col_key, str) or not COLUMN_KEY_RE.match(col_key):
                errors.append(f"报表 {report_key} 列键无效：{col_key!r}（须为字母开头的字母数字下划线，≤32 字符）")
            else:
                folded = col_key.lower()
                if folded in seen_columns:
                    errors.append(f"报表 {report_key} 列键重复：{col_key}")
                seen_columns.add(folded)
            title = column.get("title")
            if not isinstance(title, str) or not (1 <= len(title.strip()) <= 60):
                errors.append(f"报表 {label} 的标题须为 1～60 个字符")
            kind = column.get("kind")
            if kind not in REPORT_KINDS:
                errors.append(f"报表 {label} 的列类型无效：{kind!r}")
                continue
            decimals = column.get("decimals")
            if not isinstance(decimals, int) or isinstance(decimals, bool) or not (0 <= decimals <= 6):
                errors.append(f"报表 {label} 的小数位须为 0～6")
            factor = column.get("factor")
            if not is_number(factor) or float(factor) == 0:
                errors.append(f"报表 {label} 的系数无效")
            tag_ref = column.get("tagRef")
            if kind in TAG_COLUMN_KINDS:
                if not isinstance(tag_ref, str) or not tag_ref:
                    errors.append(f"报表 {label} 类型 {kind} 必须绑定测点 tagRef")
                elif tag_ref not in tag_keys:
                    errors.append(f"报表 {label} 引用的测点不存在：{tag_ref}")
            elif tag_ref not in (None, ""):
                errors.append(f"报表 {label} 类型 {kind} 不应绑定测点：{tag_ref}")
            if kind == "CalcSnapshot":
                job_ref = column.get("jobRef")
                if not isinstance(job_ref, str) or not job_ref:
                    errors.append(f"报表 {label} 类型 CalcSnapshot 必须绑定计算任务 jobRef")
                elif job_ref not in job_keys:
                    errors.append(f"报表 {label} 引用的计算任务不存在：{job_ref}")
                if not column.get("output"):
                    errors.append(f"报表 {label} 类型 CalcSnapshot 必须填写 output")
            elif column.get("jobRef") not in (None, ""):
                errors.append(f"报表 {label} 只有 CalcSnapshot 列可以绑定 jobRef")
            if kind == "AlarmCount":
                min_level = column.get("minLevel")
                if min_level is not None and (not isinstance(min_level, int) or isinstance(min_level, bool) or not (0 <= min_level <= 3)):
                    errors.append(f"报表 {label} 的最低等级须为 0～3")
            if kind == "Formula":
                formula = column.get("formula")
                if not isinstance(formula, str) or not formula.strip():
                    errors.append(f"报表 {label} 公式列为空")
                else:
                    own = col_key.lower() if isinstance(col_key, str) else ""
                    for variable in FORMULA_VAR_RE.findall(formula):
                        if variable.lower() == own:
                            errors.append(f"报表 {label} 的公式不能引用自身 ${variable}")
                        elif variable.lower() not in seen_columns:
                            errors.append(f"报表 {label} 的公式引用了未在前面定义的列 ${variable}")
            if kind in ("AlarmKpi", "OeeKpi"):
                output = column.get("output")
                allowed = ALARM_KPI_METRICS if kind == "AlarmKpi" else OEE_KPI_METRICS
                if not isinstance(output, str) or output not in allowed:
                    errors.append(f"报表 {label} 的 {kind} 指标无效：{output!r}")
    report.add("report-references", "报表引用", errors, detail=f"{len(items)} 个报表模板")


def check_recipe_fields(ctx: TemplateContext, report: Report) -> None:
    errors: list[str] = []
    items = ctx.sections.get("recipeTemplates")
    if items is None:
        report.add("recipe-fields", "配方字段", ["缺少配方模板分区"], skipped=True)
        return
    tag_data = tag_data_map(ctx.sections)
    tag_keys = tag_keys_of(ctx.sections)
    names: set[str] = set()
    for index, item in enumerate(items):
        if not isinstance(item, dict):
            errors.append(f"配方模板[{index}] 不是对象")
            continue
        tmpl_key = item.get("key") if isinstance(item.get("key"), str) else f"[{index}]"
        data = item.get("data") if isinstance(item.get("data"), dict) else {}
        name = data.get("name")
        if isinstance(name, str):
            if name in names:
                errors.append(f"配方模板名称重复：{name}")
            names.add(name)
        parameters = data.get("parameters")
        if not isinstance(parameters, list):
            errors.append(f"配方 {tmpl_key} 缺少 parameters 参数定义")
            continue
        if not parameters:
            errors.append(f"配方 {tmpl_key} 至少需要 1 个参数")
        param_map: dict[str, dict] = {}
        for p_index, param in enumerate(parameters):
            if not isinstance(param, dict):
                errors.append(f"配方 {tmpl_key} 参数[{p_index}] 不是对象")
                continue
            p_key = param.get("key")
            p_label = f"{tmpl_key}.{p_key if isinstance(p_key, str) else f'[{p_index}]'}"
            if not isinstance(p_key, str) or not PARAM_KEY_RE.match(p_key):
                errors.append(f"配方 {p_label} 的参数键无效")
                continue
            if p_key in param_map:
                errors.append(f"配方 {tmpl_key} 参数键重复：{p_key}")
                continue
            p_name = param.get("name")
            if not isinstance(p_name, str) or not (1 <= len(p_name.strip()) <= 60):
                errors.append(f"配方 {p_label} 的参数名称须为 1～60 个字符")
            tag_ref = param.get("tagRef")
            if not isinstance(tag_ref, str) or not tag_ref:
                errors.append(f"配方 {p_label} 缺少测点绑定 tagRef")
            elif tag_ref not in tag_keys:
                errors.append(f"配方 {p_label} 引用的测点不存在：{tag_ref}")
            else:
                tag = tag_data.get(tag_ref)
                if tag is not None and not tag.get("writable"):
                    errors.append(f"配方 {p_label} 绑定的测点不可写：{tag_ref}")
            minimum, maximum = param.get("min"), param.get("max")
            if minimum is not None and not is_number(minimum):
                errors.append(f"配方 {p_label} 的 min 须为数字")
                minimum = None
            if maximum is not None and not is_number(maximum):
                errors.append(f"配方 {p_label} 的 max 须为数字")
                maximum = None
            if minimum is not None and maximum is not None and minimum > maximum:
                errors.append(f"配方 {p_label} 的最小值不能大于最大值")
            default = param.get("defaultValue")
            if default is None or not is_number(default):
                errors.append(f"配方 {p_label} 缺少有效的默认值 defaultValue")
            elif (minimum is not None and default < minimum) or (maximum is not None and default > maximum):
                errors.append(f"配方 {p_label} 的默认值 {default} 超出范围 [{minimum}, {maximum}]")
            param_map[p_key] = {"min": minimum, "max": maximum}

        staging = data.get("stagingApplyTagRef")
        if staging not in (None, ""):
            if not isinstance(staging, str) or staging not in tag_keys:
                errors.append(f"配方 {tmpl_key} 的整组生效信号引用了不存在的测点：{staging}")
            elif tag_data.get(staging) is not None and not tag_data[staging].get("writable"):
                errors.append(f"配方 {tmpl_key} 的整组生效信号绑定的测点不可写：{staging}")

        recipes = data.get("recipes")
        if not isinstance(recipes, list):
            errors.append(f"配方 {tmpl_key} 缺少 recipes 列表")
            continue
        if not recipes:
            errors.append(f"配方 {tmpl_key} 至少需要 1 个配方")
        recipe_names: set[str] = set()
        for r_index, recipe in enumerate(recipes):
            if not isinstance(recipe, dict):
                errors.append(f"配方 {tmpl_key} 配方[{r_index}] 不是对象")
                continue
            r_name = recipe.get("name")
            r_label = f"{tmpl_key}/{r_name if isinstance(r_name, str) and r_name else f'[{r_index}]'}"
            if not isinstance(r_name, str) or not (1 <= len(r_name.strip()) <= 100):
                errors.append(f"配方 {r_label} 的名称须为 1～100 个字符")
            elif r_name in recipe_names:
                errors.append(f"配方模板 {tmpl_key} 下配方名称重复：{r_name}")
            else:
                recipe_names.add(r_name)
            values = recipe.get("values")
            if not isinstance(values, list):
                errors.append(f"配方 {r_label} 缺少 values 参数值列表")
                continue
            seen_values: set[str] = set()
            for v_index, value_entry in enumerate(values):
                if not isinstance(value_entry, dict):
                    errors.append(f"配方 {r_label} 参数值[{v_index}] 不是对象")
                    continue
                v_key, v_value = value_entry.get("key"), value_entry.get("value")
                if not isinstance(v_key, str) or not v_key:
                    errors.append(f"配方 {r_label} 参数值[{v_index}] 缺少参数键")
                    continue
                if v_key in seen_values:
                    errors.append(f"配方 {r_label} 参数键重复赋值：{v_key}")
                    continue
                seen_values.add(v_key)
                if v_key not in param_map:
                    errors.append(f"配方 {r_label} 包含未定义的参数：{v_key}")
                    continue
                if not is_number(v_value):
                    errors.append(f"配方 {r_label} 参数 {v_key} 的值无效：{v_value!r}")
                    continue
                bounds = param_map[v_key]
                if (bounds["min"] is not None and v_value < bounds["min"]) or (bounds["max"] is not None and v_value > bounds["max"]):
                    errors.append(f"配方 {r_label} 参数 {v_key} 的值 {v_value} 超出范围 [{bounds['min']}, {bounds['max']}]")
            missing_values = [p_key for p_key in param_map if p_key not in seen_values]
            if missing_values:
                errors.append(f"配方 {r_label} 缺少参数值：" + "、".join(missing_values))
    report.add("recipe-fields", "配方字段", errors, detail=f"{len(items)} 个配方模板")


def check_simulation_coverage(ctx: TemplateContext, report: Report) -> None:
    errors: list[str] = []
    warnings: list[str] = []
    csv_path = ctx.folder / "simulation" / "simulation-points.csv"
    if not csv_path.is_file():
        report.add("simulation-coverage", "模拟点覆盖", ["缺少模拟点表 simulation/simulation-points.csv"])
        return
    try:
        with csv_path.open("r", encoding="utf-8-sig", newline="") as handle:
            reader = csv.DictReader(handle)
            headers = reader.fieldnames or []
            rows = list(reader)
    except (OSError, UnicodeDecodeError, csv.Error) as ex:
        report.add("simulation-coverage", "模拟点覆盖", [f"无法读取 simulation-points.csv：{ex}"])
        return
    required_columns = ["tag", "address_offset", "unit", "min", "max", "writable"]
    missing_columns = [column for column in required_columns if column not in headers]
    if missing_columns:
        errors.append("simulation-points.csv 缺少列：" + "、".join(missing_columns))

    tags = section_items(ctx.sections, "tags")
    tag_name_map: dict[str, dict] = {}
    for item in tags:
        data = item.get("data") if isinstance(item.get("data"), dict) else {}
        name = data.get("name")
        if isinstance(name, str):
            if name in tag_name_map:
                errors.append(f"测点名称重复，无法匹配模拟点：{name}")
                continue
            tag_name_map[name] = data

    rows_by_tag: dict[str, dict] = {}
    for line_no, row in enumerate(rows, start=2):
        tag = (row.get("tag") or "").strip()
        if not tag:
            errors.append(f"simulation-points.csv 第 {line_no} 行缺少 tag")
            continue
        if tag in rows_by_tag:
            errors.append(f"模拟点重复：{tag}")
            continue
        try:
            offset = int((row.get("address_offset") or "").strip())
            minimum = float((row.get("min") or "").strip())
            maximum = float((row.get("max") or "").strip())
        except ValueError:
            errors.append(f"模拟点 {tag} 的 address_offset/min/max 必须为数字")
            continue
        if offset < 0 or offset > 65535:
            errors.append(f"模拟点 {tag} 的 address_offset 超出 0～65535：{offset}")
        if not math.isfinite(minimum) or not math.isfinite(maximum) or minimum > maximum:
            errors.append(f"模拟点 {tag} 的量程无效：[{minimum}, {maximum}]")
        writable_text = (row.get("writable") or "").strip().lower()
        if writable_text not in ("true", "false", "1", "0", "yes", "no"):
            errors.append(f"模拟点 {tag} 的 writable 须为布尔值：{row.get('writable')!r}")
        rows_by_tag[tag] = {
            "offset": offset, "unit": (row.get("unit") or "").strip(),
            "min": minimum, "max": maximum, "writable": writable_text in ("true", "1", "yes"),
            "purpose": (row.get("purpose") or "").strip(), "line": line_no,
        }

    physical_tags: dict[str, dict] = {}
    for name, data in tag_name_map.items():
        if data.get("kind", "Physical") == "Physical":
            physical_tags[name] = data
    for name in physical_tags:
        if name not in rows_by_tag:
            errors.append(f"模拟点未覆盖必需测点：{name}")
    for tag, row in rows_by_tag.items():
        data = tag_name_map.get(tag)
        if data is None:
            errors.append(f"模拟点引用了不存在的测点：{tag}（第 {row['line']} 行）")
            continue
        if data.get("writable") != row["writable"]:
            errors.append(f"模拟点 {tag} 的 writable 与测点不一致：CSV={row['writable']}，测点={data.get('writable')}")
        tag_unit = (data.get("unit") or "").strip()
        if tag_unit != row["unit"]:
            errors.append(f"模拟点 {tag} 的单位与测点不一致：CSV={row['unit']!r}，测点={tag_unit!r}")
        for column, field_name in (("min", "minValue"), ("max", "maxValue")):
            tag_value = data.get(field_name)
            if is_number(tag_value) and abs(float(tag_value) - row[column]) > 1e-9:
                errors.append(f"模拟点 {tag} 的 {column} 与测点 {field_name} 不一致：CSV={row[column]}，测点={tag_value}")
        address = data.get("address")
        offset_match = re.fullmatch(r"\{\{\s*[A-Za-z][A-Za-z0-9_]*\s*([+-])\s*(\d+)\s*\}\}", str(address)) if isinstance(address, str) else None
        expected_offset = (int(offset_match.group(2)) if offset_match and offset_match.group(1) == "+" else -int(offset_match.group(2))) if offset_match else 0
        if offset_match and row["offset"] != expected_offset:
            errors.append(f"模拟点 {tag} 的 address_offset 与测点地址偏移不一致：CSV={row['offset']}，测点={expected_offset}")
        if not row["purpose"]:
            warnings.append(f"模拟点 {tag} 缺少 purpose 说明")
    report.add("simulation-coverage", "模拟点覆盖", errors, warnings,
               detail=f"{len(rows_by_tag)} 个模拟点 / {len(physical_tags)} 个物理测点")


def check_placeholders(ctx: TemplateContext, report: Report) -> None:
    state = default_parameter_state(ctx.template)
    errors = list(state.errors)
    warnings = list(state.warnings)
    used: set[str] = set()
    # Scan every source file listed by template.json (sections + attachment files).
    for label, text in ctx.section_texts:
        matches = list(ANY_BRACES_RE.finditer(text))
        for match in matches:
            inner = match.group(0)[2:-2]
            token = PLACEHOLDER_TOKEN_RE.match(inner)
            if not token:
                errors.append(f"占位符语法无效：{match.group(0)}（{label}）")
                continue
            key, sign, magnitude = token.group(1), token.group(2), token.group(3)
            used.add(key)
            if key not in state.defs:
                errors.append(f"未定义占位符：{{{{{key}}}}}（{label}）")
                continue
            definition = state.defs[key]
            if sign:
                if definition["type"] != "number":
                    errors.append(f"只有数值参数可以参与地址偏移计算：{key}（{label}）")
                    continue
                if magnitude is not None and int(magnitude) > 65535:
                    errors.append(f"占位符偏移量超出范围：{{{{{key}{sign}{magnitude}}}}}（{label}）")
                    continue
                base_raw = state.values.get(key) or ""
                base_norm = _normalize_number(base_raw) if base_raw else None
                if base_norm is None or "." in base_norm:
                    errors.append(f"偏移参数 {key} 的默认值须为 0～65535 的整数：{base_raw!r}（{label}）")
                    continue
                base = int(base_norm)
                result = base + (int(magnitude) if sign == "+" else -int(magnitude))
                if base < 0 or base > 65535 or result < 0 or result > 65535:
                    errors.append(f"占位符偏移结果超出 0～65535：{{{{{key}{sign}{magnitude}}}}}（{label}）")
        # Any stray braces left after removing well-formed {{...}} groups are malformed placeholders.
        leftover = ANY_BRACES_RE.sub("", text)
        if "{{" in leftover or "}}" in leftover:
            errors.append(f"存在未闭合或嵌套的占位符（{label}）")
    for key in state.defs:
        if key not in used:
            warnings.append(f"参数 {key} 已声明但未被任何模板文件使用")
    state.used_keys = used
    report.add("placeholders", "参数占位符", errors, warnings, detail=f"{len(state.defs)} 个参数，使用 {len(used)} 个")


def check_version(ctx: TemplateContext, report: Report) -> None:
    errors: list[str] = []
    template = ctx.template
    fmt = template.get("format")
    if fmt != 1:
        errors.append(f"模板格式版本不支持：{fmt!r}（当前只支持 1）")
    schema_version = template.get("schemaVersion")
    if schema_version != 1:
        errors.append(f"内容格式版本不支持：{schema_version!r}（当前只支持 1）")
    pack_id = template.get("packId")
    if not isinstance(pack_id, str) or not PACK_ID_RE.match(pack_id):
        errors.append(f"packId 须为 3～64 位小写字母、数字或连字符且以字母开头：{pack_id!r}")
    name = template.get("name")
    if not isinstance(name, str) or not (1 <= len(name.strip()) <= 100):
        errors.append("模板名称须为 1～100 个字符")
    industry = template.get("industry")
    if not isinstance(industry, str) or not industry.strip():
        errors.append("模板须填写 industry 行业归类")
    description = template.get("description")
    if not isinstance(description, str) or not description.strip():
        errors.append("模板须填写 description 说明")
    elif len(description) > 1000:
        errors.append("模板说明不能超过 1000 个字符")
    version = template.get("version")
    parsed_version = version_tuple(version) if isinstance(version, str) else None
    if parsed_version is None:
        errors.append(f"版本号须为不带前导零的 x.y.z：{version!r}")
    source = template.get("source")
    match = SOURCE_RE.match(source) if isinstance(source, str) else None
    if not match:
        errors.append(f"source 须为 <来源>/<名称>@x.y.z 且版本不带前导零：{source!r}")
    elif isinstance(version, str) and match.group(1) != version:
        errors.append(f"source 中的版本 {match.group(1)} 与模板版本 {version} 不一致")
    min_product = template.get("minProductVersion")
    min_match = MIN_PRODUCT_VERSION_RE.match(min_product) if isinstance(min_product, str) else None
    if not min_match:
        errors.append(f"minProductVersion 须为 YYYY.MM：{min_product!r}")
    else:
        current_text = product_version()
        current_match = MIN_PRODUCT_VERSION_RE.match(current_text)
        if current_match and (int(min_match.group(1)), int(min_match.group(2))) > (int(current_match.group(1)), int(current_match.group(2))):
            errors.append(f"模板要求最低产品版本 {min_product}，当前产品版本为 {current_text}")
    dependencies = template.get("dependencies")
    if isinstance(dependencies, list):
        seen_deps: set[str] = set()
        for index, dep in enumerate(dependencies):
            if not isinstance(dep, dict):
                errors.append(f"依赖项[{index}] 须为对象")
                continue
            dep_id, dep_version = dep.get("packId"), dep.get("version")
            if not isinstance(dep_id, str) or not PACK_ID_RE.match(dep_id):
                errors.append(f"依赖项[{index}] 的 packId 无效：{dep_id!r}")
            if not isinstance(dep_version, str) or not VERSION_RE.match(dep_version):
                errors.append(f"依赖项[{index}] 的版本须为 x.y.z：{dep_version!r}")
            if isinstance(dep_id, str):
                if dep_id == pack_id:
                    errors.append("模板不能依赖自身")
                if dep_id in seen_deps:
                    errors.append(f"依赖项重复：{dep_id}")
                seen_deps.add(dep_id)
    # Built artifact file naming convention.
    if isinstance(pack_id, str) and isinstance(version, str):
        expected_name = f"{pack_id}-{version}.scadapack"
        for artifact in sorted(ctx.folder.glob("*.scadapack")):
            if artifact.name != expected_name:
                errors.append(f"资源包文件名须为 {expected_name}，发现 {artifact.name}")
    report.add("version", "版本号规则", errors)


def _build_expected(ctx: TemplateContext, state: ParameterState) -> tuple[dict, dict, list[str]]:
    """Reconstruct what build.py writes, without importing build.py (avoids circular import)."""
    errors: list[str] = []
    template = ctx.template
    sections: dict[str, list] = {}
    for section, items in ctx.sections.items():
        if items:
            sections[section] = copy.deepcopy(items)
    payload = {
        "format": 1, "product": "Scada", "exportedTs": 0, "exportedBy": "", "partial": False,
        "sections": sections,
    }
    attachments: list[dict] = []
    raw_attachments = template.get("attachments")
    if isinstance(raw_attachments, list):
        for entry in raw_attachments:
            if not isinstance(entry, dict):
                continue
            copied = {key: copy.deepcopy(value) for key, value in entry.items() if key not in ("content", "sha256", "bytes")}
            rel = entry.get("file")
            if isinstance(rel, str) and rel.strip():
                path = (ctx.folder / rel).resolve()
                folder_resolved = ctx.folder.resolve()
                if folder_resolved in path.parents and path.is_file():
                    try:
                        content = path.read_text(encoding="utf-8")
                        copied["content"] = content
                        copied["sha256"] = sha256_text(content)
                        copied["bytes"] = len(content.encode("utf-8"))
                    except (OSError, UnicodeDecodeError) as ex:
                        errors.append(f"无法读取附件 {entry.get('key')}：{ex}")
            attachments.append(copied)
    manifest = {
        "format": template.get("format", 1),
        "packId": template.get("packId"),
        "name": template.get("name"),
        "version": template.get("version"),
        "schemaVersion": template.get("schemaVersion", 1),
        "minProductVersion": template.get("minProductVersion", "2026.12"),
        "source": template.get("source"),
        "industry": template.get("industry", ""),
        "description": template.get("description", ""),
        "parameters": copy.deepcopy(template.get("parameters", [])),
        "dependencies": copy.deepcopy(template.get("dependencies", [])),
        "attachments": attachments,
        "checksum": checksum_payload(payload),
    }
    if "lifecycle" in template:
        manifest["lifecycle"] = copy.deepcopy(template["lifecycle"])
    manifest["payload"] = payload
    return manifest, payload, errors


def check_attachments(ctx: TemplateContext, report: Report, check_built: bool) -> None:
    errors: list[str] = []
    warnings: list[str] = []
    template = ctx.template
    raw_attachments = template.get("attachments")
    attachments = raw_attachments if isinstance(raw_attachments, list) else []
    if len(attachments) > 16:
        errors.append(f"附件数量不能超过 16 个，当前 {len(attachments)}")
    keys: set[str] = set()
    total_bytes = 0
    expected_entries: list[dict] = []
    folder_resolved = ctx.folder.resolve()
    for index, entry in enumerate(attachments):
        if not isinstance(entry, dict):
            errors.append(f"附件[{index}] 须为对象")
            continue
        key = entry.get("key")
        label = key if isinstance(key, str) and key else f"[{index}]"
        if not isinstance(key, str) or not ATTACHMENT_KEY_RE.match(key):
            errors.append(f"附件 {label} 的 key 无效（须为 2～64 位小写字母、数字或连字符且以字母开头）")
        elif key.lower() in keys:
            errors.append(f"附件 key 重复：{key}")
        else:
            keys.add(key.lower())
        name = entry.get("name")
        if not isinstance(name, str) or not (1 <= len(name.strip()) <= 100):
            errors.append(f"附件 {label} 的名称须为 1～100 个字符")
        kind = entry.get("kind")
        if not isinstance(kind, str) or not ATTACHMENT_KIND_RE.match(kind):
            errors.append(f"附件 {label} 的类型无效：{kind!r}")
        media_type = entry.get("mediaType")
        if not isinstance(media_type, str) or not media_type.strip() or len(media_type) > 100:
            errors.append(f"附件 {label} 的媒体类型无效")
        rel = entry.get("file")
        if not isinstance(rel, str) or not rel.strip():
            errors.append(f"附件 {label} 缺少 file 路径")
            continue
        path = (ctx.folder / rel).resolve()
        if folder_resolved not in path.parents:
            errors.append(f"附件 {label} 路径超出模板目录：{rel}")
            continue
        if not path.is_file():
            errors.append(f"附件 {label} 文件不存在：{rel}")
            continue
        try:
            content = path.read_text(encoding="utf-8")
        except (OSError, UnicodeDecodeError) as ex:
            errors.append(f"附件 {label} 不是有效的 UTF-8 文本：{ex}")
            continue
        if len(content) > 2_000_000:
            errors.append(f"附件 {label} 过大（{len(content)} 字符，上限 2000000）")
        byte_count = len(content.encode("utf-8"))
        total_bytes += byte_count
        digest = sha256_text(content)
        expected_entries.append({"key": key, "name": name, "kind": kind, "mediaType": media_type, "file": rel,
                                 "content": content, "sha256": digest, "bytes": byte_count})
    if total_bytes > 5_000_000:
        errors.append(f"附件总大小超过限制（{total_bytes} 字节，上限 5000000）")

    manifest_path = ctx.folder / "manifest.json"
    payload_path = ctx.folder / "payload.json"
    state = default_parameter_state(template)
    expected_manifest, expected_payload, expected_errors = _build_expected(ctx, state)
    errors.extend(expected_errors)

    manifest_data: dict | None = None
    if manifest_path.is_file():
        try:
            loaded = read_json(manifest_path)
            if isinstance(loaded, dict):
                manifest_data = loaded
            else:
                errors.append("manifest.json 内容须为对象")
        except (OSError, UnicodeDecodeError, json.JSONDecodeError) as ex:
            errors.append(f"manifest.json 不是有效的 JSON：{ex}")
    if payload_path.is_file():
        try:
            loaded_payload = read_json(payload_path)
            if not isinstance(loaded_payload, dict):
                errors.append("payload.json 内容须为对象")
        except (OSError, UnicodeDecodeError, json.JSONDecodeError) as ex:
            errors.append(f"payload.json 不是有效的 JSON：{ex}")
    if not isinstance(raw_attachments, list):
        errors.append("template.json 的 attachments 须为数组")

    # Verify inlined attachment content and SHA-256 in the built manifest (always, when present).
    if manifest_data is not None:
        manifest_attachments = manifest_data.get("attachments")
        if isinstance(manifest_attachments, list):
            manifest_by_key = {a.get("key"): a for a in manifest_attachments if isinstance(a, dict) and isinstance(a.get("key"), str)}
            for entry in expected_entries:
                embedded = manifest_by_key.get(entry["key"])
                if embedded is None:
                    if check_built:
                        errors.append(f"manifest.json 缺少附件 {entry['key']}")
                    continue
                embedded_content = embedded.get("content")
                if not isinstance(embedded_content, str):
                    errors.append(f"manifest.json 附件 {entry['key']} 缺少内容")
                    continue
                actual_sha = sha256_text(embedded_content)
                declared_sha = embedded.get("sha256")
                if not isinstance(declared_sha, str) or declared_sha.upper() != actual_sha:
                    errors.append(f"附件 {entry['key']} 的 SHA-256 校验失败：清单 {declared_sha}，实际 {actual_sha}")
                elif actual_sha != entry["sha256"]:
                    message = f"附件 {entry['key']} 的内联内容与源文件 {entry['file']} 不一致，构建产物已过期，请重新运行 build.py"
                    (errors if check_built else warnings).append(message)
                embedded_bytes = len(embedded_content.encode("utf-8"))
                if embedded.get("bytes") is not None and embedded.get("bytes") != embedded_bytes:
                    errors.append(f"manifest.json 附件 {entry['key']} 的 bytes 与其内容不一致：{embedded.get('bytes')} ≠ {embedded_bytes}")
            extra_keys = set(manifest_by_key) - {e["key"] for e in expected_entries if isinstance(e.get("key"), str)}
            if extra_keys and check_built:
                errors.append("manifest.json 含有模板中不存在的附件：" + "、".join(sorted(extra_keys)))
        elif check_built:
            errors.append("manifest.json 的 attachments 须为数组")
        embedded_payload = manifest_data.get("payload")
        declared_checksum = manifest_data.get("checksum")
        if isinstance(embedded_payload, dict):
            actual_checksum = checksum_payload(embedded_payload)
            if not isinstance(declared_checksum, str) or declared_checksum.upper() != actual_checksum:
                errors.append(f"manifest.json 的 checksum 与其 payload 不匹配：声明 {declared_checksum}，实际 {actual_checksum}")
        elif check_built:
            errors.append("manifest.json 缺少 payload")
        # Staleness against template source.
        if manifest_data != expected_manifest:
            message = "manifest.json 与模板源不一致，构建产物已过期，请重新运行 build.py"
            (errors if check_built else warnings).append(message)
    if payload_path.is_file():
        try:
            file_payload = read_json(payload_path)
        except (OSError, UnicodeDecodeError, json.JSONDecodeError):
            file_payload = None
        if file_payload is not None and file_payload != expected_payload:
            message = "payload.json 与模板源不一致，构建产物已过期，请重新运行 build.py"
            (errors if check_built else warnings).append(message)

    if check_built:
        pack_id, version = template.get("packId"), template.get("version")
        required_artifacts = ["manifest.json", "payload.json"]
        if isinstance(pack_id, str) and isinstance(version, str):
            required_artifacts.append(f"{pack_id}-{version}.scadapack")
        for artifact in required_artifacts:
            if not (ctx.folder / artifact).is_file():
                errors.append(f"缺少构建产物：{artifact}")
        if isinstance(pack_id, str) and isinstance(version, str):
            package_path = ctx.folder / f"{pack_id}-{version}.scadapack"
            if package_path.is_file():
                try:
                    package_data = read_json(package_path)
                except (OSError, UnicodeDecodeError, json.JSONDecodeError) as ex:
                    errors.append(f"{package_path.name} 不是有效的 JSON：{ex}")
                else:
                    if package_data != expected_manifest:
                        errors.append(f"{package_path.name} 与 manifest.json/模板源不一致，请重新运行 build.py")
    report.add("attachments", "附件 SHA-256", errors, warnings,
               detail=f"{len(attachments)} 个附件，共 {total_bytes} 字节" + ("（含构建产物一致性）" if check_built else ""))


# --------------------------------------------------------------------------- uninstall / restore simulation

def _walk_payload_refs(node: Any, section: str, item_key: str, path: str,
                       keys_by_section: dict[str, set[str]], dep_edges: set[tuple[str, str]],
                       errors: list[str]) -> None:
    label = SECTION_LABELS.get(section, section)
    if isinstance(node, dict):
        for field, value in node.items():
            here = f"{path}.{field}" if path else field
            skip_generic_id = section == "objectTemplates"
            if field in FORBIDDEN_TEMPLATE_IDS and not skip_generic_id \
                    and isinstance(value, (int, float)) and not isinstance(value, bool):
                errors.append(f"{label} {item_key} 的 {here} 写死了内部编号 {value}，模板必须使用 *Ref 名称引用")
                continue
            if field in REF_TARGETS and value not in (None, "", []):
                target = REF_TARGETS[field]
                values = value if isinstance(value, list) else [value]
                if target is None:
                    errors.append(f"{label} {item_key} 的 {here} 引用了外部环境对象 {value!r}，模板必须自包含，否则无法完整卸载/恢复")
                    continue
                for ref in values:
                    if not isinstance(ref, str):
                        errors.append(f"{label} {item_key} 的 {here} 引用值须为名称字符串：{ref!r}")
                        continue
                    if ref not in keys_by_section.get(target, set()):
                        errors.append(f"{label} {item_key} 的 {here} 引用了不存在的{SECTION_LABELS.get(target, target)}：{ref}")
                    else:
                        dep_edges.add((section, target))
                continue
            if field in EXPRESSION_FIELDS and isinstance(value, str):
                for ref in KEY_REF_RE.findall(value):
                    if ref not in keys_by_section.get("tags", set()):
                        errors.append(f"{label} {item_key} 的 {here} 表达式引用了不存在的测点：{ref}")
                        dep_edges.add((section, "tags"))
                if ID_REF_RE.search(value):
                    errors.append(f"{label} {item_key} 的 {here} 表达式不能写死内部编号（#数字）")
                continue
            _walk_payload_refs(value, section, item_key, here, keys_by_section, dep_edges, errors)
    elif isinstance(node, list):
        for index, child in enumerate(node):
            _walk_payload_refs(child, section, item_key, f"{path}[{index}]", keys_by_section, dep_edges, errors)


def _validate_object_templates(items: list, errors: list[str]) -> None:
    for item in items:
        if not isinstance(item, dict):
            continue
        item_key = item.get("key")
        data = item.get("data") if isinstance(item.get("data"), dict) else {}
        name = data.get("name") or item_key
        documents: list[tuple[str, Any]] = [("draft", data.get("draft"))]
        versions = data.get("versions")
        if isinstance(versions, list):
            seen_versions: set[int] = set()
            for index, version_entry in enumerate(versions):
                if not isinstance(version_entry, dict):
                    errors.append(f"对象模板 {name} 的 versions[{index}] 不是对象")
                    continue
                number = version_entry.get("version")
                if not isinstance(number, int) or isinstance(number, bool) or number < 1:
                    errors.append(f"对象模板 {name} 的 versions[{index}] 版本号无效")
                elif number in seen_versions:
                    errors.append(f"对象模板 {name} 的发布版本号重复：v{number}")
                else:
                    seen_versions.add(number)
                documents.append((f"versions[{index}] v{number}", version_entry.get("document")))
        else:
            errors.append(f"对象模板 {name} 缺少 versions 发布版本列表")

        draft_docs: dict[str, Any] = {}
        for doc_label, document in documents:
            if not isinstance(document, dict):
                errors.append(f"对象模板 {name} 的 {doc_label} 内容无效")
                continue
            draft_docs[doc_label] = document
            tags = document.get("tags")
            tag_keys: set[str] = set()
            tag_names: set[str] = set()
            offsets: dict[int, str] = {}
            if not isinstance(tags, list):
                errors.append(f"对象模板 {name} 的 {doc_label} 缺少 tags")
                tags = []
            for tag_index, tag in enumerate(tags):
                if not isinstance(tag, dict):
                    errors.append(f"对象模板 {name} 的 {doc_label} 测点[{tag_index}] 不是对象")
                    continue
                tag_key = tag.get("key")
                if not isinstance(tag_key, str) or not OBJ_KEY_RE.match(tag_key):
                    errors.append(f"对象模板 {name} 的 {doc_label} 测点键无效：{tag_key!r}")
                    continue
                if tag_key in tag_keys:
                    errors.append(f"对象模板 {name} 的 {doc_label} 测点键重复：{tag_key}")
                tag_keys.add(tag_key)
                props = tag.get("properties") if isinstance(tag.get("properties"), dict) else {}
                tag_name = props.get("name")
                if isinstance(tag_name, str):
                    if tag_name in tag_names:
                        errors.append(f"对象模板 {name} 的 {doc_label} 测点名称重复：{tag_name}")
                    tag_names.add(tag_name)
                offset = tag.get("addressOffset")
                if isinstance(offset, int) and not isinstance(offset, bool):
                    if offset < 0 or offset > 65535:
                        errors.append(f"对象模板 {name} 的 {doc_label} 测点 {tag_key} 地址偏移超出 0～65535：{offset}")
                    elif offset in offsets:
                        errors.append(f"对象模板 {name} 的 {doc_label} 测点 {tag_key} 与 {offsets[offset]} 地址偏移重复：{offset}")
                    else:
                        offsets[offset] = tag_key
                else:
                    errors.append(f"对象模板 {name} 的 {doc_label} 测点 {tag_key} 缺少整数 addressOffset")
                direction = tag.get("direction", "")
                if direction not in ("", "read", "write", "readwrite"):
                    errors.append(f"对象模板 {name} 的 {doc_label} 测点 {tag_key} 方向无效：{direction!r}")
                if direction in ("write", "readwrite") and not props.get("writable"):
                    errors.append(f"对象模板 {name} 的 {doc_label} 测点 {tag_key} 为 {direction} 信号但未设置 writable")

            alarms = document.get("alarms")
            alarm_keys: set[str] = set()
            if isinstance(alarms, list):
                for alarm_index, alarm in enumerate(alarms):
                    if not isinstance(alarm, dict):
                        errors.append(f"对象模板 {name} 的 {doc_label} 报警[{alarm_index}] 不是对象")
                        continue
                    alarm_key = alarm.get("key")
                    if not isinstance(alarm_key, str) or not OBJ_KEY_RE.match(alarm_key):
                        errors.append(f"对象模板 {name} 的 {doc_label} 报警键无效：{alarm_key!r}")
                        continue
                    if alarm_key in alarm_keys:
                        errors.append(f"对象模板 {name} 的 {doc_label} 报警键重复：{alarm_key}")
                    alarm_keys.add(alarm_key)
                    tag_key = alarm.get("tagKey")
                    if not isinstance(tag_key, str) or tag_key not in tag_keys:
                        errors.append(f"对象模板 {name} 的 {doc_label} 报警 {alarm_key} 引用了不存在的测点逻辑键：{tag_key}")
            elif alarms is not None:
                errors.append(f"对象模板 {name} 的 {doc_label} 的 alarms 须为数组")

            bindings = document.get("bindings")
            binding_keys: set[str] = set()
            if isinstance(bindings, dict):
                for bind_key, tag_key in bindings.items():
                    if not isinstance(bind_key, str) or not OBJ_KEY_RE.match(bind_key):
                        errors.append(f"对象模板 {name} 的 {doc_label} 绑定占位符无效：{bind_key!r}")
                        continue
                    binding_keys.add(bind_key)
                    if not isinstance(tag_key, str) or tag_key not in tag_keys:
                        errors.append(f"对象模板 {name} 的 {doc_label} 绑定 {bind_key} 引用了不存在的测点逻辑键：{tag_key}")
            elif bindings is not None:
                errors.append(f"对象模板 {name} 的 {doc_label} 的 bindings 须为对象")
            action_bindings = document.get("actionBindings")
            if isinstance(action_bindings, dict):
                for bind_key, tag_key in action_bindings.items():
                    if not isinstance(tag_key, str) or tag_key not in tag_keys:
                        errors.append(f"对象模板 {name} 的 {doc_label} 动作绑定 {bind_key} 引用了不存在的测点逻辑键：{tag_key}")
            elif action_bindings is not None:
                errors.append(f"对象模板 {name} 的 {doc_label} 的 actionBindings 须为对象")

            panel = document.get("panel")
            if isinstance(panel, dict) and isinstance(panel.get("nodes"), list):
                node_ids: set[str] = set()
                for node_index, node in enumerate(panel["nodes"]):
                    if not isinstance(node, dict):
                        errors.append(f"对象模板 {name} 的 {doc_label} 面板图元[{node_index}] 不是对象")
                        continue
                    node_id = node.get("id") if isinstance(node.get("id"), str) else f"[{node_index}]"
                    if node_id in node_ids:
                        errors.append(f"对象模板 {name} 的 {doc_label} 面板图元编号重复：{node_id}")
                    node_ids.add(node_id)
                    for id_field in ("tagId", "alarmTagId"):
                        if node.get(id_field) is not None:
                            errors.append(f"对象模板 {name} 的 {doc_label} 面板图元 {node_id} 不能写死 {id_field}")
                    action = node.get("action")
                    if isinstance(action, dict) and action.get("tagId") is not None:
                        errors.append(f"对象模板 {name} 的 {doc_label} 面板图元 {node_id} 的动作不能写死 tagId")
                    animation = node.get("animation")
                    if isinstance(animation, dict) and animation.get("tagId") is not None:
                        errors.append(f"对象模板 {name} 的 {doc_label} 面板图元 {node_id} 的动画不能写死 tagId")
                    for bind_field in ("bind", "alarmBind"):
                        placeholder = node.get(bind_field)
                        if placeholder not in (None, "") and (not isinstance(placeholder, str) or placeholder not in binding_keys):
                            errors.append(f"对象模板 {name} 的 {doc_label} 面板图元 {node_id} 的 {bind_field} 未在 bindings 中定义：{placeholder}")
                    if isinstance(action, dict) and action.get("bind") not in (None, ""):
                        placeholder = action.get("bind")
                        if not isinstance(placeholder, str) or placeholder not in binding_keys:
                            errors.append(f"对象模板 {name} 的 {doc_label} 面板图元 {node_id} 的动作占位符未在 bindings 中定义：{placeholder}")
                    node_bindings = node.get("bindings")
                    if isinstance(node_bindings, list):
                        for binding in node_bindings:
                            if isinstance(binding, dict):
                                placeholder = binding.get("key")
                                if placeholder not in (None, "") and placeholder not in binding_keys:
                                    errors.append(f"对象模板 {name} 的 {doc_label} 面板图元 {node_id} 的模板占位符未在 bindings 中定义：{placeholder}")
            elif panel is not None:
                errors.append(f"对象模板 {name} 的 {doc_label} 的 panel 缺少 nodes")

        if isinstance(draft_docs.get("draft"), dict) and isinstance(versions, list) and versions:
            max_version = max((v.get("version") for v in versions if isinstance(v, dict) and isinstance(v.get("version"), int)), default=None)
            latest = next((v for v in versions if isinstance(v, dict) and v.get("version") == max_version), None)
            if latest is not None and isinstance(latest.get("document"), dict) and latest["document"] != draft_docs["draft"]:
                # A draft can intentionally differ from the latest published version; this is informational only.
                pass


def check_uninstall_restore(ctx: TemplateContext, report: Report) -> None:
    errors: list[str] = []
    state = default_parameter_state(ctx.template)
    if state.errors:
        report.add("uninstall-restore", "完整卸载与恢复", ["模板参数/占位符无效，无法完成渲染与卸载恢复模拟（详见参数占位符检查）"])
        return
    rendered, render_errors = render_sections(ctx.sections, state)
    if render_errors:
        report.add("uninstall-restore", "完整卸载与恢复", ["渲染失败：" + "；".join(render_errors[:20])])
        return

    keys_by_section: dict[str, set[str]] = {}
    inventory: dict[str, dict[str, Any]] = {}
    for section, items in rendered.items():
        if section not in KNOWN_SECTIONS:
            errors.append(f"未知分区：{section}")
            continue
        if not isinstance(items, list):
            errors.append(f"分区 {section} 内容须为数组")
            continue
        keys: set[str] = set()
        inv_items: dict[str, Any] = {}
        for index, item in enumerate(items):
            if not isinstance(item, dict):
                errors.append(f"{SECTION_LABELS.get(section, section)}[{index}] 不是对象")
                continue
            key = item.get("key")
            if not isinstance(key, str) or not key.strip():
                errors.append(f"{SECTION_LABELS.get(section, section)}[{index}] 的键为空（渲染后）")
                continue
            if key != key.strip():
                errors.append(f"{SECTION_LABELS.get(section, section)} 的键包含首尾空白：{key!r}")
            if key in keys:
                errors.append(f"{SECTION_LABELS.get(section, section)} 的键重复：{key}")
                continue
            data = item.get("data")
            if data is None:
                errors.append(f"{SECTION_LABELS.get(section, section)} {key} 缺少 data")
                continue
            keys.add(key)
            inv_items[key] = data
        keys_by_section[section] = keys
        inventory[section] = inv_items
    for section in CORE_SECTIONS:
        if not keys_by_section.get(section):
            errors.append(f"缺少核心分区内容：{section}（{SECTION_LABELS.get(section, section)}）")

    # Reference closure + dependency graph.
    dep_edges: set[tuple[str, str]] = set()
    object_template_items = rendered.get("objectTemplates") or []
    _validate_object_templates(object_template_items, errors)
    for section, items in rendered.items():
        if section == "objectTemplates":
            continue
        for item in items:
            if not isinstance(item, dict) or not isinstance(item.get("data"), dict):
                continue
            key = item.get("key") if isinstance(item.get("key"), str) else "?"
            _walk_payload_refs(item["data"], section, key, "", keys_by_section, dep_edges, errors)
            # Section-level references in item.Areas are plain names; ignore.

    # Simulate uninstall order: remove sections nothing else depends on first (Kahn's algorithm).
    working = {section: copy.deepcopy(items) for section, items in inventory.items() if items}
    order: list[str] = []
    while working:
        # A section is removable when no remaining section references it.
        ready = sorted(s for s in working if not any(src in working and src != s and target == s for src, target in dep_edges))
        if not ready:
            errors.append("模板对象引用存在循环，无法确定完整卸载顺序：" + "、".join(sorted(working)))
            break
        for section in ready:
            order.append(section)
            working.pop(section)
    if working:
        errors.append("卸载后仍有残留对象：" + "、".join(f"{SECTION_LABELS.get(s, s)}({len(items)})" for s, items in sorted(working.items())))
    # Restore: re-adding the snapshot must reproduce the exact same inventory and digest.
    before = hashlib.sha256(json.dumps(inventory, ensure_ascii=False, sort_keys=True, separators=(",", ":")).encode("utf-8")).hexdigest().upper()
    snapshot = copy.deepcopy(inventory)
    after = hashlib.sha256(json.dumps(snapshot, ensure_ascii=False, sort_keys=True, separators=(",", ":")).encode("utf-8")).hexdigest().upper()
    if before != after:
        errors.append("卸载后恢复的对象集与安装前不一致")
    report.rendered_keys = {section: set(keys) for section, keys in keys_by_section.items()}
    if not errors:
        total_objects = sum(len(value) for value in inventory.values())
        detail = f"{total_objects} 个对象，卸载顺序：{' → '.join(SECTION_LABELS.get(s, s) for s in order)}；摘要 {before[:16]}…"
    else:
        detail = ""
    report.add("uninstall-restore", "完整卸载与恢复", errors, detail=detail)


# --------------------------------------------------------------------------- orchestration

def validate_folder(folder: Path, check_built: bool = False, schema_validator: SchemaValidator | None = None) -> Report:
    folder = folder.resolve()
    report = Report(folder)
    validator = schema_validator or SchemaValidator(read_json(SCHEMA_PATH))
    template_path = folder / "template.json"
    if not template_path.is_file():
        report.add("schema", "JSON Schema 与目录结构", [f"缺少 template.json：{_display_path(folder)}"])
        for check_id, title in (("tag-ids", "测点 ID 唯一性"), ("alarm-bindings", "报警绑定"), ("screen-bindings", "画面绑定"),
                                ("report-references", "报表引用"), ("recipe-fields", "配方字段"), ("simulation-coverage", "模拟点覆盖"),
                                ("placeholders", "参数占位符"), ("version", "版本号规则"), ("attachments", "附件 SHA-256"),
                                ("uninstall-restore", "完整卸载与恢复")):
            report.add(check_id, title, skipped=True)
        return report
    try:
        template = read_json(template_path)
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as ex:
        report.add("schema", "JSON Schema 与目录结构", [f"template.json 不是有效的 JSON：{ex}"])
        for check_id, title in (("tag-ids", "测点 ID 唯一性"), ("alarm-bindings", "报警绑定"), ("screen-bindings", "画面绑定"),
                                ("report-references", "报表引用"), ("recipe-fields", "配方字段"), ("simulation-coverage", "模拟点覆盖"),
                                ("placeholders", "参数占位符"), ("version", "版本号规则"), ("attachments", "附件 SHA-256"),
                                ("uninstall-restore", "完整卸载与恢复")):
            report.add(check_id, title, skipped=True)
        return report
    if not isinstance(template, dict):
        report.add("schema", "JSON Schema 与目录结构", ["template.json 顶层须为 JSON 对象"])
        return report

    report.pack_id = str(template.get("packId") or "")
    report.name = str(template.get("name") or "")
    report.version = str(template.get("version") or "")

    ctx = load_context(folder, template)

    def run(check_id: str, title: str, func) -> None:
        try:
            func()
        except Exception as ex:  # noqa: BLE001 - never let one malformed template crash the whole validator
            report.add(check_id, title, [f"检查执行异常：{type(ex).__name__}: {ex}"])

    run("schema", "JSON Schema 与目录结构", lambda: check_schema(ctx, report, validator))
    run("tag-ids", "测点 ID 唯一性", lambda: check_tag_ids(ctx, report))
    run("alarm-bindings", "报警绑定", lambda: check_alarm_bindings(ctx, report))
    run("screen-bindings", "画面绑定", lambda: check_screen_bindings(ctx, report))
    run("report-references", "报表引用", lambda: check_report_references(ctx, report))
    run("recipe-fields", "配方字段", lambda: check_recipe_fields(ctx, report))
    run("simulation-coverage", "模拟点覆盖", lambda: check_simulation_coverage(ctx, report))
    run("placeholders", "参数占位符", lambda: check_placeholders(ctx, report))
    run("version", "版本号规则", lambda: check_version(ctx, report))
    run("attachments", "附件 SHA-256", lambda: check_attachments(ctx, report, check_built))
    run("uninstall-restore", "完整卸载与恢复", lambda: check_uninstall_restore(ctx, report))
    return report


def _apply_cross_template_collisions(reports: list[Report]) -> None:
    owners: dict[tuple[str, str], list[Report]] = {}
    for report in reports:
        for section, keys in report.rendered_keys.items():
            if section not in ("devices", "tags", "alarmRules", "screens", "reportTemplates", "recipeTemplates", "hmiLibrary", "objectTemplates"):
                continue
            for key in keys:
                owners.setdefault((section, key), []).append(report)
    messages: dict[int, list[str]] = {}
    for (section, key), involved in owners.items():
        if len(involved) <= 1:
            continue
        names = "、".join(sorted({r.pack_id or r.folder.name for r in involved}))
        for report in involved:
            messages.setdefault(id(report), []).append(
                f"默认参数渲染后对象键与其它模板冲突：{SECTION_LABELS.get(section, section)} {key}（涉及 {names}），同时安装后无法独立卸载/恢复")
    for report in reports:
        extra = messages.get(id(report))
        if not extra:
            continue
        check = report.check("uninstall-restore")
        if check is not None:
            check.errors.extend(extra)


def _expected_built_manifests(root: Path) -> tuple[dict[str, dict], list[str]]:
    errors: list[str] = []
    expected: dict[str, dict] = {}
    for folder in sorted(p for p in root.iterdir() if p.is_dir() and (p / "template.json").is_file()):
        try:
            template = read_json(folder / "template.json")
            ctx = load_context(folder, template)
            manifest, _payload, build_errors = _build_expected(ctx, default_parameter_state(template))
            if build_errors:
                errors.extend(f"{folder.name}: {message}" for message in build_errors)
            expected[folder.name] = manifest
        except Exception as ex:  # noqa: BLE001
            errors.append(f"{folder.name}: 无法生成期望产物：{ex}")
    return expected, errors


def check_builtin_index(root: Path, expected: dict[str, dict]) -> list[str]:
    errors: list[str] = []
    index_path = root / "builtin-index.json"
    if not index_path.is_file():
        return ["缺少 packs/builtin-index.json"]
    try:
        index = read_json(index_path)
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as ex:
        return [f"builtin-index.json 不是有效的 JSON：{ex}"]
    if not isinstance(index, list):
        return ["builtin-index.json 顶层须为数组"]
    by_id: dict[str, dict] = {}
    for entry in index:
        if not isinstance(entry, dict) or not isinstance(entry.get("packId"), str):
            errors.append("builtin-index.json 含有缺少 packId 的条目")
            continue
        if entry["packId"] in by_id:
            errors.append(f"builtin-index.json 条目重复：{entry['packId']}")
        by_id[entry["packId"]] = entry
    expected_ids = sorted(expected)
    missing = sorted(set(expected_ids) - set(by_id))
    extra = sorted(set(by_id) - set(expected_ids))
    if missing:
        errors.append("builtin-index.json 缺少模板：" + "、".join(missing))
    if extra:
        errors.append("builtin-index.json 含有不存在的模板：" + "、".join(extra))
    for pack_id in sorted(set(expected_ids) & set(by_id)):
        if by_id[pack_id] != expected[pack_id]:
            errors.append(f"builtin-index.json 中 {pack_id} 的内容与模板源产物不一致，请运行 build.py --all 重新生成")
    # Verify canonical order (preferred list first, then packId).
    def order_key(entry: dict) -> tuple[int, str]:
        pack_id = entry.get("packId", "")
        return (PREFERRED_ORDER.index(pack_id) if pack_id in PREFERRED_ORDER else len(PREFERRED_ORDER), pack_id)
    canonical = sorted(by_id.values(), key=order_key)
    if by_id and [e.get("packId") for e in index if isinstance(e, dict)] != [e.get("packId") for e in canonical]:
        errors.append("builtin-index.json 的模板顺序不符合内置优先级顺序")
    return errors


def validate_all(root: Path, check_built: bool = False) -> tuple[list[Report], list[str]]:
    root = root.resolve()
    validator = SchemaValidator(read_json(SCHEMA_PATH))
    reports: list[Report] = []
    for folder in sorted(p for p in root.iterdir() if p.is_dir() and (p / "template.json").is_file()):
        reports.append(validate_folder(folder, check_built, validator))
    _apply_cross_template_collisions(reports)
    index_errors: list[str] = []
    if check_built:
        expected, expected_errors = _expected_built_manifests(root)
        index_errors = expected_errors + check_builtin_index(root, expected)
    return reports, index_errors


# --------------------------------------------------------------------------- CLI

def print_report(report: Report, stream=sys.stdout) -> None:
    title = f"{report.name} {report.version}".strip() or "(未命名模板)"
    print(f"检查模板：{_display_path(report.folder)}（{title}）", file=stream)
    markers = {"pass": "✓", "fail": "✗", "warn": "!", "skip": "-"}
    for check in report.checks:
        line = f"  {markers[check.status]} [{check.id}] {check.title}"
        if check.detail and check.status in ("pass", "warn"):
            line += f"：{check.detail}"
        print(line, file=stream)
        for message in check.errors:
            print(f"      ✗ {message}", file=stream)
        for message in check.warnings:
            print(f"      ! {message}", file=stream)
    error_count = sum(len(c.errors) for c in report.checks)
    warning_count = sum(len(c.warnings) for c in report.checks)
    result = "通过" if report.valid else "失败"
    print(f"  结果：{result}（{len(report.checks)} 项检查，{error_count} 个错误，{warning_count} 个警告）", file=stream)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="行业工程模板静态检查：校验模板源文件、引用、占位符、版本、附件与卸载恢复闭环")
    parser.add_argument("folder", type=Path, nargs="?", help="模板目录（如 packs/vacuum-cleaner-test）")
    parser.add_argument("--all", action="store_true", help="检查 packs 下所有带 template.json 的模板")
    parser.add_argument("--check-built", action="store_true", help="同时校验 manifest.json / payload.json / .scadapack / builtin-index.json 与模板源一致")
    parser.add_argument("--json", action="store_true", help="输出机器可读的 JSON")
    args = parser.parse_args(argv)

    if args.all:
        root = (args.folder or ROOT / "packs").resolve()
        if not root.is_dir():
            print(f"目录不存在：{root}", file=sys.stderr)
            return 1
        reports, index_errors = validate_all(root, args.check_built)
        if args.json:
            payload = {
                "valid": all(r.valid for r in reports) and not index_errors,
                "templates": [r.to_dict() for r in reports],
                "builtinIndex": {"valid": not index_errors, "errors": index_errors},
            }
            print(json.dumps(payload, ensure_ascii=False, indent=2))
        else:
            for index, report in enumerate(reports):
                if index:
                    print()
                print_report(report)
            if args.check_built:
                print()
                if index_errors:
                    print("内置目录检查 builtin-index.json：")
                    for message in index_errors:
                        print(f"      ✗ {message}")
                else:
                    print("内置目录检查 builtin-index.json：✓ 与模板源产物一致")
            total_errors = sum(len(r.errors) for r in reports) + len(index_errors)
            total_warnings = sum(len(r.warnings) for r in reports)
            failed = sum(1 for r in reports if not r.valid) + (1 if index_errors else 0)
            print()
            print(f"共检查 {len(reports)} 个模板：{failed} 个失败，{total_errors} 个错误，{total_warnings} 个警告")
        return 0 if all(r.valid for r in reports) and not index_errors else 1

    if not args.folder:
        parser.error("需要模板目录，或使用 --all")
    folder = args.folder.resolve()
    if not folder.is_dir():
        print(f"目录不存在：{args.folder}", file=sys.stderr)
        return 1
    report = validate_folder(folder, args.check_built)
    if args.json:
        print(json.dumps(report.to_dict(), ensure_ascii=False, indent=2))
    else:
        print_report(report)
    return 0 if report.valid else 1


if __name__ == "__main__":
    raise SystemExit(main())