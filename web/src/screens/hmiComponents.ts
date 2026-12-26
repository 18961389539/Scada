import type { ScreenNode, ScreenBinding } from './model'
import { createNode } from './model'
import type { TagValue } from '../types'
import { tr } from '../i18n'

export const HMI_COMPONENT_SDK_VERSION = 1
export interface HmiComponentLifecycleEvent { key: string; version: string; phase: string; ts: number }
const lifecycleLog: HmiComponentLifecycleEvent[] = []
export function recordHmiComponentLifecycle(event: HmiComponentLifecycleEvent): void {
  lifecycleLog.push(event)
  if (lifecycleLog.length > 200) lifecycleLog.shift()
}
export function hmiComponentLifecycleLog(): readonly HmiComponentLifecycleEvent[] { return lifecycleLog }

export interface HmiComponentSize { defaultWidth: number; defaultHeight: number; minWidth: number; minHeight: number }
export interface HmiComponentParamDefinition {
  key: string; type: 'string' | 'number' | 'boolean' | 'color' | 'enum'; label: string; description?: string | null
  required: boolean; default?: string | number | boolean | null; options?: string[] | null
  min?: number | null; max?: number | null; minLength?: number | null; maxLength?: number | null; pattern?: string | null
}
export interface HmiComponentBindingDefinition {
  key: string; type: 'tag'; label: string; required: boolean; dataTypes?: string[] | null
}
export interface HmiComponentViewNode {
  type: 'stack' | 'row' | 'text' | 'value' | 'bar' | 'badge' | 'divider'
  text?: string | null; binding?: string | null; tone?: string | null; variant?: string | null
  align?: string | null; justify?: string | null; gap?: number | null; padding?: number | null
  background?: string | null; border?: string | null; color?: string | null; radius?: number | null
  min?: number | null; max?: number | null; decimals?: number | null; precisionParam?: string | null
  showUnit?: boolean | null; showQuality?: boolean | null; children?: HmiComponentViewNode[] | null
}
export interface HmiComponentManifest {
  schemaVersion: number; packageKind: 'hmi-component'; id: string; version: string; sdkVersion: number
  minimumHostVersion: string; maximumHostVersion?: string | null; name: string; description: string
  category: string; kind: string; size: HmiComponentSize; params: HmiComponentParamDefinition[]
  bindings: HmiComponentBindingDefinition[]; permissions: string[]
  subscription: { mode: string; throttleMs: number }
  lifecycle: { mount: string; update: string; unmount: string; pauseWhenHidden: boolean }
  view: HmiComponentViewNode
  i18n?: Record<string, Record<string, string>> | null
  themes?: Record<string, Record<string, string>> | null
}
export interface HmiComponentPackageView {
  id: string; version: string; manifestSha256: string; signatureSha256?: string | null
  signatureVerified: boolean; active: boolean; installedTs: number; manifest: HmiComponentManifest
}
export interface HmiComponentLifecycleEntry {
  componentKey: string; activeVersion?: string | null; previousVersion?: string | null; enabled: boolean; status: string
  installedVersions: { version: string; manifestSha256: string; signatureSha256?: string | null; signatureVerified: boolean; installedTs: number }[]
  lastError?: string | null; updatedTs: number
}
export interface HmiComponentIssue { code: string; message: string; nodeId?: string | null }
export interface HmiComponentPrecheckResult {
  ok: boolean; manifest?: HmiComponentManifest | null; manifestSha256?: string | null
  signatureVerified: boolean; issues: HmiComponentIssue[]
}
export interface HmiComponentOperationResult {
  ok: boolean; action: string; componentKey: string; activeVersion?: string | null; previousVersion?: string | null
  message: string; issues: HmiComponentIssue[]; lifecycle?: HmiComponentLifecycleEntry | null; package?: HmiComponentPackageView | null
}
export interface HmiComponentCatalogSnapshot {
  capturedTs: number; root: string; requireSignature: boolean
  packages: HmiComponentPackageView[]; lifecycle: HmiComponentLifecycleEntry[]
}

export function hmiComponentText(manifest: HmiComponentManifest, locale: string, key: string, fallback = ''): string {
  const exact = manifest.i18n?.[locale]?.[key]
  if (exact) return exact
  const language = locale.split('-')[0]
  const languageMatch = manifest.i18n && Object.entries(manifest.i18n).find(([code]) => code.split('-')[0] === language)?.[1]?.[key]
  if (languageMatch) return languageMatch
  return manifest.i18n?.['zh-CN']?.[key] ?? manifest.i18n?.['en-US']?.[key] ?? fallback
}

