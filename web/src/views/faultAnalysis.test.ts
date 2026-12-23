import { describe, expect, it } from 'vitest'
import type { ActionDefinition, ActionTimingRecord, ActionTimingSnapshot, ActionTimingStats } from '../api/actionTiming'
import type { AiAlarmContextSignal } from '../api/aiDiagnosis'
import type { IncidentManifest } from '../api/incidentReplay'
import type { LineTaktReport, StationCycleStats, StationDefinition } from '../api/lineTakt'
import type { AlarmEvent, Device } from '../types'
import {
  buildDeviceHealthRows,
  formatMs,
  formatPercentValue,
  formatRatioPercent,
  matchActionForAlarm,
  matchIncidentsForAlarm,
  matchStationForDevice,
  playbackDelayMs,
  rankSignalChanges,
  summarizeSameFaults
} from './faultAnalysis'

const T0 = 1_780_000_000_000

function alarm(overrides: Partial<AlarmEvent> = {}): AlarmEvent {
  return {
    id: 101, tagId: 501, deviceId: 30, ruleId: 9, level: 'Critical', value: 1,
    startTs: T0, endTs: null, ackUser: null, ackTs: null, message: '夹紧气缸伸出超时', simulated: false,
    ...overrides
  }
}

function definition(overrides: Partial<ActionDefinition> = {}): ActionDefinition {
  return {
    id: 'clamp-extend', name: '夹紧气缸伸出', sequence: 2, deviceId: 30, areaId: 3, category: 'Motion',
    standardMs: 320, warningMs: 480, timeoutMs: 800, windowSize: 200, enabled: true,
    timeSource: 'SampleTs', nominalPollIntervalMs: 50, idleGapThresholdMs: 5000,
    revision: 1,
    startCondition: { tagId: 501, operator: 'Rising', value: 1 },
    endCondition: { tagId: 502, operator: 'Rising', value: 1 },
    ...overrides
  }
}

function stats(overrides: Partial<ActionTimingStats> = {}): ActionTimingStats {
  return {
    actionId: 'clamp-extend', actionName: '夹紧气缸伸出', category: 'Motion', sequence: 2,
    standardMs: 320, warningMs: 480, timeoutMs: 800, windowSize: 200, count: 180,
    meanMs: 410, minMs: 280, maxMs: 1250, stdDevMs: 95, p50Ms: 350, p95Ms: 720, p99Ms: 1100,
    meanDeviationRatio: 0.28, latestMs: 1250, latestDeviationRatio: 2.9,
    warningCount: 9, timeoutCount: 3, abortedCount: 0, histogram: [], meanGapBeforeMs: null, gapTrendMsPer100: null,
    precision: { timestampSource: 'SampleTs', maxMeasurementErrorMs: 50, confidence: 'high', interpolated: false, note: '' },
    trend: { segmentMeansMs: [330, 360, 420, 470], slopeMsPer100: 32, slopePctPer100OfStandard: 0.1, degrading: true, note: 'continuous increase' },
    ...overrides
  }
}

function record(overrides: Partial<ActionTimingRecord> = {}): ActionTimingRecord {
  return {
    actionId: 'clamp-extend', actionName: '夹紧气缸伸出', sequence: 2, startTs: T0 - 1250, endTs: T0, durationMs: 1250,
    deviationRatio: 2.9, outcome: 'Timeout', timeSource: 'SampleTs', timingConfidence: 'high',
    maxMeasurementErrorMs: 50, timestampFallback: false, startTagId: 501, endTagId: 502,
    ...overrides
  }
}

function snapshot(overrides: Partial<ActionTimingSnapshot> = {}): ActionTimingSnapshot {
  return {
    generatedTs: T0, readOnly: true, definitions: [definition()], stats: [stats()],
    anomalies: [{
      kind: 'timeout', severity: 'critical', actionId: 'clamp-extend', actionName: '夹紧气缸伸出', detectedTs: T0,
      title: '夹紧气缸伸出超时', detail: '本次 1250 ms 超过超时线 800 ms', basis: '最近一次动作',
      observedMs: 1250, expectedMs: 320, deviationPct: 290.6
    }],
    recentRecords: [record(), record({ outcome: 'Normal', durationMs: 330, deviationRatio: 0.03, startTs: T0 - 600_000, endTs: T0 - 599_670 })],
    droppedBusSamples: 0,
    ...overrides
  }
}

