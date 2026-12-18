import type { SerialPortOwner, SerialProfileInfo, SerialProfileList } from '../api/serialProfiles'

export type SerialTelemetryState = 'none' | 'stale-ok' | 'stale-fail' | 'ok' | 'fail'
export type SerialWorkerState = 'unknown' | 'ready' | 'needs-one' | 'draft-only'

export function telemetryState(row: Pick<SerialProfileInfo, 'lastUsedAt' | 'lastOk' | 'lastStale'>): SerialTelemetryState {
  if (row.lastUsedAt == null) return 'none'
  if (row.lastStale) return row.lastOk ? 'stale-ok' : 'stale-fail'
  return row.lastOk ? 'ok' : 'fail'
}

export function workerState(list: Pick<SerialProfileList, 'serialReady'> | null, hasActiveProfiles: boolean): SerialWorkerState {
  if (!list) return 'unknown'
  if (list.serialReady) return 'ready'
  return hasActiveProfiles ? 'needs-one' : 'draft-only'
}

export function normalizePort(port: string | null | undefined): string {
  return (port ?? '').trim().toLowerCase()
}

export function portExists(port: string, ports: string[]): boolean {
  const key = normalizePort(port)
  return key.length > 0 && ports.some(item => normalizePort(item) === key)
}

export function groupOwnersByPort(owners: SerialPortOwner[]): Map<string, SerialPortOwner[]> {
  const map = new Map<string, SerialPortOwner[]>()
  for (const owner of owners) {
    const key = normalizePort(owner.port)
    if (!key) continue
    const list = map.get(key) ?? []
    list.push(owner)
    map.set(key, list)
  }
  return map
}

export function mergePortOptions(ports: string[], owners: SerialPortOwner[], current?: string | null): string[] {
  const seen = new Set<string>()
  const result: string[] = []
  const add = (value: string | null | undefined) => {
    const trimmed = (value ?? '').trim()
    const key = normalizePort(trimmed)
    if (!trimmed || seen.has(key)) return
    seen.add(key)
    result.push(trimmed)
  }
  for (const port of ports) add(port)
  for (const owner of owners) add(owner.port)
  add(current)
  return result
}
