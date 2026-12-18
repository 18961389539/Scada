import type { AlarmEvent } from '../../types'

const levelRank: Record<string, number> = { Critical: 0, Warning: 1, Info: 2 }

/** 与报警查询的 live 视图一致：活动报警，或 7 天内已恢复但未确认、且不是瞬动变位。 */
export const CONSOLE_RTN_RETAIN_MS = 7 * 24 * 60 * 60 * 1000
/** 推送更新单条；这个间隔只做全量对账，补漏并纠正汇总。 */
export const CONSOLE_ALARM_RECONCILE_MS = 20_000
/** 超过两个对账周期仍没有成功刷新，才把列表或汇总标成待校验。 */
export const CONSOLE_ALARM_STALE_MS = CONSOLE_ALARM_RECONCILE_MS * 2 + 5_000

export function isConsoleLiveAlarm(alarm: AlarmEvent, now = Date.now()): boolean {
  if (alarm.endTs == null) return true
  if (alarm.ackTs != null || alarm.endTs === alarm.startTs) return false
  return alarm.endTs >= now - CONSOLE_RTN_RETAIN_MS
}

export function rankConsoleAlarms(rows: AlarmEvent[]): AlarmEvent[] {
  return [...rows].sort((a, b) => (levelRank[a.level ?? ''] ?? 9) - (levelRank[b.level ?? ''] ?? 9) || b.startTs - a.startTs)
}

/** 用推送里的整条报警替换本地行。不再属于实时视图的条目删掉，并按操作台的优先级重新截断。 */
export function applyConsoleAlarmPush(current: readonly AlarmEvent[], alarm: AlarmEvent, limit: number, now = Date.now()): { alarms: AlarmEvent[]; truncated: boolean } {
  const next = current.filter(item => item.id !== alarm.id)
  if (isConsoleLiveAlarm(alarm, now)) next.push(alarm)
  const ranked = rankConsoleAlarms(next)
  const truncated = ranked.length > limit
  return { alarms: truncated ? ranked.slice(0, limit) : ranked, truncated }
}

/**
 * 排队等待合并的推送：同一报警只保留最新一条，队列长度不超过上限。
 * 长时间对账卡住或推送风暴时不会无限占用内存，也不会把过期条目带回刷新后的列表。
 */
export function enqueueConsoleAlarmPush(queue: AlarmEvent[], alarm: AlarmEvent, limit: number): void {
  const existing = queue.findIndex(item => item.id === alarm.id)
  if (existing >= 0) queue.splice(existing, 1)
  queue.push(alarm)
  if (queue.length > limit) queue.splice(0, queue.length - limit)
}
