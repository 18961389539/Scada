#!/usr/bin/env bash
# 用法：sudo ./upgrade.sh <新发布目录> [版本号]
# 验签 → 新版本升级前兼容性校验 → 停服务 → 数据快照 → 切换 current → 启动证明 → 失败自动回滚。
source "$(dirname "$0")/common.sh"
need_root
SRC="${1:?用法：upgrade.sh <发布目录> [版本号]}"
VERSION="${2:-$(date +%Y%m%d%H%M%S)}"
[ -f "$SRC/Scada.Gateway.Host.dll" ] || die "$SRC 不是 Linux 网关发布目录"
[ -f "$SRC/Scada.Gateway.Host.runtimeconfig.json" ] || die "$SRC 缺少 runtimeconfig.json"
verify_package "$SRC"
command -v dotnet >/dev/null || die "未安装 .NET 10 ASP.NET Core Runtime"
PREVIOUS="$(current_release)"; [ -n "$PREVIOUS" ] || die "未安装，请使用 install.sh"
TARGET="$PREFIX/releases/$VERSION"; [ -e "$TARGET" ] && die "$TARGET 已存在"
GROUP="$(id -gn "$RUN_USER")"

mkdir -p "$TARGET"; cp -a "$SRC/." "$TARGET/"
chown -R root:root "$TARGET"; chmod -R go-w "$TARGET"

# 升级前兼容性预检只读，不停止旧服务、不改 current；失败时旧版本保持运行。
if command -v runuser >/dev/null; then
  runuser -u "$RUN_USER" -- dotnet "$TARGET/Scada.Gateway.Host.dll" "--GatewayConfig=$CONFIG" --ValidateUpgrade=true \
    || { rm -rf "$TARGET"; die "新版本升级前兼容性校验失败；旧版本未改动"; }
else
  dotnet "$TARGET/Scada.Gateway.Host.dll" "--GatewayConfig=$CONFIG" --ValidateUpgrade=true \
    || { rm -rf "$TARGET"; die "新版本升级前兼容性校验失败；旧版本未改动"; }
fi

systemctl stop "$SERVICE"
STAMP="$(date +%Y%m%d-%H%M%S)"
SNAPSHOT="$DATA/upgrade-snapshots/$STAMP"
mkdir -p "$SNAPSHOT"
for name in gateway.db gateway.db-wal gateway.db-shm last-confirmed.json; do
  [ -f "$DATA/$name" ] && cp -a "$DATA/$name" "$SNAPSHOT/$name"
done
echo "$PREVIOUS" > "$PREFIX/previous-release"
echo "$SNAPSHOT" > "$PREFIX/previous-snapshot"
ln -sfn "$TARGET" "$PREFIX/current"
NOT_BEFORE="$(now_ms)"
systemctl start "$SERVICE" || true
if wait_ready "$NOT_BEFORE"; then
  echo "已升级 Gateway 到 $VERSION（上一版本 $PREVIOUS，数据快照 $SNAPSHOT）"
else
  echo "新版本未写出匹配的状态，自动回滚旧版本并恢复数据快照" >&2
  "$(dirname "$0")/rollback.sh" --restore-data
  exit 1
fi
