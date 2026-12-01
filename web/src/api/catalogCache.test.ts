import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { CATALOG_TTL_MS, cachedCatalog, invalidateCatalogs, writeInvalidatesCatalogs } from './catalogCache'

describe('cachedCatalog', () => {
  beforeEach(() => { invalidateCatalogs(); vi.useFakeTimers() })
  afterEach(() => { vi.useRealTimers() })

  it('shares one request between concurrent callers and reuses it within the TTL', async () => {
    const load = vi.fn(async () => [{ id: 1 }])
    const [a, b] = await Promise.all([cachedCatalog('devices', load), cachedCatalog('devices', load)])
    expect(a).toEqual([{ id: 1 }])
    expect(b).toEqual([{ id: 1 }])
    await cachedCatalog('devices', load)
    expect(load).toHaveBeenCalledTimes(1)

    vi.advanceTimersByTime(CATALOG_TTL_MS)
    await cachedCatalog('devices', load)
    expect(load).toHaveBeenCalledTimes(2)
  })

  it('hands each caller its own copy', async () => {
    const load = vi.fn(async () => [{ id: 1, name: 'P-101' }])
    const first = await cachedCatalog('tags', load)
    first[0].name = 'edited'
    first.push({ id: 2, name: 'extra' })
    expect(await cachedCatalog('tags', load)).toEqual([{ id: 1, name: 'P-101' }])
  })

  it('does not cache failures so a retry hits the server again', async () => {
    const load = vi.fn<() => Promise<number[]>>()
      .mockRejectedValueOnce(new Error('500'))
      .mockResolvedValueOnce([1])
    await expect(cachedCatalog('areas', load)).rejects.toThrow('500')
    await expect(cachedCatalog('areas', load)).resolves.toEqual([1])
    expect(load).toHaveBeenCalledTimes(2)
  })

  it('drops a response that was in flight when the catalog was invalidated', async () => {
    let resolveStale!: (value: string[]) => void
    const stale = vi.fn(() => new Promise<string[]>(resolve => { resolveStale = resolve }))
    const pending = cachedCatalog('devices', stale)
    invalidateCatalogs()
    resolveStale(['before-save'])
    await pending

    const fresh = vi.fn(async () => ['after-save'])
    expect(await cachedCatalog('devices', fresh)).toEqual(['after-save'])
    expect(fresh).toHaveBeenCalledTimes(1)
  })
})

describe('writeInvalidatesCatalogs', () => {
  it('ignores reads and periodic runtime writes', () => {
    expect(writeInvalidatesCatalogs('get', '/devices')).toBe(false)
    expect(writeInvalidatesCatalogs(undefined, '/devices')).toBe(false)
    expect(writeInvalidatesCatalogs('post', '/hmi/workstations/3/heartbeat')).toBe(false)
    expect(writeInvalidatesCatalogs('post', '/auth/refresh')).toBe(false)
    expect(writeInvalidatesCatalogs('post', '/commands')).toBe(false)
    expect(writeInvalidatesCatalogs('post', '/alarms/12/ack')).toBe(false)
    expect(writeInvalidatesCatalogs('post', '/control/check')).toBe(false)
  })

  it('treats any other write as a possible catalog change', () => {
    expect(writeInvalidatesCatalogs('put', '/devices/5')).toBe(true)
    expect(writeInvalidatesCatalogs('POST', '/tags/import/abc')).toBe(true)
    expect(writeInvalidatesCatalogs('delete', '/areas/2')).toBe(true)
    expect(writeInvalidatesCatalogs('post', '/project/import?dryRun=false')).toBe(true)
    expect(writeInvalidatesCatalogs('post', '/alarm-rules')).toBe(true)
  })
})
