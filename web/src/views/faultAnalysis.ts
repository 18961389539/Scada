import type {
  ActionAnomaly,
  ActionDefinition,
  ActionTimingRecord,
  ActionTimingSnapshot,
  ActionTimingStats
} from '../api/actionTiming'
import type { AiAlarmContextSignal } from '../api/aiDiagnosis'
import type { IncidentManifest } from '../api/incidentReplay'
import type { LineTaktReport, StationCycleStats, StationDefinition } from '../api/lineTakt'
import type { AlarmEvent, Device } from '../types'

// 故障分析工作台的纯逻辑：可单测、不依赖组件与网络。
// 所有结论都从后端真实返回派生；缺失数据明确返回 null，不编造数字。

export interface AlarmActionMatch {
  definition: ActionDefinition
  stats: ActionTimingStats | null
  anomaly: ActionAnomaly | null
  record: ActionTimingRecord | null
  normalMs: number
  currentMs: number | null
  score: number
}

export interface SignalChange {
  signal: AiAlarmContextSignal
  changePct: number | null
  delta: number | null
}

export interface SameFaultSummary {
  count: number
  firstTs: number | null
  lastTs: number | null
  events: AlarmEvent[]
}

export interface MatchedIncident {
  manifest: IncidentManifest
  score: number
}

export interface StationMatch {
  station: StationDefinition
  stats: StationCycleStats | null
  isConstraint: boolean
}

export type DeviceHealthStatus = 'critical' | 'warning' | 'ok' | 'unknown'

export interface DeviceHealthRow {
  device: Device
  areaName: string
  status: DeviceHealthStatus
  activeAlarms: number
  criticalAlarms: number
  anomalies: number
  criticalAnomalies: number
  incidents: number
  stationName: string | null
  isBottleneck: boolean
}

export function formatMs(ms?: number | null): string {
  if (ms == null || !Number.isFinite(ms)) return '—'
  if (Math.abs(ms) < 1000) return `${Math.round(ms)} ms`
  return `${(ms / 1000).toFixed(2)} s`
}

export function formatRatioPercent(ratio?: number | null, digits = 1): string {
  if (ratio == null || !Number.isFinite(ratio)) return '—'
  const sign = ratio > 0 ? '+' : ''
  return `${sign}${(ratio * 100).toFixed(digits)}%`
}

export function formatSignedPercent(value?: number | null, digits = 1): string {
  if (value == null || !Number.isFinite(value)) return '—'
  const sign = value > 0 ? '+' : ''
  return `${sign}${value.toFixed(digits)}%`
}

/** 无符号百分比（如开动率）：入参为 0..1 的比率。 */
export function formatPercentValue(ratio?: number | null, digits = 1): string {
  if (ratio == null || !Number.isFinite(ratio)) return '—'
  return `${(ratio * 100).toFixed(digits)}%`
}

function recordNearAlarmStart(a: ActionTimingRecord, b: ActionTimingRecord, alarmTs: number): number {
  const da = Math.abs(a.endTs - alarmTs)
  const db = Math.abs(b.endTs - alarmTs)
  if (da !== db) return da - db
  return b.endTs - a.endTs
}

/**
 * 为一条报警匹配最可能的故障动作：优先同设备、其次动作名出现在报警文本中；
 * 多个候选用「超时记录 / 自动异常 / 距报警时间近」打分择优。
 */
