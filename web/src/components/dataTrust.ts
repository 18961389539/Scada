export type DataTrustState = 'live' | 'waiting' | 'partial' | 'stale' | 'bad-quality' | 'disconnected'

export interface DataTrustFacts {
  hasValue: boolean
  quality?: string | null
  stale?: boolean
  connected?: boolean
  unreadCount?: number
}

export function deriveDataTrustState(facts: DataTrustFacts): DataTrustState {
  if (facts.connected === false) return 'disconnected'
  if (!facts.hasValue) return 'waiting'
  if (facts.quality && facts.quality !== 'Good') return 'bad-quality'
  if (facts.stale) return 'stale'
  if ((facts.unreadCount ?? 0) > 0) return 'partial'
  return 'live'
}

export const dataTrustLabelKeys: Record<DataTrustState, string> = {
  live: 'dataTrust.live',
  waiting: 'dataTrust.waiting',
  partial: 'dataTrust.partial',
  stale: 'dataTrust.stale',
  'bad-quality': 'dataTrust.badQuality',
  disconnected: 'dataTrust.disconnected'
}