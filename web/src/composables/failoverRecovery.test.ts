import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { ControlRequest } from '../api/control'
import {
  FAILOVER_MARKER_KEY,
  RECOVERY_MARKER_KEY,
  consumeFailoverMarker,
  consumeRecoveryMarker,
  recoverAfterFailover,
  recoverAfterPageRecovery
} from './failoverRecovery'
import {
  pendingApprovalCount,
  pendingApprovalRows,
  resetPendingApprovalsForTests,
  type ControlRequestRow
} from './pendingApprovals'

vi.mock('../api/control', () => ({
  controlApi: {
    requests: vi.fn(async () => [] as ControlRequestRow[])
  }
}))

vi.mock('../api/http', () => ({
  http: { get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() },
  errorMessage: (error: unknown) => String(error)
}))

vi.mock('../i18n', () => ({ tr: (key: string) => key }))

function request(partial: Partial<ControlRequest> = {}): ControlRequest {
  return {
    id: 'r1',
    kind: 'command',
    tagId: 1,
    value: 10,
    sequenceId: null,
    source: 'runtime',
    requestedByUserId: 1,
    requestedBy: 'op',
    requestedTs: 1,
    expiresTs: Date.now() + 60_000,
    status: 'Pending',
    decidedBy: null,
    decidedTs: null,
    comment: null,
    resultMessage: null,
    runId: null,
    ...partial
  }
}

beforeEach(() => {
  sessionStorage.clear()
  resetPendingApprovalsForTests()
})

afterEach(() => {
  sessionStorage.clear()
  resetPendingApprovalsForTests()
  vi.clearAllMocks()
  vi.restoreAllMocks()
})

describe('failoverRecovery', () => {
  it('consumes the failover marker only once', () => {
    sessionStorage.setItem(FAILOVER_MARKER_KEY, JSON.stringify({ from: 'http://standby:5080', at: 1 }))
    expect(consumeFailoverMarker()).toEqual({ from: 'http://standby:5080', at: 1 })
    expect(consumeFailoverMarker()).toBeNull()
  })

  it('re-queries pending controls from the server after failover without submitting anything', async () => {
    const { controlApi } = await import('../api/control')
    const { http } = await import('../api/http')
    vi.mocked(controlApi.requests).mockResolvedValue([{ request: request({ id: 'pending-1' }), sequenceName: null, mine: false }])
    sessionStorage.setItem(FAILOVER_MARKER_KEY, JSON.stringify({ from: 'http://standby:5080', at: 1 }))
    const notify = vi.fn()

    const handled = await recoverAfterFailover({ notify, canQueryPending: () => true })

    expect(handled).toBe(true)
    expect(controlApi.requests).toHaveBeenCalledTimes(1)
    expect(pendingApprovalCount(pendingApprovalRows())).toBe(1)
    expect(notify).toHaveBeenCalledWith('failoverRecovery.requeried')
    expect(http.post).not.toHaveBeenCalled()
    expect(sessionStorage.getItem(FAILOVER_MARKER_KEY)).toBeNull()
  })

  it('does nothing on an ordinary page load', async () => {
    const { controlApi } = await import('../api/control')
    const notify = vi.fn()
    expect(await recoverAfterFailover({ notify })).toBe(false)
    expect(controlApi.requests).not.toHaveBeenCalled()
    expect(notify).not.toHaveBeenCalled()
  })

  it('keeps the restored screen usable when the pending-control query fails', async () => {
    const { controlApi } = await import('../api/control')
    vi.mocked(controlApi.requests).mockRejectedValue(new Error('offline'))
    sessionStorage.setItem(FAILOVER_MARKER_KEY, '1')
    const notify = vi.fn()

    expect(await recoverAfterFailover({ notify })).toBe(true)
    expect(notify).toHaveBeenCalledWith('failoverRecovery.requeryFailed')
  })

  it('skips the query when the user cannot control but still consumes the marker', async () => {
    const { controlApi } = await import('../api/control')
    sessionStorage.setItem(FAILOVER_MARKER_KEY, '1')
    expect(await recoverAfterFailover({ canQueryPending: () => false })).toBe(true)
    expect(controlApi.requests).not.toHaveBeenCalled()
    expect(sessionStorage.getItem(FAILOVER_MARKER_KEY)).toBeNull()
  })
})

describe('pageRecovery', () => {
  it('consumes the desktop recovery marker only once', () => {
    sessionStorage.setItem(RECOVERY_MARKER_KEY, JSON.stringify({ at: 1, reason: 'RenderProcessExited', attempt: 1, submitBlocked: true }))
    expect(consumeRecoveryMarker()).toMatchObject({ attempt: 1, submitBlocked: true })
    expect(consumeRecoveryMarker()).toBeNull()
  })

  it('only re-queries pending controls and warns that unfinished operations were not resubmitted', async () => {
    const { controlApi } = await import('../api/control')
    const { http } = await import('../api/http')
    vi.mocked(controlApi.requests).mockResolvedValue([])
    sessionStorage.setItem(RECOVERY_MARKER_KEY, JSON.stringify({ at: 1, attempt: 1, submitBlocked: true }))
    const notify = vi.fn()

    const handled = await recoverAfterPageRecovery({ notify, canQueryPending: () => true })

    expect(handled).toBe(true)
    expect(controlApi.requests).toHaveBeenCalledTimes(1)
    expect(http.post).not.toHaveBeenCalled()
    expect(http.put).not.toHaveBeenCalled()
    expect(http.delete).not.toHaveBeenCalled()
    expect(notify).toHaveBeenCalledWith('desktopRecovery.recovered')
    expect(sessionStorage.getItem(RECOVERY_MARKER_KEY)).toBeNull()
  })

  it('does nothing on an ordinary page load', async () => {
    const { controlApi } = await import('../api/control')
    const notify = vi.fn()
    expect(await recoverAfterPageRecovery({ notify })).toBe(false)
    expect(controlApi.requests).not.toHaveBeenCalled()
    expect(notify).not.toHaveBeenCalled()
  })

  it('notifies the operator without querying when controls are not allowed', async () => {
    const { controlApi } = await import('../api/control')
    sessionStorage.setItem(RECOVERY_MARKER_KEY, JSON.stringify({ at: 1, attempt: 1 }))
    const notify = vi.fn()
    expect(await recoverAfterPageRecovery({ notify, canQueryPending: () => false })).toBe(true)
    expect(controlApi.requests).not.toHaveBeenCalled()
    expect(notify).toHaveBeenCalledWith('desktopRecovery.recovered')
  })
})