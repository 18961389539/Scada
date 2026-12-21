import type { AlarmEvent } from '../types'

const DEFAULT_BLOCKING_LEVELS = ['Critical', 'Warning'] as const
const SUPPORTED_LEVELS = new Set(['Critical', 'Warning'])
const RELEASE_ACTIONS = new Set(['recover', 'ack', 'shelve', 'suppress'])

export type KioskAlarmPauseOptions = {
  /** 触发暂停轮播的报警级别（来自播放列表配置）；不传时沿用严重 + 警告。 */
  levels?: readonly string[]
  /** 操作员已明确“恢复轮播”的报警编号：这些报警仍活动时不再重复暂停。 */
  resumed?: ReadonlySet<number>
}

/** 播放列表按报警暂停的配置：未配置的旧数据保持旧行为（严重 + 警告）。 */
export function normalizeKioskPauseLevels(levels: readonly string[] | undefined, pauseOnAlarm: boolean | undefined): string[] {
  if (pauseOnAlarm === false) return []
  const picked = (levels ?? []).filter(level => SUPPORTED_LEVELS.has(level))
  return picked.length > 0 ? [...new Set(picked)] : [...DEFAULT_BLOCKING_LEVELS]
}

/** 活动且未确认、未暂挂/抑制的指定级别报警，会让 Kiosk 保持横幅并暂停轮播。 */
export function isBlockingKioskAlarm(
  alarm: Pick<AlarmEvent, 'level' | 'endTs' | 'ackTs' | 'shelved' | 'suppressed' | 'simulated'>,
  levels: readonly string[] = DEFAULT_BLOCKING_LEVELS
): boolean {
  if (alarm.simulated) return false
  if (!levels.includes(alarm.level ?? '')) return false
  if (alarm.endTs != null || alarm.ackTs != null) return false
  if (alarm.shelved || alarm.suppressed) return false
  return true
}

export type KioskAlarmPauseState = {
  paused: boolean
  banner: string
  alarm: AlarmEvent | null
  count: number
  drillCount: number
}

export function emptyKioskAlarmPause(): KioskAlarmPauseState {
  return { paused: false, banner: '', alarm: null, count: 0, drillCount: 0 }
}

/** 演练报警不阻断轮播，但可单独提示。 */
export function isDrillKioskAlarm(
  alarm: Pick<AlarmEvent, 'level' | 'endTs' | 'ackTs' | 'shelved' | 'suppressed' | 'simulated'>,
  levels: readonly string[] = DEFAULT_BLOCKING_LEVELS
): boolean {
  if (!alarm.simulated) return false
  if (!levels.includes(alarm.level ?? '')) return false
  if (alarm.endTs != null || alarm.ackTs != null) return false
  if (alarm.shelved || alarm.suppressed) return false
  return true
}

function preferred(current: AlarmEvent | null, next: AlarmEvent): AlarmEvent {
  if (!current) return next
  if (current.level !== 'Critical' && next.level === 'Critical') return next
  if (current.level === next.level && next.startTs > current.startTs) return next
  return current
}

function summarize(open: Map<number, AlarmEvent>, messageOf: (item: AlarmEvent) => string, options?: KioskAlarmPauseOptions): KioskAlarmPauseState {
  const levels = options?.levels ?? DEFAULT_BLOCKING_LEVELS
  const resumed = options?.resumed
  let selected: AlarmEvent | null = null
  let blockingCount = 0
  let drillCount = 0
  for (const item of open.values()) {
    if (isDrillKioskAlarm(item, levels)) {
      drillCount += 1
      continue
    }
    if (!isBlockingKioskAlarm(item, levels)) continue
    if (resumed?.has(item.id)) continue
    blockingCount += 1
    selected = preferred(selected, item)
  }
  return selected
    ? { paused: true, banner: messageOf(selected), alarm: selected, count: blockingCount, drillCount }
    : { ...emptyKioskAlarmPause(), drillCount }
}

