import { describe, expect, it } from 'vitest'
import { buildSnapshot, diffSnapshot, isComplete, missingSections, parseSnapshot, type SectionStatus, type SnapshotInput } from './handoverModel'

const ok = (): SectionStatus => ({ state: 'ok' })

function input(overrides: Partial<SnapshotInput> = {}): SnapshotInput {
  return {
    generatedTs: 1000,
    cutoffTs: 900,
    shiftName: '白班',
    areaName: '一线',
    handoverBy: '张三',
    statuses: { alarms: ok(), attention: ok(), quality: ok() },
    labels: { alarms: '未确认报警', attention: '重点关注', quality: '质量待办' },
    metrics: [{ key: 'alarm.Critical', label: '严重', value: 2 }],
    items: [{ key: 'alarm-1', section: 'alarms', label: '严重报警 #1', link: '/alarms?focus=1' }],
    followUps: [],
    ...overrides
  }
}

describe('handoverModel', () => {
  it('treats failed and partial sections as unverified, never as zero', () => {
    const statuses: Record<string, SectionStatus> = {
      alarms: ok(),
      summary: { state: 'failed', error: '超时' },
      quality: { state: 'partial', error: '仅展示部分' }
    }
    const missing = missingSections(statuses, { alarms: '报警', summary: '汇总', quality: '质量' })
    expect(missing.map(m => m.label)).toEqual(['汇总', '质量'])
    expect(missing.find(m => m.state === 'partial')?.state).toBe('partial')
    expect(isComplete(statuses)).toBe(false)
    expect(isComplete({ alarms: ok() })).toBe(true)
  })

  it('builds an incomplete snapshot without items from failed sections blocking the marker', () => {
    const snapshot = buildSnapshot(input({
      statuses: { alarms: ok(), attention: { state: 'failed', error: '读取失败' }, quality: ok() }
    }))
    expect(snapshot.complete).toBe(false)
    expect(snapshot.missing).toEqual(['重点关注'])
    expect(snapshot.metrics['alarm.Critical']).toBe(2)
    expect(snapshot.sections.attention).toBe('failed')
  })

  it('round-trips snapshot json and rejects malformed input', () => {
    const snapshot = buildSnapshot(input())
    expect(parseSnapshot(JSON.stringify(snapshot))).toEqual(snapshot)
    expect(parseSnapshot('{"schema":2}')).toBeNull()
    expect(parseSnapshot('not json')).toBeNull()
    expect(parseSnapshot('')).toBeNull()
  })

  it('reports post-submit additions and recoveries without trusting partial sections', () => {
    const snapshot = buildSnapshot(input({
      statuses: { alarms: ok(), attention: ok(), quality: ok() },
      items: [
        { key: 'alarm-1', section: 'alarms', label: 'A', link: '/a' },
        { key: 'recipe-1', section: 'attention', label: 'B', link: '/b' },
        { key: 'quality-1', section: 'quality', label: 'C', link: '/c' }
      ]
    }))
    const diff = diffSnapshot(snapshot, {
      items: [
        { key: 'alarm-1', section: 'alarms', label: 'A', link: '/a' },
        { key: 'alarm-2', section: 'alarms', label: '新增', link: '/d' }
      ],
      metrics: [{ key: 'alarm.Critical', label: '严重', value: 3 }],
      statuses: { alarms: ok(), attention: { state: 'partial', error: '仅显示前 20 条' }, quality: ok() },
      labels: { alarms: '未确认报警', attention: '重点关注', quality: '质量待办' }
    })
    expect(diff.added.map(item => item.key)).toEqual(['alarm-2'])
    // 质量项确实缺失且分区完整 → 判定已恢复；关注项仅展示部分 → 不误判为恢复
    expect(diff.removed.map(item => item.key)).toEqual(['quality-1'])
    expect(diff.metricDeltas).toEqual([{ key: 'alarm.Critical', label: '严重', from: 2, to: 3, delta: 1 }])
    expect(diff.unverifiedSections).toEqual(['重点关注'])
  })

  it('skips metric deltas when the live value is unverified', () => {
    const snapshot = buildSnapshot(input())
    const diff = diffSnapshot(snapshot, {
      items: [],
      metrics: [{ key: 'alarm.Critical', label: '严重', value: null }],
      statuses: { alarms: { state: 'failed' } },
      labels: { alarms: '未确认报警' }
    })
    expect(diff.metricDeltas).toEqual([])
    // 分区获取失败时不能把未加载到的条误判为已恢复
    expect(diff.removed).toEqual([])
  })
})
