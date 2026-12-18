import type { TagQuality } from '../types'

export type TagValueState = 'missing' | 'pending-verify' | 'simulated' | 'bad-quality' | 'last-valid' | 'live'

export interface TagValueStateFacts {
  hasValue: boolean
  quality?: TagQuality | null
  stale?: boolean
  simulated?: boolean
  receivedSinceReconnect?: boolean
}

export function deriveTagValueState(facts: TagValueStateFacts): TagValueState {
  if (!facts.hasValue) return 'missing'
  if (facts.receivedSinceReconnect === false) return 'pending-verify'
  if (facts.simulated) return 'simulated'
  if (facts.quality && facts.quality !== 'Good') return 'bad-quality'
  if (facts.stale) return 'last-valid'
  return 'live'
}

export const tagValueStateLabelKeys: Record<Exclude<TagValueState, 'live'>, string> = {
  missing: 'realtimeView.valueStateMissing',
  'pending-verify': 'realtimeView.valueStatePendingVerify',
  simulated: 'realtimeView.valueStateSimulated',
  'bad-quality': 'realtimeView.valueStateBadQuality',
  'last-valid': 'realtimeView.valueStateLastValid'
}