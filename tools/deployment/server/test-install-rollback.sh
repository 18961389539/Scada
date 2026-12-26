#!/usr/bin/env bash
# Linux 安装/升级/回退演练：全部落在临时目录与 PATH 替身中，不触碰真实 systemd 与系统账户。
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
TMP="$(mktemp -d)"
cleanup() { rm -rf "$TMP"; }
trap cleanup EXIT

mkdir -p "$TMP/bin" "$TMP/systemd" "$TMP/releases/v1" "$TMP/releases/v2"
printf '1\n' > "$TMP/releases/v1/Scada.Server.dll"
printf '1\n' > "$TMP/releases/v1/version.txt"
printf '2\n' > "$TMP/releases/v2/Scada.Server.dll"
printf '2\n' > "$TMP/releases/v2/version.txt"

cat > "$TMP/bin/id" <<'SH'
#!/usr/bin/env bash
# 替身：id -u 返回 root，查询主组返回当前服务组，用户视为已存在。
if [ "${1:-}" = "-u" ]; then echo 0; exit 0; fi
if [ "${1:-}" = "-gn" ]; then echo scada-test; exit 0; fi
exit 0
SH
cat > "$TMP/bin/systemctl" <<'SH'
#!/usr/bin/env bash
echo "systemctl $*" >> "$SYSTEMCTL_LOG"
exit 0
SH
cat > "$TMP/bin/curl" <<'SH'
#!/usr/bin/env bash
echo "curl $*" >> "$SYSTEMCTL_LOG"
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
chmod +x "$TMP/bin/"*

export PATH="$TMP/bin:$PATH"
export SCADA_PREFIX="$TMP/opt/scada"
export SCADA_DATA="$TMP/var/lib/scada"
export SCADA_ETC="$TMP/etc/scada"
export SCADA_SERVICE="scada-test"
export SCADA_USER="scada-test"
export SCADA_PORT="5080"
export SCADA_SYSTEMD_DIR="$TMP/systemd"
export SCADA_SCRIPT_DATA="$TMP/var/lib/scada-script"
export SCADA_SCRIPT_RUN="$TMP/run/scada-script"
export SCADA_SCRIPT_SOCKET="scada-test-script.socket"
export SCADA_TMPFILES_DIR="$TMP/tmpfiles"
export SYSTEMCTL_LOG="$TMP/systemctl.log"
: > "$SYSTEMCTL_LOG"

fail() { echo "FAIL: $*" >&2; exit 1; }
current_target() { readlink -f "$SCADA_PREFIX/current"; }

