import { describe, expect, it } from 'vitest'
import { groupOwnersByPort, mergePortOptions, normalizePort, portExists, telemetryState, workerState } from './serialProfiles'
import type { SerialPortOwner } from '../api/serialProfiles'

function row(lastUsedAt: number | null | undefined, lastOk: boolean | null | undefined, lastStale: boolean | null | undefined) {
  return { lastUsedAt, lastOk, lastStale }
}

describe('serialProfiles helpers', () => {
  it('distinguishes no record since start from stale and current call results', () => {
    expect(telemetryState(row(null, null, null))).toBe('none')
    expect(telemetryState(row(1000, true, null))).toBe('ok')
    expect(telemetryState(row(1000, false, false))).toBe('fail')
    expect(telemetryState(row(1000, true, true))).toBe('stale-ok')
    expect(telemetryState(row(1000, false, true))).toBe('stale-fail')
  })

  it('reports worker readiness for ready, active conflict and draft-only modes', () => {
    expect(workerState(null, false)).toBe('unknown')
    expect(workerState({ serialReady: true }, false)).toBe('ready')
    expect(workerState({ serialReady: false }, true)).toBe('needs-one')
    expect(workerState({ serialReady: false }, false)).toBe('draft-only')
  })

  it('merges scanned, occupied and current ports case-insensitively', () => {
    const owners: SerialPortOwner[] = [
      { kind: 'scanner', name: '包装线', port: 'COM3' },
      { kind: 'channel', name: '产线', port: 'COM5' }
    ]
    expect(normalizePort(' COM3 ')).toBe('com3')
    expect(mergePortOptions(['COM1', 'com3'], owners, 'COM9')).toEqual(['COM1', 'com3', 'COM5', 'COM9'])
    expect(portExists('COM3', ['com3'])).toBe(true)
    expect(portExists('', ['com3'])).toBe(false)
  })

  it('groups owners by normalized port', () => {
    const grouped = groupOwnersByPort([
      { kind: 'scanner', name: '包装线', port: 'COM3' },
      { kind: 'device', name: 'PLC', port: ' com3 ' },
      { kind: 'channel', name: '产线', port: '' }
    ])
    expect(grouped.get('com3')?.map(owner => owner.name)).toEqual(['包装线', 'PLC'])
    expect(grouped.size).toBe(1)
  })
})
