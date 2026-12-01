"""Parse every GitHub Actions workflow with a real YAML parser.

A syntax error in ci.yml prevents that workflow from starting, so this check
is invoked by workflow-yaml.yml rather than by a step inside ci.yml.
"""
from pathlib import Path
import sys

import yaml

root = Path(__file__).resolve().parents[2]
directory = root / ".github" / "workflows"
workflows = sorted(directory.glob("*.yml")) + sorted(directory.glob("*.yaml"))
if not workflows:
    print("no workflow files found", file=sys.stderr)
    sys.exit(1)

failed = False
for path in workflows:
    relative = path.relative_to(root)
    try:
        with path.open(encoding="utf-8") as handle:
            documents = list(yaml.safe_load_all(handle))
    except yaml.YAMLError as error:
        print(f"{relative}: {error}", file=sys.stderr)
        failed = True
        continue
    if not documents or not isinstance(documents[0], dict) or "jobs" not in documents[0]:
        print(f"{relative}: workflow has no jobs", file=sys.stderr)
        failed = True

if failed:
    sys.exit(1)
print(f"parsed {len(workflows)} workflow files")
