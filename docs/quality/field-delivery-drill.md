# B5 现场交付演练手册（真实工控机与客户见证）

本文档落实商业化交付 10 项方案中的 **B5：真实工控机与客户见证演练**（5–8 人日）。目标是在干净工控机与客户见证下，把「离线部署 → 客户见证 SAT → 断电恢复 → 七类材料归档 → 脱网备用机恢复」完整跑通，并留下**可离线复核**的证据包。

工具与证据位置：

| 用途 | 位置 |
|---|---|
| 交付归档离线校验器（17 项检查） | `tools/drills/delivery-archive.mjs` |
| 离线校验器自测（21 例） | `tools/drills/test-delivery-archive.mjs` |
| 现场演练编排器（rehearsal / field） | `tools/drills/field-drill.mjs` |
| 本机演练证据样例 | `docs/quality/drills/2026-12-23-rehearsal/`（`evidence.json`、`report.md`、`artifacts/`、`logs/`） |
| 恢复清单与空白机验收口径 | `docs/recovery-checklist.md` |
| 故障注入与恢复演练口径 | `docs/quality/fault-injection-acceptance.md` |

## 1. 角色与到场条件

| 角色 | 职责 |
|---|---|
| 演练负责人（交付工程师） | 执行部署与演练步骤、在验收页面记录用例/证据/问题、导出归档与证据包 |
| 客户见证人 | 现场见证 SAT 用例执行、在纸质签认表签字（与交付方身份独立） |
| 设备/工艺配合人 | 确认真实写入动作的设备安全状态、现场条件并签署一次性授权与现场确认（不得与执行写入测试的人为同一人） |
| QA / 复核人 | 复核 `evidence.json`、`report.md` 与离线归档校验结果，确认无阻断项 |

到场条件（任一不满足不得开始）：

- 工控机为**干净目标机**：不含原站点 `appsettings.Site.json`、`data/`、历史站点凭据；系统时间已校准；磁盘可用空间 ≥ 20GB。
- 离线发布包与 `Scada.BackupTool`（与发布版本同一次构建）已拷贝到工控机；发布目录中无 `appsettings.Site.json`。
- 客户已确认演练窗口、参与人、安全联锁状态；现场具备真实写入测试的安全条件（SAT-04 必须执行，不能标不适用）。
- 打印机/扫描或扫描 App 可用（纸质签认扫描件，PDF/PNG/JPEG，≤10MB）。
- 网络为离线/隔离环境，不需要外网；演练结束后也应在脱网状态复核归档与备份。
- 演练工具运行环境：Node.js ≥ 20 与 .NET SDK/Runtime（仅校验与恢复工具需要；归档校验器只用 Node 内置模块，不联网）。

## 2. 流程图

```text
F0 离线部署预检 → F1 离线部署与首次启动 → F2 客户见证 SAT 与签收归档
   → F3 断电重启恢复 → F4 空白目录恢复与备用机启动 → F5 证据归档与移交
```

每一步都由 `field-drill.mjs field` 生成结构化检查记录；现场人工步骤（真实写入、纸质签字扫描）在业务页面完成后，由 field 模式做**只读复核与离线校验**，不替代人工签字。

## 3. F0 离线部署预检

在工控机上执行（示例路径按现场替换）：

```powershell
# 1) 打包前/拷贝后核对发布包无站点配置与数据目录
Test-Path .\server\appsettings.Site.json   # 必须为 False
Test-Path .\server\data                    # 必须为 False
# 2) 记录版本与摘要
Get-FileHash .\server\Scada.Server.exe -Algorithm SHA256
Get-FileHash .\tools\Scada.BackupTool.dll -Algorithm SHA256
```

预检要点：

- 发布包、备份工具、验收前端与本次演练版本一致；记录 `Scada.Server.exe` 与 `Scada.BackupTool.dll` 的 SHA-256。
- 目标机为空白数据目录，服务首次启动会自动生成站点配置（含随机 JWT 密钥）与初始化数据库。
- 离线许可可用：按 B2-04 流程用本机机器码签发许可并激活；换机台账保持待核销，不自动声称旧机已停用（见 `docs/license-renewal.md`）。
- 备份口令等凭据由客户方保管；本演练使用明文备份包仅限隔离演练，正式交付须配置备份口令（`Set-BackupPassword.ps1`）。

## 4. F1 离线部署与首次启动

