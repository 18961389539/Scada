# shellcheck shell=bash
# Linux Gateway 公共路径与校验函数：程序、配置、数据、日志、证书五个目录完全独立。
set -euo pipefail
PREFIX="${SCADA_GATEWAY_PREFIX:-/opt/scada-gateway}"
DATA="${SCADA_GATEWAY_DATA:-/var/lib/scada-gateway}"
ETC="${SCADA_GATEWAY_ETC:-/etc/scada-gateway}"
LOG="${SCADA_GATEWAY_LOG:-/var/log/scada-gateway}"
CERTS="${SCADA_GATEWAY_CERTS:-$ETC/certs}"
SERVICE="${SCADA_GATEWAY_SERVICE:-scada-gateway}"
RUN_USER="${SCADA_GATEWAY_USER:-scada-gateway}"
SYSTEMD_DIR="${SCADA_GATEWAY_SYSTEMD_DIR:-/etc/systemd/system}"
CONFIG="$ETC/gateway.json"
WAIT_ATTEMPTS="${SCADA_GATEWAY_WAIT_ATTEMPTS:-60}"
WAIT_INTERVAL="${SCADA_GATEWAY_WAIT_INTERVAL:-2}"

die() { echo "错误：$*" >&2; exit 1; }
need_root() { [ "$(id -u)" -eq 0 ] || die "需要 root 权限"; }

# 强制验签与逐文件哈希在改动目录或服务之前完成；产品固定为 Scada.Gateway。
verify_package() {
  [ "${SCADA_REQUIRE_SIGNATURE:-0}" = "1" ] || return 0
  local script_dir; script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
  bash "$script_dir/verify-release.sh" "$1" --require-signature \
    --product Scada.Gateway --public-key "${SCADA_PUBLIC_KEY:-}"
}

current_release() { readlink -f "$PREFIX/current" 2>/dev/null || true; }

expected_gateway_id() {
  python3 - "$CONFIG" <<'PY'
import json, sys
with open(sys.argv[1], encoding="utf-8") as f:
    print(int(json.load(f)["GatewayAgent"]["GatewayId"]))
PY
}

# GatewayAgentService 写出 status.json 才说明新进程真正开始工作；仅 systemctl active 不足以证明新版本生效。
wait_ready() {
  local not_before="${1:-0}" gateway_id i status="$DATA/status.json"
  gateway_id="$(expected_gateway_id)"
  for i in $(seq 1 "$WAIT_ATTEMPTS"); do
    if systemctl is-active --quiet "$SERVICE" && [ -f "$status" ]; then
      if python3 - "$status" "$gateway_id" "$not_before" <<'PY'
import json, sys
try:
    with open(sys.argv[1], encoding="utf-8") as f:
        data = json.load(f)
    ok = int(data.get("gatewayId", 0)) == int(sys.argv[2]) and int(data.get("updatedTs", 0)) >= int(sys.argv[3])
except Exception:
    ok = False
raise SystemExit(0 if ok else 1)
PY
      then return 0; fi
    fi
    sleep "$WAIT_INTERVAL"
  done
  return 1
}

now_ms() { python3 -c 'import time; print(int(time.time()*1000))'; }
