import axios from 'axios'
import { alarmApi } from '../api'
import { errorMessage } from '../api/http'
import type { AlarmEvent } from '../types'
import { alarmMessage } from '../utils'
import { runBatch, type BatchProgress } from './batchRunner'

export type BatchAckStatus = 'active' | 'recovered'

export type BatchAckFailure = {
  id: number
  label: string
  error: string
}

export type BatchAckTimeout = BatchAckFailure & {
  verification: 'unacked' | 'unknown'
}

export type AlarmBatchOutcome = {
  /** All acknowledgements confirmed by a response or by checking the server after a timeout. */
  ok: number
  active: number
  recovered: number
  /** Explicit server rejections; these are the only items offered for retry. */
  failed: BatchAckFailure[]
  rejected: BatchAckFailure[]
  /** Timed-out requests that the server check did not confirm. */
  timeouts: BatchAckTimeout[]
  failedIds: number[]
  total: number
  processed: number
  /** Items never submitted because the operator stopped the batch. */
  remaining: number
  canceled: boolean
  skipped: number
}

export type AckResponse = { success?: boolean; alarm?: AlarmEvent } | void

export type AckVerification = {
  acked: boolean
  status: BatchAckStatus
}

export type RunAlarmAckBatchOptions = {
  targets: AlarmEvent[]
  note?: string
  skipped?: number
  onProgress?: (progress: BatchProgress) => void
  shouldStop?: () => boolean
  ack?: (alarm: AlarmEvent, note: string) => Promise<AckResponse>
  verify?: (alarm: AlarmEvent) => Promise<AckVerification | null>
  isAborted?: () => boolean
}

/**
 * 请求超时或没有拿到响应时，服务端可能已经落库，不能直接当成失败项重试。
 * 显式 HTTP 错误（含 408/504 之外的 4xx/5xx）才是服务端明确拒绝。
 */
export function isTimeoutAckError(error: unknown): boolean {
  if (axios.isAxiosError(error)) {
    const status = error.response?.status
    if (status === 408 || status === 504) return true
    if (error.response) return false
    const code = error.code ?? ''
    return code === 'ECONNABORTED' || code === 'ETIMEDOUT' || code === 'ERR_NETWORK' || /timeout/i.test(error.message)
  }
  const candidate = error as { code?: string; name?: string } | null
  return candidate?.name === 'TimeoutError' || candidate?.code === 'ECONNABORTED' || candidate?.code === 'ETIMEDOUT'
}

export async function verifyAlarmAck(alarm: AlarmEvent): Promise<AckVerification | null> {
  try {
    const timeline = await alarmApi.timeline(alarm.id)
    const found = (timeline as { alarm?: AlarmEvent } | null)?.alarm ?? (timeline as unknown as AlarmEvent | null)
    if (found && typeof found.id === 'number') {
      return { acked: found.ackTs != null, status: statusOf(found) }
    }
  } catch { /* 时间线不可用时再用实时列表兜底核对 */ }
  try {
    const rows = await alarmApi.query({ live: true, limit: 500 })
    const found = Array.isArray(rows) ? rows.find(row => row.id === alarm.id) : undefined
    if (found) return { acked: found.ackTs != null, status: statusOf(found) }
  } catch { /* 核对失败按结果未知处理，不直接归入重试失败项 */ }
  return null
}

function statusOf(alarm: Pick<AlarmEvent, 'endTs'> | null | undefined): BatchAckStatus {
  return alarm?.endTs == null ? 'active' : 'recovered'
}

/**
 * 报警批量确认共用实现：逐条提交、支持停止、区分明确拒绝与超时，并对超时项回查服务端状态。
 * 停止只阻止下一条尚未提交的项目，当前在途请求会正常收尾并计入结果。
 */
export async function runAlarmAckBatch(options: RunAlarmAckBatchOptions): Promise<AlarmBatchOutcome> {
  const ack = options.ack ?? ((alarm: AlarmEvent, note: string) => alarmApi.ack(alarm.id, note))
  const verify = options.verify ?? verifyAlarmAck
  const note = options.note ?? ''
  const records: Array<{ alarm: AlarmEvent; response?: AckResponse; error?: unknown }> = []
  const report = await runBatch(
    options.targets,
    alarm => `#${alarm.id} ${alarmMessage(alarm)}`,
    async alarm => {
      try {
        const response = await ack(alarm, note)
        records.push({ alarm, response })
      } catch (error) {
        records.push({ alarm, error })
        throw error
      }
    },
    options.onProgress,
    options.shouldStop
  )

  let active = 0
  let recovered = 0
  const rejected: BatchAckFailure[] = []
  const timedOut: Array<{ alarm: AlarmEvent; error: unknown }> = []
  for (const record of records) {
    if (!record.error) {
      const status = statusOf(record.response?.alarm ?? record.alarm)
      if (status === 'recovered') recovered++
      else active++
    } else if (isTimeoutAckError(record.error)) {
      timedOut.push({ alarm: record.alarm, error: record.error })
    } else {
      rejected.push({ id: record.alarm.id, label: `#${record.alarm.id} ${alarmMessage(record.alarm)}`, error: errorMessage(record.error) })
    }
  }

  const timeouts: BatchAckTimeout[] = []
  for (const item of timedOut) {
    if (options.isAborted?.()) break
    const checked = await verify(item.alarm)
    if (checked?.acked) {
      if (checked.status === 'recovered') recovered++
      else active++
      continue
    }
    timeouts.push({
      id: item.alarm.id,
      label: `#${item.alarm.id} ${alarmMessage(item.alarm)}`,
      error: errorMessage(item.error),
      verification: checked ? 'unacked' : 'unknown'
    })
  }

  const processed = records.length
  return {
    ok: active + recovered,
    active,
    recovered,
    failed: rejected,
    rejected,
    timeouts,
    failedIds: rejected.map(item => item.id),
    total: options.targets.length,
    processed,
    remaining: Math.max(0, options.targets.length - processed),
    canceled: report.canceled,
    skipped: options.skipped ?? 0
  }
}