export function hmiComponentName(manifest: HmiComponentManifest, locale: string): string {
  return hmiComponentText(manifest, locale, 'name', manifest.name)
}

export function hmiComponentDescription(manifest: HmiComponentManifest, locale: string): string {
  return hmiComponentText(manifest, locale, 'description', manifest.description)
}

export function hmiParamLabel(manifest: HmiComponentManifest, param: HmiComponentParamDefinition, locale: string): string {
  return hmiComponentText(manifest, locale, `param.${param.key}.label`, param.label || param.key)
}

export function hmiBindingLabel(manifest: HmiComponentManifest, binding: HmiComponentBindingDefinition, locale: string): string {
  return hmiComponentText(manifest, locale, `binding.${binding.key}.label`, binding.label || binding.key)
}

export function hmiDefaults(manifest: HmiComponentManifest): Record<string, string | number | boolean> {
  const out: Record<string, string | number | boolean> = {}
  for (const param of manifest.params) {
    if (param.default != null && ['string', 'number', 'boolean'].includes(typeof param.default)) out[param.key] = param.default as string | number | boolean
  }
  return out
}

export function createHmiComponentNode(pkg: HmiComponentPackageView, x = 80, y = 80): ScreenNode {
  const manifest = pkg.manifest
  const node = createNode('component', x, y)
  const width = Math.max(manifest.size.minWidth, manifest.size.defaultWidth)
  const height = Math.max(manifest.size.minHeight, manifest.size.defaultHeight)
  return {
    ...node, width, height, text: '{{i18n.name}}',
    componentKey: manifest.id, componentVersion: null, componentTheme: null,
    componentBindings: manifest.bindings.map(binding => ({ key: binding.key, tagId: null })),
    componentParams: hmiDefaults(manifest)
  }
}

// 组件包版本只允许 2～4 段数字和可选预发布后缀；与后端 HmiComponentVersions 的排序语义保持一致。
export function compareHmiVersions(left: string | null | undefined, right: string | null | undefined): number {
  if (!left && !right) return 0
  if (!left) return -1
  if (!right) return 1
  const parse = (value: string) => {
    const [core, prerelease = ''] = value.trim().replace(/^v/i, '').split('-', 2)
    const numbers = core.split('.').map(part => Number.parseInt(part, 10))
    return { numbers: Array.from({ length: 4 }, (_, index) => Number.isFinite(numbers[index]) ? numbers[index]! : 0), prerelease }
  }
  const a = parse(left), b = parse(right)
  for (let index = 0; index < 4; index++) if (a.numbers[index] !== b.numbers[index]) return a.numbers[index]! < b.numbers[index]! ? -1 : 1
  if (a.prerelease === b.prerelease) return 0
  if (!a.prerelease) return 1
  if (!b.prerelease) return -1
  const leftParts = a.prerelease.split('.'), rightParts = b.prerelease.split('.')
  for (let index = 0; index < Math.min(leftParts.length, rightParts.length); index++) {
    if (leftParts[index] === rightParts[index]) continue
    const leftNumber = /^\d+$/.test(leftParts[index]!), rightNumber = /^\d+$/.test(rightParts[index]!)
    if (leftNumber && rightNumber) return Number(leftParts[index]) < Number(rightParts[index]) ? -1 : 1
    if (leftNumber !== rightNumber) return leftNumber ? -1 : 1
    return leftParts[index]! < rightParts[index]! ? -1 : 1
  }
  return leftParts.length < rightParts.length ? -1 : 1
}

export function effectiveHmiParams(node: ScreenNode, manifest: HmiComponentManifest): Record<string, string | number | boolean> {
  const params = { ...hmiDefaults(manifest) }
  for (const [key, value] of Object.entries(node.componentParams ?? {})) {
    if (value != null && ['string', 'number', 'boolean'].includes(typeof value)) params[key] = value
  }
  return params
}

export function hmiBindingMap(node: ScreenNode): Map<string, number> {
  const map = new Map<string, number>()
  for (const binding of node.componentBindings ?? []) if (binding?.key && binding.tagId != null) map.set(binding.key, binding.tagId)
  return map
}

