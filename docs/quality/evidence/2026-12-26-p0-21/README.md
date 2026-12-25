# P0-21 证据目录说明（2026-12-26）

> **本目录不是正式 8h / 72h / 168h 验收结果。**
> `docs/quality/endurance/baseline-freeze.json` 仍为 `awaiting-dedicated-machine`，三档采集 P95 基线为 `null`；固定测试机尚未就位，因此三档正式长稳未执行。

## 目录内容

- `02-probe-replay/checker-synthetic-pass-summary.json`
  - 门禁脚本正/负向自测使用的**合成报告**输出（用于验证 16 场景矩阵与冻结基线通过路径），不代表真实长稳结果；负向探针验证了未冻结基线与双主=1 会被拒绝。
- `03-regression/`
  - `endurance-regression-run-report.json`、`endurance-regression-manifest.json`、`metrics.jsonl`、`verify-endurance-report.log`：`run-endurance.ps1 -Mode run -Scale regression` 的真实回归产物（16/16 场景，Development 模式）。
  - `dotnet-test-regression.log`：`Scada.Endurance.Tests` 41/41 通过日志。
  - `browser-end-to-end-latency.json`、`browser-hmi-soak.json`：真实浏览器延迟与 20s HMI 刷新/重连冒烟证据（非正式档位时长）。
- `06-environment.json`
  - 本次归档机器、工具版本、冻结基线 SHA-256 与“正式运行未执行”说明。

正式验收必须按 `docs/quality/endurance/formal-runbook.md` 在专用固定机完成标定与 28,800 / 259,200 / 604,800 秒连续运行后重新归档。