1. 将离线发布包解压到目标目录（路径建议不含中文与空格），从目标目录启动 `Scada.Server.exe`（服务方式可用 `Install-*` 脚本或现场服务管理器）。
2. 首次启动后确认：
   - `/api/health/live` 返回 `{"status":"ok"}`；
   - 管理员首次登录按策略修改默认口令（演练脚本的临时实例关闭了强制改密，仅用于演练）；
   - 站点配置、端口、DataRoot 与许可状态符合交付清单（`docs/configuration-planes.md`）。
3. 在工具中执行预检与部署记录（可选，若使用现场已有实例，可直接进入 F2）：

```powershell
node tools\drills\field-drill.mjs rehearsal   # 仅本机验证工具链，不是现场签收
```

现场正式演练由人工完成部署后，使用 `field` 模式对现场实例做复核（见第 8 节）。

## 5. F2 客户见证 SAT

### 5.1 创建验收运行

在业务页面 `/acceptance/cases`（或 API）创建 **SAT 运行**（环境自动为 `site`）：

- 先在 `/api/project-acceptance/runs?phase=sat` 生成自动 SAT 只读验收报告；将自动报告与 SAT 运行绑定（版本必须一致：软件版本、配置版本与配置摘要）。自动报告在空站/演练站可能因未配置备份计划、无历史数据等显示失败或未执行项，应逐项核对；它不替代分层 SAT 用例与双签认。
- 运行创建后包含固定 8 条 SAT 用例（`SAT-01`～`SAT-08`）。

### 5.2 逐条执行与证据

- 只读用例：现场逐项核对后记录 `pass`，并上传证据（`note` / `measurement` / `log` / `screenshot` / `acceptance-report` 等）。SAT 环境**拒绝模拟值证据**。
- **SAT-04 现场写入与回读（真实动作，必做）**：
  1. 在控制会话内执行既有写入测试（`POST /api/project-acceptance/write-tests`），需要**一次性独立授权**（授权人与执行人不同）与**现场条件确认**（现场确认人与执行人不同，且与授权人区分）。
  2. 写入成功并回读一致后，在用例记录中关联 `writeTestId` 并记 `pass`；系统会自动附带 `write-test` 证据与摘要。
  3. 写入超时/待核实时只能记失败或待核实，禁止直接记通过；复核后重新记录。
- 问题闭环：登记问题（`P0/P1/P2`）→ 复验（首次失败可再次复验）→ 全部 `verified`；**P0 必须有复验通过记录**，否则签收被阻止。
- 任何用例处于未执行、失败、待核实或未知状态，**不能签收**。

### 5.3 双签认、扫描件与锁定

1. 交付方签认（`delivery`）与客户方签认（`customer`）必须由**两名独立不同身份**的人员签署（身份可为工号、职务或证件号后四位，不能相同）。
2. 上传纸质签认扫描件（PDF/PNG/JPEG，≤10MB）；扫描件摘要写入运行与归档清单。
3. 就绪检查 `readiness.ready == true` 后执行锁定：状态变为 `signed`、`locked=true`、生成 64 位 `signatureHash`；**锁定后任何修改返回 409，原件不可改**。
4. 导出七类交付材料 ZIP：`GET /api/project-acceptance/case-runs/{id}/archive`。响应头 `X-Archive-Sha256`、`X-Archive-Manifest-Sha256` 与文件内容一致；ZIP 内含：
   - `01-FAT报告.html`、`02-SAT报告.html`
   - `03-测点检查清单.csv`、`04-报警测试记录.csv`、`05-设备通信报告.csv`、`06-系统性能报告.csv`、`07-未解决问题清单.csv`
   - `manifest.json` / `manifest.sha256` / `SHA256SUMS.txt`，以及 `support/` 下的运行、计划、用例、证据索引、问题复验、签认与扫描件。

### 5.4 归档离线校验（可在任意脱网机器）

```powershell
node tools\drills\delivery-archive.mjs <acceptance-SAT-xxx.zip> `
  --expected-run-id <SAT-运行号> --expected-phase sat `
  --expected-sha256 <响应头 X-Archive-Sha256> --report archive-verification.json
```

17 项检查（`A01`–`A17`）全部通过才输出 `PASS`：

| 检查 | 阻断内容 |
|---|---|
| A01–A03 | ZIP 可读、SHA-256 匹配、无路径穿越/重复条目/超限 |
| A04 | 七类材料与全部元数据文件齐全 |
| A05–A08 | `manifest.sha256`、清单标识/阶段/环境/锁定、逐文件摘要与大小、`SHA256SUMS.txt` 全覆盖 |
| A09 | 七类材料非空且形态正确（HTML/CSV） |
| A10–A11 | 运行记录与清单一致；8 条用例全部通过/不适用；通过用例均有证据；真实动作通过时必须带 `write-test` |
| A12 | 双签认为两名不同身份人员 |
| A13 | 证据索引文件摘要一致；**SAT 不得出现模拟值证据** |
| A14 | 计划目录与阶段一致（8 条、同阶段） |
| A15 | 扫描件存在且摘要与清单/运行一致 |
| A16 | 问题全部闭环；P0 必须有复验通过记录 |
| A17 | 十项计数在清单/运行/用例/证据/问题/签认间一致 |

