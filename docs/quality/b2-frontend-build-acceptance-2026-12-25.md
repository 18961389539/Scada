# B2 阶段实施与验收记录（2026-12-25）

> 对应 `docs/quality/landing-plan-2026-12-25.md` 第 3 阶段（P0-5 前端构建内存与包体治理）。
> 历史验收时点基线：`main@d8379bd`（本记录为历史验收快照，不随当前基线更新；当前统一基线见 `build-info.json` 与 `docs/quality/status.md`）。只写已实际执行并取得三层证据的结果；未达成项明确保留。
> 当前统一基线：`main@faf45d8`（历史记录保留原验收时点，不改变本记录结论）。
> 后续注记（P0-1）：新增统一构建信息“关于”页后，4GB 堆完整构建的 PWA 预缓存实测由 6,334,076 B 增至 6,348,787 B，`web/bundle-budget.json` 已按该实测值同步；B2 原始验收数据保留如下。

## 1. 任务与结果总览

| 任务 | 状态 | 结果 |
|---|---|---|
| B2-T1 契约拆分 | 完成 | 1.48 MB 单文件拆为 58 个按路径域生成的契约文件 + barrel；最大生成文件 495 KB |
| B2-T2 构建内存与稳定性 | **MVP 完成（4GB 统一堆）** | CI 与发布流程统一 `NODE_OPTIONS=--max-old-space-size=4096`；2GB 堆 OOM 仍未收敛（见 §5） |
| B2-T3 路由与 TS 项目引用 | 完成 | 路由已全量懒加载、Monaco/ECharts 独立 chunk；新增 `tsconfig.contract.json` 项目引用，类型检查 1m45s → 28s |
| B2-T4 包体预算扩展 | 完成 | `bundle-check.mjs` 增业务 chunk ≤1.5 MB、PWA 预缓存总量 ≤ 基线 6,334,076 B |
| B2-T5 发布解耦 | 完成 | `Scada.Server.csproj` 发布只消费已验收 `dist`；CI/Release 先构建前端并上传/下载 artifact |

## 2. 代码审查证据（file:line）

| 位置 | 审查结论 |
|---|---|
| `web/scripts/api-contract-generator.mjs:1-110` | 按路径域分组（稀有路径合并 `misc`），以 `$ref` 传递闭包裁剪每个域的 `components.schemas`；深拷贝 `structuredClone` 避免 `openapi-typescript` 就地修改输入；域内 `operations[` 引用改名；单一事实源供生成与漂移检查共用 |
| `web/scripts/generate-api-types.mjs:1-40` | 写出 58 个文件并清理过期域文件；`contract.ts` barrel 保留 `paths` / `operations` / `components` / `webhooks` / `$defs` 五个导出，10 处既有消费方零改动 |
| `web/scripts/check-api-contract.mjs:1-140` | 与实时 `/openapi/v1.json` 逐文件比对；保留响应覆盖棘轮与手写 DTO 漂移门禁 |
| `web/scripts/check-mock-contract.mjs:8-20` | E2E mock 路由校验改为扫描 `src/api/generated/domains/*.ts` |
| `web/tsconfig.contract.json`、`web/tsconfig.json:1-7`、`web/tsconfig.app.json:19-21` | 契约独立 composite 项目（仅 `.d.ts` 输出到临时目录），应用项目排除生成目录并引用契约项目 |
| `web/bundle-budget.json`、`web/scripts/bundle-check.mjs:71-100` | 业务 chunk 上限 1,572,864 B（vendor 单列豁免）、PWA 预缓存总量 6,334,076 B；保留 Login 372 KB / Overview 512 KB 与路由增量 640 KB 预算 |
| `src/Scada.Server/Scada.Server.csproj:54-62` | `PublishFrontend` 移除 `npm ci`/`npm run build`，缺 `dist/index.html` 或 `.vite/manifest.json` 即报错 |
| `.github/workflows/ci.yml:480-570`、`release.yml:111-144,290-325` | 前端作业统一 4GB 堆并上传 `frontend-dist`；`package` 与发布构建下载已验收 `dist` 后再 `dotnet publish` |

## 3. 独立 probe 回放与量化基线

| Probe | 观测结果 |
|---|---|
| 2GB 堆 OOM 复现（改动前） | `NODE_OPTIONS=--max-old-space-size=2048 npm run build` 在 `vue-tsc -b` ~100 s 达到 2042 MB 堆上限，退出码 134 |
| 4GB 堆基线（改动前） | 3m25s 构建成功；PWA 预缓存 379 条 / 6,185.62 KiB；最大 JS chunk `vendor-monaco` 2,736,377 B，最大业务 chunk `en-US` 365,212 B；Login 286,936 B、Overview 416,503 B、路由增量上限 527,509 B |
| 契约拆分完整性 | 718 条路径 / 996 个 schema 全部覆盖；`components.ts` 495 KB、最大域文件 93 KB，barrel 7.5 KB；`api:types:check` 实时比对 58 个文件一致 |
| 预算超限拦截 | `bundle-check.mjs` 读取 `bundle-budget.json`，预缓存与业务 chunk 双门禁通过（6,334,076 / 6,334,076 B；365,212 / 1,572,864 B） |
| 发布解耦负向验证 | `Scada.Server.csproj` 在无 `dist/index.html` 时由 MSBuild `Error` 阻断（改动前为现场 `npm ci + build`） |

## 4. 回归证据

| 命令 | 结果 |
|---|---|
| `NODE_OPTIONS=--max-old-space-size=4096 npm run build` | **通过**（1m51s）：`vue-tsc -b + vite build + check:bundle` 全绿 |
| `npx vitest run` | **91 文件 / 471 用例通过** |
| `node scripts/check-mock-contract.mjs` | **713 处 e2e mock 路由均存在于 715 条契约路由** |
| `npm run api:types:check` | 58 个拆分契约文件一致；**响应契约覆盖 466/868 低于 478** 为 HEAD 既有门禁缺口（B1 时点即 465/867 < 477，本次未放宽棘轮） |
| `python tools/ci/check-workflows.py`、`node tools/ci/check-architecture.mjs` | 全部通过 |

> 环境注记：`npm run test:unit` 的 vitest coverage 清理在本会话沙箱触发 `[safe-delete][SAFE_DELETE_BULK_CONFIRM_REQUIRED]`（`web/coverage/.tmp` 91 个文件 > 50 阈值），属沙箱删除守卫而非测试失败；已用 `npx vitest run` 完整跑通 471 用例，CI 无此沙箱限制。

## 5. 未达成与后续

1. **2GB 堆完整构建仍未通过**：拆分契约 + TS 项目引用后，`vue-tsc -b --force` 在 2GB 下仍于 ~34 s 触顶（基线 ~100 s），全量视图/组件的 TypeScript 检查峰值仍超 2 GB。当前以统一 4GB 堆消除随机 OOM 作为 MVP 交付；进一步收敛需按页面域继续拆分 `tsconfig` 项目或降低单轮 type-check 并发。
2. **100,000 行虚拟滚动与弱网恢复 E2E、响应契约覆盖棘轮补齐** 归入 B7-T6 / P1-2 继续推进，不宣称已完成。
