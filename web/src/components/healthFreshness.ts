export type HealthSnapshotState = 'unknown' | 'live' | 'delayed' | 'expired' | 'disconnected'

export const HEALTH_DELAYED_CYCLES = 2
export const HEALTH_EXPIRED_CYCLES = 3
export const HEALTH_BACKOFF_MAX_MS = 300_000
export const HEALTH_BACKOFF_MIN_CAP_MS = 60_000
export const HEALTH_BACKOFF_MAX_FACTOR = 8

export interface HealthSnapshotFacts {
  /** 最近一次成功刷新的本地时间戳；从未成功时为 null */
  lastSuccessAt: number | null
  /** 当前时间戳，由共享时钟每秒推进 */
  now: number
  /** 当前刷新周期（毫秒） */
  intervalMs: number
  /** 连续失败次数，成功后归零 */
  failureStreak: number
}

/**
 * 健康快照有效状态：
 * - disconnected：存在连续失败（红色提示，优先级最高）
 * - unknown：尚未成功刷新过
 * - expired：距上次成功刷新超过 3 个刷新周期（灰色）
 * - delayed：超过 2 个刷新周期（黄色）
 * - live：最近一次刷新成功且数据仍在有效期内（正常颜色）
 */
export function deriveHealthSnapshotState(facts: HealthSnapshotFacts): HealthSnapshotState {
  if (facts.failureStreak > 0) return 'disconnected'
  if (facts.lastSuccessAt == null) return 'unknown'
  const interval = Math.max(1, facts.intervalMs)
  const age = Math.max(0, facts.now - facts.lastSuccessAt)
  if (age > interval * HEALTH_EXPIRED_CYCLES) return 'expired'
  if (age > interval * HEALTH_DELAYED_CYCLES) return 'delayed'
  return 'live'
}

export function healthSnapshotAgeSeconds(lastSuccessAt: number | null, now: number): number | null {
  if (lastSuccessAt == null) return null
  return Math.max(0, Math.floor((now - lastSuccessAt) / 1000))
}

export function isStaleHealthSnapshot(state: HealthSnapshotState): boolean {
  return state === 'delayed' || state === 'expired' || state === 'disconnected'
}

export function healthSnapshotTagType(state: HealthSnapshotState): 'success' | 'warning' | 'danger' | 'info' {
  switch (state) {
    case 'live':
      return 'success'
    case 'delayed':
      return 'warning'
    case 'disconnected':
      return 'danger'
    default:
      return 'info'
  }
}

/**
 * 连续失败后的退避重试间隔：首次失败按基础周期重试，之后每次翻倍，
 * 封顶取 max(60 秒, 8 个基础周期) 且不超过 5 分钟。
 */
export function healthRetryDelayMs(failureStreak: number, baseIntervalMs: number): number {
  const base = Math.max(1, baseIntervalMs)
  const cap = Math.min(HEALTH_BACKOFF_MAX_MS, Math.max(HEALTH_BACKOFF_MIN_CAP_MS, base * HEALTH_BACKOFF_MAX_FACTOR))
  const exponent = Math.max(0, Math.min(20, Math.floor(failureStreak) - 1))
  return Math.min(cap, base * 2 ** exponent)
}