校验器自测：`node tools\drills\test-delivery-archive.mjs`（21 例，覆盖篡改、缺失、穿越、重复、阶段环境错配、模拟值、未闭环 P0、计数不一致等）。

## 6. F3 断电重启恢复

1. 锁定归档后，在维护页面或 `POST /api/maintenance/backups` 生成一次完整备份，记录文件名与 SHA-256。
2. 记录断电前状态：运行 `signatureHash` / `locked` / `counts`、扫描件摘要、数据目录内 WAL/SHM 文件。
3. **模拟断电**：直接切断工控机电源，或强制终止服务进程（工具 rehearsal 使用 `TerminateProcess/Kill`）。不得先优雅停机。
4. 重新上电并启动服务，核对：
   - 服务健康探针恢复、管理员可登录；
   - 锁定验收运行仍为 `signed`/`locked`，`signatureHash`、用例计数、扫描件摘要与断电前完全一致；
   - 再次导出归档并通过 17 项离线校验，且 `signatureHash` 与断电前一致；
   - 尝试修改锁定运行被拒绝（HTTP 409）；
   - 断电前生成的完整备份文件仍可读取、SHA-256 不变。
5. 现场记录：断电时间、恢复时间、重启耗时、执行人与见证人；由 `field` 模式的 `--power-cycle-attested-by` / `--witness` 写入证据（两人必须不同）。

## 7. F4 空白目录恢复与备用机启动

在**不连接现场 PLC/现场网络**的备用机或隔离目录执行：

```powershell
dotnet tools\Scada.BackupTool.dll verify  --backup <full_xxx.zip>
dotnet tools\Scada.BackupTool.dll drill   --backup <full_xxx.zip> --report backup-drill.json
dotnet tools\Scada.BackupTool.dll restore --backup <full_xxx.zip> --target <空目录> --report backup-restore.json
```

- `verify` 校验清单、结构、摘要、迁移版本；
- `drill` 在临时目录还原并做完整性/数量/结构检查与抽查（历史趋势、签批报告、SN 链路、画面/权限），任何问题 `ok=false` 阻断；
- `restore` 只写空目录；`deploymentRemaining` 列出仍需在目标机补齐的部署面（站点配置、JWT 密钥、备份口令、驱动插件、网关本地身份、许可等，见 `docs/recovery-checklist.md` 与 `docs/configuration-planes.md`）。
- 备用机以还原目录为 DataRoot 启动同一发布包，登录后确认锁定 SAT 运行可读、可再次导出归档并通过离线校验；完成后按恢复清单补齐部署项，再由客户确认是否具备切换条件。

## 8. 现场一键复核：`field` 模式

现场实例已启动、SAT 运行已锁定并导出归档与备份后，在工控机或脱网复核机执行：

```powershell
node tools\drills/field-drill.mjs field `
  --server-url http://127.0.0.1:5080 `
  --user admin --password <管理员口令或 SCADA_B5_PASSWORD> `
  --run-id <SAT-运行号> `
  --archive <acceptance-SAT-xxx.zip> `
  --backup <full_xxx.zip> `
  --power-cycle-attested-by "<断电重启执行人>" `
  --witness "<客户见证人>" `
  --power-cycle-note "已按演练方案断电并重新上电" `
  --archive-sha256 <交付归档 SHA-256> `
  --out docs\quality\drills\<日期>-field