export function matchActionForAlarm(alarm: AlarmEvent, snapshot: ActionTimingSnapshot | null): AlarmActionMatch | null {
  if (!snapshot) return null
  const defs = snapshot.definitions.filter(d => d.enabled)
  if (!defs.length) return null
  const message = (alarm.message ?? '').toLowerCase()
  const candidates = defs.filter(d => {
    if (alarm.deviceId != null && d.deviceId === alarm.deviceId) return true
    const name = d.name.trim().toLowerCase()
    return name.length > 0 && message.includes(name)
  })
  const pool = candidates.length ? candidates : (alarm.deviceId == null ? defs : [])
  let best: AlarmActionMatch | null = null
  for (const definition of pool) {
    const stats = snapshot.stats.find(s => s.actionId === definition.id) ?? null
    const records = snapshot.recentRecords.filter(r => r.actionId === definition.id)
    const anomaly = snapshot.anomalies
      .filter(a => a.actionId === definition.id)
      .sort((a, b) => {
        const rank = (x: ActionAnomaly) => x.severity === 'critical' ? 2 : 1
        return rank(b) - rank(a) || b.detectedTs - a.detectedTs
      })[0] ?? null
    const timedOut = records.filter(r => r.outcome === 'Timeout')
    const near = records.filter(r => Math.abs(r.endTs - alarm.startTs) <= 10 * 60_000)
    const record = (timedOut.length ? timedOut : near.length ? near : records)
      .slice()
      .sort((a, b) => recordNearAlarmStart(a, b, alarm.startTs))[0] ?? null
    let score = 0
    if (record?.outcome === 'Timeout') score += 4
    if (record?.outcome === 'Warning') score += 1
    if (anomaly) score += anomaly.severity === 'critical' ? 4 : 2
    if (record && Math.abs(record.endTs - alarm.startTs) <= 10 * 60_000) score += 2
    if (alarm.deviceId != null && definition.deviceId === alarm.deviceId) score += 1
    if (message.includes(definition.name.trim().toLowerCase()) && definition.name.trim()) score += 3
    const match: AlarmActionMatch = {
      definition,
      stats,
      anomaly,
      record,
      normalMs: stats?.standardMs ?? definition.standardMs,
      currentMs: record?.durationMs ?? anomaly?.observedMs ?? null,
      score
    }
    if (!best || match.score > best.score || (match.score === best.score && (match.currentMs ?? 0) > (best.currentMs ?? 0))) {
      best = match
    }
  }
  return best
}

/** 报警上下文里非主测点的信号：给出窗口首值→末值的变化幅度，供定位关联因素。 */
export function rankSignalChanges(signals: AiAlarmContextSignal[]): SignalChange[] {
  return signals
    .filter(s => s.hasData && s.lastValue != null)
    .map(signal => {
      const first = signal.firstValue
      const last = signal.lastValue
      const delta = first != null && last != null ? last - first : null
      const changePct = first != null && last != null && first !== 0 ? ((last - first) / Math.abs(first)) * 100 : null
      return { signal, changePct, delta }
    })
    .sort((a, b) => {
      if (a.signal.isPrimary !== b.signal.isPrimary) return a.signal.isPrimary ? 1 : -1
      return Math.abs(b.changePct ?? -1) - Math.abs(a.changePct ?? -1)
    })
}

/** 统计时间窗内与目标报警同规则（无规则时同消息）的历史发生次数。 */
export function summarizeSameFaults(
  alarms: AlarmEvent[],
  target: Pick<AlarmEvent, 'id' | 'ruleId' | 'message'>,
  fromTs: number,
  toTs: number
): SameFaultSummary {
  const events = alarms
    .filter(a =>
      a.id !== target.id &&
      a.startTs >= fromTs &&
      a.startTs <= toTs &&
      (target.ruleId != null ? a.ruleId === target.ruleId : a.message === target.message))
    .sort((a, b) => b.startTs - a.startTs)
  return {
    count: events.length,
    firstTs: events.length ? events[events.length - 1].startTs : null,
    lastTs: events.length ? events[0].startTs : null,
    events
  }
}

