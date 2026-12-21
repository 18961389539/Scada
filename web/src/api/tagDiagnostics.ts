import { http } from './http'
import type { TagQuality } from '../types'

export type TagDiagnosticsFaultKind =
  | 'None'
  | 'CommunicationFailure'
  | 'ConversionFailure'
  | 'QualityAnomaly'
  | 'ArchiveFailure'
  | 'PushFailure'

export type TagDiagnosticsStageStatus = 'ok' | 'warning' | 'error' | 'skipped' | 'waiting'

export interface TagDiagnosticsSample {
  seq: number
  ts: number
  readDurationMs: number | null
  rawValue: number | null
  rawText: string | null
  value: number
  text: string | null
  quality: TagQuality
  error: string | null
  fault: TagDiagnosticsFaultKind
  faultStage: string | null
  archiveStatus: string
  archiveTs: number | null
  archiveError: string | null
  archiveDetail: string | null
  pushStatus: string
  pushTs: number | null
  pushSubscribers: number
  pushError: string | null
}

export interface TagDiagnosticsStage {
  key: string
  status: TagDiagnosticsStageStatus
  summary: string
  detail: string | null
  ts: number | null
}

export interface TagDiagnosticsSession {
  active: boolean
  recording: boolean
  watching: boolean
  tracking: boolean
  watchSessionId: string | null
  watcherCount: number
  sampleCount: number
  sampleCapacity: number
  openedAtTs: number | null
  watchUntilTs: number | null
  trackUntilTs: number | null
  trackDurationSec: number | null
  lastSampleTs: number | null
}

export interface TagDiagnosticsWebPush {
  subscribers: number
  subscribed: boolean
  lastStatus: string | null
  lastPushTs: number | null
  lastAttemptTs: number | null
  lastError: string | null
}

export interface TagDiagnosticsArchiveState {
  mode: string
  lastArchivedTs: number | null
  writerDegraded: boolean
  pendingRecords: number
  pendingSpoolSamples: number
  lostSamples: number
  lastStatus: string | null
  lastAttemptTs: number | null
  lastError: string | null
}

export interface TagDiagnosticsAlarmState {
  enabledRules: number
  activeAlarms: number
  latestMessage: string | null
}

export interface TagDiagnosticsFaultItem {
  kind: TagDiagnosticsFaultKind
  stage: string
  message: string
  ts: number | null
}

export interface TagDiagnosticsFaultSummary {
  communicationFailures: number
  conversionFailures: number
  qualityAnomalies: number
  archiveFailures: number
  pushFailures: number
  active: TagDiagnosticsFaultItem[]
}

export interface TagDiagnosticsSnapshot {
  tagId: number
  tagName: string
  tagKind: string
  description: string | null
  deviceId: number | null
  deviceName: string | null
  protocol: string | null
  address: string | null
  dataType: string
  scale: number
  offset: number
  unit: string | null
  scanPeriodMs: number | null
  archiveMode: string
  archivePeriodSec: number
  deadband: number
  expression: string | null
  rawValue: number | null
  rawText: string | null
  value: number | null
  text: string | null
  quality: string | null
  error: string | null
  lastReadDurationMs: number | null
  lastUpdateTs: number | null
  lastArchiveTs: number | null
  stale: boolean
  ageMs: number | null
  session: TagDiagnosticsSession
  webPush: TagDiagnosticsWebPush
  archive: TagDiagnosticsArchiveState
  alarm: TagDiagnosticsAlarmState
  stages: TagDiagnosticsStage[]
  samples: TagDiagnosticsSample[]
  faults: TagDiagnosticsFaultSummary
  generatedAtTs: number
}

export interface TagDiagnosticsTrackRequest {
  durationSec?: number | null
}

export interface TagDiagnosticsExport {
  schemaVersion: number
  exportedTs: number
  redacted: boolean
  snapshot: TagDiagnosticsSnapshot
}

export const tagDiagnosticsApi = {
  open: async (tagId: number) =>
    (await http.post<TagDiagnosticsSnapshot>(`/tags/${tagId}/diagnostics/session`)).data,
  snapshot: async (tagId: number, sessionId?: string | null, signal?: AbortSignal) =>
    (await http.get<TagDiagnosticsSnapshot>(`/tags/${tagId}/diagnostics`, {
      params: sessionId ? { sessionId } : undefined,
      signal
    })).data,
  close: async (tagId: number, sessionId?: string | null) => {
    await http.delete(`/tags/${tagId}/diagnostics/session`, { params: sessionId ? { sessionId } : undefined })
  },
  track: async (tagId: number, durationSec: number) =>
    (await http.post<TagDiagnosticsSnapshot>(`/tags/${tagId}/diagnostics/track`, { durationSec } satisfies TagDiagnosticsTrackRequest)).data,
  untrack: async (tagId: number) =>
    (await http.delete<TagDiagnosticsSnapshot>(`/tags/${tagId}/diagnostics/track`)).data,
  export: async (tagId: number, signal?: AbortSignal) =>
    (await http.get<Blob>(`/tags/${tagId}/diagnostics/export`, { responseType: 'blob', signal })).data
}