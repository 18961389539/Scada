# P0-1 正式长稳测试与 Ubuntu 现场验收：落地与阻断记录（2026-12-26）

> 结论先行：**自动化执行链、环境冻结、现场 SAT 执行器与 Release 阻断门禁已全部落地并通过正/负向探针；三档正式长稳（8h/72h/168h）与真实 Ubuntu SAT 尚未在真机执行，正式发布保持阻断。**
> 本环境为 Windows 开发机，无专用 `scada-endurance` 固定机、无可用 Ubuntu/WSL（wsl.exe 被安全策略拦截）、无真实中心 mTLS 现场，因此不能也不允许伪造正式报告或 SAT 证据。

## 1. 改动位置逐项核对

| 用户指定位置 | 既有基础 | 本次落地 | 证据（file:line） |
|---|---|---|---|
| `.github/workflows/endurance.yml` | 三档执行（small 8h / medium 72h / large 168h 持久化）、regression 冒烟、浏览器延迟、状态/收集 | 正式档位运行前接入固定机环境冻结校验，漂移或缺文件即阻断；同步更新冻结哈希 | `endurance.yml:64-73`、`endurance.yml:108-117`；`baseline-freeze.json:110` |
| `tools/ci/run-endurance.ps1` | 三档运行、进程树采样、指标与 16 场景报告、正式门槛自动判定 | 未改动（已满足正式执行需求，避免无谓变更冻结脚本） | `baseline-freeze.json:97`；`docs/quality/p0-21-stability-acceptance-2026-12-26.md:42-47` |
| `docs/quality/endurance/` | `formal-runbook.md`、`baseline-freeze.json`（`status=awaiting-dedicated-machine`） | 手册补齐固定机冻结/漂移校验、Ubuntu SAT 与 Release 阻断章节；新增 `machine-freeze.json` 由采集脚本在专用机生成 | `formal-runbook.md:6-31`、`formal-runbook.md:17-31`、`formal-runbook.md:115-145` |
| `tools/deployment/gateway/linux/` | `install.sh`/`upgrade.sh`/`rollback.sh`/`common.sh`/`test-install-rollback.sh` | 新增真实 Ubuntu SAT 执行器 `run-field-sat.sh`（14 场景 + preflight + 证据采集），缺失材料只标 `blocked` | `run-field-sat.sh:1-40`、`run-field-sat.sh:228-248`、`run-field-sat.sh:563-606` |
| `docs/quality/evidence/` | 2026-12-25/26 各阶段 regression 与 probe 证据 | 新增归档规范 `README.md`、正式验收清单模板 `formal-acceptance.template.json`、本记录；`formal-acceptance.json` 故意不存在以阻断发布 | `evidence/README.md:1-59`、`formal-acceptance.template.json:1-28` |

同步新增/修改的门禁：`tools/ci/collect-machine-freeze.ps1`、`tools/ci/check-ubuntu-sat-evidence.mjs`、`tools/ci/check-formal-acceptance-gate.mjs`、`.github/workflows/release.yml:818-834`。

## 2. 验收标准覆盖对照

| 验收标准 | 自动化门禁/执行器覆盖 | 真机证据要求 |
|---|---|---|
| 无异常退出 | `p0-21-summary` 的 `unexpected-process-exit=0`；SAT `14-72h-soak` 每 60s 检查 `systemctl is-active` | 三档 `metrics.jsonl` + SAT `soak-samples.jsonl` |
| 无重复控制命令 | `p0-21-summary` 的 `duplicate-control=0`；SAT `13-duplicate-control-check` 核对中心端命令确认表 | `logs/duplicate-control-check.json` |
| 无无法解释的数据缺口 | `p0-21-summary` 的 `history-write-recovery`、历史账目守恒；SAT `08` 重传序号表 `gaps=[]` | `logs/retransmit-sequence.json` |
| 内存没有持续增长 | `p0-21-summary` 的 `memory-growth/thread-growth/file-handle-growth` 与 `metrics.jsonl` 分桶单调性；SAT soak 采样 `rssKb` | 8h/72h/168h `metrics.jsonl` |
| 网关断网后按序补传 | SAT `08-gateway-offline-retransmit`：`--offline-hook` 断网 → 恢复 → 中心确认序号排序核对 | `logs/gateway-offline-timeline.jsonl`、`logs/retransmit-sequence.json` |
| 升级失败自动回滚 | SAT `10-upgrade-fail-rollback`：损坏升级包触发 `upgrade.sh` 自动回滚并恢复快照；Release Linux 演练已有同项 | `snapshots/10-upgrade-fail-rollback/status.json`、`logs/journal-*.log` |
| 证据包含提交号、包 SHA-256、环境信息、日志 | `check-formal-acceptance-gate.mjs` 与 `check-ubuntu-sat-evidence.mjs` 逐项强制校验 | 三档 `run-report.json` + `machine-freeze.json` + `sat-report.json`/`environment.json` |