# 1. 全新安装：独立目录、环境文件、systemd 单元与健康检查。
bash "$ROOT/install.sh" "$TMP/releases/v1" "1.0.0" >/dev/null
[ "$(current_target)" = "$SCADA_PREFIX/releases/1.0.0" ] || fail "install did not point current to v1"
[ -f "$SCADA_ETC/scada.env" ] || fail "install did not create env file"
grep -q "Scada__ConfigDbPath=$SCADA_DATA/scada.db" "$SCADA_ETC/scada.env" || fail "env file missing config db path"
[ -f "$SCADA_SYSTEMD_DIR/scada-test.service" ] || fail "install did not write systemd unit"
grep -q "$SCADA_PREFIX/current" "$SCADA_SYSTEMD_DIR/scada-test.service" || fail "unit file does not use current symlink"
grep -q "systemctl enable --now scada-test" "$SYSTEMCTL_LOG" || fail "install did not enable service"
grep -q "curl -fsS http://127.0.0.1:5080/health" "$SYSTEMCTL_LOG" || fail "install did not wait for health"
[ -f "$SCADA_SYSTEMD_DIR/scada-test-script.socket" ] || fail "install did not write script worker socket unit"
[ -f "$SCADA_SYSTEMD_DIR/scada-test-script@.service" ] || fail "install did not write script worker service template"
grep -q "ListenStream=$SCADA_SCRIPT_RUN/worker.sock" "$SCADA_SYSTEMD_DIR/scada-test-script.socket" || fail "script socket path mismatch"
grep -q "User=scada-script" "$SCADA_SYSTEMD_DIR/scada-test-script@.service" || fail "script worker not using dedicated user"
grep -q "IPAddressDeny=any" "$SCADA_SYSTEMD_DIR/scada-test-script@.service" || fail "script worker network not denied by default"
grep -q "ProtectSystem=strict" "$SCADA_SYSTEMD_DIR/scada-test-script@.service" || fail "script worker filesystem not sandboxed"
grep -q "MemoryMax=768M" "$SCADA_SYSTEMD_DIR/scada-test-script@.service" || fail "script worker memory cgroup limit missing"
grep -q "TasksMax=64" "$SCADA_SYSTEMD_DIR/scada-test-script@.service" || fail "script worker task cgroup limit missing"
grep -q "Scada__CSharpScripts__RequireSystemdSandbox=true" "$SCADA_ETC/scada.env" || fail "env file missing systemd sandbox switch"
grep -q "Scada__CSharpScripts__RequireScriptSignature=true" "$SCADA_ETC/scada.env" || fail "env file missing script signature gate"
grep -q "systemctl enable --now scada-test-script.socket" "$SYSTEMCTL_LOG" || fail "install did not enable script socket unit"

# 已安装时再次 install 应拒绝。
if bash "$ROOT/install.sh" "$TMP/releases/v2" "2.0.0" >/dev/null 2>&1; then fail "install should refuse existing installation"; fi

# 2. 升级：保留快照并切换 current。
mkdir -p "$SCADA_DATA"
printf 'old-db\n' > "$SCADA_DATA/scada.db"
bash "$ROOT/upgrade.sh" "$TMP/releases/v2" "2.0.0" >/dev/null
[ "$(current_target)" = "$SCADA_PREFIX/releases/2.0.0" ] || fail "upgrade did not point current to v2"
[ "$(cat "$SCADA_PREFIX/previous-release")" = "$SCADA_PREFIX/releases/1.0.0" ] || fail "upgrade did not record previous release"
SNAPSHOT="$(cat "$SCADA_PREFIX/previous-snapshot")"
[ -f "$SNAPSHOT" ] || fail "upgrade did not create config snapshot"
[ "$(cat "$SNAPSHOT")" = "old-db" ] || fail "snapshot content mismatch"
grep -q "systemctl stop scada-test" "$SYSTEMCTL_LOG" || fail "upgrade did not stop service"
grep -q "systemctl start scada-test" "$SYSTEMCTL_LOG" || fail "upgrade did not start service"

# 3. 模拟新版本已修改配置库，回退时恢复升级前快照。
printf 'migrated-db\n' > "$SCADA_DATA/scada.db"
bash "$ROOT/rollback.sh" --restore-db >/dev/null
[ "$(current_target)" = "$SCADA_PREFIX/releases/1.0.0" ] || fail "rollback did not point current to v1"
[ "$(cat "$SCADA_DATA/scada.db")" = "old-db" ] || fail "rollback did not restore pre-upgrade snapshot"
ls "$SCADA_DATA/upgrade-snapshots"/failed-*.db >/dev/null 2>&1 || fail "rollback did not archive failed database"
grep -q "curl -fsS http://127.0.0.1:5080/health" "$SYSTEMCTL_LOG" || fail "rollback did not wait for health"

# 4. 无上一版本时回退应拒绝。
mv "$SCADA_PREFIX/previous-release" "$TMP/previous-release.bak"
if bash "$ROOT/rollback.sh" >/dev/null 2>&1; then fail "rollback should fail without previous release"; fi
mv "$TMP/previous-release.bak" "$SCADA_PREFIX/previous-release"

echo "PASS: server install/upgrade/rollback drill"
