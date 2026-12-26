# 正式验收证据归档规范（B5 / B6 / P0-1）

> 原则：**证据只能来自真实固定机与真实 Ubuntu 现场**；regression 冒烟、调试覆盖时长、模拟器结果与合成探针一律不得进入本目录的正式证据链。
> 每份证据必须包含：**提交号、包 SHA-256、环境信息、日志**。

## 目录结构

```text
docs/quality/evidence/
├── formal-acceptance.template.json       # 正式验收清单模板（复制为 formal-acceptance.json 后填写）
├── formal-acceptance.json                # Release 阻断门禁读取的实际清单（未取得全部正式证据前不得创建）
└── YYYY-MM-DD-B5/                        # 固定机正式长稳归档
    ├── machine-freeze.json               # 固定机 CPU/内存/磁盘/OS/网络/工具链冻结副本
    ├── endurance-small/                  # 8h 正式报告
    │   ├── run-report.json / .md         # 提交号、档位、时长、机器规格、P50/P95/P99、验收门
    │   ├── p0-21-summary.json / .md      # 10 项 P0-21 验收矩阵
    │   ├── manifest.json + 16 场景报告    # 每个场景独立 JSON/MD
    │   ├── metrics/metrics.jsonl         # CPU/工作集/线程/句柄/进程重启时间序列
    │   └── browser-hmi-soak.json / .md   # 同档位时长的真实浏览器刷新/重连证据
    ├── endurance-medium/                 # 72h 正式报告（同上）
    └── endurance-large/                  # 168h 正式报告（同上）
    └── YYYY-MM-DD-B6/                    # 真实 Ubuntu Gateway SAT 归档
        └── ubuntu-sat/
            ├── sat-report.json / .md     # 14 场景汇总与结论
            ├── environment.json          # OS/内核/硬件/网络/包 SHA-256/证书指纹/提交号
            ├── scenarios/*.json          # 14 个场景逐项结果（passed/failed/blocked）
            ├── logs/                     # sat-execution.log、journal、断网时间点、重传序号表、证书验证日志、soak 采样
            └── snapshots/                # 关键节点 status.json 与 gateway.json 快照
```

## 归档与门禁命令

1. 固定机环境冻结与漂移校验：
   ```powershell
   pwsh tools/ci/collect-machine-freeze.ps1 -Mode freeze -Commit <sha> -Package '<发布包路径>' -BackgroundLoadSuppressed
   pwsh tools/ci/collect-machine-freeze.ps1 -Mode verify
   ```
2. 三档正式报告生成与复核（见 `docs/quality/endurance/formal-runbook.md`）。
3. 真实 Ubuntu SAT：
   ```bash
   sudo bash tools/deployment/gateway/linux/run-field-sat.sh \
     --pkg-v1 <v1目录> --pkg-v2 <v2目录> --identity identity.json \
     --out docs/quality/evidence/YYYY-MM-DD-B6/ubuntu-sat --commit <sha> \
     --cert-current <pem> --cert-next <pem> --cert-ca <pem> \
     --cert-expired <pem> --cert-expired-verify <script> \
     --cert-revoked <pem> --cert-revoked-verify <script> \
     --center-tls-verify <script> --offline-hook <script> \
     --center-orders <url> --center-token <token> --soak-hours 72
   node tools/ci/check-ubuntu-sat-evidence.mjs --evidence docs/quality/evidence/YYYY-MM-DD-B6/ubuntu-sat --commit <sha>
   ```
4. 填写 `formal-acceptance.json` 后运行发布阻断门禁：
   ```bash
   node tools/ci/check-formal-acceptance-gate.mjs --commit <sha>
   ```
   `.github/workflows/release.yml` 的 `formal-acceptance-gate` 作业在 `publish-release` 之前执行；门禁未通过时 GitHub Release 不会创建或上传资产。

## 阻断清单（当前状态）

详见 `2026-12-26-p0-1/status.md`。三档正式长稳与真实 Ubuntu Gateway SAT 尚未执行，因此 `formal-acceptance.json` 不存在，Release 门禁处于阻断状态。
