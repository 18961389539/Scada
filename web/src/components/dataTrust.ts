export type DataTrustState = 'live' | 'waiting' | 'partial' | 'stale' | 'bad-quality' | 'simulated' | 'disconnected' | 'unverified'

export interface DataTrustFacts {
  hasValue: boolean
  quality?: string | null
  stale?: boolean
  simulated?: boolean
  connected?: boolean
  unreadCount?: number
  unverified?: boolean
  receivedSinceReconnect?: boolean
}

export function deriveDataTrustState(facts: DataTrustFacts): DataTrustState {
  if (facts.connected === false) return 'disconnected'
  if (!facts.hasValue) return 'waiting'
  if (facts.receivedSinceReconnect === false) return 'waiting'
  if (facts.quality && facts.quality !== 'Good') return 'bad-quality'
  if (facts.stale) return 'stale'
  if (facts.simulated) return 'simulated'
  if (facts.unverified) return 'unverified'
  if ((facts.unreadCount ?? 0) > 0) return 'partial'
  return 'live'
}

export const dataTrustLabelKeys: Record<DataTrustState, string> = {
  live: 'dataTrust.live',
  waiting: 'dataTrust.waiting',
  partial: 'dataTrust.partial',
  stale: 'dataTrust.stale',
  'bad-quality': 'dataTrust.badQuality',
  simulated: 'dataTrust.simulated',
  disconnected: 'dataTrust.disconnected',
  unverified: 'dataTrust.unverified'
}