```

`field` 模式只读取证，不修改站点数据；产出 `evidence.json`、`report.md`、`artifacts/`（交付归档副本、归档校验 JSON、备份演练/还原 JSON、重启后归档复验）与 `logs/`。检查项：

| 阶段 | 检查 |
|---|---|
| F0 | 现场归档/备份文件存在，备份工具与执行环境记录 |
| F1 | 站点存活与登录；运行锁定、双签认独立身份、扫描件、就绪；无用例失败/未执行/待核实；站点实时导出归档通过离线校验且签名一致 |
| F2 | 现场交付归档 17 项离线校验通过；归档签名与扫描件摘要与运行一致 |
| F3 | 现场完整备份校验、恢复演练（抽查）、空白目录还原全部通过 |
| F4 | 断电重启见证记录（执行人/见证人不同）；重启后运行锁定签名不变；重启后导出归档仍通过离线校验 |

结论为 `PASS` 的必要条件：全部检查通过。任何一项失败都不得口头宣称验收通过；修复后重新演练并保留新证据包。

## 9. F5 证据归档与移交

每次演练的证据目录（建议纳入交付归档，另存一份异地带）：

```text
docs/quality/drills/<日期>-field/         # 或 2026-12-23-rehearsal/
  evidence.json                          # 机器可读：环境指纹、检查、阶段耗时、产物摘要
  report.md                              # 人可读：结论、检查表、产物表、边界说明
  artifacts/
    field-acceptance-<run>.zip           # 交付归档副本
    field-archive-verification.json      # 17 项离线校验结果
    field-live-archive-<run>.zip         # 站点实时导出副本
    field-backup-<run>.zip               # 完整备份副本
    f3-backup-drill.json / f3-backup-restore.json
    field-archive-after-powercycle-*.zip / *-verification.json
  logs/                                  # 演练日志与服务器启动日志（脱敏）
```

同时保留：纸质签认原件（客户方留存）、扫描件、现场照片（工控机铭牌/机器码/接线/上电状态，注意遮挡凭据）、恢复清单补齐记录与交接单。

移交前自检：

- [ ] `report.md` 结论为 `PASS`，`evidence.json.verdict == "pass"`，全部检查 `ok=true`
- [ ] 交付归档 ZIP 与 `manifest.json` 摘要已抄录到交付单并在异地复核通过
- [ ] 备份文件在备用机 `drill` 通过且 `deploymentRemaining` 已逐项补齐/记录
- [ ] 断电重启执行人与见证人不同，且与交付单签名一致
- [ ] 临时目录与演练账号/口令已清理；站点保留正式管理员口令与备份口令

## 10. 阻断、回退与异常处理

| 场景 | 处理 |
|---|---|
| 任意检查失败（归档/备份/重启/恢复） | 停止签收结论；**不得修改锁定运行原件**（锁定后接口会 409）；定位后重新执行受影响阶段并生成新证据目录 |
| 断电后服务未恢复 | 保留现场，采集日志与 `*-wal/*-shm` 状态；使用最近完整备份按 `docs/recovery-checklist.md` 还原到空目录，核对后决定是否回退 |
| 备份校验/演练失败 | 不得删除旧备份；重新生成完整备份并复核 `verify`/`drill`；若迁移版本过新导致旧版工具无法还原，使用与备份同版本或更新的 `Scada.BackupTool` |
| SAT-04 写入失败/超时 | 记为失败或待核实，登记问题并复验；严禁改记为通过 |
| 客户见证人未到场或身份与交付方相同 | 不得完成双签认；重新约定见证人 |
| 换机或许可变更 | 走 B2-04 申请/签发与换机台账；旧站停用凭证线下核对后登记核销，系统不自动声称旧站已撤销 |

## 11. 本机演练样例（2026-12-23，rehearsal）

`docs/quality/drills/2026-12-23-rehearsal/report.md` 为本工具链在本机临时数据目录的真实执行结果，42/42 项检查通过：

- F0 离线包纯净与空格/目录预检；
- F1 真实 `Scada.Server` 首次启动（约 10s）与管理员登录；
- F2 SAT 运行创建、8 条用例（通过 7、`SAT-04` 因演练站无 PLC 按不适用并注明）、问题 `fail→pass` 复验、双签认（演练身份）、扫描件上传、锁定、导出归档并通过 17 项离线校验；
- F3 完整备份生成、强制终止进程（SIGKILL）、同目录重启、锁定运行/归档/签名一致、锁定后写入返回 409、备份摘要不变；
- F4 完整备份 `verify`/`drill`/`restore`，还原目录启动备用机并再次导出校验归档。

边界声明（rehearsal 不构成客户验收）：

- `rehearsal` 的 `SAT-04` 按不适用记录，现场演练必须执行真实写入测试并取得 `write-test` 记录；
- `rehearsal` 的双签认为演练身份（`REHEARSAL-DELIVERY-001` / `REHEARSAL-WITNESS-002`），不是客户签字；
- `rehearsal` 未覆盖：现场纸质签认原件、真实 PLC 写入回读、客户见证人现场签字、B1-02/B1-03/B2-05/B2-06 若现场尚未上线的能力缺口；凡未实际执行的项不得在交付单上勾选为已通过。