## 3. 三层证据

### 3.1 代码审查（file:line）

- `tools/ci/collect-machine-freeze.ps1:1-40,166-190,222-258`：采集 CPU/内存/磁盘/OS/网络/时区/电源计划/SDK/Node/PowerShell，计算排除易变字段的环境指纹；`freeze` 模式强制 `-BackgroundLoadSuppressed` 与 `-Commit`，`verify` 模式检出环境漂移。
- `tools/deployment/gateway/linux/run-field-sat.sh:1-40,228-248,563-606`：14 场景真实执行；证书过期/吊销/中心 TLS 验证必须由现场 `*-verify` 脚本返回 0 才判 `passed`，否则 `blocked`（退出码 87）；汇总 `sat-report.json` 要求 `failed=0 && blocked=0` 才算通过。
- `tools/ci/check-ubuntu-sat-evidence.mjs:1-112`：校验 14 场景、提交号、包 SHA-256、环境信息、断网时间线、重传序号、回滚快照、证书轮换、零重复控制、72h soak 与 journal。
- `tools/ci/check-formal-acceptance-gate.mjs:1-150`：校验清单、基线冻结、固定机冻结、三档报告时长/P0-21 矩阵/指标字段/浏览器 soak、Ubuntu SAT 证据；任一缺失即阻断。
- `.github/workflows/release.yml:818-834`：`formal-acceptance-gate` 为 `publish-release` 前置依赖；`endurance.yml:64-73,109-118` 正式档位前置环境校验。

### 3.2 独立 probe 回放

| Probe | 观测结果 |
|---|---|
| 固定机采集正/负向 | `probe` 实跑产出 `TestResults/machine-probe.json`，`missingFields=0`；`verify` 退出码 0；篡改 `cpuModel` 后 `verify` 退出码 1 并列出漂移字段 |
| SAT preflight 正/负向 | 无缺失时 `preflight.json.missing=[]`、退出码 0；指定不存在证书路径时退出码 1 并列出 `path:/nonexistent/cert.pem` |
| 发布门禁无清单阻断 | `check-formal-acceptance-gate.mjs --commit faf45d8...` 退出码 1，提示缺少 `formal-acceptance.json` |
| 发布门禁正向合成探针 | `TestResults/p0-1-gate-probe/` 合成完整三档 + SAT 证据 → 退出码 0 |
| 发布门禁负向探针 ×3 | SAT 场景 14 改 `blocked` → 阻断；medium 时长改 7200s → 阻断；baseline 状态改 `awaiting-dedicated-machine` → 阻断 |

### 3.3 回归

| 命令 | 结果 |
|---|---|
| `node --check` ×2、`bash -n` | 通过 |
| `python tools/ci/check-workflows.py` | 通过（4 个工作流文件解析正常） |
| `node tools/ci/check-architecture.mjs` | 通过（10 个项目引用符合白名单） |
| `node tools/ci/check-endurance-freeze.mjs` | 通过（16 场景、3 档负载、14 固定脚本哈希一致） |

## 4. 真机执行阻塞与启动条件

1. **固定测试机**：专用 `[self-hosted, windows, scada-endurance]` runner 就位，执行 `collect-machine-freeze.ps1 -Mode freeze`，按 `formal-runbook.md` 完成三档采集 P95 标定并回填 `baseline-freeze.json`（`status=frozen`）。
2. **三档正式长稳**：按 `formal-runbook.md` 第 3 节依次执行 8h → 72h → 168h 完整连续窗口，归档到 `docs/quality/evidence/YYYY-MM-DD-B5/`。
3. **Ubuntu 现场**：干净 Ubuntu 真机 + 真实中心 + 真实 mTLS 证书链 + 现场 `*-verify`/`--offline-hook` 脚本，执行 `run-field-sat.sh` 并归档到 `docs/quality/evidence/YYYY-MM-DD-B6/ubuntu-sat/`。
4. **解除阻断**：按 `formal-acceptance.template.json` 填写 `docs/quality/evidence/formal-acceptance.json`，`node tools/ci/check-formal-acceptance-gate.mjs --commit <sha>` 通过后 Release 才能发布。
