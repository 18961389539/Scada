#!/usr/bin/env bash
# 统一构建信息与文档基线门禁（Linux / macOS 入口）。
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SCRIPT="$ROOT/tools/ci/check-baseline.py"
if command -v py >/dev/null 2>&1 && py -3 --version >/dev/null 2>&1; then
  exec py -3 "$SCRIPT" "$@"
fi
if command -v python3 >/dev/null 2>&1 && python3 --version >/dev/null 2>&1; then
  exec python3 "$SCRIPT" "$@"
fi
if command -v python >/dev/null 2>&1 && python --version >/dev/null 2>&1; then
  exec python "$SCRIPT" "$@"
fi
echo '未找到可用的 Python 3，无法执行基线门禁。' >&2
exit 1
