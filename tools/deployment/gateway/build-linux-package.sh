#!/usr/bin/env bash
# 用法：bash tools/deployment/gateway/build-linux-package.sh <空的暂存目录>
# 生成 linux-x64 网关发布目录（框架依赖，运行机需 .NET 10 ASP.NET Core Runtime）。
set -euo pipefail
STAGE="${1:?用法：build-linux-package.sh <暂存目录>}"
[ -d "$STAGE" ] || { echo "暂存目录不存在：$STAGE" >&2; exit 1; }
[ -z "$(ls -A "$STAGE")" ] || { echo "暂存目录必须为空" >&2; exit 1; }
ROOT="$(cd "$(dirname "$0")/../../.." && pwd)"
dotnet publish "$ROOT/src/Scada.Gateway.Host/Scada.Gateway.Host.csproj" -c Release -r linux-x64 --self-contained false -o "$STAGE" --nologo
for name in common.sh install.sh upgrade.sh rollback.sh uninstall.sh test-install-rollback.sh; do
  cp "$ROOT/tools/deployment/gateway/linux/$name" "$STAGE/$name"
done
cp "$ROOT/tools/deployment/gateway/linux/gateway.service" "$STAGE/gateway.service"
cp "$ROOT/tools/deployment/server/verify-release.sh" "$STAGE/verify-release.sh"
chmod +x "$STAGE"/*.sh
cp "$ROOT/tools/release/verify-release-package.mjs" "$STAGE/verify-release-package.mjs"
mkdir -p "$STAGE/docs"
cp "$ROOT/docs/gateway-offline-recovery.md" "$ROOT/docs/high-availability.md" "$STAGE/docs/"
cat > "$STAGE/INSTALL.md" <<'EOF'
# SCADA Gateway（Linux x64 / systemd）

前置条件：.NET 10 ASP.NET Core Runtime、python3、curl。

1. 验签：`bash verify-release.sh <解压目录> --require-signature --public-key release-public.pem --product Scada.Gateway --version <版本>`
2. 安装：`SCADA_REQUIRE_SIGNATURE=1 SCADA_PUBLIC_KEY=./release-public.pem sudo ./install.sh <解压目录> <identity.json> <版本>`
3. 升级（预检失败不动旧服务；启动失败自动回滚程序与数据）：`SCADA_REQUIRE_SIGNATURE=1 SCADA_PUBLIC_KEY=./release-public.pem sudo ./upgrade.sh <新解压目录> <版本>`
4. 手动回滚：`sudo ./rollback.sh --restore-data`
5. 目录：程序 `/opt/scada-gateway`、配置 `/etc/scada-gateway/gateway.json`、数据 `/var/lib/scada-gateway`、日志 `/var/log/scada-gateway`、证书 `/etc/scada-gateway/certs`。
6. mTLS：把客户端证书与 CA 放入证书目录后编辑 `gateway.json` 的 `ClientCertPath` / `ClientCertPassword` / `ClientCaPath`（绝对路径），再 `systemctl restart scada-gateway`。

ARM64 仅作为下一阶段评估目标，本包只发布 linux-x64。
EOF
