#!/usr/bin/env bash
# 用法：sudo ./install.sh <已发布目录> [版本号]
# 发布目录由 `dotnet publish src/Scada.Server -c Release -o <目录>` 生成（含前端 wwwroot）。
source "$(dirname "$0")/common.sh"
need_root
SRC="${1:?用法：install.sh <发布目录> [版本号]}"; VERSION="${2:-$(date +%Y%m%d%H%M%S)}"
[ -f "$SRC/Scada.Server.dll" ] || die "$SRC 不是服务端发布目录"
verify_package "$SRC"
command -v dotnet >/dev/null || die "未安装 .NET 10 ASP.NET Core Runtime"
[ -e "$PREFIX/current" ] && die "已安装，请使用 upgrade.sh"

id "$RUN_USER" >/dev/null 2>&1 || useradd --system --home-dir "$DATA" --shell /usr/sbin/nologin "$RUN_USER"
mkdir -p "$PREFIX/releases/$VERSION" "$DATA" "$DATA/logs" "$ETC"
cp -a "$SRC/." "$PREFIX/releases/$VERSION/"
ln -sfn "$PREFIX/releases/$VERSION" "$PREFIX/current"
chown -R root:root "$PREFIX"; chown -R "$RUN_USER:$RUN_USER" "$DATA"; chmod 750 "$DATA"
install_script_isolation
ensure_script_signing_key

if [ ! -f "$ETC/scada.env" ]; then
  KEY="$(head -c 48 /dev/urandom | base64 | tr -d '\n')"
  cat > "$ETC/scada.env" <<ENV
ASPNETCORE_ENVIRONMENT=Production
Kestrel__Endpoints__Http__Url=http://0.0.0.0:$PORT
# 默认安装只监听 HTTP 供现场反向代理终结 TLS；以下两项是明确的内网明文风险开关。
# 配置 HTTPS 或可信反向代理后删除/改为 false，并恢复 Jwt__RequireSecureCookies=true。
Security__AllowInsecureHttp=true
Jwt__RequireSecureCookies=false
Scada__ConfigDbPath=$DATA/scada.db
Scada__HistoryRoot=$DATA/history
Scada__BackupRoot=$DATA/backups
Scada__LogRoot=$DATA/logs
# C# 脚本 OS 隔离：独立低权限账户 + systemd socket/cgroup 沙箱，默认禁网、受限目录与串口。
Scada__CSharpScripts__PolicyVersion=linux-systemd-1
Scada__CSharpScripts__RequireRestrictedIdentity=true
Scada__CSharpScripts__RequireSystemdSandbox=true
Scada__CSharpScripts__SystemdSocketDirectory=$SCRIPT_RUN
Scada__CSharpScripts__WorkerCount=2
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
Jwt__Key=$KEY
# 主备：两台节点 Jwt__Key 与 Ha__SharedKey 必须相同，详见 docs/high-availability.md
# Ha__Enabled=true
# Ha__NodeId=node-a
# Ha__SelfUrl=http://10.0.0.11:$PORT
# Ha__PeerUrl=http://10.0.0.12:$PORT
# Ha__SharedKey=
# Ha__WitnessPath=/mnt/scada-witness
# Ha__StateDir=$DATA/ha
# Scada__MetricsToken=
ENV
  chmod 640 "$ETC/scada.env"; chown root:"$RUN_USER" "$ETC/scada.env"
fi
ensure_script_server_env

sed -e "s#@PROGRAM@#$PREFIX/current#g" -e "s#@USER@#$RUN_USER#g" -e "s#@ENVFILE@#$ETC/scada.env#g" \
  "$(dirname "$0")/scada.service" > "$SYSTEMD_DIR/$SERVICE.service"
systemctl daemon-reload
systemctl enable --now "$SERVICE"
wait_healthy || die "服务未在 120 秒内就绪，查看 journalctl -u $SERVICE"
echo "已安装 $VERSION，配置 $ETC/scada.env，数据 $DATA"
