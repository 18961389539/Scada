import { describe, expect, it } from 'vitest'
import type { AccessHolder } from './access/policies'
import { alarmTrendQuery, canAckAlarmEvent, expressionTagIds, healthWarningSummary, minuteToTime, timeToMinute } from './utils'

describe('healthWarningSummary', () => {
  it('replaces engineering history warnings with a short localized summary', () => {
    const summary = healthWarningSummary({ code: 'history_config_capacity_risk', message: 'History planning scenario exceeds the size/disk budget: 9000 tags' })
    expect(summary).not.toContain('History planning scenario')
    expect(summary.length).toBeGreaterThan(0)
  })
  it('keeps server text for warnings without a local summary', () => {
    expect(healthWarningSummary({ code: 'ha_peer_down', message: '主备对端不可达' })).toBe('主备对端不可达')
  })
})

describe('alarmTrendQuery', () => {
  it('keeps the alarm drill-down context and time window', () => {
    const query = alarmTrendQuery({ tagId: 601, startTs: 1_700_000_000_000, endTs: 1_700_000_600_000 })
    expect(query.path).toBe('/trends')
    expect(query.query.tagId).toBe('601')
    expect(Number(query.query.from)).toBeLessThan(1_700_000_000_000)
    expect(Number(query.query.to)).toBeGreaterThan(1_700_000_600_000)
  })
})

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
