
export function formatRecipeNumber(value: number | null | undefined, basis?: number | null): string {
  if (value == null || !Number.isFinite(value)) return '—'
  if (value === 0) return '0'
  const reference = Math.max(Math.abs(value), Math.abs(basis ?? 0))
  const decimals = reference >= 1 ? 3 : Math.min(12, Math.max(3, Math.ceil(-Math.log10(reference)) + 2))
  return value.toFixed(decimals).replace(/0+$/, '').replace(/\.$/, '')
}