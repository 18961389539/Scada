import type { HmiLayout, HmiRegion } from '../../api/hmiLayouts'
import { contentMonitor } from './layoutGeometry'

export type LayoutUpdateRisk = 'normal' | 'danger'

export interface LayoutUpdateAssessment {
  risk: LayoutUpdateRisk
  /** 当前显示器中会因更新而消失的区域 */
  closedRegions: string[]
  /** 编号保留但类型或画面绑定发生变化的区域 */
  changedRegions: string[]
  /** 新版本不再包含当前显示器 */
  monitorRemoved: boolean
}

function regionLabel(region: HmiRegion): string {
  return region.title || region.id
}

/**
 * 评估应用布局新版本对当前监看的影响。
 * 只比较当前显示器：关闭区域、改动区域类型或画面绑定、移除当前显示器都视为危险更新，
 * 需要危险色提示并强制确认；仅改名称或其它显示器的更新保持普通提示。
 */
export function assessLayoutUpdate(current: HmiLayout, next: HmiLayout, monitorIndex: number): LayoutUpdateAssessment {
  const monitorRemoved = next.document.monitors.length <= monitorIndex
  const currentRaw = current.document.monitors[Math.min(monitorIndex, Math.max(0, current.document.monitors.length - 1))]
  const nextRaw = next.document.monitors[Math.min(monitorIndex, Math.max(0, next.document.monitors.length - 1))]
  const currentRegions = currentRaw ? contentMonitor(currentRaw).regions : []
  const nextRegions = monitorRemoved || !nextRaw ? [] : contentMonitor(nextRaw).regions
  const nextById = new Map(nextRegions.map(region => [region.id, region]))
  const closedRegions = currentRegions.filter(region => !nextById.has(region.id)).map(regionLabel)
  const changedRegions: string[] = []
  for (const region of currentRegions) {
    const nextRegion = nextById.get(region.id)
    if (!nextRegion) continue
    const kindChanged = nextRegion.kind !== region.kind
    const screenChanged = region.kind === 'screen' && (nextRegion.screenId ?? null) !== (region.screenId ?? null)
    const scopeChanged = (nextRegion.alarmAreaId ?? null) !== (region.alarmAreaId ?? null)
      || (nextRegion.alarmDeviceId ?? null) !== (region.alarmDeviceId ?? null)
      || (nextRegion.alarmScreenId ?? null) !== (region.alarmScreenId ?? null)
    if (kindChanged || screenChanged || scopeChanged) changedRegions.push(regionLabel(region))
  }
  const risk: LayoutUpdateRisk = monitorRemoved || closedRegions.length > 0 || changedRegions.length > 0 ? 'danger' : 'normal'
  return { risk, closedRegions, changedRegions, monitorRemoved }
}
