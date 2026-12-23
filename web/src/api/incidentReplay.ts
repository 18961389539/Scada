import { http } from './http'

/** 故障现场回放（只读）。回放帧、趋势、时间线都来自冻结的故障包，绝不写 PLC。 */

export interface IncidentPrecision {
  nominalSampleIntervalMs?: number | null
  actualMinIntervalMs?: number | null
  actualMaxIntervalMs?: number | null
  actualMedianIntervalMs?: number | null
  timestampSource: string
  interpolated: boolean
  note: string
}

export interface IncidentTrigger {
  kind: string
  triggerTs: number
  reason: string
  operator?: string | null
  alarmEventId?: number | null
  downtimeEventId?: number | null
  deviceId?: number | null
  tagId?: number | null
}

export interface IncidentGap {
  fromTs: number
  toTs: number
  reason: string
  detail?: string | null
  tagId?: number | null
}

export interface IncidentSourceStatus {
  source: string
  available: boolean
  error?: string | null
}

export interface IncidentTagProfile {
  tagId: number
  configuredPeriodMs?: number | null
  actualPeriodMs?: number | null
  actualMinIntervalMs?: number | null
  actualMaxIntervalMs?: number | null
  samplingJitterMs?: number | null
  samplingJitterRatio?: number | null
  sampleCount: number
  gapCount: number
  estimatedMissingSamples: number
  staleAfterMs?: number | null
  lastSampleTs?: number | null
  lastSampleAgeMs?: number | null
  staleState: string
  credibilityScore: number
  credibilityGrade: string
  credibilityReasons?: string[] | null
}

export interface IncidentRecipeSnapshot {
  recipeId: number
  name: string
  versionId?: number | null
  version?: string | null
  parameters: Record<string, string>
}

export interface IncidentScreenSnapshot {
  screenId: number
  name: string
  publishedVersionId?: number | null
  revision?: string | null
}

export interface IncidentDeviceSnapshot {
  deviceId: number
  name: string
  protocol: string
  address?: string | null
  online?: boolean | null
  lastError?: string | null
}

export interface IncidentEngineeringSnapshot {
  productVersion: string
  siteName: string
  configVersionId?: number | null
  configContentSha256?: string | null
  configVersionNote?: string | null
  configVersionTs?: number | null
  recipes: IncidentRecipeSnapshot[]
  screens: IncidentScreenSnapshot[]
  devices: IncidentDeviceSnapshot[]
}

export interface IncidentManifest {
  id: string
  formatVersion: string
  readOnly: boolean
  createdTs: number
  windowFromTs: number
  windowToTs: number
  trigger: IncidentTrigger
  precision: IncidentPrecision
  sampleCount: number
  tagCount: number
  timelineEventCount: number
  gaps: IncidentGap[]
  sourceStatus: IncidentSourceStatus[]
  engineering: IncidentEngineeringSnapshot
  samplesSha256: string
  manifestSha256: string
  tagProfiles?: IncidentTagProfile[]
  mergedTriggers?: IncidentTrigger[]
}

export interface IncidentSample {
  ts: number
  tagId: number
  value: number
  quality: string
  text?: string | null
  simulated: boolean
  source?: string | null
  sourceTs?: number | null
}

export interface IncidentTimelineEvent {
  ts: number
  kind: string
  source: string
  title: string
  detail: string
  tagId?: number | null
  deviceId?: number | null
  refId?: string | null
  missingEvidence: boolean
}

export interface IncidentPackageResponse {
  manifest: IncidentManifest
  timeline: IncidentTimelineEvent[]
  readOnly: boolean
}

export interface IncidentTimelineResponse {
  events: IncidentTimelineEvent[]
  sourceStatus: IncidentSourceStatus[]
  engineering: IncidentEngineeringSnapshot
  readOnly: boolean
}

export interface IncidentFrameItem {
  tagId: number
  value?: number | null
  text?: string | null
  quality?: string | null
  sampleTs?: number | null
  simulated: boolean
  state: string
  source?: string | null
  configuredPeriodMs?: number | null
  actualPeriodMs?: number | null
  staleAfterMs?: number | null
  ageMs?: number | null
  credibilityScore?: number | null
  credibilityGrade?: string | null
}

export interface IncidentReplayFrameResponse {
  ts: number
  readOnly: boolean
  speed: number
  supportedSpeeds: number[]
  items: IncidentFrameItem[]
  activeGaps: IncidentGap[]
  alarmsSoFar: IncidentTimelineEvent[]
  precision: IncidentPrecision
}

export interface IncidentTrendSeries {
  tagId: number
  samples: IncidentSample[]
  profile?: IncidentTagProfile | null
}

export interface IncidentTrendResult {
  fromTs: number
  toTs: number
  readOnly: boolean
  series: IncidentTrendSeries[]
  gaps: IncidentGap[]
  precision: IncidentPrecision
  tagProfiles?: IncidentTagProfile[]
}

export interface IncidentTriggerAccepted {
  captureId: string
  kind: string
  triggerTs: number
  windowFromTs: number
  windowToTs: number
  status: string
}

export interface IncidentRecordingTask {
  captureId: string
  trigger: IncidentTrigger
  windowFromTs: number
  windowToTs: number
  status: string
  createdTs: number
  updatedTs: number
  sealedTs?: number | null
  savedTs?: number | null
  incidentId?: string | null
  attempts: number
  lastError?: string | null
  nextRetryTs?: number | null
  runId?: string | null
}

export interface IncidentTaskOverview {
  total: number
  recording: number
  pendingSave: number
  saved: number
  interrupted: number
  tasks: IncidentRecordingTask[]
}

export const incidentReplayApi = {
  list: async (signal?: AbortSignal) => (await http.get<IncidentManifest[]>('/incidents', { signal })).data,
  tasks: async (signal?: AbortSignal) => (await http.get<IncidentTaskOverview>('/incidents/tasks', { params: { limit: 50 }, signal })).data,
  get: async (id: string, signal?: AbortSignal) =>
    (await http.get<IncidentPackageResponse>(`/incidents/${encodeURIComponent(id)}`, { signal })).data,
  frame: async (id: string, params: { ts?: number; speed?: number }, signal?: AbortSignal) =>
    (await http.get<IncidentReplayFrameResponse>(`/incidents/${encodeURIComponent(id)}/frame`, { params, signal })).data,
  timeline: async (id: string, signal?: AbortSignal) =>
    (await http.get<IncidentTimelineResponse>(`/incidents/${encodeURIComponent(id)}/timeline`, { signal })).data,
  trends: async (id: string, tagIds?: number[], signal?: AbortSignal) =>
    (await http.get<IncidentTrendResult>(`/incidents/${encodeURIComponent(id)}/trends`, {
      params: tagIds?.length ? { tagIds: tagIds.join(',') } : undefined,
      signal
    })).data,
  report: async (id: string, signal?: AbortSignal) =>
    (await http.get<string>(`/incidents/${encodeURIComponent(id)}/report`, { responseType: 'text', signal })).data,
  exportPackage: async (id: string) =>
    (await http.get<Blob>(`/incidents/${encodeURIComponent(id)}/export`, { responseType: 'blob' })).data,
  trigger: async (reason: string) =>
    (await http.post<IncidentTriggerAccepted>('/incidents/trigger', { reason })).data
}