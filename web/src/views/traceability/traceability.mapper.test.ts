import { describe, expect, it } from 'vitest'
import type { TraceabilityHistoryEvent, TraceabilityJob } from '../../api/traceability'
import {
  curvePath,
  diagnosisToneFor,
  formatNumber,
  mergeHistoryEvents,
  pendingSnOf,
  remainingTextOf,
  scanStateOf
} from './traceability.mapper'
import { recordConditionsOf } from './useTraceabilityQuery'

function historyEvent(key: string, ts: number): TraceabilityHistoryEvent {
  return {
    eventKey: key,
    type: 'capture',
    ts,
    title: key,
    detail: null,
    recordId: null,
    attemptId: null,
    inspectionId: null,
    dispositionId: null,
    jobId: 1,
    jobName: 'Job',
    outcome: 'Passed',
    runKind: 'Normal',
    failureKind: null,
    status: 'Acknowledged',
    source: null
  }
}

function job(overrides: Partial<TraceabilityJob> = {}): TraceabilityJob {
  return {
    id: 1,
    name: 'Job',
    enabled: true,
    triggerTagId: 1,
    cycleTagId: null,
    snSource: 'WebScan',
    snFormat: 'Numeric',
    snTagIds: [],
    fields: [],
    scanExpirySeconds: 300,
    revision: 1,
    scanner: {
      tcpMode: 'Client', host: '127.0.0.1', port: 9004, serialPort: 'COM1',
      baudRate: 9600, dataBits: 8, parity: 'None', stopBits: 'One',
      terminator: 'CrLf', encoding: 'Utf8', allowedSources: []
    },
    duplicateCheckEnabled: false,
    duplicateCheckWindowDays: 10,
    canConfigure: true,
    canScan: true,
    status: {
      jobId: 1, state: 'ready', pendingSn: 'SN-READY', scanExpiresTs: 2_000,
      reply: null, error: null
    },
    scannerStatus: { state: 'stopped', error: null },
    ...overrides
  }
}

describe('traceability.mapper', () => {
  it('maps draft filters into query conditions without blank values', () => {
    const conditions = recordConditionsOf({
      sn: '  SN-1  ',
      cycleNo: '  C-2 ',
      jobId: 7,
      range: [new Date(1_000), new Date(2_000)],
      outcome: 'Failed',
      repeatedOnly: true
    })
    expect(conditions).toEqual({
      sn: 'SN-1',
      cycleNo: 'C-2',
      jobId: 7,
      from: 1_000,
      to: 2_000,
      outcome: 'Failed',
      repeatedOnly: true
    })
    expect(recordConditionsOf({
      sn: ' ', cycleNo: '', jobId: undefined, range: null, outcome: '', repeatedOnly: false
    })).toEqual({
      sn: undefined, cycleNo: undefined, jobId: undefined,
      from: undefined, to: undefined, outcome: undefined, repeatedOnly: undefined
    })
  })

  it('formats values and draws deterministic SVG curves', () => {
    expect(formatNumber(12)).toBe('12')
    expect(formatNumber(12.34)).toBe('12.34')
    expect(formatNumber(null)).toBe('-')
    const path = curvePath([
      { ts: 1, value: 10 },
      { ts: 2, value: 20 },
      { ts: 3, value: 15 }
    ])
    expect(path.startsWith('M0.0,')).toBe(true)
    expect(path.match(/[ML]/g)).toHaveLength(3)
    expect(path).not.toContain('NaN')
    expect(curvePath([])).toBe('')
  })

  it('derives pending scan state and countdown from the current clock', () => {
    const scanJob = job()
    expect(pendingSnOf(scanJob, 1_500)).toBe('SN-READY')
    expect(pendingSnOf(scanJob, 2_000)).toBeNull()
    expect(remainingTextOf(2_000, 'SN-READY', 1_000)).toBe('00:01')
    expect(remainingTextOf(2_000, 'SN-READY', 2_100)).toContain('过期')
    expect(scanStateOf(scanJob).tagType).toBe('primary')
    expect(scanStateOf(job({ status: { ...scanJob.status, state: 'failed' } })).tagType).toBe('danger')
    expect(scanStateOf(null).tone).toBe('idle')
  })

  it('maps diagnosis tones and merges older history without duplicates', () => {
    expect(diagnosisToneFor('RecordFound')).toBe('success')
    expect(diagnosisToneFor('DuplicateBlocked')).toBe('danger')
    expect(diagnosisToneFor('ScanWithoutCapture')).toBe('warning')
    expect(diagnosisToneFor(undefined)).toBe('info')
    const merged = mergeHistoryEvents(
      [historyEvent('record:3', 300), historyEvent('record:4', 400)],
      [historyEvent('record:1', 100), historyEvent('record:3', 300)]
    )
    expect(merged.map(event => event.eventKey)).toEqual(['record:1', 'record:3', 'record:4'])
  })
})
