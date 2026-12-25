import { describe, expect, it, vi } from 'vitest'
import { createTraceabilityGateway } from './traceability.gateway'

function deferred<T>() {
  let resolve!: (value: T) => void
  let reject!: (reason?: unknown) => void
  const promise = new Promise<T>((res, rej) => {
    resolve = res
    reject = rej
  })
  return { promise, resolve, reject }
}

describe('createTraceabilityGateway', () => {
  it('coalesces concurrent identical reads and forgets them after completion', async () => {
    const pending = deferred<never[]>()
    const jobs = vi.fn(() => pending.promise)
    const gateway = createTraceabilityGateway({ jobs })

    const first = gateway.jobs()
    const second = gateway.jobs()
    expect(jobs).toHaveBeenCalledTimes(1)
    expect(second).toBe(first)

    pending.resolve([])
    await expect(first).resolves.toEqual([])

    const next = deferred<never[]>()
    jobs.mockReturnValueOnce(next.promise)
    const refreshed = gateway.jobs()
    expect(jobs).toHaveBeenCalledTimes(2)
    next.resolve([])
    await refreshed
  })

  it('normalizes parameter order so equivalent queries share one request', async () => {
    const pending = deferred<{ total: number; items: never[] }>()
    const records = vi.fn(() => pending.promise)
    const gateway = createTraceabilityGateway({ records })

    const first = gateway.records({ sn: 'SN-1', page: 1, pageSize: 50 })
    const second = gateway.records({ pageSize: 50, sn: 'SN-1', page: 1 })
    expect(records).toHaveBeenCalledTimes(1)
    expect(second).toBe(first)

    pending.resolve({ total: 0, items: [] })
    await first
  })

  it('allows a fresh reload to bypass an older in-flight overview request', async () => {
    const oldRequest = deferred<never>()
    const freshRequest = deferred<never>()
    const overview = vi.fn()
      .mockReturnValueOnce(oldRequest.promise)
      .mockReturnValueOnce(freshRequest.promise)
    const gateway = createTraceabilityGateway({ overview })

    const stale = gateway.overview('SN-1')
    const fresh = gateway.overview('SN-1', undefined, true)
    expect(overview).toHaveBeenCalledTimes(2)
    expect(fresh).not.toBe(stale)

    freshRequest.resolve('fresh' as never)
    oldRequest.resolve('stale' as never)
    await expect(fresh).resolves.toBe('fresh')
    await expect(stale).resolves.toBe('stale')
  })

  it('clears a failed in-flight request so the next retry is sent', async () => {
    const jobs = vi.fn()
      .mockRejectedValueOnce(new Error('offline'))
      .mockResolvedValueOnce([])
    const gateway = createTraceabilityGateway({ jobs })

    await expect(gateway.jobs()).rejects.toThrow('offline')
    await expect(gateway.jobs()).resolves.toEqual([])
    expect(jobs).toHaveBeenCalledTimes(2)
  })
})
