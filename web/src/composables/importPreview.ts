import { ElMessageBox } from 'element-plus'
import { tr } from '../i18n'
import type { ExcelImportPreview } from '../types'

export function importPreviewSummary(preview: ExcelImportPreview): string {
  return tr('importPreview.summary', [preview.created, preview.updated, preview.skipped, preview.conflicts])
}

function importPreviewDetails(preview: ExcelImportPreview): string {
  const changes = preview.changes ?? []
  const deviceChanges = preview.deviceChanges ?? []
  const impacts = preview.impacts ?? []
  const samples = preview.samples ?? []
  const lines: string[] = []
  if (changes.length || deviceChanges.length) {
    lines.push('', tr('importPreview.diff', [changes.length + deviceChanges.length]))
    for (const change of changes.slice(0, 20)) {
      const fields = change.fields
        .map(field => `${field.field} ${field.before ?? '∅'}→${field.after ?? '∅'}${field.readOnlyToWritable ? tr('importPreview.readOnlyToWritable') : ''}`)
        .join('；')
      lines.push(tr('importPreview.diffRow', [change.row, change.device, change.name, fields]))
    }
    for (const device of deviceChanges) {
      lines.push(tr('importPreview.deviceDiff', [device.device, device.field, device.before ?? '∅', device.after ?? '∅']))
    }
    if (changes.length > 20) lines.push('…')
  }
  if (impacts.length) {
    lines.push('', tr('importPreview.impacts', [impacts.length]))
    for (const impact of impacts.slice(0, 12)) lines.push(tr('importPreview.impactLine', [impact.tagName, impact.name, impact.detail]))
    if (impacts.length > 12) lines.push('…')
  }
  if (samples.length) {
    lines.push('', tr('importPreview.samples', [samples.length]))
    for (const sample of samples.slice(0, 12)) {
      lines.push(tr('importPreview.sampleLine', [
        sample.row, sample.name, sample.rawValue, sample.convertedValue,
        sample.unit ? ` ${sample.unit}` : '', sample.writeBack
      ]))
    }
    if (samples.length > 12) lines.push('…')
  }
  return lines.join('\n')
}

export async function confirmExcelImportPreview(preview: ExcelImportPreview, title: string): Promise<boolean> {
  const errors = preview.errors.length
    ? `\n${tr('importPreview.errors', [preview.errors.length])}\n${preview.errors.join('\n')}`
    : ''
  const warnings = preview.warnings.length ? `\n${preview.warnings.join('\n')}` : ''
  const details = importPreviewDetails(preview)
  const body = `${importPreviewSummary(preview)}\n${tr('importPreview.impact')}${warnings}${errors}${details}`
  if (!preview.canApply) {
    await ElMessageBox.alert(body || tr('importPreview.noChanges'), title, {
      type: 'warning',
      confirmButtonText: tr('importPreview.cancel')
    })
    return false
  }
  try {
    await ElMessageBox.confirm(body, title, {
      type: 'warning',
      confirmButtonText: tr('importPreview.confirm'),
      cancelButtonText: tr('importPreview.cancel')
    })
    return true
  } catch {
    return false
  }
}
