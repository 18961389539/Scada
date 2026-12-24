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

die() { echo "错误：$*" >&2; exit 1; }
need_root() { [ "$(id -u)" -eq 0 ] || die "需要 root 权限"; }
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
