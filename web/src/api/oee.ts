import type { components } from './contract'
import { http } from './http'

export type OeeLossCategory = NonNullable<components['schemas']['OeeLossCategory']>
export type LineState = NonNullable<components['schemas']['LineState']>

export interface ProductionLine {
  id: number; name: string; areaId: number; description?: string | null
  stateTagId?: number | null; stateMapJson: string
  stateMapStrict?: boolean; stateFreshnessSec?: number; countFreshnessSec?: number; counterModulus?: number
  goodCountTagId?: number | null; rejectCountTagId?: number | null; totalCountTagId?: number | null
  productId?: number | null; idealCycleSec: number; ratedUnitsPerHour?: number | null; targetUnitsPerHour?: number | null
  enabled: boolean; revision: number; updatedTs: number; updatedBy?: string | null
  freezeReason?: string | null
}
export interface ProductionProduct {
  id: number; name: string; code?: string | null; areaId?: number | null
  idealCycleSec: number; ratedUnitsPerHour?: number | null; description?: string | null; revision: number
}
export interface ProductionShift {
  id: number; name: string; areaId: number; startMinute: number; endMinute: number; days: number; enabled: boolean; revision: number
}
export interface DowntimeReason {
  id: number; code: string; name: string; areaId?: number | null; category: OeeLossCategory | string
  isPlanned: boolean; enabled: boolean; revision: number
}
export interface DowntimeEvent {
  id: number; lineId: number; lineName?: string; startTs: number; endTs?: number | null
  reasonId?: number | null; state: LineState; source: string; alarmEventId?: number | null
  note?: string | null; confirmed: boolean; createdBy: string; createdTs: number
}
export interface DowntimeInput {
  lineId: number; startTs: number; endTs?: number | null; reasonId?: number | null
  state: LineState; note?: string; confirmed: boolean
}
export interface CountCorrectionInput {
  lineId: number; productId?: number | null; periodFrom: number; periodTo: number
  goodDelta: number; rejectDelta: number; scrapDelta: number; reason: string
}
export interface CountCorrectionRow {
  id: number; lineId: number; lineName?: string | null; productId?: number | null
  periodFrom: number; periodTo: number; goodDelta: number; rejectDelta: number; scrapDelta: number
  reason: string; createdBy: string; createdTs: number
}
export interface OeeThresholds {
  clampPerformance: boolean; targetAvailability: number; targetPerformance: number; targetQuality: number; targetOee: number; topN: number
}
// 停机排行行：downtimePareto 默认只含影响 OEE 的损失，downtimeParetoAll 含计划停机的完整排行。
export interface OeeDowntimeItem {
  code: string; name: string; category: string; isPlanned: boolean; hours: number; count: number
  percent: number; cumulativePercent: number; isOther?: boolean
}
// 数据完整性提示：哪条线、哪个指标、哪段时间、为什么不可信。reason 为稳定代码，前端按其本地化。
export interface OeeDataGap {
  lineId?: number | null; lineName?: string | null; metric: string; from: number; to: number; reason: string
}
// 分解行（按班次/产品/日）。performanceRaw 为封顶前的原始表现率；runTimeUnattributed 表示同班多产品、
// 运行时间无法按产品拆分，该行 OEE 仅供参考。
export interface OeeBreakdown {
  label: string; shiftName?: string; productName?: string; from?: number; to?: number
  availability?: number | null; performance?: number | null; quality?: number | null; oee?: number | null
  performanceRaw?: number | null; good: number; total: number; mtbfHours?: number | null; runTimeUnattributed?: boolean
  excludedMs?: number
}
export interface OeeKpi {
  from: number; to: number; availability?: number | null; performance?: number | null; quality?: number | null; oee?: number | null
  plannedMs: number; runMs: number; downMs: number; faultMs: number; good: number; reject: number; scrap: number; total: number
  excludedMs?: number
  // scrapRate / productionVsTargetPercent 为 null 表示「无产量/未设目标」，与「确实为 0」要区分展示。
  scrapRate?: number | null; mtbfHours?: number | null; mttrHours?: number | null; faultCount: number
  productionVsTargetPercent?: number | null; target: number; performanceOver100: boolean; performanceClamped: boolean
  performanceRaw?: number | null; idealSeconds?: number
  downtimePareto: OeeDowntimeItem[]
  downtimeParetoAll?: OeeDowntimeItem[]
  dataGaps?: OeeDataGap[]
  byShift: OeeBreakdown[]
  byProduct: OeeBreakdown[]
  byDay: OeeBreakdown[]
}
export interface OeeUnmappedCode {
  rawCode: string; ms: number; count: number; strictExcluded: boolean; lineId?: number | null; lineName?: string | null
}
export interface OeeCaliberSummary {
  mode: string; availability?: number | null; performance?: number | null; quality?: number | null; oee?: number | null
  plannedMs: number; runMs: number; downMs: number; excludedMs: number
  good: number; reject: number; scrap: number; total: number; idealSeconds: number; idealCycleSec?: number | null
}
export interface OeeStrictComparison { currentMode: string; strict: OeeCaliberSummary; loose: OeeCaliberSummary }
export interface OeeCounterEventRow {
  id: number; lineId: number; lineName?: string | null; ts: number; counter: string; kind: string
  prevValue: number; curValue: number; delta: number; note?: string | null
}
export interface OeeCounterResetView {
  id: number; lineId: number; lineName?: string | null; declaredTs: number; declaredBy: string
  note?: string | null; consumedTs?: number | null; prevValue?: number | null; newValue?: number | null
}
export interface OeeReport {
  kpi: OeeKpi; detailFrom: number; usedRollups: boolean; faultCountsStored?: boolean; trend: OeeKpi['byDay']; thresholds: OeeThresholds
  unmappedCodes?: OeeUnmappedCode[]; counterEvents?: OeeCounterEventRow[]; strictComparison?: OeeStrictComparison | null
}

