// 值班交接的纯逻辑：分区核实状态、快照构建、提交后差异对比。
// 与组件解耦，便于单元测试，也保证“失败不显示为 0”“提交后变化不覆盖原记录”的口径一致。

export type SectionState = 'loading' | 'ok' | 'partial' | 'failed'

export interface SectionStatus {
  state: SectionState
  error?: string
  updatedTs?: number
  shown?: number
  total?: number
}

export interface SnapshotItem {
  key: string
  section: string
  label: string
  link: string
}

export interface SnapshotMetric {
  key: string
  label: string
  value: number
}

export interface SnapshotFollowUp {
  id: number
  sourceType: string
  sourceId: string
  title: string
  linkPath: string
  owner: string
  nextCheck: string
  reviewDueTs: number | null
}

export interface HandoverSnapshot {
  schema: 1
  complete: boolean
  missing: string[]
  generatedTs: number
  cutoffTs: number
  shiftName: string
  areaName: string
  handoverBy: string
  metrics: Record<string, number>
  sections: Record<string, string>
  items: SnapshotItem[]
  followUps: SnapshotFollowUp[]
}

export interface MissingSection {
  key: string
  label: string
  state: SectionState
  error?: string
}

/** 返回所有未完全核实的分区：失败与“仅展示部分”都不能算已核实。 */
export function missingSections(statuses: Record<string, SectionStatus>, labels: Record<string, string>): MissingSection[] {
  return Object.entries(statuses)
    .filter(([, value]) => value.state !== 'ok')
    .map(([key, value]) => ({ key, label: labels[key] ?? key, state: value.state, error: value.error }))
}

export function isComplete(statuses: Record<string, SectionStatus>): boolean {
  const values = Object.values(statuses)
  return values.length > 0 && values.every(value => value.state === 'ok')
}

export interface SnapshotInput {
  generatedTs: number
  cutoffTs: number
  shiftName: string
  areaName: string
  handoverBy: string
  statuses: Record<string, SectionStatus>
  labels: Record<string, string>
  metrics: SnapshotMetric[]
  items: SnapshotItem[]
  followUps: SnapshotFollowUp[]
}

export function buildSnapshot(input: SnapshotInput): HandoverSnapshot {
  const missing = missingSections(input.statuses, input.labels)
  const sections: Record<string, string> = {}
  for (const [key, value] of Object.entries(input.statuses)) sections[key] = value.state
  const metrics: Record<string, number> = {}
  for (const metric of input.metrics) metrics[metric.key] = metric.value
  return {
    schema: 1,
    complete: missing.length === 0,
    missing: missing.map(item => item.label),
    generatedTs: input.generatedTs,
    cutoffTs: input.cutoffTs,
    shiftName: input.shiftName,
    areaName: input.areaName,
    handoverBy: input.handoverBy,
    metrics,
    sections,
    items: input.items.map(item => ({ ...item })),
    followUps: input.followUps.map(item => ({ ...item }))
  }
}

export function parseSnapshot(json: string | null | undefined): HandoverSnapshot | null {
  if (!json) return null
  try {
    const raw = JSON.parse(json) as Partial<HandoverSnapshot> | null
    if (!raw || typeof raw !== 'object' || raw.schema !== 1) return null
    if (!Array.isArray(raw.items) || !Array.isArray(raw.missing) || !Array.isArray(raw.followUps)) return null
    if (!raw.metrics || typeof raw.metrics !== 'object' || !raw.sections || typeof raw.sections !== 'object') return null
    return {
      schema: 1,
      complete: raw.complete === true,
      missing: raw.missing.filter((value): value is string => typeof value === 'string'),
      generatedTs: typeof raw.generatedTs === 'number' ? raw.generatedTs : 0,
      cutoffTs: typeof raw.cutoffTs === 'number' ? raw.cutoffTs : 0,
      shiftName: typeof raw.shiftName === 'string' ? raw.shiftName : '',
      areaName: typeof raw.areaName === 'string' ? raw.areaName : '',
      handoverBy: typeof raw.handoverBy === 'string' ? raw.handoverBy : '',
      metrics: Object.fromEntries(Object.entries(raw.metrics).filter((entry): entry is [string, number] => typeof entry[1] === 'number')),
      sections: Object.fromEntries(Object.entries(raw.sections).filter((entry): entry is [string, string] => typeof entry[1] === 'string')),
      items: raw.items.filter((item): item is SnapshotItem => !!item && typeof item.key === 'string' && typeof item.section === 'string'),
      followUps: raw.followUps.filter((item): item is SnapshotFollowUp => !!item && typeof item.id === 'number')
    }
  } catch {
    return null
  }
}

export interface LiveMetric {
  key: string
  label: string
  value: number | null
}

export interface SnapshotDiff {
  added: SnapshotItem[]
  removed: SnapshotItem[]
  metricDeltas: { key: string; label: string; from: number; to: number; delta: number }[]
  unverifiedSections: string[]
}

/**
 * 对比冻结快照与当前实时状态。只有当前分区已核实（ok）时才判定“已恢复/已消失”；
 * 分区仅展示部分或获取失败时，只能报告新增，不能把未加载到的条误判为已恢复。
 */
export function diffSnapshot(
  snapshot: HandoverSnapshot,
  current: {
    items: SnapshotItem[]
    metrics: LiveMetric[]
    statuses: Record<string, SectionStatus>
    labels: Record<string, string>
  }
): SnapshotDiff {
  const snapshotKeys = new Set(snapshot.items.map(item => item.key))
  const liveKeys = new Set(current.items.map(item => item.key))
  const sectionState = (section: string): SectionState => current.statuses[section]?.state ?? 'loading'
  const added = current.items.filter(item => !snapshotKeys.has(item.key) && ['ok', 'partial'].includes(sectionState(item.section)))
  const removed = snapshot.items.filter(item =>
    !liveKeys.has(item.key) && sectionState(item.section) === 'ok' &&
    !current.items.some(live => live.key === item.key))
  const metricDeltas: SnapshotDiff['metricDeltas'] = []
  for (const metric of current.metrics) {
    if (metric.value == null) continue
    const before = snapshot.metrics[metric.key]
    if (typeof before !== 'number' || before === metric.value) continue
    metricDeltas.push({ key: metric.key, label: metric.label, from: before, to: metric.value, delta: metric.value - before })
  }
  const unverifiedSections = Object.entries(current.statuses)
    .filter(([, value]) => value.state !== 'ok')
    .map(([key]) => current.labels[key] ?? key)
  return { added, removed, metricDeltas, unverifiedSections }
}
