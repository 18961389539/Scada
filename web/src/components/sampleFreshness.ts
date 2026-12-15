export function isSampleStale(sampleTs: number | null | undefined, nowMs: number, staleAfterMs: number | null | undefined): boolean {
  if (typeof sampleTs !== 'number' || !Number.isFinite(sampleTs)) return false
  if (typeof staleAfterMs !== 'number' || !Number.isFinite(staleAfterMs)) return false
  return nowMs - sampleTs > staleAfterMs
}