function signal(overrides: Partial<AiAlarmContextSignal> = {}): AiAlarmContextSignal {
  return {
    tagId: 601, name: '供气压力', unit: 'bar', isPrimary: false, samples: 120, goodSamples: 120, badSamples: 0,
    simulatedSamples: 0, min: 5.1, max: 6.0, firstValue: 6.0, lastValue: 5.28, hasData: true,
    qualityGaps: [], uiPath: '', apiPath: '', ...overrides
  }
}

function manifest(overrides: Partial<IncidentManifest> = {}): IncidentManifest {
  return {
    id: 'INC-1', formatVersion: '1', readOnly: true, createdTs: T0 + 30_000,
    windowFromTs: T0 - 15_000, windowToTs: T0 + 15_000,
    trigger: { kind: 'alarm', triggerTs: T0, reason: '夹紧气缸伸出超时', alarmEventId: 101, deviceId: 30, tagId: 501 },
    precision: { timestampSource: 'SampleTs', interpolated: false, note: '' },
    sampleCount: 120, tagCount: 4, timelineEventCount: 5, gaps: [], sourceStatus: [],
    engineering: { productVersion: '1', siteName: 'S', recipes: [], screens: [], devices: [] },
    samplesSha256: 'a', manifestSha256: 'b',
    ...overrides
  }
}

function station(id: string, overrides: Partial<StationDefinition> = {}): StationDefinition {
  return { id, name: id, sequence: 1, standardCycleMs: 30_000, deviceId: 30, enabled: true, revision: 1, ...overrides }
}

function stationStats(id: string, overrides: Partial<StationCycleStats> = {}): StationCycleStats {
  return {
    stationId: id, name: id, sequence: 1, sampleCount: 100, standardCycleMs: 30_000, meanCycleMs: 31_000,
    p50CycleMs: 30_500, p95CycleMs: 33_000, p99CycleMs: 35_000, minCycleMs: 29_000, maxCycleMs: 36_000,
    stdDevMs: 900, meanOccupiedCycleMs: 29_000, utilization: 0.93, p95ExcessRatio: 0.1,
    judgement: 'normal', basis: '', dataGaps: [], evidences: [], ...overrides
  }
}

function taktReport(overrides: Partial<LineTaktReport> = {}): LineTaktReport {
  return {
    from: T0 - 3_600_000, to: T0, generatedTs: T0, readOnly: true,
    stations: [station('OP30', { sequence: 3, deviceId: 30 }), station('OP40', { sequence: 4, deviceId: 40 })],
    stats: [stationStats('OP30'), stationStats('OP40')],
    bottleneck: {
      constraintStationId: 'OP30', constraintStationName: 'OP30', candidateStationIds: ['OP30'],
      basis: '', confidence: 'high', explanation: '', upstreamStarvation: [], downstreamBlocking: []
    },
    capacity: {
      scenarios: [], estimateKind: 'simulation-estimate', estimateVsActualNote: '', realizationRisks: [], validationPlan: []
    },
    recommendations: [], dataGaps: [], precisionNote: '', totalSamples: 200, rejectedSamples: 0,
    ...overrides
  }
}

function device(id: number, overrides: Partial<Device> = {}): Device {
  return {
    id, name: `Device ${id}`, areaId: 1, protocol: 'ModbusTcp', enabled: true,
    ...overrides
  } as Device
}

