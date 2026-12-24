"""Unit tests for the industry template static validator and build gate.

Run: python -m unittest discover -s tools/industry-pack -p "test_*.py" -v
"""
from __future__ import annotations

import contextlib
import io
import json
import shutil
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

TOOL_DIR = Path(__file__).resolve().parent
ROOT = TOOL_DIR.parents[1]
sys.path.insert(0, str(TOOL_DIR))

import build  # noqa: E402
import validate  # noqa: E402

EXPECTED_CHECKS = [
    "schema", "tag-ids", "alarm-bindings", "screen-bindings", "report-references",
    "recipe-fields", "simulation-coverage", "placeholders", "version", "attachments", "uninstall-restore",
]


def load(path: Path):
    return json.loads(path.read_text(encoding="utf-8"))


def save(path: Path, value) -> None:
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def find_node_with_key(node, key: str):
    if isinstance(node, dict):
        if key in node:
            return node
        for child in node.values():
            found = find_node_with_key(child, key)
            if found is not None:
                return found
    elif isinstance(node, list):
        for child in node:
            found = find_node_with_key(child, key)
            if found is not None:
                return found
    return None


class ValidateAllBuiltInsTests(unittest.TestCase):
    def test_all_built_in_templates_pass_every_check(self):
        reports, index_errors = validate.validate_all(ROOT / "packs", check_built=True)
        self.assertTrue(reports, "should discover built-in templates")
        self.assertEqual([r.pack_id for r in reports], sorted(r.pack_id for r in reports))
        self.assertIn("test-bench", [r.pack_id for r in reports])
        self.assertEqual(index_errors, [])
        for report in reports:
            self.assertTrue(report.valid, f"{report.pack_id}: {report.errors}")
            self.assertEqual([c.id for c in report.checks], EXPECTED_CHECKS)
            self.assertFalse([c for c in report.checks if c.status == "fail"], report.pack_id)

    def test_cli_all_check_built_json_is_machine_readable(self):
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = validate.main(["--all", "--check-built", "--json"])
        payload = json.loads(output.getvalue())
        self.assertEqual(code, 0)
        self.assertTrue(payload["valid"])
        self.assertTrue(payload["builtinIndex"]["valid"])
        self.assertGreaterEqual(len(payload["templates"]), 7)
        for template in payload["templates"]:
            self.assertEqual([check["id"] for check in template["checks"]], EXPECTED_CHECKS)

    def test_missing_template_directory_fails_cli(self):
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(validate.main([str(ROOT / "packs" / "not-a-template")]), 1)


class BrokenTemplateTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.folder = Path(self._tmp.name) / "vacuum-cleaner-test"
        shutil.copytree(ROOT / "packs" / "vacuum-cleaner-test", self.folder)

    def tearDown(self):
        self._tmp.cleanup()

    def mutate(self) -> None:
        template_path = self.folder / "template.json"
        template = load(template_path)
        template["format"] = 2
        template["version"] = "01.0.0"
        template["source"] = "scada-samples/vacuum-cleaner-test@01.0.0"
        save(template_path, template)

        tags_path = self.folder / "tags" / "tags.json"
        tags = load(tags_path)
        tags.append(json.loads(json.dumps(tags[0])))
        save(tags_path, tags)

        alarms_path = self.folder / "alarms" / "alarms.json"
        alarms = load(alarms_path)
        alarms[0]["data"]["tagRef"] = "missing-tag"
        save(alarms_path, alarms)

        screens_path = self.folder / "screens" / "screens.json"
        screens = load(screens_path)
        node = find_node_with_key(screens[0]["data"]["draft"]["nodes"], "tagRef")
        if node is None:
            node = {"id": "broken-node", "type": "value", "x": 0, "y": 0, "width": 10, "height": 10, "tagRef": "missing-screen-tag"}
            screens[0]["data"]["draft"]["nodes"].append(node)
        else:
            node["tagRef"] = "missing-screen-tag"
        save(screens_path, screens)

        reports_path = self.folder / "reports" / "report-templates.json"
        reports = load(reports_path)
        reports[0]["data"]["columns"][0]["tagRef"] = "missing-report-tag"
        save(reports_path, reports)

        recipes_path = self.folder / "recipes" / "recipe-templates.json"
        recipes = load(recipes_path)
        recipes[0]["data"]["recipes"][0]["values"][0]["key"] = "ghostParam"
        save(recipes_path, recipes)

        devices_path = self.folder / "devices" / "devices.json"
        devices = load(devices_path)
        devices[0]["data"]["host"] = "{{missingParam}}"
        devices[0]["data"]["name"] = "{{stationName}}"
        devices[0]["key"] = "{{stationName}}"
        save(devices_path, devices)

    def test_validator_reports_all_broken_categories_in_one_run(self):
        self.mutate()
        report = validate.validate_folder(self.folder)
        self.assertFalse(report.valid)
        failed = {check.id: check for check in report.checks if check.status == "fail"}
        self.assertIn("schema", failed)
        self.assertIn("tag-ids", failed)
        self.assertIn("alarm-bindings", failed)
        self.assertIn("screen-bindings", failed)
        self.assertIn("report-references", failed)
        self.assertIn("recipe-fields", failed)
        self.assertIn("placeholders", failed)
        self.assertIn("version", failed)
        self.assertTrue(any("测点 ID 重复" in message for message in failed["tag-ids"].errors))
        self.assertTrue(any("报警规则" in message for message in failed["alarm-bindings"].errors))
        self.assertTrue(any("画面" in message for message in failed["screen-bindings"].errors))
        self.assertTrue(any("报表" in message for message in failed["report-references"].errors))
        self.assertTrue(any("配方" in message for message in failed["recipe-fields"].errors))
        self.assertTrue(any("missingParam" in message for message in failed["placeholders"].errors))
        self.assertTrue(any("版本" in message for message in failed["version"].errors))

    def test_invalid_template_cannot_be_built_and_artifacts_stay_untouched(self):
        tags_path = self.folder / "tags" / "tags.json"
        tags = load(tags_path)
        tags.append(json.loads(json.dumps(tags[0])))
        save(tags_path, tags)
        manifest_path = self.folder / "manifest.json"
        before = manifest_path.read_bytes()
        stderr = io.StringIO()
        with contextlib.redirect_stderr(stderr), mock.patch.object(sys, "argv", ["build.py", str(self.folder)]):
            code = build.main()
        self.assertEqual(code, 1)
        message = stderr.getvalue()
        self.assertIn("拒绝打包", message)
        self.assertIn("测点 ID 重复", message)
        self.assertEqual(manifest_path.read_bytes(), before)
        with self.assertRaises(build.TemplateValidationError):
            build.build(self.folder)
        self.assertEqual(manifest_path.read_bytes(), before)

    def test_bad_version_and_undefined_placeholder_are_detected(self):
        template_path = self.folder / "template.json"
        template = load(template_path)
        template["version"] = "01.0.0"
        template["source"] = "scada-samples/vacuum-cleaner-test@01.0.0"
        save(template_path, template)
        devices_path = self.folder / "devices" / "devices.json"
        devices = load(devices_path)
        devices[0]["data"]["host"] = "{{undefinedHost}}"
        save(devices_path, devices)
        report = validate.validate_folder(self.folder)
        self.assertFalse(report.valid)
        version = report.check("version")
        placeholders = report.check("placeholders")
        self.assertIsNotNone(version)
        self.assertIsNotNone(placeholders)
        self.assertTrue(any("版本" in message for message in version.errors))
        self.assertTrue(any("undefinedHost" in message for message in placeholders.errors))

    def test_attachment_tampering_is_detected(self):
        target = Path(self._tmp.name) / "test-bench"
        shutil.copytree(ROOT / "packs" / "test-bench", target)
        csv_path = target / "simulation" / "simulation-points.csv"
        text = csv_path.read_text(encoding="utf-8")
        self.assertIn("false", text)
        csv_path.write_text(text.replace("false", "true", 1), encoding="utf-8")
        report = validate.validate_folder(target, check_built=True)
        self.assertFalse(report.valid)
        attachments = report.check("attachments")
        self.assertIsNotNone(attachments)
        self.assertEqual(attachments.status, "fail")
        self.assertTrue(attachments.errors, "tampered attachment/source mismatch should be reported")


if __name__ == "__main__":
    unittest.main()