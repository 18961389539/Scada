#!/usr/bin/env bash
# 用法：sudo ./install.sh <已发布目录> <identity.json> [版本号]
# identity.json 与中心签发的网关身份文件一致：gatewayId、serverUrl、token。默认只接受 HTTPS。
source "$(dirname "$0")/common.sh"
need_root
SRC="${1:?用法：install.sh <已发布目录> <identity.json> [版本号]}"
IDENTITY="${2:?缺少网关身份文件 identity.json}"
VERSION="${3:-$(date +%Y%m%d%H%M%S)}"
[ -f "$SRC/Scada.Gateway.Host.dll" ] || die "$SRC 不是 Linux 网关发布目录"
[ -f "$SRC/Scada.Gateway.Host.runtimeconfig.json" ] || die "$SRC 缺少 runtimeconfig.json"
[ -f "$IDENTITY" ] || die "身份文件不存在：$IDENTITY"
verify_package "$SRC"
command -v dotnet >/dev/null || die "未安装 .NET 10 ASP.NET Core Runtime"
command -v python3 >/dev/null || die "未安装 python3（用于校验身份与等待 status.json）"
[ -e "$PREFIX/current" ] && die "网关已安装，请使用 upgrade.sh"
[ ! -e "$CONFIG" ] || die "配置 $CONFIG 已存在，拒绝覆盖"

id "$RUN_USER" >/dev/null 2>&1 || useradd --system --home-dir "$DATA" --shell /usr/sbin/nologin "$RUN_USER"
GROUP="$(id -gn "$RUN_USER")"
TARGET="$PREFIX/releases/$VERSION"
mkdir -p "$TARGET" "$PREFIX" "$DATA" "$ETC" "$LOG" "$CERTS" "$SYSTEMD_DIR"
cp -a "$SRC/." "$TARGET/"
chown -R root:root "$TARGET"; chmod -R go-w "$TARGET"

python3 - "$IDENTITY" "$CONFIG" "$RUN_USER" "$DATA" "${SCADA_GATEWAY_ALLOW_LOOPBACK_HTTP:-0}" <<'PY'
import ipaddress, json, os, re, sys, urllib.parse
identity_path, config_path, service, data_root, allow_loopback = sys.argv[1:6]
if os.path.getsize(identity_path) > 16384:
    raise SystemExit("身份文件过大")
with open(identity_path, encoding="utf-8-sig") as f:
    identity = json.load(f)
gid = identity.get("gatewayId")
if not isinstance(gid, int) or isinstance(gid, bool) or gid < 1:
    raise SystemExit("gatewayId 必须为正整数")
url = str(identity.get("serverUrl") or "")
parsed = urllib.parse.urlsplit(url)
if parsed.scheme not in ("https", "http") or not parsed.hostname or parsed.username or parsed.query or parsed.fragment:
    raise SystemExit("serverUrl 无效")
if parsed.scheme == "http":
    loopback = parsed.hostname == "localhost"
    try:
        loopback = loopback or ipaddress.ip_address(parsed.hostname).is_loopback
    except ValueError:
        pass
    if allow_loopback != "1" or not loopback:
        raise SystemExit("serverUrl 默认只接受 HTTPS；回环测试须显式设置 SCADA_GATEWAY_ALLOW_LOOPBACK_HTTP=1")
token = str(identity.get("token") or "")
if not re.fullmatch(r"[A-Za-z0-9_-]{40,256}", token):
    raise SystemExit("token 格式无效")
config = {"GatewayAgent": {
    "ServiceName": service, "ServerUrl": url, "GatewayId": gid, "Token": token,
    "DataRoot": data_root, "AllowLoopbackHttp": allow_loopback == "1"
}}
flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL
fd = os.open(config_path, flags, 0o640)
with os.fdopen(fd, "w", encoding="utf-8") as f:
    json.dump(config, f, ensure_ascii=False, indent=2)
PY
chown root:"$GROUP" "$CONFIG"; chmod 640 "$CONFIG"
chown root:"$GROUP" "$ETC" "$CERTS"; chmod 750 "$ETC" "$CERTS"
chown "$RUN_USER:$GROUP" "$DATA" "$LOG"; chmod 750 "$DATA" "$LOG"

# 先以将来运行服务的同一账号做配置校验；校验失败不切换 current，也不注册 systemd。
if command -v runuser >/dev/null; then
  runuser -u "$RUN_USER" -- dotnet "$TARGET/Scada.Gateway.Host.dll" "--GatewayConfig=$CONFIG" --ValidateConfig=true \
    || { rm -f "$CONFIG"; rm -rf "$TARGET"; die "网关配置校验失败；请检查证书读取权限与中心地址"; }
else
  dotnet "$TARGET/Scada.Gateway.Host.dll" "--GatewayConfig=$CONFIG" --ValidateConfig=true \
    || { rm -f "$CONFIG"; rm -rf "$TARGET"; die "网关配置校验失败"; }
fi
ln -sfn "$TARGET" "$PREFIX/current"
sed -e "s#@PROGRAM@#$PREFIX/current#g" -e "s#@USER@#$RUN_USER#g" -e "s#@GROUP@#$GROUP#g" \
    -e "s#@CONFIG@#$CONFIG#g" -e "s#@DATA@#$DATA#g" -e "s#@LOG@#$LOG#g" \
    "$(dirname "$0")/gateway.service" > "$SYSTEMD_DIR/$SERVICE.service"
systemctl daemon-reload
NOT_BEFORE="$(now_ms)"
systemctl enable --now "$SERVICE"
if wait_ready "$NOT_BEFORE"; then
  echo "已安装 Gateway $VERSION；配置 $CONFIG；数据 $DATA；日志 $LOG；证书 $CERTS"
else
  systemctl disable --now "$SERVICE" >/dev/null 2>&1 || true
  die "网关未在等待时间内写出匹配的 status.json，请查看 $LOG/gateway.log 或 journalctl -u $SERVICE"
fi
