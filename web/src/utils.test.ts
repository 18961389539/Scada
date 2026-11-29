import { describe, expect, it } from 'vitest'
import type { AccessHolder } from './access/policies'
import { canAckAlarmEvent, expressionTagIds, minuteToTime, timeToMinute } from './utils'

describe('expressionTagIds', () => {
  it('extracts unique positive tag ids from alarm expressions', () => {
    expect(expressionTagIds('#12 + #7 * 2')).toEqual([12, 7])
    expect(expressionTagIds('#3 + #3 + #0 + #-1')).toEqual([3])
    expect(expressionTagIds(null)).toEqual([])
    expect(expressionTagIds('1 + 2')).toEqual([])
  })
})

describe('minute helpers', () => {
  it('wraps day boundaries and parses clock text', () => {
    expect(minuteToTime(0)).toBe('00:00')
    expect(minuteToTime(1440)).toBe('00:00')
    expect(minuteToTime(510)).toBe('08:30')
    expect(timeToMinute('08:30')).toBe(510)
    expect(timeToMinute('bad')).toBe(0)
  })
})

describe('canAckAlarmEvent', () => {
  const areaOnly = { access: { global: [], areas: [{ areaId: 2, permissions: ['AckAlarm'] }] } } as AccessHolder
  const globalUser = { access: { global: ['AckAlarm'], areas: [] } } as AccessHolder

  it('hides acknowledgement when the alarm area is unknown and the user lacks global permission', () => {
    expect(canAckAlarmEvent(areaOnly, { deviceId: 1 }, new Map())).toBe(false)
    expect(canAckAlarmEvent(areaOnly, { deviceId: 1 })).toBe(false)
  })

  it('allows acknowledgement when the mapped area is permitted or the user has global permission', () => {
    expect(canAckAlarmEvent(areaOnly, { deviceId: 1 }, new Map([[1, 2]]))).toBe(true)
    expect(canAckAlarmEvent(areaOnly, { deviceId: 1 }, new Map([[1, 9]]))).toBe(false)
    expect(canAckAlarmEvent(globalUser, { deviceId: 1 }, new Map())).toBe(true)
  })
})
