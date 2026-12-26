# shellcheck shell=bash
# 公共函数：程序目录采用 releases/<版本> + current 符号链接，升级与回滚只切换链接，数据目录独立。
set -euo pipefail
PREFIX="${SCADA_PREFIX:-/opt/scada}"
DATA="${SCADA_DATA:-/var/lib/scada}"
ETC="${SCADA_ETC:-/etc/scada}"
SERVICE="${SCADA_SERVICE:-scada}"
RUN_USER="${SCADA_USER:-scada}"
PORT="${SCADA_PORT:-5080}"
SYSTEMD_DIR="${SCADA_SYSTEMD_DIR:-/etc/systemd/system}"
SCRIPT_USER="${SCADA_SCRIPT_USER:-scada-script}"
SCRIPT_DATA="${SCADA_SCRIPT_DATA:-${DATA}-script}"
SCRIPT_RUN="${SCADA_SCRIPT_RUN:-/run/scada-script}"
SCRIPT_SOCKET="${SCADA_SCRIPT_SOCKET:-scada-script-worker.socket}"
TMPFILES_DIR="${SCADA_TMPFILES_DIR:-/etc/tmpfiles.d}"
SCRIPT_MEMORY_MAX="${SCADA_SCRIPT_MEMORY_MAX:-768M}"
SCRIPT_CPU_QUOTA="${SCADA_SCRIPT_CPU_QUOTA:-100%}"
SCRIPT_TASKS_MAX="${SCADA_SCRIPT_TASKS_MAX:-64}"
SCRIPT_SERIAL_DEVICES="${SCADA_SCRIPT_SERIAL_DEVICES:-}"

die() { echo "错误：$*" >&2; exit 1; }
need_root() { [ "$(id -u)" -eq 0 ] || die "需要 root 权限"; }

