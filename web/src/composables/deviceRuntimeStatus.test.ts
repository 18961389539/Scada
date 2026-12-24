import { describe, expect, it } from 'vitest'
import { deviceRuntimeKind, deviceStateI18nKey, deviceStateOf, deviceStateTagType, matchesDeviceRuntimeFilter } from './deviceRuntimeStatus'

describe('deviceStateOf', () => {
  it('prefers the unified server state over legacy online/error flags', () => {
    expect(deviceStateOf({ online: false, error: 'timeout', state: 'Disconnected' })).toBe('Disconnected')
    expect(deviceStateOf({ online: true, error: 'bad quality', state: 'Degraded' })).toBe('Degraded')
    expect(deviceStateOf({ online: true, error: null, state: 'Faulted' })).toBe('Faulted')
    expect(deviceStateOf({ online: true, error: null, state: 'Connected' })).toBe('Connected')
    expect(deviceStateOf({ online: false, error: null, state: 'Disabled' })).toBe('Disabled')
    expect(deviceStateOf({ online: false, error: null, state: 'Recovering' })).toBe('Recovering')
    expect(deviceStateOf({ online: false, error: null, state: 'Connecting' })).toBe('Connecting')
    expect(deviceStateOf({ online: false, error: null, state: 'Created' })).toBe('Created')
  })

  it('normalizes state casing and falls back to legacy flags only when state is missing', () => {
    expect(deviceStateOf({ online: false, error: null, state: 'disconnected' })).toBe('Disconnected')
    expect(deviceStateOf({ online: true, error: 'timeout' })).toBe('Faulted')
    expect(deviceStateOf({ online: true, error: null })).toBe('Connected')
    expect(deviceStateOf({ online: false, error: null })).toBe('Disconnected')
    expect(deviceStateOf(undefined)).toBeUndefined()
  })

  it('maps unified states to the shared i18n keys and tag styles', () => {
    expect(deviceStateI18nKey('Connected')).toBe('deviceState.connected')
    expect(deviceStateI18nKey('Faulted')).toBe('deviceState.faulted')
    expect(deviceStateTagType('Connected')).toBeUndefined()
    expect(deviceStateTagType('Degraded')).toBe('warning')
    expect(deviceStateTagType('Disconnected')).toBe('danger')
    expect(deviceStateTagType('Faulted')).toBe('danger')
    expect(deviceStateTagType('Disabled')).toBe('info')
  })
})

describe('deviceRuntimeKind', () => {
  it('treats a missing snapshot as unknown', () => {
    expect(deviceRuntimeKind(undefined)).toBe('unknown')
    expect(deviceRuntimeKind(null)).toBe('unknown')
  })

  it('prefers fault when an error is present, even if the device is still marked online', () => {
    expect(deviceRuntimeKind({ online: true, error: 'timeout' })).toBe('fault')
  })

  it('maps online and offline flags', () => {
    expect(deviceRuntimeKind({ online: true, error: null })).toBe('online')
    expect(deviceRuntimeKind({ online: false, error: null })).toBe('offline')
  })

  it('uses the unified state as the source of truth when present', () => {
    expect(deviceRuntimeKind({ online: true, error: 'bad quality', state: 'Degraded' })).toBe('online')
    expect(deviceRuntimeKind({ online: false, error: 'timeout', state: 'Disconnected' })).toBe('offline')
    expect(deviceRuntimeKind({ online: true, error: null, state: 'Faulted' })).toBe('fault')
    expect(deviceRuntimeKind({ online: true, error: null, state: 'Recovering' })).toBe('offline')
    expect(deviceRuntimeKind({ online: false, error: null, state: 'Disabled' })).toBe('offline')
  })
})

describe('matchesDeviceRuntimeFilter', () => {
  const offline = { online: false, error: null }
  it('lets every snapshot through the all filter', () => {
    expect(matchesDeviceRuntimeFilter(undefined, 'all')).toBe(true)
    expect(matchesDeviceRuntimeFilter(offline, 'all')).toBe(true)
  })

  it('filters by the resolved runtime kind', () => {
    expect(matchesDeviceRuntimeFilter(offline, 'offline')).toBe(true)
    expect(matchesDeviceRuntimeFilter(offline, 'online')).toBe(false)
    expect(matchesDeviceRuntimeFilter(undefined, 'offline')).toBe(false)
  })
})
