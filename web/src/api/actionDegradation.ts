import { http } from './http'
import type { ActionTimingRecord } from './actionTiming'

/** Action degradation prediction API (read-only analysis, demo report and single-action detail). */

export type ActionHealthStatus = 'Normal' | 'Watch' | 'Warning' | 'Critical' | 'NoData'

export type ActionBaselineMatchLevel =
  | 'Exact'
  | 'DeviceModelLoadCondition'
  | 'DeviceModelCondition'
  | 'DeviceModel'
  | 'AnyForAction'
  | 'Standard'

export interface ActionOperatingContext {
  deviceModel?: string | null
  recipeId?: string | null
  loadLevel?: string | null
  condition?: string | null
}

export interface ActionBaselineProfile {
  actionId: string
  actionName: string
  context: ActionOperatingContext
  baselineMs: number
  meanMs: number
  stdDevMs: number
  madMs: number
  p95Ms: number
  p99Ms: number
  sampleCount: number
  outlierCount: number
  source: string
  establishedTs: number
  updatedTs: number
  standardMs?: number | null
}

export interface ActionDegradationSignals {
  ewmaLatestMs: number
  ewmaShiftPct: number
  ewmaZScore: number
  ewmaLimitMs: number
  ewmaDrift: boolean
  cusumUpper: number
  cusumLower: number
  cusumAllowanceMs: number
  cusumDecisionMs: number
  cusumAlarm: boolean
  cusumAlarmIndex?: number | null
  robustZScore: number
  madMs: number
  outlierRatio: number
}

export interface ActionHealthPenalty {
  code: string
  points: number
  observed: number
}

export interface ActionChangePoint {
  index: number
  ts: number
  beforeMs: number
  afterMs: number
  deltaMs: number
  deltaPct: number
  tStatistic: number
}

export interface ActionFactorCorrelation {
  factorName: string
  unit?: string | null
  sampleCount: number
  pearsonR: number
  spearmanRho: number
  rSquared: number
  tStatistic: number
  significant: boolean
  direction: string
  strength: string
}

export interface ActionDegradationForecast {
  slopeMsPerSample: number
  slopeMsPerDay: number
  rSquared: number
  cyclesToWarning?: number | null
  daysToWarning?: number | null
  cyclesToTimeout?: number | null
  daysToTimeout?: number | null
  note: string
}

export interface ActionDegradationItem {
  actionId: string
  actionName: string
  deviceId?: number | null
  sequence: number
  context: ActionOperatingContext
  baseline: ActionBaselineProfile
  baselineMatch: ActionBaselineMatchLevel
  completedSampleCount: number
  recentSampleCount: number
  timeoutCount: number
  abortedCount: number
  currentMs: number
  currentEwmaMs: number
  degradationPct: number
  currentP95Ms: number
  currentP99Ms: number
  baselineP95Ms: number
  baselineP99Ms: number
  trendSlopeMsPer100: number
  trendSlopePctPer100: number
  trendRSquared: number
  madOutlierRatio: number
  signals: ActionDegradationSignals
  changePoints: ActionChangePoint[]
  factorCorrelations: ActionFactorCorrelation[]
  forecast: ActionDegradationForecast
  healthScore: number
  status: ActionHealthStatus
  scorePenalties: ActionHealthPenalty[]
  recentDurationsMs: number[]
  ewmaSeriesMs: number[]
}

export interface ActionPredictionSummary {
  total: number
  normal: number
  watch: number
  warning: number
  critical: number
  noData: number
  averageHealthScore: number
  worstActionId?: string | null
  worstActionName?: string | null
}

export interface ActionDegradationReport {
  generatedTs: number
  readOnly: boolean
  basis: string
  items: ActionDegradationItem[]
  summary: ActionPredictionSummary
}

export interface ActionFactorSample {
  ts: number
  value: number
}

export interface ActionFactorSeries {
  name: string
  unit?: string | null
  samples: ActionFactorSample[]
  actionId?: string | null
}

export interface ActionDegradationDetail {
  item: ActionDegradationItem
  recentRecords: ActionTimingRecord[]
  factors: ActionFactorSeries[]
  readOnly: boolean
}

export const actionDegradationApi = {
  snapshot: async (signal?: AbortSignal) =>
    (await http.get<ActionDegradationReport>('/action-timing/degradation', { signal })).data,
  example: async (signal?: AbortSignal) =>
    (await http.get<ActionDegradationReport>('/action-timing/degradation/example', { signal })).data,
  detail: async (actionId: string, signal?: AbortSignal) =>
    (await http.get<ActionDegradationDetail>(`/action-timing/degradation/${encodeURIComponent(actionId)}`, { signal })).data
}