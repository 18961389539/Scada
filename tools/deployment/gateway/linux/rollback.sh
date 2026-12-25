#!/usr/bin/env bash
# 用法：sudo ./rollback.sh [--restore-data]
# 切回 upgrade.sh 记录的上一版本；带 --restore-data 时同时恢复升级前 gateway.db 等数据快照。
source "$(dirname "$0")/common.sh"
need_root
PREVIOUS="$(cat "$PREFIX/previous-release" 2>/dev/null || true)"
[ -n "$PREVIOUS" ] && [ -d "$PREVIOUS" ] || die "没有可回滚的上一版本"
GROUP="$(id -gn "$RUN_USER")"
systemctl stop "$SERVICE"
if [ "${1:-}" = "--restore-data" ]; then
  SNAPSHOT="$(cat "$PREFIX/previous-snapshot" 2>/dev/null || true)"
  [ -n "$SNAPSHOT" ] && [ -d "$SNAPSHOT" ] || die "没有升级前数据快照"
  FAILED="$DATA/upgrade-snapshots/failed-$(date +%Y%m%d-%H%M%S)"
  mkdir -p "$FAILED"
  for name in gateway.db gateway.db-wal gateway.db-shm last-confirmed.json; do
    [ -f "$DATA/$name" ] && cp -a "$DATA/$name" "$FAILED/$name"
  done
  rm -f "$DATA/gateway.db-wal" "$DATA/gateway.db-shm"
  for name in gateway.db gateway.db-wal gateway.db-shm last-confirmed.json; do
    if [ -f "$SNAPSHOT/$name" ]; then cp -a "$SNAPSHOT/$name" "$DATA/$name"; fi
  done
  chown -R "$RUN_USER:$GROUP" "$DATA" 2>/dev/null || true
fi
ln -sfn "$PREVIOUS" "$PREFIX/current"
NOT_BEFORE="$(now_ms)"
systemctl start "$SERVICE" || true
wait_ready "$NOT_BEFORE" || die "回滚后网关仍未写出匹配的 status.json，请查看 $LOG/gateway.log"
echo "已回滚到 $PREVIOUS"
