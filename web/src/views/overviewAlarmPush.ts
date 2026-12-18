import type { AlarmEvent } from '../types'
import { isConsoleLiveAlarm } from '../components/console/alarmPush'

const levelRank: Record<string, number> = { Critical: 0, Warning: 1, Info: 2 }

/** 健康和汇总仍要给火花线采样，但不必再跟着报警列表每 5 秒打一次。 */
export const OVERVIEW_STATUS_POLL_MS = 15_000
/** 活动列表最多 200 条，已恢复未确认再补 50 条。推送超出这个容量时丢掉排序靠后的。 */
export const OVERVIEW_ALARM_LIMIT = 250

export function isOverviewLiveAlarm(alarm: AlarmEvent, now = Date.now()): boolean {
  if (alarm.shelved || alarm.suppressed) return false
  return isConsoleLiveAlarm(alarm, now)
}

/** 与总览待关注列表一致：未确认在前，其次按优先级，同级保留较新的。 */
export function rankOverviewAlarms(rows: AlarmEvent[]): AlarmEvent[] {
  return [...rows].sort((a, b) => Number(!!a.ackTs) - Number(!!b.ackTs) || (levelRank[a.level ?? ''] ?? 9) - (levelRank[b.level ?? ''] ?? 9) || b.startTs - a.startTs)
}

export function applyOverviewAlarmPush(current: readonly AlarmEvent[], alarm: AlarmEvent, limit = OVERVIEW_ALARM_LIMIT, now = Date.now()): AlarmEvent[] {
  const next = current.filter(item => item.id !== alarm.id)
  if (isOverviewLiveAlarm(alarm, now)) next.push(alarm)
  const ranked = rankOverviewAlarms(next)
  return ranked.length > limit ? ranked.slice(0, limit) : ranked
}