export const oeeApi = {
  lines: async () => (await http.get<ProductionLine[]>('/oee/lines')).data,
  saveLine: async (id: number | null, body: Omit<ProductionLine, 'id' | 'revision' | 'updatedTs' | 'updatedBy'> & { revision?: number }) =>
    id ? (await http.put<ProductionLine>(`/oee/lines/${id}`, body)).data : (await http.post<ProductionLine>('/oee/lines', body)).data,
  removeLine: async (id: number) => http.delete(`/oee/lines/${id}`),
  products: async () => (await http.get<ProductionProduct[]>('/oee/products')).data,
  saveProduct: async (id: number | null, body: Record<string, unknown>) => id ? (await http.put(`/oee/products/${id}`, body)).data : (await http.post('/oee/products', body)).data,
  removeProduct: async (id: number) => http.delete(`/oee/products/${id}`),
  shifts: async () => (await http.get<ProductionShift[]>('/oee/shifts')).data,
  saveShift: async (id: number | null, body: Record<string, unknown>) => id ? (await http.put(`/oee/shifts/${id}`, body)).data : (await http.post('/oee/shifts', body)).data,
  removeShift: async (id: number) => http.delete(`/oee/shifts/${id}`),
  reasons: async () => (await http.get<DowntimeReason[]>('/oee/reasons')).data,
  saveReason: async (id: number | null, body: Record<string, unknown>) => id ? (await http.put(`/oee/reasons/${id}`, body)).data : (await http.post('/oee/reasons', body)).data,
  removeReason: async (id: number) => http.delete(`/oee/reasons/${id}`),
  downtimes: async (params: { from: number; to: number; lineId?: number; confirmed?: boolean; ongoing?: boolean; unassigned?: boolean }) => (await http.get<DowntimeEvent[]>('/oee/downtimes', { params })).data,
  createDowntime: async (body: DowntimeInput) => (await http.post<DowntimeEvent>('/oee/downtimes', body)).data,
  updateDowntime: async (id: number, body: DowntimeInput) => (await http.put<DowntimeEvent>(`/oee/downtimes/${id}`, body)).data,
  confirmDowntime: async (id: number, reasonId: number) => (await http.post(`/oee/downtimes/${id}/confirm`, { reasonId })).data,
  removeDowntime: async (id: number) => http.delete(`/oee/downtimes/${id}`),
  correct: async (body: CountCorrectionInput) => (await http.post('/oee/corrections', body)).data,
  corrections: async (params: { from: number; to: number; lineId?: number }) => (await http.get<CountCorrectionRow[]>('/oee/corrections', { params })).data,
  declareCounterReset: async (body: { lineId: number; note?: string; ts?: number }) => (await http.post<OeeCounterResetView>('/oee/counters/reset', body)).data,
  counterEvents: async (params: { from: number; to: number; lineId?: number }) => (await http.get<OeeCounterEventRow[]>('/oee/counters/events', { params })).data,
  analytics: async (params: Record<string, unknown>) => (await http.get<OeeReport>('/oee/analytics', { params })).data,
  exportUrl: (params: Record<string, unknown>) => {
    const q = new URLSearchParams()
    Object.entries(params).forEach(([k, v]) => { if (v !== undefined && v !== null && v !== '') q.set(k, String(v)) })
    return `/api/oee/export?${q}`
  },
  thresholds: async () => (await http.get<{ thresholds: OeeThresholds; revision: number; defaults: OeeThresholds }>('/oee/thresholds')).data,
  saveThresholds: async (thresholds: OeeThresholds, revision: number) => (await http.put('/oee/thresholds', { thresholds, revision })).data,
  rollups: async () => (await http.get('/oee/rollups')).data,
  rebuild: async (days: number) => (await http.post('/oee/rollups/rebuild', { days })).data,
  shiftTimezone: async () => (await http.get<ShiftTimeZoneView>('/oee/shift-timezone')).data,
  saveShiftTimezone: async (timeZone: string | null) =>
    (await http.put<ShiftTimeZoneView>('/oee/shift-timezone', { timeZone })).data
}

export interface ShiftTimeZoneOption { id: string; display: string }
export interface ShiftTimeZoneView {
  configured: string | null
  effectiveId: string
  effectiveDisplay: string
  usesServerLocal: boolean
  persisted: boolean
  options: ShiftTimeZoneOption[]
}

export const oeeKpiMetrics = ['availability', 'performance', 'quality', 'oee', 'plannedHours', 'runHours', 'downHours', 'good', 'reject', 'scrap', 'total', 'scrapRate', 'mtbfHours', 'mttrHours', 'faultCount', 'productionVsTarget', 'target'] as const
