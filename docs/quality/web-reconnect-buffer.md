# SignalR 重连期间内存增长限制（评审项 09 追加）

## 问题

`web/src/realtime/hub.ts` 在重连对齐阶段把快照返回前到达的实时值全部 `push` 到 `bufferedValues: TagValue[]`。
快照越慢缓存越大：每秒 10,000 次测点变化、快照等待 30 秒就会积累 30 万条记录；连续重连或快照长期不返回时内存持续增长。

## 改动

| 位置 | 改动 |
|---|---|
| `bufferedValues` | 由 `TagValue[]` 改为 `Map<number, TagValue>`，按测点合并，每个测点只保留最新有效值；只为仍有消费者且未被服务端拒绝（`denied`）的测点缓存 |
| 合并判定 | 新值必须通过 `isNewerValue` 才覆盖：沿用来源、代次（`SourceGeneration`）、序号（`Sequence`）、时间戳与质量比较；同时与 `lastApplied` 水位比较，旧连接迟到值、回退值直接丢弃并计入 `dropped` |
| 快照对齐超时 | `HUB_SNAPSHOT_TIMEOUT_MS = 15000`：从进入对齐起算的总时限（多次重拉共享同一 deadline）。超时记录 `snapshotTimeoutCount`/`lastError`，按连接失败 `failed()` 退役连接 → 状态 `disconnected`（界面状态条显示「实时连接已断开」错误提示）→ 5 秒后自动重连并重新恢复订阅/对齐快照；成功后清空 `lastError` 并记录恢复耗时 |
| 缓存数量上限 | 单个对齐窗口累计接受增量条数上限 `max(HUB_MAX_BUFFERED_UPDATES=100000, 活跃测点数 × HUB_MIN_BUFFERED_UPDATES_PER_TAG=50)`；测点数兜底上限 `max(HUB_MAX_BUFFERED_TAGS=4096, 活跃测点数 × 2)`。超限时清空合并缓存、推进对齐纪元（在途旧快照响应因纪元不匹配被丢弃）并重新拉取 `Snapshot`，计入 `bufferLimitResyncCount` |
| 合并数量与恢复耗时 | 恢复完成后记录 `lastRecoveryMergedCount`（同测点旧缓存被新值覆盖的合并次数）、`lastRecoveryAcceptedUpdates`、`lastRecoveryBufferedTags`、`lastRecoverySnapshotRequests`、`lastRecoveryResyncCount`、`lastRecoveryDurationMs`，并输出一条 `[realtime] snapshot alignment complete ...` 日志 |
| 完整顺序事件 | 报警（`alarm`）、画面发布（`screenPublished`）等 `onHubEvent` 事件不经过对齐缓存，仍按到达顺序直接 `dispatch`；本次不改变其处理机制 |
| 内存回收 | `onreconnecting` / `onreconnected` / `onclose` / `retire` / `resetHub` 统一调用 `abortAlignment`：清理快照超时定时器、清空 Map、释放 `onResync` 回调；`releaseTags` 在测点无消费者时删除 `bufferedValues` 与 `lastApplied` 中的记录；`resetHub` 重置统计标量 |

## `hubDiagnostics()` 新增字段

- `bufferedValues`：当前对齐缓存中的测点数（每测点一条最新值）
- `bufferedUpdates` / `bufferedMerged`：当前对齐窗口累计接受条数 / 同测点覆盖合并次数
- `lastRecoveryDurationMs`、`lastRecoveryMergedCount`、`lastRecoveryAcceptedUpdates`、`lastRecoveryBufferedTags`、`lastRecoverySnapshotRequests`、`lastRecoveryResyncCount`
- `snapshotTimeoutCount`、`bufferLimitResyncCount`、`lastError`（恢复成功后清空）

原有字段（`state`、`hasConnection`、`tagSubscriptionCount`、`serverSubscribedCount` 等）保持不变。

## 验收对照

自动化验收用例：`web/tests/hub-reconnect-buffer.spec.ts`（真实 `hub.ts` 产物 + 模拟 SignalR，虚拟时钟）。

| 验收场景 | 验收要求 | 用例与结果 |
|---|---|---|
| 1000 测点，每秒刷新 10 次 | 稳定运行 | `snapshot delayed 60s with 1000 tags at 10Hz...`：60 秒 × 每秒 10 批 × 1000 测点（60 万条增量）期间缓存峰值 ≤ 1000，单窗口接受条数 ≤ 100000，通过 |
| 快照延迟 60 秒 | 最新值缓存不超过 1000 个测点 | 同上：逐秒采样 `hubDiagnostics().bufferedValues <= 1000`，全部通过；最终恢复回放 1000 个测点且均为最新值 |
| 重连期间同一测点变化 10000 次 | 恢复后显示最新有效值 | `10000 changes of one tag during reconnect...`：10000 条有效变化 + 4 条旧代次/旧序号/重复/旧代次大时间戳干扰，恢复后仅快照值 + 最新值（ts=12000, value=10000）被交付，`lastRecoveryMergedCount=9999`、`lastRecoveryAcceptedUpdates=10000`、`lastRecoveryDurationMs` 有记录 |
| 快照超时 | 自动恢复且有错误提示 | `snapshot timeout raises an error state...`：推进 15 秒后状态 `disconnected`、`snapshotTimeoutCount=1`、`lastError` 含 timeout、缓存清零；再推进 5 秒自动建立新连接、重新 `Subscribe`+`Snapshot` 并回到 `connected`，`lastError` 清空 |
| 连续重连 100 次 | 无持续性内存增长 | `100 consecutive reconnects keep buffers empty, timers released and heap bounded`：100 轮重连每轮 200 测点 × 5 次变化，每轮结束缓存为 0、无残留 `pendingSnapshots`、连接仍为 1 个；强制 GC 后 JS 堆增量 < 12 MB（实测远低于阈值） |
| 旧连接迟到数据 | 不覆盖新连接有效数据 | `late data from the retired connection cannot enter or overwrite...`：旧连接关闭后在新连接对齐期间投递更大时间戳的迟到值被忽略，新连接按快照 400 → 缓冲增量 500 生效，旧值 999 未生效；`10000 changes...` 同时验证恢复后旧代次迟到值被拒 |
| 缓存超限重拉快照 | 超限后重新拉取快照 | `buffer limit reached during a slow snapshot...`：累计 100000 条接受增量后缓存清空、`bufferLimitResyncCount=1`，会话内发出第 2 次 `Snapshot`；旧快照响应被纪元丢弃，新快照 + 新缓存恢复并记录 `lastRecoveryResyncCount=1`、`lastRecoverySnapshotRequests=2` |

## 验证记录（2026-12-21）

- `npx playwright test tests/hub-reconnect-buffer.spec.ts`：6/6 通过
- `npx playwright test tests/hub-recovery.spec.ts`：18/18 通过（与订阅允许/拒绝状态改动合并后回归）
- `npx vue-tsc --noEmit -p tsconfig.app.json`：通过
- `npx eslint src/realtime/hub.ts tests/hub-reconnect-buffer.spec.ts`：通过（0 error/0 warning）
- `node scripts/i18n-check.mjs`：通过（6029 keys, 388 files）