import { http } from './http'

export type BusinessSemanticsDomain = 'oee' | 'spc' | 'traceability' | 'calendar'

export interface BusinessRuleVersionView {
  id: number
  domain: string
  scope: string
  version: number
  status: string
  definitionHash: string
  calendarVersion: number
  timeZoneId: string
  effectiveFromTs: number
  effectiveToTs: number | null
  createdTs: number
  createdBy: string
  note: string
  definition: unknown
  source?: string
}

export interface FactoryCalendarVersionView {
  id: number
  version: number
  timeZoneId: string
  sourceRevision: number
  definitionHash: string
  createdTs: number
  createdBy: string
  note: string
  shifts: unknown
}

export interface CalendarVersionPublishRequest { note?: string | null }
export interface RuleVersionPublishRequest { note?: string | null }

export interface OeeRecomputeRequest {
  from?: string | null
  to?: string | null
  areaId?: number | null
  lineId?: number | null
  baselineVersionId?: number | null
  candidateVersionId?: number | null
}

export interface SpcRecomputeRequest {
  chartId: number
  from?: number | null
  to?: number | null
  baselineVersionId?: number | null
  candidateVersionId?: number | null
}

export interface TraceabilityRecomputeRequest {
  jobId: number
  from?: number | null
  to?: number | null
  baselineVersionId?: number | null
  candidateVersionId?: number | null
}

export interface RecomputeDifference {
  scope: string
  metric: string
  key?: string | null
  before?: number | null
  after?: number | null
  delta?: number | null
  relativePercent?: number | null
  beforeText?: string | null
  afterText?: string | null
  detail?: string | null
}

export interface RecomputeRunView {
  id: number
  domain: string
  scope: string
  areaId: number | null
  fromTs: number
  toTs: number
  baselineVersionId: number | null
  baselineVersion: number | null
  candidateVersionId: number | null
  candidateVersion: number | null
  calendarVersion: number
  timeZoneId: string
  inputDigest: string
  beforeHash: string
  afterHash: string
  summary: string
  status: string
  createdBy: string
  createdTs: number
  durationMs: number
  before: unknown
  after: unknown
  differences: RecomputeDifference[]
}

const clean = <T extends object>(value: T): Partial<T> =>
  Object.fromEntries(Object.entries(value).filter(([, item]) => item !== undefined)) as Partial<T>

export const businessSemanticsApi = {
  versions: async (params: { domain?: string; scope?: string; take?: number } = {}) =>
    (await http.get<BusinessRuleVersionView[]>('/business-semantics/versions', { params: clean(params) })).data,
  version: async (id: number) =>
    (await http.get<BusinessRuleVersionView>(`/business-semantics/versions/${id}`)).data,
  calendarVersions: async (take = 50) =>
    (await http.get<FactoryCalendarVersionView[]>('/business-semantics/calendar/versions', { params: { take } })).data,
  publishCalendar: async (note?: string) =>
    (await http.post<FactoryCalendarVersionView>('/business-semantics/calendar/publish', { note })).data,
  publishOeeRules: async (note?: string) =>
    (await http.post<BusinessRuleVersionView>('/business-semantics/oee/rules/publish', { note })).data,
  publishSpcRules: async (chartId: number, note?: string) =>
    (await http.post<BusinessRuleVersionView>(`/business-semantics/spc/charts/${chartId}/publish`, { note })).data,
  publishTraceabilityRules: async (jobId: number, note?: string) =>
    (await http.post<BusinessRuleVersionView>(`/business-semantics/traceability/jobs/${jobId}/publish`, { note })).data,
  recomputeOee: async (body: OeeRecomputeRequest) =>
    (await http.post<RecomputeRunView>('/business-semantics/oee/recompute', clean(body))).data,
  recomputeSpc: async (body: SpcRecomputeRequest) =>
    (await http.post<RecomputeRunView>('/business-semantics/spc/recompute', clean(body))).data,
  recomputeTraceability: async (body: TraceabilityRecomputeRequest) =>
    (await http.post<RecomputeRunView>('/business-semantics/traceability/recompute', clean(body))).data,
  runs: async (params: { domain?: string; take?: number } = {}) =>
    (await http.get<RecomputeRunView[]>('/business-semantics/recompute-runs', { params: clean(params) })).data,
  run: async (id: number) =>
    (await http.get<RecomputeRunView>(`/business-semantics/recompute-runs/${id}`)).data
}