describe('faultAnalysis helpers', () => {
  it('formats durations and ratios for display', () => {
    expect(formatMs(320)).toBe('320 ms')
    expect(formatMs(1250)).toBe('1.25 s')
    expect(formatMs(null)).toBe('—')
    expect(formatRatioPercent(2.9)).toBe('+290.0%')
    expect(formatPercentValue(0.934)).toBe('93.4%')
    expect(formatPercentValue(null)).toBe('—')
  })

  it('matches the clamping action to its alarm and exposes normal/current timing', () => {
    const match = matchActionForAlarm(alarm(), snapshot())
    expect(match).not.toBeNull()
    expect(match?.definition.id).toBe('clamp-extend')
    expect(match?.normalMs).toBe(320)
    expect(match?.currentMs).toBe(1250)
    expect(match?.record?.outcome).toBe('Timeout')
    expect(match?.anomaly?.severity).toBe('critical')
    expect(match?.stats?.trend.degrading).toBe(true)
  })

  it('falls back to action-name matching in the alarm message when the alarm has no device', () => {
    const match = matchActionForAlarm(alarm({ deviceId: null, message: '报警：夹紧气缸伸出 动作超时' }), snapshot())
    expect(match?.definition.id).toBe('clamp-extend')
  })

  it('returns null when no action definition can be related to the alarm', () => {
    expect(matchActionForAlarm(alarm({ deviceId: 99, message: '其他报警' }), snapshot())).toBeNull()
    expect(matchActionForAlarm(alarm(), null)).toBeNull()
  })

  it('ranks related (non-primary) signal changes first and computes the drop percentage', () => {
    const changes = rankSignalChanges([
      signal({ tagId: 1, name: '主测点', isPrimary: true, firstValue: 1, lastValue: 2 }),
      signal(),
      signal({ tagId: 602, name: '节流阀开度', unit: '%', firstValue: 50, lastValue: 50 })
    ])
    expect(changes[0].signal.name).toBe('供气压力')
    expect(changes[0].changePct).toBeCloseTo(-12)
    expect(changes[changes.length - 1].signal.isPrimary).toBe(true)
  })

  it('counts same-rule alarms in the last 30 days excluding the target itself', () => {
    const target = alarm()
    const history = [
      target,
      alarm({ id: 102, startTs: T0 - 2 * 86_400_000 }),
      alarm({ id: 103, startTs: T0 - 9 * 86_400_000 }),
      alarm({ id: 104, ruleId: 10, startTs: T0 - 3 * 86_400_000 }),
      alarm({ id: 105, startTs: T0 - 40 * 86_400_000 })
    ]
    const result = summarizeSameFaults(history, target, T0 - 30 * 86_400_000, T0)
    expect(result.count).toBe(2)
    expect(result.lastTs).toBe(T0 - 2 * 86_400_000)
  })

  it('scores incident packages by alarm event id, device, tag and time proximity', () => {
    const exact = manifest({ id: 'INC-EXACT' })
    const byDevice = manifest({ id: 'INC-DEVICE', trigger: { kind: 'alarm', triggerTs: T0 - 60_000, reason: 'r', deviceId: 30, tagId: null } })
    const unrelated = manifest({ id: 'INC-OTHER', trigger: { kind: 'manual', triggerTs: T0 + 3_600_000, reason: 'r', deviceId: 99 } })
    const matched = matchIncidentsForAlarm([byDevice, unrelated, exact], alarm())
    expect(matched.map(item => item.manifest.id)).toEqual(['INC-EXACT', 'INC-DEVICE'])
    expect(matchIncidentsForAlarm([unrelated], alarm())).toEqual([])
  })

  it('maps a device to its takt station and flags the constraint station', () => {
    const match = matchStationForDevice(taktReport(), 30)
    expect(match?.station.id).toBe('OP30')
    expect(match?.isConstraint).toBe(true)
    expect(matchStationForDevice(taktReport(), 99)).toBeNull()
    expect(matchStationForDevice(null, 30)).toBeNull()
  })

  it('derives device health rows from active alarms, anomalies and takt bottlenecks', () => {
    const rows = buildDeviceHealthRows({
      devices: [device(30), device(40), device(50), device(60, { enabled: false })],
      areaNames: new Map([[1, '装配区']]),
      activeAlarms: [alarm(), alarm({ id: 102, deviceId: 40, level: 'Warning' })],
      snapshot: snapshot({
        definitions: [definition(), definition({ id: 'sensor-check', name: '传感器检测', deviceId: 40, category: 'Sensor' })],
        anomalies: [{ ...snapshot().anomalies[0], actionId: 'clamp-extend' }]
      }),
      incidents: [manifest()],
      takt: taktReport()
    })
    const byId = new Map(rows.map(row => [row.device.id, row]))
    expect(byId.get(30)?.status).toBe('critical')
    expect(byId.get(30)?.criticalAlarms).toBe(1)
    expect(byId.get(30)?.isBottleneck).toBe(true)
    expect(byId.get(30)?.incidents).toBe(1)
    expect(byId.get(40)?.status).toBe('warning')
    expect(byId.get(50)?.status).toBe('ok')
    expect(byId.get(60)?.status).toBe('unknown')
    expect(rows.map(row => row.device.id).slice(0, 2)).toEqual([30, 40])
  })

  it('computes playback wall-clock delay from replay span and speed', () => {
    expect(playbackDelayMs(1000, 11_000, 5)).toBe(2000)
    expect(playbackDelayMs(1000, 11_000, 0)).toBe(0)
    expect(playbackDelayMs(11_000, 1000, 1)).toBe(0)
  })
})