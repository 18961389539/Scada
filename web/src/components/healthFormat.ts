import { tr } from '../i18n'
import { formatBytes, formatTime } from '../utils'
import type { SystemHealthMetric } from '../api/systemHealth'

function compact(value: number, digits = 1): string {
  if (!Number.isFinite(value)) return '—'
  const rounded = Number(value.toFixed(digits))
  return Number.isInteger(rounded) ? String(rounded) : String(rounded)
}

export function formatHealthDuration(seconds: number): string {
  const total = Math.max(0, Math.round(seconds))
  if (total < 60) return tr('healthCenter.units.sec', [total])
  if (total < 3600) return tr('healthCenter.units.minSec', [Math.floor(total / 60), total % 60])
  if (total < 86400) return tr('healthCenter.units.hourMin', [Math.floor(total / 3600), Math.floor((total % 3600) / 60)])
  return tr('healthCenter.units.dayHour', [Math.floor(total / 86400), Math.floor((total % 86400) / 3600)])
}

export function formatHealthMetric(metric: SystemHealthMetric): string {
  const value = metric.value
  switch (metric.kind) {
    case 'bytes':
      return value == null ? '—' : formatBytes(value)
    case 'percent':
      return value == null ? '—' : `${compact(value)}%`
    case 'timestamp':
      return value == null ? '—' : formatTime(value)
    case 'milliseconds':
      return value == null ? '—' : tr('healthCenter.units.ms', [compact(value)])
    case 'seconds':
      return value == null ? '—' : formatHealthDuration(value)
    case 'ratio':
      return `${compact(value ?? 0)} / ${compact(metric.secondaryValue ?? 0)}`
    case 'text':
      return metric.text?.trim() ? metric.text : '—'
    case 'number':
      return value == null ? '—' : value.toLocaleString(undefined, { maximumFractionDigits: 1 })
    default:
      return value == null ? metric.text ?? '—' : compact(value)
  }
}

export function healthStatusTagType(status?: string | null): 'success' | 'warning' | 'danger' | 'info' {
  if (status === 'ok') return 'success'
  if (status === 'warning') return 'warning'
  if (status === 'error' || status === 'timeout') return 'danger'
  return 'info'
}

export function healthStatusLabel(status?: string | null): string {
  const key = status && ['ok', 'warning', 'error', 'timeout'].includes(status) ? status : 'unknown'
  return tr(`healthCenter.status.${key}`)
}

export function healthModuleLabel(module: string): string {
  return tr(`healthCenter.modules.${module}`)
}

export function healthMetricLabel(key: string): string {
  return tr(`healthCenter.metrics.${key}`)
}