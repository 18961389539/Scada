#!/usr/bin/env bash
# 卸载程序与 systemd 单元，默认保留 ETC/DATA/LOG/CERTS；仅显式 --purge 才删除。
source "$(dirname "$0")/common.sh"
need_root
systemctl disable --now "$SERVICE" >/dev/null 2>&1 || true
rm -f "$SYSTEMD_DIR/$SERVICE.service"
systemctl daemon-reload
rm -f "$PREFIX/current" "$PREFIX/previous-release" "$PREFIX/previous-snapshot"
rm -rf "$PREFIX/releases"
if [ "${1:-}" = "--purge" ]; then rm -rf "$PREFIX" "$DATA" "$ETC" "$LOG" "$CERTS"; fi
echo "已卸载 $SERVICE（默认保留配置、数据、日志与证书）"