/** 按当前未确认报警、级别配置和“已恢复轮播”标记重新汇总暂停状态（配置或恢复操作变化后调用）。 */
export function summarizeKioskAlarmPause(
  open: ReadonlyMap<number, AlarmEvent>,
  messageOf: (item: AlarmEvent) => string,
  options?: KioskAlarmPauseOptions
): KioskAlarmPauseState {
  return summarize(new Map(open), messageOf, options)
}

/** 当前处于活动状态、按配置会暂停轮播的报警（不含已恢复/确认/暂挂/抑制与已点“恢复轮播”的）。 */
export function activeKioskPauseAlarms(
  open: ReadonlyMap<number, AlarmEvent>,
  levels: readonly string[] = DEFAULT_BLOCKING_LEVELS,
  resumed?: ReadonlySet<number>
): AlarmEvent[] {
  const result: AlarmEvent[] = []
  for (const item of open.values()) {
    if (isBlockingKioskAlarm(item, levels) && !resumed?.has(item.id)) result.push(item)
  }
  return result
}

/**
 * 按推送更新暂停集合。恢复或确认（以及暂挂/抑制）后，若没有其余活动报警，即可恢复轮播。
 * 横幅始终展示当前最严重、最近发生的一条，单画面大屏同样适用。
 */
export function applyKioskAlarmEvent(
  open: Map<number, AlarmEvent>,
  action: string,
  alarm: AlarmEvent,
  messageOf: (item: AlarmEvent) => string,
  options?: KioskAlarmPauseOptions
): { open: Map<number, AlarmEvent>; state: KioskAlarmPauseState } {
  const levels = options?.levels ?? DEFAULT_BLOCKING_LEVELS
  const next = new Map(open)
  if (action === 'raise' || action === 'change' || action === 'unshelve' || action === 'unsuppress') {
    if (isBlockingKioskAlarm(alarm, levels) || isDrillKioskAlarm(alarm, levels)) next.set(alarm.id, alarm)
    else next.delete(alarm.id)
  } else if (RELEASE_ACTIONS.has(action) || (!isBlockingKioskAlarm(alarm, levels) && !isDrillKioskAlarm(alarm, levels))) {
    next.delete(alarm.id)
  }
  return { open: next, state: summarize(next, messageOf, options) }
}

/**
 * 用服务器快照整体替换暂停集合：断线、隐藏页签或漏推期间已恢复/已确认的报警会随之清除，
 * 避免旧条目在无人值守大屏上长期积压成“假报警”。
 */
export function replaceKioskAlarms(
  alarms: readonly AlarmEvent[],
  messageOf: (item: AlarmEvent) => string,
  options?: KioskAlarmPauseOptions
): { open: Map<number, AlarmEvent>; state: KioskAlarmPauseState } {
  const levels = options?.levels ?? DEFAULT_BLOCKING_LEVELS
  const next = new Map<number, AlarmEvent>()
  for (const alarm of alarms) {
    if (isBlockingKioskAlarm(alarm, levels) || isDrillKioskAlarm(alarm, levels)) next.set(alarm.id, alarm)
  }
  return { open: next, state: summarize(next, messageOf, options) }
}

export interface KioskAlarmScreenBinding {
  id: number
  tagIds: readonly number[]
}

/**
 * 报警定位到对应画面：优先当前画面（已绑定该测点时不跳转），否则按播放列表顺序找第一张绑定该测点的画面。
 * 找不到绑定画面时返回 null（保持当前画面，仅暂停轮播）。
 */
export function alarmFocusScreenId(
  alarm: Pick<AlarmEvent, 'tagId'> | null,
  screens: readonly KioskAlarmScreenBinding[],
  currentScreenId: number | null
): number | null {
  const tagId = alarm?.tagId
  if (!tagId || screens.length === 0) return null
  const current = screens.find(screen => screen.id === currentScreenId)
  if (current?.tagIds.includes(tagId)) return current.id
  const matched = screens.find(screen => screen.tagIds.includes(tagId))
  return matched ? matched.id : null
}