export interface HmiComponentValidationIssue { field: string; message: string }

export interface HmiComponentValidationTag { id: number; dataType?: string | null }

export function validateHmiComponentNode(node: ScreenNode, manifest: HmiComponentManifest, tags?: ReadonlyMap<number, HmiComponentValidationTag>): HmiComponentValidationIssue[] {
  const issues: HmiComponentValidationIssue[] = []
  const params = effectiveHmiParams(node, manifest)
  for (const param of manifest.params) {
    const value = params[param.key]
    if (value == null) { if (param.required) issues.push({ field: `param-${param.key}`, message: tr('hmiComponent.paramRequired', [hmiParamLabel(manifest, param, 'zh-CN')]) }); continue }
    if (param.type === 'string') {
      let patternOk = true
      if (typeof value === 'string' && param.pattern) {
        try { patternOk = new RegExp(param.pattern).test(value) } catch { patternOk = false }
      }
      if (typeof value !== 'string' || (param.minLength != null && value.length < param.minLength) || (param.maxLength != null && value.length > param.maxLength) || !patternOk)
        issues.push({ field: `param-${param.key}`, message: tr(patternOk ? 'hmiComponent.paramInvalid' : 'hmiComponent.paramPatternInvalid', [param.key]) })
    }
    if (param.type === 'number' && (typeof value !== 'number' || !Number.isFinite(value) || (param.min != null && value < param.min) || (param.max != null && value > param.max)))
      issues.push({ field: `param-${param.key}`, message: tr('hmiComponent.paramInvalid', [param.key]) })
    if (param.type === 'boolean' && typeof value !== 'boolean') issues.push({ field: `param-${param.key}`, message: tr('hmiComponent.paramInvalid', [param.key]) })
    if (param.type === 'enum' && (typeof value !== 'string' || !(param.options ?? []).includes(value))) issues.push({ field: `param-${param.key}`, message: tr('hmiComponent.paramInvalid', [param.key]) })
    if (param.type === 'color' && (typeof value !== 'string' || !/^#[0-9a-fA-F]{6}$/.test(value))) issues.push({ field: `param-${param.key}`, message: tr('hmiComponent.paramInvalid', [param.key]) })
  }
  const bindings = hmiBindingMap(node)
  for (const binding of manifest.bindings) {
    const tagId = bindings.get(binding.key)
    if (binding.required && tagId == null) issues.push({ field: `binding-${binding.key}`, message: tr('hmiComponent.bindingRequired', [hmiBindingLabel(manifest, binding, 'zh-CN')]) })
    if (tagId != null && tags) {
      const tag = tags.get(tagId)
      if (!tag) issues.push({ field: `binding-${binding.key}`, message: tr('hmiComponent.bindingTagMissing', [tagId]) })
      else if (binding.dataTypes?.length && tag.dataType && !binding.dataTypes.includes(tag.dataType))
        issues.push({ field: `binding-${binding.key}`, message: tr('hmiComponent.bindingDataType', [tag.dataType, binding.dataTypes.join(', ')]) })
    }
  }
  const declaredParams = new Set(manifest.params.map(p => p.key))
  for (const key of Object.keys(node.componentParams ?? {})) if (!declaredParams.has(key)) issues.push({ field: `param-${key}`, message: tr('hmiComponent.paramUnknown', [key]) })
  const declaredBindings = new Set(manifest.bindings.map(b => b.key))
  for (const binding of node.componentBindings ?? []) if (binding?.key && !declaredBindings.has(binding.key)) issues.push({ field: `binding-${binding.key}`, message: tr('hmiComponent.bindingUnknown', [binding.key]) })
  return issues
}

export function hmiComponentBindingEntries(node: ScreenNode): ScreenBinding[] {
  return (node.componentBindings ?? []).filter((binding): binding is ScreenBinding => binding != null && typeof binding.key === 'string')
}

export interface HmiThemeTokens { surface: string; surfaceAlt: string; border: string; text: string; muted: string; accent: string; success: string; warning: string; danger: string }

const baseThemes: Record<string, HmiThemeTokens> = {
  dark: { surface: '#0f172a', surfaceAlt: '#1e293b', border: '#334155', text: '#e5effa', muted: '#9fb3c8', accent: '#63e6be', success: '#34d399', warning: '#f59f00', danger: '#e03131' },
  light: { surface: '#ffffff', surfaceAlt: '#f4f7fb', border: '#d7e0ec', text: '#1f2937', muted: '#64748b', accent: '#2563eb', success: '#16a34a', warning: '#d97706', danger: '#dc2626' }
}

export function resolveHmiTheme(manifest: HmiComponentManifest, node: ScreenNode, themeMode: 'light' | 'dark'): HmiThemeTokens {
  const name = node.componentTheme?.trim() || themeMode
  const baseMode = name === 'light' || name === 'dark' ? name : themeMode
  const base = { ...(baseThemes[baseMode] ?? baseThemes.dark) }
  const manifestTokens = manifest.themes?.[name] ?? manifest.themes?.[baseMode] ?? manifest.themes?.default ?? {}
  return { ...base, ...manifestTokens } as HmiThemeTokens
}

export interface HmiResolvedBinding { key: string; tagId: number | null; value?: TagValue; unit: string; good: boolean; valueText: string }

export function resolveHmiBindings(
  node: ScreenNode, manifest: HmiComponentManifest, values: Record<number, TagValue>, tagMeta: Record<number, { name: string; unit: string }>
): Record<string, HmiResolvedBinding> {
  const map = hmiBindingMap(node)
  const decimalsParam = manifest.view.decimals
  const out: Record<string, HmiResolvedBinding> = {}
  for (const binding of manifest.bindings) {
    const tagId = map.get(binding.key) ?? null
    const sample = tagId != null ? values[tagId] : undefined
    const good = !!sample && sample.quality === 'Good' && Number.isFinite(sample.value)
    const unit = tagId != null ? tagMeta[tagId]?.unit ?? '' : ''
    out[binding.key] = {
      key: binding.key, tagId, value: sample, unit, good,
      valueText: sample == null ? '--' : good ? sample.value.toFixed(decimalsParam ?? 2) : '--'
    }
  }
  return out
}

export function resolveHmiColor(value: string | null | undefined, fallback: string, tokens: HmiThemeTokens): string {
  if (!value) return fallback
  if (value.startsWith('theme.')) return (tokens as unknown as Record<string, string>)[value.slice(6)] ?? fallback
  if (value === 'accent' || value === 'success' || value === 'warning' || value === 'danger' || value === 'muted' || value === 'text') return tokens[value]
  return /^#[0-9a-fA-F]{6}([0-9a-fA-F]{2})?$/.test(value) ? value : fallback
}

export function interpolateHmiText(
  template: string | null | undefined, manifest: HmiComponentManifest, node: ScreenNode, values: Record<number, TagValue>,
  tagMeta: Record<number, { name: string; unit: string }>, locale: string, themeMode: 'light' | 'dark'
): string {
  if (!template) return ''
  const params = effectiveHmiParams(node, manifest)
  const bindings = resolveHmiBindings(node, manifest, values, tagMeta)
  const tokens = resolveHmiTheme(manifest, node, themeMode)
  return template.replace(/\{\{([^{}]{1,120})\}\}/g, (raw, tokenRaw: string) => {
    const token = tokenRaw.trim()
    if (token.startsWith('params.')) {
      const value = params[token.slice(7)]
      return value == null ? '' : String(value)
    }
    if (token.startsWith('binding.')) {
      const [, key, field] = token.split('.')
      const binding = bindings[key]
      if (!binding) return ''
      if (field === 'value') return binding.valueText
      if (field === 'unit') return binding.unit
      if (field === 'quality') return binding.value?.quality ?? 'Unavailable'
      if (field === 'text') return binding.value?.text ?? ''
      if (field === 'ts') return binding.value?.ts ? new Date(binding.value.ts).toLocaleString(locale) : ''
      return ''
    }
    if (token.startsWith('i18n.')) return hmiComponentText(manifest, locale, token.slice(5), raw)
    if (token.startsWith('theme.')) return (tokens as unknown as Record<string, string>)[token.slice(6)] ?? ''
    return raw
  })
}

export function hmiComponentNodeText(
  node: ScreenNode, manifest: HmiComponentManifest, locale: string,
  values: Record<number, TagValue> = {}, tagMeta: Record<number, { name: string; unit: string }> = {},
  themeMode: 'light' | 'dark' = 'dark'
): string {
  const template = node.text?.trim() || '{{i18n.name}}'
  return interpolateHmiText(template, manifest, node, values, tagMeta, locale, themeMode) || hmiComponentName(manifest, locale)
}
