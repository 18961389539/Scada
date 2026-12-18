import { describe, expect, it } from 'vitest'
import { backgroundTrustView, trustDegradedLevel, trustStateLabelKey } from './workspaceTrust'

describe('workspaceTrust', () => {
  it('已显示的标签不需要后台标识', () => {
    expect(backgroundTrustView({ live: true, mounted: true, snapshot: { state: 'live' } })).toBeNull()
  })

  it('后台已挂载且有正常快照时显示暂停标记而不是警告', () => {
    const view = backgroundTrustView({ live: false, mounted: true, snapshot: { state: 'live', lastSuccessAt: 1 } })
    expect(view).toMatchObject({ level: 'ok', icon: 'pause', messageKey: 'workspaceTrust.lastKnownLive', stateKey: 'workspaceTrust.stateLive' })
  })

  it('后台保留坏质量与采集中断作为严重警告', () => {
    for (const state of ['bad-quality', 'disconnected'] as const) {
      const view = backgroundTrustView({ live: false, mounted: true, snapshot: { state } })
      expect(view).toMatchObject({ level: 'bad', icon: 'warn', messageKey: 'workspaceTrust.lastKnownIssue', state })
      expect(view?.stateKey).toBe(trustStateLabelKey(state))
    }
  })

  it('过期、未核实、部分缺失与等待数据按警告展示', () => {
    for (const state of ['stale', 'unverified', 'partial', 'waiting'] as const) {
      const view = backgroundTrustView({ live: false, mounted: true, snapshot: { state } })
      expect(view).toMatchObject({ level: 'warn', icon: 'warn', messageKey: 'workspaceTrust.lastKnownIssue', state })
    }
  })

  it('未挂载或没有快照时明确是暂停/未加载而不是正常', () => {
    expect(backgroundTrustView({ live: false, mounted: false, snapshot: { state: 'live' } }))
      .toMatchObject({ level: 'paused', icon: 'pause', messageKey: 'workspaceTrust.backgroundUncached' })
    expect(backgroundTrustView({ live: false, mounted: true, snapshot: undefined }))
      .toMatchObject({ level: 'paused', icon: 'pause', messageKey: 'workspaceTrust.backgroundNoSnapshot' })
  })

  it('maps degraded levels consistently', () => {
    expect(trustDegradedLevel('live')).toBe('ok')
    expect(trustDegradedLevel('stale')).toBe('warn')
    expect(trustDegradedLevel('bad-quality')).toBe('bad')
  })
})
