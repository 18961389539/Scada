import { siteSuffix } from './nav/siteStorage'

export type ThemeMode = 'light' | 'dark'
export type DensityMode = 'comfortable' | 'compact'
export type DisplayMode = 'standard' | 'control-room'

const THEME_KEY = 'scada_theme'
const DENSITY_KEY = 'scada_density'
const DISPLAY_KEY = 'scada_display'

function readPreference(key: string): string | null {
  return localStorage.getItem(`${key}_${siteSuffix()}`) ?? localStorage.getItem(key)
}

function writePreference(key: string, value: string): void {
  localStorage.setItem(`${key}_${siteSuffix()}`, value)
  localStorage.setItem(key, value)
}

export function currentTheme(): ThemeMode {
  return readPreference(THEME_KEY) === 'dark' ? 'dark' : 'light'
}

export function currentDensity(): DensityMode {
  return readPreference(DENSITY_KEY) === 'compact' ? 'compact' : 'comfortable'
}

export function currentDisplay(): DisplayMode {
  return readPreference(DISPLAY_KEY) === 'control-room' ? 'control-room' : 'standard'
}

// 主题切换不再整页刷新：图表在 canvas 上绘制、不跟随 CSS 变量，由各页面监听该事件后重建配色，
// 这样正在编辑的表单和组态草稿不会因为换主题被清空。
export const THEME_CHANGED_EVENT = 'scada:theme-changed'

export function applyTheme(mode: ThemeMode): void {
  writePreference(THEME_KEY, mode)
  document.documentElement.classList.toggle('dark', mode === 'dark')
  document.documentElement.dataset.theme = mode
  window.dispatchEvent(new CustomEvent<ThemeMode>(THEME_CHANGED_EVENT, { detail: mode }))
}

export function onThemeChanged(handler: (mode: ThemeMode) => void): () => void {
  const listener = (event: Event): void => handler((event as CustomEvent<ThemeMode>).detail)
  window.addEventListener(THEME_CHANGED_EVENT, listener)
  return () => window.removeEventListener(THEME_CHANGED_EVENT, listener)
}

export function applyDensity(mode: DensityMode): void {
  writePreference(DENSITY_KEY, mode)
  document.documentElement.dataset.density = mode
}

// 控制室档与紧凑档方向相反：面向 2–3 米观看距离，放大字号、提高对比、去掉装饰阴影。
export function applyDisplay(mode: DisplayMode): void {
  writePreference(DISPLAY_KEY, mode)
  document.documentElement.dataset.display = mode
}

// 在挂载前执行，避免暗色主题闪一帧白底
export function initAppearance(): void {
  applyTheme(currentTheme())
  applyDensity(currentDensity())
  applyDisplay(currentDisplay())
}

export interface ChartPalette {
  text: string
  muted: string
  split: string
  annotationBg: string
  annotationText: string
  zoom: {
    borderColor: string
    backgroundColor: string
    fillerColor: string
    dataBackground: { lineStyle: { color: string }; areaStyle: { color: string } }
    selectedDataBackground: { lineStyle: { color: string }; areaStyle: { color: string } }
    handleStyle: { color: string; borderColor: string }
    moveHandleStyle: { color: string }
  }
}

// ECharts 用 canvas 绘制，不继承 CSS 变量，暗色下必须显式换色，否则图例是深灰、缩放条是白条。
export function chartPalette(): ChartPalette {
  if (currentTheme() === 'dark') {
    return {
      text: '#a9b8cc',
      muted: '#9baac0',
      split: '#273344',
      annotationBg: 'rgba(22,30,43,0.9)',
      annotationText: '#a9b8cc',
      zoom: {
        borderColor: '#36465c',
        backgroundColor: '#1b2534',
        fillerColor: 'rgba(99,230,190,0.14)',
        dataBackground: { lineStyle: { color: '#3a4a60' }, areaStyle: { color: '#243247' } },
        selectedDataBackground: { lineStyle: { color: '#63e6be' }, areaStyle: { color: '#1f3b3a' } },
        handleStyle: { color: '#161e2b', borderColor: '#63e6be' },
        moveHandleStyle: { color: '#4a5c74' }
      }
    }
  }
  return {
    text: '#5b6b82',
    muted: '#586a80',
    split: '#edf1f7',
    annotationBg: 'rgba(255,255,255,0.9)',
    annotationText: '#606266',
    zoom: {
      borderColor: '#e3e9f2',
      backgroundColor: '#f7fafd',
      fillerColor: 'rgba(22,104,220,0.10)',
      dataBackground: { lineStyle: { color: '#cdd9e8' }, areaStyle: { color: '#eaf0f8' } },
      selectedDataBackground: { lineStyle: { color: '#8fb4e8' }, areaStyle: { color: '#dbe8f8' } },
      handleStyle: { color: '#fff', borderColor: '#1668dc' },
      moveHandleStyle: { color: '#cbd8e8' }
    }
  }
}
