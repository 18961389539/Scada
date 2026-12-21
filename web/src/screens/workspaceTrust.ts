import type { DataTrustState } from '../components/dataTrust'

/**
 * 多标签监视里后台标签的数据可信状态。
 *
 * 单页模式下非活动标签会暂停实时订阅，网格模式下未显示的标签也不会挂载运行时：
 * 这些标签只能保留暂停前最后一帧的可信状态，切回后才会刷新。视图用它给出轻量提示，
 * 避免值班员把“后台暂停/未加载”误认为“画面一切正常”。
 */
export interface WorkspaceTrustSnapshot {
  state: DataTrustState
  lastSuccessAt?: number | null
  missing?: number
}

export type BackgroundTrustLevel = 'ok' | 'warn' | 'bad' | 'paused'

export interface BackgroundTrustView {
  level: BackgroundTrustLevel
  icon: 'pause' | 'warn'
  /** i18n key for the tooltip；当 stateKey 存在时把该状态文案作为 {0} 传入。 */
  messageKey: string
  stateKey: string | null
  state: DataTrustState | null
}

export const trustStateKeys: Record<DataTrustState, string> = {
  live: 'workspaceTrust.stateLive',
  waiting: 'workspaceTrust.stateWaiting',
  partial: 'workspaceTrust.statePartial',
  stale: 'workspaceTrust.stateStale',
  'bad-quality': 'workspaceTrust.stateBadQuality',
  simulated: 'workspaceTrust.stateSimulated',
  disconnected: 'workspaceTrust.stateDisconnected',
  unverified: 'workspaceTrust.stateUnverified'
}

export function trustStateLabelKey(state: DataTrustState): string {
  return trustStateKeys[state]
}

/** 采集中断与坏质量按“严重”展示，其余降级按“警告”展示。 */
export function trustDegradedLevel(state: DataTrustState): BackgroundTrustLevel {
  if (state === 'disconnected' || state === 'bad-quality') return 'bad'
  if (state === 'live') return 'ok'
  return 'warn'
}

export function backgroundTrustView(input: {
  /** 该标签当前是否处于实时可见状态（单页当前标签或网格已显示的格子）。 */
  live: boolean
  /** 该标签的运行时实例是否还挂着（关闭“缓存页面”后后台标签会被卸载）。 */
  mounted: boolean
  snapshot?: WorkspaceTrustSnapshot | null
}): BackgroundTrustView | null {
  if (input.live) return null
  if (!input.mounted) {
    return { level: 'paused', icon: 'pause', messageKey: 'workspaceTrust.backgroundUncached', stateKey: null, state: null }
  }
  const snapshot = input.snapshot
  if (!snapshot) {
    return { level: 'paused', icon: 'pause', messageKey: 'workspaceTrust.backgroundNoSnapshot', stateKey: null, state: null }
  }
  const stateKey = trustStateLabelKey(snapshot.state)
  if (snapshot.state === 'live') {
    return { level: 'ok', icon: 'pause', messageKey: 'workspaceTrust.lastKnownLive', stateKey, state: 'live' }
  }
  return {
    level: trustDegradedLevel(snapshot.state),
    icon: 'warn',
    messageKey: 'workspaceTrust.lastKnownIssue',
    stateKey,
    state: snapshot.state
  }
}
