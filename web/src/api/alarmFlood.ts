import { http } from './http'
import type { AlarmCategory, AlarmLevel } from '../types'

export interface FloodAnalysisQuery {
  from: number
  to: number
  deviceId?: number | null
  groupId?: string | null
  windowMinutes?: number
  includeSimulated?: boolean
}

export interface FloodAdvice {
  source: 'rule' | 'knowledge' | 'workOrder' | string
  title: string
  cause: string
  action: string
  reference: string
  ruleId: number | null
  knowledgeId: number | null
  workOrderId: number | null
  workOrderNumber: string
}

export interface FloodEvent {
  id: number
  ruleId: number | null
  tagId: number | null
  deviceId: number | null
  deviceName: string
  gatewayId: number | null
  level: AlarmLevel
  category: AlarmCategory
  message: string
  messageEn: string | null
  startTs: number
  endTs: number | null
  ackTs: number | null
  ackUser: string | null
  state: string
  acknowledged: boolean
  recovered: boolean
  shelved: boolean
  suppressed: boolean
  suppressReason: string | null
  chattering: boolean
  firstOut: boolean
  firstUp: boolean
  simulated: boolean
  role: 'rootCandidate' | 'derived' | string
  primaryRootCause: boolean
  derivedFromEventId: number | null
  durationMs: number
  downtimeMs: number
  oeeDowntimeMs: number | null
  advice: FloodAdvice[]
}

export interface FloodLink {
  fromEventId: number
  toEventId: number
  fromDeviceId: number | null
  toDeviceId: number | null
  relation: string
}

export interface FloodGroup {
  groupId: string
  startTs: number
  endTs: number
  ongoing: boolean
  downtimeMs: number
  eventCount: number
  rootCauseCandidateCount: number
  derivedCount: number
  suppressedCount: number
  criticalCount: number
  highestLevel: AlarmLevel
  isFlood: boolean
  firstEventId: number
  primaryRootCauseEventId: number
  primaryRootCauseMessage: string
  primaryRootCauseDeviceId: number | null
  primaryRootCauseDeviceName: string
  primaryRootCauseLevel: AlarmLevel
  rootCauseBasis: string
  chainEventIds: number[]
  links: FloodLink[]
  events: FloodEvent[]
}

export interface FloodChatterStat {
  source: string
  ruleId: number | null
  tagId: number | null
  deviceId: number | null
  deviceName: string
  message: string
  level: AlarmLevel
  activations: number
  episodes: number
  maxInWindow: number
  chatteringEvents: number
  frequent: boolean
}

export interface FloodSummary {
  totalEvents: number
  groupCount: number
  correlatedGroupCount: number
  floodGroupCount: number
  rootCauseCandidateCount: number
  derivedCount: number
  criticalEvents: number
  suppressedEvents: number
  chatteringEvents: number
  chatteringSources: number
  firstOutMarked: number
  openEvents: number
  groupDowntimeMs: number
  eventDowntimeMs: number
}

export interface FloodAnalysisResult {
  from: number
  to: number
  generatedTs: number
  windowMinutes: number
  floodThreshold: number
  chatterCount: number
  chatterWindowSec: number
  loadedEvents: number
  truncated: boolean
  deviceFilter: number | null
  groupFilter: string | null
  summary: FloodSummary
  groups: FloodGroup[]
  chatter: FloodChatterStat[]
}

export interface FloodDependency {
  id: number
  upstreamDeviceId: number
  upstreamDeviceName: string
  downstreamDeviceId: number
  downstreamDeviceName: string
  relation: string
  note: string
  enabled: boolean
  updatedTs: number
  updatedBy: string
}

export interface FloodDependencyInput {
  upstreamDeviceId: number
  downstreamDeviceId: number
  relation: string
  note: string
  enabled: boolean
}

export interface FloodKnowledge {
  id: number
  title: string
  deviceId: number | null
  deviceName: string | null
  ruleId: number | null
  ruleMessage: string | null
  keywords: string
  cause: string
  action: string
  reference: string
  enabled: boolean
  updatedTs: number
  updatedBy: string
}

export interface FloodKnowledgeInput {
  title: string
  deviceId: number | null
  ruleId: number | null
  keywords: string
  cause: string
  action: string
  reference: string
  enabled: boolean
}

export const alarmFloodApi = {
  analyze: async (q: FloodAnalysisQuery) =>
    (await http.get<FloodAnalysisResult>('/alarms/flood-analysis', {
      params: {
        from: q.from,
        to: q.to,
        deviceId: q.deviceId ?? undefined,
        groupId: q.groupId || undefined,
        windowMinutes: q.windowMinutes ?? 10,
        includeSimulated: q.includeSimulated === true ? true : undefined
      },
      timeout: 120000
    })).data,
  dependencies: async () => (await http.get<FloodDependency[]>('/alarms/flood-dependencies')).data,
  createDependency: async (input: FloodDependencyInput) => (await http.post<FloodDependency>('/alarms/flood-dependencies', input)).data,
  updateDependency: async (id: number, input: FloodDependencyInput) => (await http.put<FloodDependency>(`/alarms/flood-dependencies/${id}`, input)).data,
  deleteDependency: async (id: number) => { await http.delete(`/alarms/flood-dependencies/${id}`) },
  knowledge: async () => (await http.get<FloodKnowledge[]>('/alarms/maintenance-knowledge')).data,
  createKnowledge: async (input: FloodKnowledgeInput) => (await http.post<FloodKnowledge>('/alarms/maintenance-knowledge', input)).data,
  updateKnowledge: async (id: number, input: FloodKnowledgeInput) => (await http.put<FloodKnowledge>(`/alarms/maintenance-knowledge/${id}`, input)).data,
  deleteKnowledge: async (id: number) => { await http.delete(`/alarms/maintenance-knowledge/${id}`) }
}