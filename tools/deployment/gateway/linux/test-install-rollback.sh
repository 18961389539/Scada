#!/usr/bin/env bash
# Linux Gateway 安装/升级/失败自动回滚演练：使用临时目录与 PATH 替身，不触发真实 systemd。
set -euo pipefail
ROOT="$(cd "$(dirname "$0")" && pwd)"
TMP="$(mktemp -d)"
cleanup() { rm -rf "$TMP"; }
trap cleanup EXIT

mkdir -p "$TMP/bin" "$TMP/systemd" "$TMP/pkg-v1" "$TMP/pkg-v2"
printf 'v1\n' > "$TMP/pkg-v1/Scada.Gateway.Host.dll"
printf '{}\n' > "$TMP/pkg-v1/Scada.Gateway.Host.runtimeconfig.json"
printf 'v2\n' > "$TMP/pkg-v2/Scada.Gateway.Host.dll"
printf '{}\n' > "$TMP/pkg-v2/Scada.Gateway.Host.runtimeconfig.json"
python3 - "$TMP/identity.json" <<'PY'
import json, sys
json.dump({"gatewayId": 7, "serverUrl": "https://center.example/", "token": "A" * 48}, open(sys.argv[1], "w"))
PY

cat > "$TMP/bin/id" <<'SH'
#!/usr/bin/env bash
if [ "${1:-}" = "-u" ]; then echo 0; exit 0; fi
if [ "${1:-}" = "-gn" ]; then echo scada-test; exit 0; fi
exit 0
SH
cat > "$TMP/bin/chown" <<'SH'
#!/usr/bin/env bash
exit 0
SH
cat > "$TMP/bin/useradd" <<'SH'
#!/usr/bin/env bash
echo "useradd $*" >> "$SYSTEMCTL_LOG"
exit 0
SH
cat > "$TMP/bin/runuser" <<'SH'
#!/usr/bin/env bash
# 替身：runuser -u user -- cmd...
shift 2
[ "${1:-}" = "--" ] && shift
exec "$@"
SH
cat > "$TMP/bin/dotnet" <<'SH'
#!/usr/bin/env bash
# 替身：仅记录 ValidateConfig / ValidateUpgrade 调用，不启动真实网关。
echo "dotnet $*" >> "$SYSTEMCTL_LOG"
exit 0
SH
cat > "$TMP/bin/systemctl" <<'SH'
#!/usr/bin/env bash
echo "systemctl $*" >> "$SYSTEMCTL_LOG"
case "${1:-}" in
  enable|start)
    target="$(readlink -f "$SCADA_GATEWAY_PREFIX/current")"
    base="$(basename "$target")"
    if [ "$base" != "${FAKE_FAIL_VERSION:-}" ]; then
      mkdir -p "$SCADA_GATEWAY_DATA"
      python3 - "$SCADA_GATEWAY_DATA/status.json" <<'PY'
import json, sys, time
json.dump({"gatewayId": 7, "updatedTs": int(time.time()*1000)}, open(sys.argv[1], "w"))
PY
    fi
    ;;
  is-active) exit 0 ;;
esac
exit 0
SH
chmod +x "$TMP/bin/"*

export PATH="$TMP/bin:$PATH"
export SCADA_GATEWAY_PREFIX="$TMP/opt/scada-gateway"
export SCADA_GATEWAY_DATA="$TMP/var/lib/scada-gateway"
export SCADA_GATEWAY_ETC="$TMP/etc/scada-gateway"
export SCADA_GATEWAY_LOG="$TMP/var/log/scada-gateway"
export SCADA_GATEWAY_SERVICE="scada-gateway-test"
export SCADA_GATEWAY_USER="scada-test"
export SCADA_GATEWAY_SYSTEMD_DIR="$TMP/systemd"
export SCADA_GATEWAY_WAIT_ATTEMPTS=2
export SCADA_GATEWAY_WAIT_INTERVAL=0
export SYSTEMCTL_LOG="$TMP/systemctl.log"
: > "$SYSTEMCTL_LOG"
fail() { echo "FAIL: $*" >&2; exit 1; }
current_target() { readlink -f "$SCADA_GATEWAY_PREFIX/current"; }

# 1. 安装：独立目录、配置权限、systemd 占位符替换、先校验后切 current。
bash "$ROOT/install.sh" "$TMP/pkg-v1" "$TMP/identity.json" "1.0.0" >/dev/null
[ "$(current_target)" = "$SCADA_GATEWAY_PREFIX/releases/1.0.0" ] || fail "install did not select v1"
[ -f "$SCADA_GATEWAY_ETC/gateway.json" ] || fail "install did not write gateway.json"
[ "$(stat -c '%a' "$SCADA_GATEWAY_ETC/gateway.json")" = "640" ] || fail "gateway.json mode must be 640"
grep -q "GatewayConfig=$SCADA_GATEWAY_ETC/gateway.json" "$SCADA_GATEWAY_SYSTEMD_DIR/scada-gateway-test.service" || fail "unit missing config path"
grep -q "ReadWritePaths=$SCADA_GATEWAY_DATA $SCADA_GATEWAY_LOG" "$SCADA_GATEWAY_SYSTEMD_DIR/scada-gateway-test.service" || fail "unit missing write paths"
grep -q -- "--ValidateConfig=true" "$SYSTEMCTL_LOG" || fail "install skipped config validation"
if bash "$ROOT/install.sh" "$TMP/pkg-v2" "$TMP/identity.json" "9.9.9" >/dev/null 2>&1; then fail "reinstall must be refused"; fi

# 2. 正常升级：保留升级前数据快照并切换 current。
printf 'old-db\n' > "$SCADA_GATEWAY_DATA/gateway.db"
echo '{"Confirmed":true}' > "$SCADA_GATEWAY_DATA/last-confirmed.json"
bash "$ROOT/upgrade.sh" "$TMP/pkg-v2" "2.0.0" >/dev/null
[ "$(current_target)" = "$SCADA_GATEWAY_PREFIX/releases/2.0.0" ] || fail "upgrade did not select v2"
grep -q -- "--ValidateUpgrade=true" "$SYSTEMCTL_LOG" || fail "upgrade skipped compatibility precheck"
[ "$(cat "$(cat "$SCADA_GATEWAY_PREFIX/previous-snapshot")/gateway.db")" = "old-db" ] || fail "upgrade did not snapshot gateway.db"

# 3. 模拟新版本启动后不写 status.json：升级自动回退 v2 并恢复本次升级前数据。
printf 'migrated-db\n' > "$SCADA_GATEWAY_DATA/gateway.db"
FAKE_FAIL_VERSION="2.0.1"
mkdir -p "$TMP/pkg-v3"; printf 'v3\n' > "$TMP/pkg-v3/Scada.Gateway.Host.dll"; printf '{}\n' > "$TMP/pkg-v3/Scada.Gateway.Host.runtimeconfig.json"
if FAKE_FAIL_VERSION="2.0.1" bash "$ROOT/upgrade.sh" "$TMP/pkg-v3" "2.0.1" >/dev/null 2>&1; then fail "failed upgrade must exit non-zero"; fi
[ "$(current_target)" = "$SCADA_GATEWAY_PREFIX/releases/2.0.0" ] || fail "automatic rollback did not restore v2"
[ "$(cat "$SCADA_GATEWAY_DATA/gateway.db")" = "migrated-db" ] || fail "automatic rollback did not restore pre-upgrade data snapshot"

echo "PASS: gateway linux install/upgrade/automatic-rollback drill"
