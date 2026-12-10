import { tr } from '../../i18n'
// 多显示器窗口：优先使用 Window Management API（Chromium，需用户授权）把窗口放到指定显示器；不可用时退化为普通新窗口。
export interface MonitorInfo { label: string; deviceName?: string; left: number; top: number; width: number; height: number; isPrimary: boolean }
export interface ReportedDisplay { deviceName: string; x: number; y: number; width: number; height: number; primary?: boolean }

/** 用桌面心跳上报的 WinForms DeviceName，按几何位置绑定到浏览器显示器。 */
export function bindReportedDisplays(monitors: MonitorInfo[], reports: ReportedDisplay[] | null | undefined): MonitorInfo[] {
  const list = (reports ?? []).filter(item => !!item.deviceName)
  const result = monitors.map(item => ({ ...item }))
  if (!list.length) return result
  const used = new Set<number>()
  const score = (monitor: MonitorInfo, display: ReportedDisplay): number => {
    const mx = monitor.left + monitor.width / 2, my = monitor.top + monitor.height / 2
    const dx = display.x + display.width / 2, dy = display.y + display.height / 2
    return Math.hypot(mx - dx, my - dy)
  }
  for (const monitor of result) {
    let best = -1, bestScore = Number.POSITIVE_INFINITY
    list.forEach((display, index) => {
      if (used.has(index)) return
      const value = score(monitor, display)
      if (value < bestScore) { bestScore = value; best = index }
    })
    const threshold = result.length === 1 && list.length === 1 ? Number.POSITIVE_INFINITY : Math.max(monitor.width, list[best]?.width ?? 0, 80)
    if (best >= 0 && bestScore <= threshold) {
      monitor.deviceName = list[best].deviceName
      used.add(best)
    }
  }
  return result
}

interface ScreenDetailed { label?: string; availLeft: number; availTop: number; availWidth: number; availHeight: number; isPrimary?: boolean }
type WindowWithScreens = Window & { getScreenDetails?: () => Promise<{ screens: ScreenDetailed[] }> }

export const windowManagementSupported = () => typeof (window as WindowWithScreens).getScreenDetails === 'function'

export type MonitorNotice = '' | 'denied' | 'unavailable'

function currentMonitor(): MonitorInfo {
  return { label: tr('windowing.currentMonitor'), left: (window.screen as unknown as ScreenDetailed).availLeft ?? 0, top: (window.screen as unknown as ScreenDetailed).availTop ?? 0, width: window.screen.availWidth, height: window.screen.availHeight, isPrimary: true }
}

/** 读取显示器。notice 区分“浏览器不支持”和“用户拒绝授权”，调用方可以单独提示。 */
export async function queryMonitors(): Promise<{ monitors: MonitorInfo[]; notice: MonitorNotice }> {
  const w = window as WindowWithScreens
  if (!w.getScreenDetails) return { monitors: [currentMonitor()], notice: 'unavailable' }
  try {
    const details = await w.getScreenDetails()
    const monitors = details.screens.map((s, i) => ({ label: s.label || tr('windowing.monitor', [i + 1]), left: s.availLeft, top: s.availTop, width: s.availWidth, height: s.availHeight, isPrimary: !!s.isPrimary }))
    return { monitors: monitors.length ? monitors : [currentMonitor()], notice: '' }
  } catch {
    return { monitors: [currentMonitor()], notice: 'denied' }
  }
}

export function openOnMonitor(url: string, name: string, monitor?: MonitorInfo): Window | null {
  const features = monitor ? `popup,left=${monitor.left},top=${monitor.top},width=${monitor.width},height=${monitor.height}` : 'popup'
  const win = window.open(url, name, features)
  // 部分浏览器忽略 left/top：打开后再移动一次（同源窗口允许）。
  if (win && monitor) { try { win.moveTo(monitor.left, monitor.top); win.resizeTo(monitor.width, monitor.height) } catch { /* 忽略 */ } }
  return win
}
