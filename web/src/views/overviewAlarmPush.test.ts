import { describe, expect, it } from 'vitest'
import type { AlarmEvent } from '../types'
import { applyOverviewAlarmPush, isOverviewLiveAlarm, OVERVIEW_ALARM_LIMIT } from './overviewAlarmPush'

function alarm(partial: Partial<AlarmEvent> = {}): AlarmEvent {
  return {
    id: 1, tagId: 10, deviceId: 2, ruleId: 3, level: 'Warning', value: 1,
    startTs: 1_000, endTs: null, ackUser: null, ackTs: null, message: 'high',
    ...partial
  }
}

describe('applyOverviewAlarmPush', () => {
  it('puts an unacknowledged alarm ahead of an acknowledged one', () => {
    const acked = alarm({ id: 1, level: 'Critical', ackTs: 500, startTs: 9_000 })
    const next = applyOverviewAlarmPush([acked], alarm({ id: 2, level: 'Info', startTs: 1_000 }), OVERVIEW_ALARM_LIMIT, 3_000)
    expect(next.map(item => item.id)).toEqual([2, 1])
  })

  it('replaces the same alarm and drops one that no longer needs attention', () => {
    const raised = applyOverviewAlarmPush([], alarm({ id: 7 }), OVERVIEW_ALARM_LIMIT, 3_000)
    const updated = applyOverviewAlarmPush(raised, alarm({ id: 7, message: 'higher', value: 12 }), OVERVIEW_ALARM_LIMIT, 3_000)
    expect(updated[0]?.message).toBe('higher')

    const returned = applyOverviewAlarmPush(updated, alarm({ id: 7, endTs: 2_000 }), OVERVIEW_ALARM_LIMIT, 3_000)
    expect(returned).toHaveLength(1)
    const acked = applyOverviewAlarmPush(returned, alarm({ id: 7, endTs: 2_000, ackTs: 2_500 }), OVERVIEW_ALARM_LIMIT, 3_000)
    expect(acked).toEqual([])
  })

  it('drops shelved, suppressed, state-change and week-old returns', () => {
    const now = 10 * 24 * 60 * 60 * 1000
    expect(isOverviewLiveAlarm(alarm({ shelved: true }), now)).toBe(false)
    expect(isOverviewLiveAlarm(alarm({ suppressed: true }), now)).toBe(false)
    expect(applyOverviewAlarmPush([alarm({ id: 4 })], alarm({ id: 4, shelved: true }), OVERVIEW_ALARM_LIMIT, now)).toEqual([])
    expect(applyOverviewAlarmPush([alarm({ id: 4 })], alarm({ id: 4, startTs: 1_000, endTs: 1_000 }), OVERVIEW_ALARM_LIMIT, now)).toEqual([])
    expect(applyOverviewAlarmPush([], alarm({ id: 5, endTs: 1_000 }), OVERVIEW_ALARM_LIMIT, now)).toEqual([])
  })

  it('keeps the unacknowledged alarm when the list is already full', () => {
    const filled = Array.from({ length: OVERVIEW_ALARM_LIMIT }, (_, index) => alarm({
      id: index + 1,
      level: 'Info',
      ackTs: 10,
      startTs: index
    }))
    const next = applyOverviewAlarmPush(filled, alarm({ id: 9_000, level: 'Warning', startTs: 50 }), OVERVIEW_ALARM_LIMIT, 3_000)
    expect(next).toHaveLength(OVERVIEW_ALARM_LIMIT)
    expect(next[0]?.id).toBe(9_000)
    expect(next.some(item => item.id === 1)).toBe(false)
  })
})