/** 找出与该报警相关的故障回放包：按报警事件 ID、测点/设备与时间邻近程度打分。 */
export function matchIncidentsForAlarm(
  incidents: IncidentManifest[],
  alarm: Pick<AlarmEvent, 'id' | 'deviceId' | 'tagId' | 'startTs' | 'endTs'>,
  limit = 5
): MatchedIncident[] {
  const anchor = alarm.startTs
  const end = alarm.endTs ?? alarm.startTs
  const scored: MatchedIncident[] = []
  for (const manifest of incidents) {
    const trigger = manifest.trigger
    let score = 0
    if (trigger.alarmEventId === alarm.id) score += 10
    const timeNear = trigger.triggerTs >= anchor - 5 * 60_000 && trigger.triggerTs <= end + 5 * 60_000
    if (alarm.deviceId != null && trigger.deviceId === alarm.deviceId) score += timeNear ? 5 : 2
    if (alarm.tagId != null && trigger.tagId === alarm.tagId) score += timeNear ? 4 : 1
    if (timeNear) score += 1
    if (score > 0) scored.push({ manifest, score })
  }
  return scored
    .sort((a, b) => b.score - a.score || b.manifest.createdTs - a.manifest.createdTs)
    .slice(0, limit)
}

/** 按设备 ID 匹配节拍工站（设备未绑定工站时返回 null）。 */
export function matchStationForDevice(report: LineTaktReport | null, deviceId?: number | null): StationMatch | null {
  if (!report || deviceId == null) return null
  const station = report.stations.find(s => s.deviceId === deviceId)
  if (!station) return null
  return {
    station,
    stats: report.stats.find(s => s.stationId === station.id) ?? null,
    isConstraint: report.bottleneck.constraintStationId === station.id
  }
}

/** 汇总设备健康度：活动报警、动作时序异常、故障回放与节拍瓶颈，全部来自只读接口。 */
export function buildDeviceHealthRows(input: {
  devices: Device[]
  areaNames: Map<number, string>
  activeAlarms: AlarmEvent[]
  snapshot: ActionTimingSnapshot | null
  incidents: IncidentManifest[]
  takt: LineTaktReport | null
}): DeviceHealthRow[] {
  const { devices, areaNames, activeAlarms, snapshot, incidents, takt } = input
  const defDevice = new Map<string, number | null>()
  for (const def of snapshot?.definitions ?? []) defDevice.set(def.id, def.deviceId ?? null)
  const stationByDevice = new Map<number, StationDefinition>()
  for (const station of takt?.stations ?? []) if (station.deviceId != null) stationByDevice.set(station.deviceId, station)
  const constraintId = takt?.bottleneck.constraintStationId ?? null

  return devices.map(device => {
    const alarms = activeAlarms.filter(a => a.deviceId === device.id)
    const criticalAlarms = alarms.filter(a => a.level === 'Critical').length
    const anomalies = (snapshot?.anomalies ?? []).filter(a => defDevice.get(a.actionId) === device.id)
    const criticalAnomalies = anomalies.filter(a => a.severity === 'critical').length
    const deviceIncidents = incidents.filter(m => m.trigger.deviceId === device.id).length
    const station = stationByDevice.get(device.id) ?? null
    const isBottleneck = station != null && constraintId === station.id
    let status: DeviceHealthStatus
    if (!device.enabled) status = 'unknown'
    else if (criticalAlarms > 0 || criticalAnomalies > 0) status = 'critical'
    else if (alarms.length > 0 || anomalies.length > 0 || isBottleneck) status = 'warning'
    else status = 'ok'
    return {
      device,
      areaName: device.areaId != null ? areaNames.get(device.areaId) ?? `#${device.areaId}` : '',
      status,
      activeAlarms: alarms.length,
      criticalAlarms,
      anomalies: anomalies.length,
      criticalAnomalies,
      incidents: deviceIncidents,
      stationName: station?.name ?? null,
      isBottleneck
    }
  }).sort((a, b) => {
    const rank: Record<DeviceHealthStatus, number> = { critical: 0, warning: 1, unknown: 2, ok: 3 }
    return rank[a.status] - rank[b.status] || a.device.name.localeCompare(b.device.name)
  })
}

/** 回放帧时间线：按工站定义的播放倍速估算从 from 到 to 需要的真实毫秒数。 */
export function playbackDelayMs(replayFromTs: number, replayToTs: number, speed: number): number {
  if (!Number.isFinite(speed) || speed <= 0) return 0
  return Math.max(0, Math.round((replayToTs - replayFromTs) / speed))
}