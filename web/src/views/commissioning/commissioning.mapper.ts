import { tr } from '../../i18n'
import { formatTime } from '../../utils'
import type { TagType } from './commissioning.types'

export function optNum(value: number | string | null | undefined): number | null {
  if (value == null || value === '') return null
  const parsed = Number(value)
  return Number.isNaN(parsed) ? null : parsed
}

export function n(value: number | string | null | undefined): number {
  return optNum(value) ?? 0
}

export function ts(value: number | string | null | undefined): string {
  const parsed = optNum(value)
  return parsed == null ? '-' : formatTime(parsed)
}

export function valText(value: number | string | null | undefined): string {
  if (value == null || value === '') return '-'
  const parsed = Number(value)
  if (Number.isNaN(parsed)) return String(value)
  return Number.isInteger(parsed) ? String(parsed) : String(Number(parsed.toFixed(4)))
}

export function fmtMs(value: number | string | null | undefined): string {
  const parsed = optNum(value)
  return parsed == null ? '-' : `${Math.round(parsed).toLocaleString()} ms`
}

export function fmtPct(value: number | string | null | undefined): string {
  const parsed = optNum(value)
  return parsed == null ? '-' : `${(parsed * 100).toFixed(1)}%`
}

export function entriesOf(obj: Record<string, number | string> | null | undefined): [string, string][] {
  if (!obj) return []
  return Object.entries(obj).map(([key, value]) => [
    key,
    typeof value === 'number' ? String(Number(value.toFixed(3))) : String(value)
  ])
}

export function camel(value: string): string {
  return value.replace(/-(\w)/g, (_, char: string) => char.toUpperCase())
}

export function catLabel(key?: string): string {
  return key ? tr(`commissioning.cat.${key}`) : '-'
}

export function catDesc(key?: string): string {
  return key ? tr(`commissioning.catDesc.${key}`) : ''
}

export function sessionStatusText(status?: string): string {
  return status ? tr(`commissioning.sessionStatus.${camel(status)}`) : '-'
}

export function taskStatusText(status?: string): string {
  return status ? tr(`commissioning.taskStatus.${camel(status)}`) : '-'
}

export function verificationText(status?: string): string {
  return status ? tr(`commissioning.pointVerification.${camel(status)}`) : '-'
}

export function mappingText(status?: string): string {
  if (status === 'unmapped') return tr('commissioning.points.mappingUnmapped')
  if (status === 'mapped') return tr('commissioning.points.mappingMapped')
  return '-'
}

export function issueStatusText(status?: string): string {
  return status ? tr(`commissioning.issueStatus.${camel(status)}`) : '-'
}

export function reportResultText(result?: string): string {
  return result ? tr(`commissioning.reportResult.${camel(result)}`) : '-'
}

export function severityText(severity?: string): string {
  if (severity === 'error') return tr('commissioning.severity.error')
  if (severity === 'warning') return tr('commissioning.severity.warning')
  return tr('commissioning.severity.info')
}

export function manualResultText(result?: string): string {
  return result ? tr(`commissioning.manualResult.${camel(result)}`) : '-'
}

export function verifyResultText(result?: string): string {
  return result ? tr(`commissioning.verifyResult.${camel(result)}`) : '-'
}

export function importKindLabel(kind?: string): string {
  return kind ? tr(`commissioning.importKind.${kind}`) : '-'
}

export function phaseLabel(phase?: string | null): string {
  if (phase === 'fat') return tr('commissioning.acceptance.phaseFat')
  if (phase === 'sat') return tr('commissioning.acceptance.phaseSat')
  return '-'
}

export function sessionStatusTag(status?: string): TagType {
  if (status === 'monitoring') return 'success'
  if (status === 'stopped') return 'warning'
  return 'info'
}

export function taskStatusTag(status?: string): TagType {
  switch (status) {
    case 'passed': return 'success'
    case 'failed':
    case 'blocked': return 'danger'
    case 'warning': return 'warning'
    default: return 'info'
  }
}

export function verificationTag(status?: string): TagType {
  switch (status) {
    case 'verified': return 'success'
    case 'manually-confirmed': return 'primary'
    case 'unverified': return 'warning'
    case 'unmapped': return 'danger'
    default: return 'info'
  }
}

export function issueStatusTag(status?: string): TagType {
  switch (status) {
    case 'open':
    case 'reopened': return 'danger'
    case 'rectified': return 'warning'
    case 'verified': return 'success'
    default: return 'info'
  }
}

export function reportResultTag(result?: string): TagType {
  switch (result) {
    case 'pass': return 'success'
    case 'warning': return 'warning'
    case 'fail': return 'danger'
    default: return 'info'
  }
}

export function severityTag(severity?: string): TagType {
  if (severity === 'error') return 'danger'
  if (severity === 'warning') return 'warning'
  return 'info'
}

export function verifyResultTag(result?: string): TagType {
  if (result === 'passed') return 'success'
  if (result === 'failed') return 'danger'
  return 'info'
}

export function phaseTag(phase?: string | null): TagType {
  return phase === 'sat' ? 'success' : 'warning'
}
