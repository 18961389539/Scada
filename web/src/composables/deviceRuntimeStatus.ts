import type { DeviceState } from '../types'

export type DeviceRuntimeKind = 'online' | 'offline' | 'fault' | 'unknown'

export interface DeviceRuntimeSnapshot {
  online: boolean
  error: string | null
  lastPollTs?: number
  commFailures?: number
  state?: DeviceState | string | null
  stateReason?: string | null
  stateChangedTs?: number | null
  recoveryAction?: string | null
  operator?: string | null
}

const DEVICE_STATES: DeviceState[] = ['Created', 'Connecting', 'Connected', 'Degraded', 'Disconnected', 'Recovering', 'Disabled', 'Faulted']

export function normalizeDeviceState(value?: string | null): DeviceState | undefined {
  if (!value) return undefined
  return DEVICE_STATES.find(state => state.toLowerCase() === value.toLowerCase())
}

function normalizeState(value?: string | null): DeviceState | undefined {
  return normalizeDeviceState(value)
}

/**
 * 统一设备状态（评审项 05）：优先使用服务端下发的 state，页面不再各自从 online/error 推导。
 * 旧快照或测试桩没有 state 时按原有口径归并（有 error 视为故障），保持兼容。
 */
export function deviceStateOf(status?: DeviceRuntimeSnapshot | null): DeviceState | undefined {
  if (!status) return undefined
  const explicit = normalizeState(status.state)
  if (explicit) return explicit
  if (status.error) return 'Faulted'
  return status.online ? 'Connected' : 'Disconnected'
}

export function deviceStateI18nKey(state: DeviceState): string {
  return `deviceState.${state[0].toLowerCase()}${state.slice(1)}`
}

/** 统一状态 → 既有筛选项归类：在线=Connected/Degraded，故障=Faulted，其余算离线。 */
export function deviceStateKind(state?: DeviceState | null): DeviceRuntimeKind {
  if (!state) return 'unknown'
  if (state === 'Faulted') return 'fault'
  if (state === 'Connected' || state === 'Degraded') return 'online'
  return 'offline'
}

export function deviceRuntimeKind(status?: DeviceRuntimeSnapshot | null): DeviceRuntimeKind {
  if (!status) return 'unknown'
  return deviceStateKind(deviceStateOf(status))
}

export function deviceStateTagType(state?: DeviceState | null): 'success' | 'danger' | 'info' | 'warning' | undefined {
  switch (state) {
    case 'Connected': return undefined
    case 'Degraded': return 'warning'
    case 'Disconnected':
    case 'Faulted': return 'danger'
    case 'Connecting':
    case 'Recovering': return 'warning'
    default: return 'info'
  }
}

export function matchesDeviceRuntimeFilter(status: DeviceRuntimeSnapshot | null | undefined, filter: 'all' | DeviceRuntimeKind): boolean {
  if (filter === 'all') return true
  return deviceRuntimeKind(status) === filter
}