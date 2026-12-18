import { describe, expect, it } from 'vitest'
import type { AlarmEvent } from '../../types'
import { applyConsoleAlarmPush, enqueueConsoleAlarmPush, isConsoleLiveAlarm } from './alarmPush'

function alarm(partial: Partial<AlarmEvent> = {}): AlarmEvent {
  return {
    id: 1, tagId: 10, deviceId: 2, ruleId: 3, level: 'Warning', value: 1,
    startTs: 1_000, endTs: null, ackUser: null, ackTs: null, message: 'high',
    ...partial
  }
}

describe('applyConsoleAlarmPush', () => {
  it('keeps the latest live alarm and orders critical ahead of an older warning', () => {
    const first = applyConsoleAlarmPush([], alarm({ id: 1, level: 'Warning', startTs: 5_000 }), 10)
    const next = applyConsoleAlarmPush(first.alarms, alarm({ id: 2, level: 'Critical', startTs: 4_000, message: 'trip' }), 10)
    expect(next.alarms.map(item => item.id)).toEqual([2, 1])
    expect(next.truncated).toBe(false)
  })

  it('replaces an existing row and drops an acknowledged return', () => {
    const raised = applyConsoleAlarmPush([], alarm({ id: 7, message: 'high' }), 10)
    const updated = applyConsoleAlarmPush(raised.alarms, alarm({ id: 7, message: 'higher', value: 12 }), 10)
    expect(updated.alarms).toHaveLength(1)
    expect(updated.alarms[0]?.message).toBe('higher')

    const returned = applyConsoleAlarmPush(updated.alarms, alarm({ id: 7, endTs: 2_000, ackTs: null }), 10, 3_000)
    expect(returned.alarms).toHaveLength(1)
    const acked = applyConsoleAlarmPush(returned.alarms, alarm({ id: 7, endTs: 2_000, ackTs: 2_500 }), 10, 3_000)
    expect(acked.alarms).toEqual([])
  })

  it('does not keep a state-change event or a return older than seven days', () => {
    const now = 10 * 24 * 60 * 60 * 1000
    expect(isConsoleLiveAlarm(alarm({ endTs: 1_000, startTs: 1_000 }), now)).toBe(false)
    const changed = applyConsoleAlarmPush([alarm({ id: 4 })], alarm({ id: 4, startTs: 1_000, endTs: 1_000 }), 10, now)
    expect(changed.alarms).toEqual([])
    const stale = applyConsoleAlarmPush([], alarm({ id: 5, endTs: 1_000, ackTs: null }), 10, now)
    expect(stale.alarms).toEqual([])
  })

  it('marks the list truncated when a push exceeds the visible limit', () => {
    const rows = [alarm({ id: 1, level: 'Critical', startTs: 3_000 }), alarm({ id: 2, level: 'Warning', startTs: 2_000 })]
    const applied = applyConsoleAlarmPush(rows, alarm({ id: 3, level: 'Info', startTs: 9_000 }), 2)
    expect(applied.truncated).toBe(true)
    expect(applied.alarms.map(item => item.id)).toEqual([1, 2])
  })
})

describe('enqueueConsoleAlarmPush', () => {
  it('bounds queued pushes and keeps only the latest state per alarm', () => {
    const queue: AlarmEvent[] = []
    for (let index = 0; index < 10_000; index++) {
      enqueueConsoleAlarmPush(queue, alarm({ id: index % 350, message: `v${index}` }), 200)
      expect(queue.length).toBeLessThanOrEqual(200)
    }
    expect(queue).toHaveLength(200)
    expect(new Set(queue.map(item => item.id)).size).toBe(200)
    expect(queue.find(item => item.id === 0)?.message).toBe(`v${Math.floor(9999 / 350) * 350}`)
  })

  it('replaces an earlier queued update for the same alarm instead of duplicating it', () => {
    const queue = [alarm({ id: 1, message: 'first' }), alarm({ id: 2, message: 'other' })]
    enqueueConsoleAlarmPush(queue, alarm({ id: 1, message: 'second' }), 200)
    expect(queue.map(item => [item.id, item.message])).toEqual([[2, 'other'], [1, 'second']])
  })
})
