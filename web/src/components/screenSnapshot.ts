/** 连接正常时，HTTP 快照只用来补漏。断开后由 1 秒节拍继续拉，直到重连。 */
export const SCREEN_SNAPSHOT_RECONCILE_MS = 30_000

export function shouldRefreshScreenSnapshot(connected: boolean, lastSnapshotAt: number, now: number): boolean {
  if (!connected) return true
  return now - lastSnapshotAt >= SCREEN_SNAPSHOT_RECONCILE_MS
}
