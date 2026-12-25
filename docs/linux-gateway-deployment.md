# Linux Gateway 发布、安装与回滚（linux-x64）

对应 P0-02。Linux Gateway 复用 Windows Gateway 同一套离线采集、Outbox 暂存、断线恢复和命令幂等实现；本任务补齐正式交付与运维闭环，不改驱动协议。

> 平台能力（P0-6）：Linux Server 与 Gateway 均不支持 Windows COM 类协议（OPC DA、Windows COM 串口）；中心端启动日志与匿名 `GET /api/platform/capabilities` 会输出当前节点能力清单，命中不支持能力返回 `501 platform_not_supported`。完整矩阵见 `README.md`。

## 目录与权限

| 用途 | 默认路径 | 权限 |
|---|---|---|
| 程序（版本目录 + `current` 符号链接） | `/opt/scada-gateway` | `root:root` 只读 |
| 配置 | `/etc/scada-gateway/gateway.json` | `root:scada-gateway` 0640 |
| 数据（`gateway.db`、`last-confirmed.json`、`status.json`、快照） | `/var/lib/scada-gateway` | 服务账号 0750 |
| 日志 | `/var/log/scada-gateway/gateway.log` | 服务账号 0750 |
| 客户端证书与中心 CA | `/etc/scada-gateway/certs` | `root:scada-gateway` 0750 |

systemd 单元以独立系统账号运行，`ProtectSystem=strict` 只开放数据与日志目录写入。程序、配置、数据、日志、证书目录可通过 `SCADA_GATEWAY_*` 环境变量重定向。

## 发布与验签

- `tools/deployment/gateway/build-linux-package.sh` 生成 `linux-x64` 框架依赖包并复制安装、升级、回滚、卸载脚本与 `gateway.service`。
- Release 工作流生成 `scada-gateway-linux-x64-<版本>.zip`，与 Server 一样包含 `release-manifest.json`、逐文件 SHA-256、`release-manifest.sig`、`dependencies.json` 和 `sbom.cdx.json`。
- 设置 `SCADA_REQUIRE_SIGNATURE=1` 与 `SCADA_PUBLIC_KEY` 后，验签和全文件哈希校验在复制程序、改 `current` 或注册 systemd 之前完成；篡改包拒绝安装。

## 安装、升级与回滚

```bash
# 安装（identity.json：gatewayId、serverUrl、token；默认仅接受 HTTPS）
SCADA_REQUIRE_SIGNATURE=1 SCADA_PUBLIC_KEY=./release-public.pem \
  sudo -E ./install.sh <解压目录> <identity.json> <版本>

# 升级：验签 → 新版本 ValidateUpgrade 预检 → 停服务 → 数据快照 → 切换 → status.json 健康证明；失败自动回滚
SCADA_REQUIRE_SIGNATURE=1 SCADA_PUBLIC_KEY=./release-public.pem \
  sudo -E ./upgrade.sh <新解压目录> <版本>

# 手动回滚（默认只切程序；--restore-data 同时恢复 gateway.db 等升级前快照）
sudo ./rollback.sh --restore-data
```

安装/升级不以 `systemctl is-active` 作为成功证据，而是等待 `GatewayAgentService` 写出匹配 `gatewayId` 且时间戳不早于本次启动的 `status.json`。升级前预检在新版本二进制上读取现有配置与 `last-confirmed.json`，失败时旧服务完全不动。

## mTLS 与离线恢复验收

1. 将中心签发的客户端证书与内部 CA 放入证书目录，编辑 `gateway.json` 的 `ClientCertPath`、`ClientCertPassword`、`ClientCaPath`（绝对路径），按中心要求逐步设置 `CertificateOnly=true`。
2. 用 `GatewayAgentService` 既有离线队列验证：中心断开后本地采集继续写入 `gateway.db`；中心恢复后按原序列补传且哈希一致。
3. 验收必须在干净 Ubuntu 主机和真实中心实例上执行，记录：安装/启动、与中心握手和 mTLS、断网暂存、恢复补传、升级失败回滚、篡改包拒绝。

CI 中 `linux-backend` 负责发布、脚本语法与模拟安装/升级/自动回滚演练；Release 的干净 Ubuntu 作业负责签名包验签、真实 systemd 启动、登记真实网关身份并验证与中心的握手进入 `Running`、停止中心后进入 `OfflineCollecting`、恢复中心后自动重连。mTLS 证书轮换、携带设备数据的断网 Outbox 补传和真实设备采集仍需在验收环境留档证据。

## ARM64 评估（下一阶段）

- 本次只发布 `linux-x64`，不混入 ARM64 或驱动重写。
- 前置验证项：.NET 10 arm64 运行时与原生依赖（SQLite、Serial/OPC UA 相关库、SkiaSharp 仅 Server 需要）、systemd 单元在 Debian/Ubuntu arm64 与国产 Linux 发行版的依赖差异、低资源内存预算和长时间采集稳定性。
- 通过上述验证后再增加 `linux-arm64` 发布矩阵和独立干净机器验收；未通过前不宣称 ARM64 支持。
