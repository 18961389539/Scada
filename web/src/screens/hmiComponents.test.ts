import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'
import {
  compareHmiVersions, createHmiComponentNode, effectiveHmiParams, hmiComponentName, hmiComponentNodeText,
  interpolateHmiText, resolveHmiBindings, resolveHmiTheme, validateHmiComponentNode,
  type HmiComponentManifest, type HmiComponentPackageView
} from './hmiComponents'
import type { TagValue } from '../types'

const manifest = JSON.parse(readFileSync(resolve(process.cwd(), '../samples/hmi-components/custom-dashboard/manifest.json'), 'utf8')) as HmiComponentManifest
const pkg: HmiComponentPackageView = {
  id: manifest.id, version: manifest.version, manifestSha256: 'abc', signatureSha256: 'def',
  signatureVerified: true, active: true, installedTs: 1, manifest
}

describe('HMI component manifest runtime', () => {
  it('creates a configured node with defaults, bindings and localized title template', () => {
    const node = createHmiComponentNode(pkg, 12, 34)
    expect(node.type).toBe('component')
    expect([node.x, node.y, node.width, node.height]).toEqual([12, 34, 420, 280])
    expect(node.text).toBe('{{i18n.name}}')
    expect(node.componentKey).toBe('example.custom-dashboard')
    expect(node.componentVersion).toBeNull()
    expect(node.componentBindings).toEqual([{ key: 'primary', tagId: null }, { key: 'reference', tagId: null }])
    expect(node.componentParams).toMatchObject({ title: '锅炉运行监盘', decimals: 1, showQuality: true, density: 'comfortable' })
    expect(hmiComponentNodeText(node, manifest, 'en-US')).toBe('Custom dashboard')
    expect(effectiveHmiParams({ ...node, componentParams: { title: '自定义' } }, manifest).title).toBe('自定义')
  })

  it('validates required bindings, tag data types and parameter ranges', () => {
    const node = createHmiComponentNode(pkg)
    const baseline = validateHmiComponentNode(node, manifest)
    expect(baseline).toContainEqual(expect.objectContaining({ field: 'binding-primary' }))

    const tags = new Map<number, { id: number; dataType: string }>([
      [1, { id: 1, dataType: 'Float' }],
      [2, { id: 2, dataType: 'String' }]
    ])
    node.componentBindings = [{ key: 'primary', tagId: 1 }]
    expect(validateHmiComponentNode(node, manifest, tags)).toEqual([])

    node.componentBindings = [{ key: 'primary', tagId: 2 }]
    node.componentParams = { title: '', decimals: 9, unknown: 1 }
    const issues = validateHmiComponentNode(node, manifest, tags)
    expect(issues.some(issue => issue.field === 'binding-primary' && issue.message.includes('String'))).toBe(true)
    expect(issues.some(issue => issue.field === 'param-decimals')).toBe(true)
    expect(issues.some(issue => issue.field === 'param-title')).toBe(true)
    expect(issues.some(issue => issue.field === 'param-unknown')).toBe(true)
  })

  it('merges host, manifest and selected themes without mutating the host palette', () => {
    const node = createHmiComponentNode(pkg)
    const dark = resolveHmiTheme(manifest, node, 'dark')
    expect(dark.surface).toBe('#0f172a')
    const light = resolveHmiTheme(manifest, { ...node, componentTheme: 'light' }, 'dark')
    expect(light.surface).toBe('#ffffff')
    expect(light.accent).toBe('#2563eb')
    const highContrast = resolveHmiTheme(manifest, { ...node, componentTheme: 'highContrast' }, 'light')
    expect(highContrast.surface).toBe('#000000')
    expect(highContrast.accent).toBe('#ffff00')
    expect(dark.surface).toBe('#0f172a')
  })

  it('localizes text and interpolates params, bindings and theme tokens', () => {
    const node = createHmiComponentNode(pkg)
    node.componentParams = { title: 'Pump A', decimals: 2 }
    node.componentBindings = [{ key: 'primary', tagId: 7 }]
    const values: Record<number, TagValue> = {
      7: { tagId: 7, value: 42.3456, quality: 'Good', ts: 1_700_000_000_000 }
    }
    const meta = { 7: { name: 'Pressure', unit: 'bar' } }
    expect(hmiComponentName(manifest, 'en-US')).toBe('Custom dashboard')
    expect(interpolateHmiText('{{params.title}} · {{binding.primary.value}} {{binding.primary.unit}} · {{theme.accent}}',
      manifest, node, values, meta, 'en-US', 'dark')).toBe('Pump A · 42.35 bar · #63e6be')
    const bindings = resolveHmiBindings(node, manifest, values, meta)
    expect(bindings.primary).toMatchObject({ good: true, unit: 'bar', tagId: 7 })
    expect(resolveHmiBindings(node, manifest, { 7: { ...values[7]!, quality: 'Bad' } }, meta).primary.good).toBe(false)
  })

  it('compares package versions using numeric segments and prerelease ordering', () => {
    expect(compareHmiVersions('1.0.0', '1.1.0')).toBeLessThan(0)
    expect(compareHmiVersions('1.1.0', '1.1.0')).toBe(0)
    expect(compareHmiVersions('1.1.0-beta', '1.1.0')).toBeLessThan(0)
    expect(compareHmiVersions('2.0', '1.9.9')).toBeGreaterThan(0)
  })
})
