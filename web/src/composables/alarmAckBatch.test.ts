import { describe, expect, it, vi } from 'vitest'
import type { AlarmEvent } from '../types'
import { isTimeoutAckError, runAlarmAckBatch, type AckResponse, type AckVerification } from './alarmAckBatch'

vi.mock('../api', () => ({ alarmApi: { ack: vi.fn(), timeline: vi.fn() } }))
vi.mock('../api/http', () => ({
  errorMessage: (error: unknown, fallback?: string) => {
    const body = (error as { response?: { data?: { message?: string } } } | null)?.response?.data
    return body?.message ?? fallback ?? (error instanceof Error ? error.message : String(error))
  }
}))

function alarm(id: number, endTs: number | null = null): AlarmEvent {
  return {
    id, tagId: id + 100, deviceId: 7, ruleId: 5, level: 'Warning', value: 10,
    startTs: 1000, endTs, ackUser: null, ackTs: null, message: `报警 ${id}`
  }
}

function axiosError(code: string, response?: { status: number; data?: unknown }) {
  return Object.assign(new Error(code), { isAxiosError: true, code, response })
}

describe('runAlarmAckBatch', () => {
  it('separates confirmed active/recovered counts from explicit server rejections', async () => {
    const ack = vi.fn(async (target: AlarmEvent): Promise<AckResponse> => {
      if (target.id === 2) throw axiosError('ERR_BAD_RESPONSE', { status: 500, data: { message: '服务端拒绝' } })
      return { success: true, alarm: { ...target, ackTs: 2000, endTs: target.id === 3 ? 3000 : null } }
    })
    const outcome = await runAlarmAckBatch({ targets: [alarm(1), alarm(2), alarm(3)], ack, verify: vi.fn() as unknown as (a: AlarmEvent) => Promise<AckVerification | null> })

    expect(outcome.ok).toBe(2)
    expect(outcome.active).toBe(1)
    expect(outcome.recovered).toBe(1)
    expect(outcome.failed.map(item => item.id)).toEqual([2])
    expect(outcome.failed[0]?.error).toContain('服务端拒绝')
    expect(outcome.failedIds).toEqual([2])
    expect(outcome.timeouts).toEqual([])
    expect(outcome.processed).toBe(3)
    expect(outcome.remaining).toBe(0)
  })

  it('checks server state for timed-out requests before counting or listing them', async () => {
    const ack = vi.fn(async (target: AlarmEvent): Promise<AckResponse> => {
      if (target.id === 1) return { success: true, alarm: { ...target, ackTs: 2000 } }
      throw axiosError('ECONNABORTED')
    })
    const verify = vi.fn(async (target: AlarmEvent): Promise<AckVerification | null> => {
      if (target.id === 2) return { acked: true, status: 'recovered' }
      return { acked: false, status: 'active' }
    })
    const outcome = await runAlarmAckBatch({ targets: [alarm(1), alarm(2), alarm(3)], ack, verify })

    expect(outcome.ok).toBe(2)
    expect(outcome.active).toBe(1)
    expect(outcome.recovered).toBe(1)
    expect(outcome.failed).toEqual([])
    expect(outcome.failedIds).toEqual([])
    expect(outcome.timeouts).toHaveLength(1)
    expect(outcome.timeouts[0]).toMatchObject({ id: 3, verification: 'unacked' })
  })

  it('keeps timed-out requests with an unreadable server check out of retry failures', async () => {
    const ack = vi.fn(async (): Promise<AckResponse> => { throw axiosError('ETIMEDOUT') })
    const verify = vi.fn(async (): Promise<AckVerification | null> => null)
    const outcome = await runAlarmAckBatch({ targets: [alarm(1)], ack, verify })

    expect(outcome.ok).toBe(0)
    expect(outcome.failedIds).toEqual([])
    expect(outcome.timeouts).toEqual([{ id: 1, label: '#1 报警 1', error: 'ETIMEDOUT', verification: 'unknown' }])
  })

  it('stops only before the next unsubmitted item and lets the in-flight request finish', async () => {
    let stop = false
    const ack = vi.fn(async (target: AlarmEvent): Promise<AckResponse> => {
      stop = true
      return { success: true, alarm: { ...target, ackTs: 2000 } }
    })
    const outcome = await runAlarmAckBatch({ targets: [alarm(1), alarm(2)], ack, shouldStop: () => stop })

    expect(ack).toHaveBeenCalledTimes(1)
    expect(outcome.ok).toBe(1)
    expect(outcome.processed).toBe(1)
    expect(outcome.remaining).toBe(1)
    expect(outcome.canceled).toBe(true)
  })

  it('treats gateway timeouts as unknown receipt and normal rejections as failures', () => {
    expect(isTimeoutAckError(axiosError('ERR_BAD_RESPONSE', { status: 504 }))).toBe(true)
    expect(isTimeoutAckError(axiosError('ERR_BAD_RESPONSE', { status: 500 }))).toBe(false)
    expect(isTimeoutAckError(new Error('device offline'))).toBe(false)
  })
})
