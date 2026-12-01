import { screenApi, type ScreenTagIndexRow } from '../api/screens'

export interface ScreenChoice { id: number; name: string }

export function screenIndexFromRows(rows: ScreenTagIndexRow[]): Map<number, ScreenChoice[]> {
  const index = new Map<number, ScreenChoice[]>()
  for (const row of rows) {
    if (!row?.tagId) continue
    const screens = (row.screens ?? []).filter(screen => screen?.id)
    if (screens.length) index.set(row.tagId, screens)
  }
  return index
}

export function loadPublishedScreenIndex(): Promise<Map<number, ScreenChoice[]>> {
  return screenApi.tagIndex().then(screenIndexFromRows)
}