# 安装/刷新 Linux 脚本沙箱：独立系统账户、socket 激活单元、cgroup 资源上限、目录权限与 worker 环境文件。
# 脚本默认关闭，但沙箱账户与 unit 先就绪；启用 Scada:CSharpScripts:Enabled 时无需再以高权限手工搭建。
install_script_isolation() {
  local group server_group unit_prefix device_lines socket_path env_file target
  id "$SCRIPT_USER" >/dev/null 2>&1 || useradd --system --home-dir "$SCRIPT_DATA" --shell /usr/sbin/nologin "$SCRIPT_USER"
  group="$(id -gn "$SCRIPT_USER" 2>/dev/null || true)"; [ -n "$group" ] || group="$SCRIPT_USER"
  server_group="$(id -gn "$RUN_USER" 2>/dev/null || true)"; [ -n "$server_group" ] || server_group="$RUN_USER"
  unit_prefix="${SCRIPT_SOCKET%.socket}"
  socket_path="$SCRIPT_RUN/worker.sock"

  mkdir -p "$SCRIPT_DATA/work" "$SCRIPT_DATA/cache" "$SCRIPT_DATA/log" "$SCRIPT_RUN" "$SYSTEMD_DIR" "$ETC"
  chown root:root "$SCRIPT_DATA"; chmod 711 "$SCRIPT_DATA"
  chown "$SCRIPT_USER:$group" "$SCRIPT_DATA/work" "$SCRIPT_DATA/cache"
  chmod 750 "$SCRIPT_DATA/work" "$SCRIPT_DATA/cache"
  # 日志目录由脚本账户写入、Server 组读取/清理（用于审计终止原因和回收旧日志）。
  chown "$SCRIPT_USER:$server_group" "$SCRIPT_DATA/log"
  chmod 2770 "$SCRIPT_DATA/log"
  chown "root:$server_group" "$SCRIPT_RUN"; chmod 750 "$SCRIPT_RUN"
  # /run 是 tmpfs：写入 tmpfiles.d，确保重启后脚本 socket 目录和 Server 组权限仍然存在。
  if mkdir -p "$TMPFILES_DIR" 2>/dev/null && printf 'd %s 0750 root %s -\n' "$SCRIPT_RUN" "$server_group" > "$TMPFILES_DIR/scada-script.conf" 2>/dev/null; then
    chmod 644 "$TMPFILES_DIR/scada-script.conf" 2>/dev/null || true
    command -v systemd-tmpfiles >/dev/null 2>&1 && systemd-tmpfiles --create "$TMPFILES_DIR/scada-script.conf" >/dev/null 2>&1 || true
  fi

  env_file="$ETC/script-worker.env"
  if [ ! -f "$env_file" ]; then
    cat > "$env_file" <<ENV
SCADA_SCRIPT_ALLOWED_DIRECTORIES_JSON=["$SCRIPT_DATA/work","$SCRIPT_DATA/cache","$SCRIPT_DATA/log"]
SCADA_SCRIPT_REQUIRE_RESTRICTED_IDENTITY=1
SCADA_SCRIPT_EXPECT_USER=$SCRIPT_USER
SCADA_SCRIPT_SYSTEMD_SANDBOX=1
SCADA_SCRIPT_ALLOW_NETWORK=0
SCADA_SCRIPT_MAX_CHILD_PROCESSES=0
ENV
  fi
  chown "root:$group" "$env_file"; chmod 640 "$env_file"

  device_lines=""
  local dev
  if [ -n "$SCRIPT_SERIAL_DEVICES" ] && command -v getent >/dev/null 2>&1 && getent group dialout >/dev/null 2>&1 \
    && command -v usermod >/dev/null 2>&1; then
    usermod -a -G dialout "$SCRIPT_USER" || true
  fi
  for dev in $SCRIPT_SERIAL_DEVICES; do
    case "$dev" in /dev/*) device_lines="${device_lines}DeviceAllow=$dev rw"$'\n' ;; *) die "串口设备必须是 /dev/ 下的路径：$dev" ;; esac
  done

  sed -e "s#@TASKS_MAX@#$SCRIPT_TASKS_MAX#g" \
    "$(dirname "${BASH_SOURCE[0]}")/scada-script.slice" > "$SYSTEMD_DIR/scada-script.slice"
  sed -e "s#@SOCKET_PATH@#$socket_path#g" -e "s#@SERVER_GROUP@#$server_group#g" \
    "$(dirname "${BASH_SOURCE[0]}")/scada-script-worker.socket" > "$SYSTEMD_DIR/${unit_prefix}.socket"
  target="$SYSTEMD_DIR/${unit_prefix}@.service"
  sed -e "s#@SCRIPT_USER@#$SCRIPT_USER#g" -e "s#@SCRIPT_GROUP@#$group#g" \
    -e "s#@SCRIPT_WORK@#$SCRIPT_DATA/work#g" -e "s#@SCRIPT_CACHE@#$SCRIPT_DATA/cache#g" \
    -e "s#@SCRIPT_LOG@#$SCRIPT_DATA/log#g" -e "s#@ENVFILE@#$env_file#g" \
    -e "s#@PROGRAM@#$PREFIX/current#g" -e "s#@SERVER_DATA@#$DATA#g" -e "s#@SERVER_ETC@#$ETC#g" \
    -e "s#@SERVER_PREFIX@#$PREFIX#g" -e "s#@MEMORY_MAX@#$SCRIPT_MEMORY_MAX#g" \
    -e "s#@CPU_QUOTA@#$SCRIPT_CPU_QUOTA#g" -e "s#@TASKS_MAX@#$SCRIPT_TASKS_MAX#g" \
    "$(dirname "${BASH_SOURCE[0]}")/scada-script-worker@.service" > "$target.tmp" || return 1
  # 串口 DeviceAllow 按部署配置注入；未配置任何串口时 Worker 在 cgroup 内连 tty 设备也不可见。
  if [ -n "$device_lines" ]; then
    awk -v allow="$device_lines" '{ if ($0 ~ /^# @SERIAL_DEVICE_ALLOW@$/) { n=split(allow, a, "\n"); for (i=1;i<=n;i++) if (a[i] != "") print a[i]; next } print }' "$target.tmp" > "$target"
    rm -f "$target.tmp"
  else
    mv "$target.tmp" "$target"
  fi
  chmod 644 "$SYSTEMD_DIR/scada-script.slice" "$SYSTEMD_DIR/${unit_prefix}.socket" "$target"
  systemctl daemon-reload
  systemctl enable --now "${unit_prefix}.socket"
}

# 生成服务端脚本发布签名密钥（RSA-2048 PKCS#8 PEM）；私钥仅管理员与服务账户可读，脚本账户无权读取。
ensure_script_signing_key() {
  local key="$DATA/script-signing-private.pem" group
  [ -f "$key" ] && return 0
  if ! command -v openssl >/dev/null 2>&1; then
    echo "警告：未安装 openssl，跳过生成脚本签名密钥 $key；启用 C# 脚本前必须配置签名密钥" >&2
    return 0
  fi
  group="$(id -gn "$RUN_USER" 2>/dev/null || true)"; [ -n "$group" ] || group="$RUN_USER"
  mkdir -p "$DATA"
  openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$key" >/dev/null 2>&1 \
    || die "生成脚本签名密钥失败：$key"
  chown "root:$group" "$key"; chmod 640 "$key"
}

# 升级旧部署时补齐服务器环境文件中的脚本隔离项；已有显式配置不覆盖。
ensure_script_server_env() {
  local env="$ETC/scada.env" server_group
  [ -f "$env" ] || return 0
  server_group="$(id -gn "$RUN_USER" 2>/dev/null || true)"; [ -n "$server_group" ] || server_group="$RUN_USER"
  if ! grep -q '^Scada__CSharpScripts__RequireSystemdSandbox=' "$env"; then
    cat >> "$env" <<ENV
# C# 脚本 OS 隔离：独立低权限账户 + systemd socket/cgroup 沙箱，默认禁网、受限目录与串口。
Scada__CSharpScripts__PolicyVersion=linux-systemd-1
Scada__CSharpScripts__RequireRestrictedIdentity=true
Scada__CSharpScripts__RequireSystemdSandbox=true
Scada__CSharpScripts__SystemdSocketDirectory=$SCRIPT_RUN
Scada__CSharpScripts__WorkingDirectoryRoot=$SCRIPT_DATA/work
Scada__CSharpScripts__CacheDirectory=$SCRIPT_DATA/cache
Scada__CSharpScripts__LogDirectory=$SCRIPT_DATA/log
Scada__CSharpScripts__AllowedDirectories__0=$SCRIPT_DATA/work
Scada__CSharpScripts__AllowedDirectories__1=$SCRIPT_DATA/cache
Scada__CSharpScripts__AllowedDirectories__2=$SCRIPT_DATA/log
Scada__CSharpScripts__MaxChildProcesses=0
Scada__CSharpScripts__AllowNetwork=false
Scada__CSharpScripts__RequireScriptSignature=true
Scada__CSharpScripts__ScriptSigningPrivateKeyPath=$DATA/script-signing-private.pem
Scada__CSharpScripts__ScriptSigningKeyId=scada-server-script
ENV
  fi
  chown "root:$server_group" "$env" 2>/dev/null || true
  chmod 640 "$env" 2>/dev/null || true
}
# 发布包验签：设置 SCADA_REQUIRE_SIGNATURE=1 与 SCADA_PUBLIC_KEY=<公钥> 时强制校验，
# 任一项失败在复制文件、切换 current 或改动 systemd 之前中止。
verify_package() {
  [ "${SCADA_REQUIRE_SIGNATURE:-0}" = "1" ] || return 0
  local script_dir; script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
  bash "$script_dir/verify-release.sh" "$1" --require-signature \
    --product Scada.Server --public-key "${SCADA_PUBLIC_KEY:-}"
}
current_release() { readlink -f "$PREFIX/current" 2>/dev/null || true; }
wait_healthy() {
  local i
  for i in $(seq 1 60); do
    if curl -fsS "http://127.0.0.1:$PORT/health" >/dev/null 2>&1; then return 0; fi
    sleep 2
  done
  return 1
}
backup_before_change() {
  # 变更前做一次离线一致的配置库拷贝（服务已停止），回滚时可用。
  local stamp; stamp="$(date +%Y%m%d-%H%M%S)"
  mkdir -p "$DATA/upgrade-snapshots"
  if [ -f "$DATA/scada.db" ]; then
    cp -a "$DATA/scada.db" "$DATA/upgrade-snapshots/scada-$stamp.db"
    echo "$DATA/upgrade-snapshots/scada-$stamp.db"
  fi
}
