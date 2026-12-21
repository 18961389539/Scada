import { describe, expect, it } from 'vitest'
import type { AlarmEvent } from '../types'
import { applyKioskAlarmEvent, activeKioskPauseAlarms, alarmFocusScreenId, emptyKioskAlarmPause, isBlockingKioskAlarm, isDrillKioskAlarm, normalizeKioskPauseLevels, replaceKioskAlarms, summarizeKioskAlarmPause } from './kioskAlarmPause'

function alarm(partial: Partial<AlarmEvent> = {}): AlarmEvent {
  return {
    id: 1,
    tagId: 10,
    deviceId: 2,
    ruleId: 3,
    level: 'Critical',
    value: 1,
    startTs: 1000,
    endTs: null,
    ackUser: null,
    ackTs: null,
    message: 'high temp',
    ...partial
  }
}

describe('kioskAlarmPause', () => {
  it('treats active unacked critical and warning alarms as blocking', () => {
    expect(isBlockingKioskAlarm(alarm({ level: 'Critical' }))).toBe(true)
    expect(isBlockingKioskAlarm(alarm({ level: 'Warning' }))).toBe(true)
    expect(isBlockingKioskAlarm(alarm({ level: 'Info' }))).toBe(false)
    expect(isBlockingKioskAlarm(alarm({ endTs: 2000 }))).toBe(false)
    expect(isBlockingKioskAlarm(alarm({ ackTs: 2000 }))).toBe(false)
    expect(isBlockingKioskAlarm(alarm({ shelved: true }))).toBe(false)
  })

  it('keeps the banner until the blocking alarm recovers or is acknowledged', () => {
    let open = new Map<number, AlarmEvent>()
    let applied = applyKioskAlarmEvent(open, 'raise', alarm({ message: 'critical' }), item => item.message)
    expect(applied.state).toMatchObject({ paused: true, banner: 'critical', count: 1 })

    applied = applyKioskAlarmEvent(applied.open, 'raise', alarm({ id: 2, level: 'Warning', startTs: 2000, message: 'warn' }), item => item.message)
    expect(applied.state.banner).toBe('critical')
    expect(applied.state.count).toBe(2)

    applied = applyKioskAlarmEvent(applied.open, 'ack', alarm({ id: 1, ackTs: 3000 }), item => item.message)
    expect(applied.state).toMatchObject({ paused: true, banner: 'warn', count: 1 })

    applied = applyKioskAlarmEvent(applied.open, 'recover', alarm({ id: 2, level: 'Warning', endTs: 4000 }), item => item.message)
    expect(applied.state).toEqual(emptyKioskAlarmPause())
  })

  it('does not treat simulated alarms as official blocking, but can count them as a drill hint', () => {
    expect(isBlockingKioskAlarm(alarm({ level: 'Critical', simulated: true }))).toBe(false)
    expect(isDrillKioskAlarm(alarm({ level: 'Critical', simulated: true }))).toBe(true)
    const applied = applyKioskAlarmEvent(new Map(), 'raise', alarm({ level: 'Critical', simulated: true, message: 'drill' }), item => item.message)
    expect(applied.state.paused).toBe(false)
    expect(applied.state.count).toBe(0)
    expect(applied.state.drillCount).toBe(1)
  })

  it('does not clear a remaining critical alarm on a timed release', () => {
    const applied = applyKioskAlarmEvent(new Map(), 'raise', alarm(), item => item.message)
    expect(applied.state.paused).toBe(true)
    expect(applyKioskAlarmEvent(applied.open, 'change', alarm(), item => item.message).state.paused).toBe(true)
  })

  it('replaces stale alarms with a fresh server snapshot after reconnect or reconcile', () => {
    const stale = applyKioskAlarmEvent(new Map(), 'raise', alarm({ id: 1, message: 'stale' }), item => item.message)
    expect(stale.state.paused).toBe(true)
    const cleared = replaceKioskAlarms([], item => item.message)
    expect(cleared.open.size).toBe(0)
    expect(cleared.state).toEqual(emptyKioskAlarmPause())

    const refreshed = replaceKioskAlarms([
      alarm({ id: 1, endTs: 5000 }),
      alarm({ id: 2, level: 'Warning', message: 'fresh' }),
      alarm({ id: 3, level: 'Critical', simulated: true, message: 'drill' }),
      alarm({ id: 4, level: 'Info', message: 'info' })
    ], item => item.message)
    expect([...refreshed.open.keys()]).toEqual([2, 3])
    expect(refreshed.state).toMatchObject({ paused: true, banner: 'fresh', count: 1, drillCount: 1 })
  })

  it('normalizes playlist pause levels: disabled clears, empty defaults to Critical and Warning, unknown dropped', () => {
    expect(normalizeKioskPauseLevels(undefined, undefined)).toEqual(['Critical', 'Warning'])
    expect(normalizeKioskPauseLevels([], true)).toEqual(['Critical', 'Warning'])
    expect(normalizeKioskPauseLevels(['Critical', 'Critical', 'Bogus'], true)).toEqual(['Critical'])
    expect(normalizeKioskPauseLevels(['Warning'], true)).toEqual(['Warning'])
    expect(normalizeKioskPauseLevels(['Critical', 'Warning'], false)).toEqual([])
  })

  it('pauses and releases only for the configured alarm levels', () => {
    expect(isBlockingKioskAlarm(alarm({ level: 'Critical' }), ['Critical'])).toBe(true)
    expect(isBlockingKioskAlarm(alarm({ level: 'Warning' }), ['Critical'])).toBe(false)
    expect(isBlockingKioskAlarm(alarm({ level: 'Warning' }), ['Warning'])).toBe(true)
    expect(isBlockingKioskAlarm(alarm({ level: 'Critical' }), [])).toBe(false)

    let result = replaceKioskAlarms([alarm({ id: 1, level: 'Warning', message: 'warn' })], item => item.message, { levels: ['Critical'] })
    expect(result.open.size).toBe(0)
    expect(result.state.paused).toBe(false)

    result = replaceKioskAlarms([alarm({ id: 1, level: 'Critical', message: 'crit' }), alarm({ id: 2, level: 'Warning', message: 'warn' })], item => item.message, { levels: ['Critical'] })
    expect([...result.open.keys()]).toEqual([1])
    expect(result.state).toMatchObject({ paused: true, banner: 'crit', count: 1 })
  })

  it('keeps rotation resumed for alarms the operator explicitly resumed, and resumes again for a new alarm', () => {
    const open = new Map<number, AlarmEvent>([
      [1, alarm({ id: 1, level: 'Critical', message: 'crit' })],
      [2, alarm({ id: 2, level: 'Warning', message: 'warn' })]
    ])
    const resumed = new Set<number>([1])
    const state = summarizeKioskAlarmPause(open, item => item.message, { levels: ['Critical', 'Warning'], resumed })
    expect(state).toMatchObject({ paused: true, banner: 'warn', count: 1 })
    expect(activeKioskPauseAlarms(open, ['Critical', 'Warning'], resumed).map(item => item.id)).toEqual([2])

    const allResumed = new Set<number>([1, 2])
    expect(summarizeKioskAlarmPause(open, item => item.message, { levels: ['Critical', 'Warning'], resumed: allResumed }).paused).toBe(false)

    const raised = applyKioskAlarmEvent(open, 'raise', alarm({ id: 3, level: 'Critical', startTs: 5000, message: 'new' }), item => item.message, { resumed: allResumed })
    expect(raised.state).toMatchObject({ paused: true, banner: 'new', count: 1 })
  })

  it('focuses the current screen when bound, otherwise the first bound screen in playlist order, or stays put', () => {
    const screens = [
      { id: 11, tagIds: [101] },
      { id: 12, tagIds: [102, 103] },
      { id: 13, tagIds: [103] }
    ]
    expect(alarmFocusScreenId(alarm({ tagId: 102 }), screens, 12)).toBe(12)
    expect(alarmFocusScreenId(alarm({ tagId: 103 }), screens, 11)).toBe(12)
    expect(alarmFocusScreenId(alarm({ tagId: 103 }), screens, 12)).toBe(12)
    expect(alarmFocusScreenId(alarm({ tagId: 999 }), screens, 11)).toBeNull()
    expect(alarmFocusScreenId(alarm({ tagId: 102 }), screens, null)).toBe(12)
    expect(alarmFocusScreenId(alarm({ tagId: 102 }), [], 12)).toBeNull()
    expect(alarmFocusScreenId(null, screens, 12)).toBeNull()
  })
})
