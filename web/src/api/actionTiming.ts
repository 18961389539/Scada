import { http } from './http'

/** 设备动作时序分析（只读分析 + 配置保存只写动作时序 JSON，不触碰 PLC）。 */

export type ActionConditionOperator = 'Eq' | 'Ne' | 'Gt' | 'Ge' | 'Lt' | 'Le' | 'Rising' | 'Falling'
export type ActionTimingCategory = 'Motion' | 'Sensor' | 'Wait'
export type ActionTimeSource = 'SampleTs' | 'SourceTs'
export type ActionOutcome = 'Normal' | 'Warning' | 'Timeout' | 'Aborted'

export interface ActionCondition {
  tagId: number
  operator: ActionConditionOperator
  value: number
  text?: string | null
}

export interface ActionDefinition {
  id: string
  name: string
  startCondition: ActionCondition
  endCondition: ActionCondition
  standardMs: number
  warningMs: number
  timeoutMs: number
  windowSize: number
  sequence: number
  deviceId?: number | null
  areaId?: number | null
  category: ActionTimingCategory
  timeSource: ActionTimeSource
  nominalPollIntervalMs: number
  idleGapThresholdMs: number
  enabled: boolean
  revision: number
  updatedTs?: number | null
  deviceModel?: string | null
}

export interface ActionTimingRecord {
  actionId: string
  actionName: string
  sequence: number
  startTs: number
  endTs: number
  durationMs: number
  deviationRatio: number
  outcome: ActionOutcome
  timeSource: string
  timingConfidence: string
  maxMeasurementErrorMs: number
  timestampFallback: boolean
  startTagId: number
  endTagId: number
  startValue?: number | null
  endValue?: number | null
  gapBeforeMs?: number | null
  detail?: string | null
  previousActionId?: string | null
}

export interface ActionHistogramBucket {
  fromMs: number
  toMs: number
  count: number
}

export interface ActionTrend {
  segmentMeansMs: number[]
  slopeMsPer100: number
  slopePctPer100OfStandard: number
  degrading: boolean
  note: string
}

export interface ActionTimingPrecision {
  timestampSource: string
  maxMeasurementErrorMs: number
  confidence: string
  interpolated: boolean
  note: string
}

export interface ActionTimingStats {
  actionId: string
  actionName: string
  category: ActionTimingCategory
  sequence: number
  standardMs: number
  warningMs: number
  timeoutMs: number
  windowSize: number
  count: number
  meanMs: number
  minMs: number
  maxMs: number
  stdDevMs: number
  p50Ms: number
  p95Ms: number
  p99Ms: number
  meanDeviationRatio: number
  latestMs: number
  latestDeviationRatio: number
  warningCount: number
  timeoutCount: number
  abortedCount: number
  histogram: ActionHistogramBucket[]
  trend: ActionTrend
  precision: ActionTimingPrecision
  meanGapBeforeMs?: number | null
  gapTrendMsPer100?: number | null
}

export interface ActionAnomaly {
  kind: string
  severity: string
  actionId: string
  actionName: string
  detectedTs: number
  title: string
  detail: string
  basis: string
  observedMs?: number | null
  expectedMs?: number | null
  deviationPct?: number | null
  tagId?: number | null
  relatedActionId?: string | null
}

export interface ActionTimingSnapshot {
  generatedTs: number
  readOnly: boolean
  definitions: ActionDefinition[]
  stats: ActionTimingStats[]
  anomalies: ActionAnomaly[]
  recentRecords: ActionTimingRecord[]
  droppedBusSamples: number
}

export interface ActionTimingAnomaliesResponse {
  active: ActionAnomaly[]
  history: ActionAnomaly[]
  readOnly: boolean
}

export const actionTimingApi = {
  snapshot: async (signal?: AbortSignal) =>
    (await http.get<ActionTimingSnapshot>('/action-timing', { signal })).data,
  definitions: async (signal?: AbortSignal) =>
    (await http.get<ActionDefinition[]>('/action-timing/definitions', { signal })).data,
  saveDefinitions: async (definitions: ActionDefinition[]) =>
    (await http.put<ActionDefinition[]>('/action-timing/definitions', definitions)).data,
  example: async (signal?: AbortSignal) =>
    (await http.get<ActionDefinition[]>('/action-timing/example', { signal })).data,
  anomalies: async (signal?: AbortSignal) =>
    (await http.get<ActionTimingAnomaliesResponse>('/action-timing/anomalies', { signal })).data
}