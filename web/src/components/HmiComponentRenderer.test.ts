import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { nextTick } from 'vue'
import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import HmiComponentRenderer from './HmiComponentRenderer'
import { createHmiComponentNode, type HmiComponentManifest, type HmiComponentPackageView } from '../screens/hmiComponents'
import type { TagValue } from '../types'

const manifest = JSON.parse(readFileSync(resolve(process.cwd(), '../samples/hmi-components/custom-dashboard/manifest.json'), 'utf8')) as HmiComponentManifest
const pkg: HmiComponentPackageView = {
  id: manifest.id, version: manifest.version, manifestSha256: 'abc', signatureVerified: true,
  active: true, installedTs: 1, manifest, signatureSha256: null
}
const good: TagValue = { tagId: 11, value: 42.345, quality: 'Good', ts: Date.now() }

describe('HmiComponentRenderer', () => {
  it('renders declarative primitives with live values, units, quality and locale-aware labels', () => {
    const node = createHmiComponentNode(pkg)
    node.componentParams = { title: 'Demo dashboard', decimals: 1 }
    node.componentBindings = [{ key: 'primary', tagId: 11 }, { key: 'reference', tagId: 12 }]
    const wrapper = mount(HmiComponentRenderer, {
      props: {
        manifest, node, locale: 'en-US', themeMode: 'dark',
        values: { 11: good, 12: { ...good, tagId: 12, value: 7 } },
        tagMeta: { 11: { name: 'Pressure', unit: 'bar' }, 12: { name: 'Ref', unit: 'bar' } }
      }
    })
    expect(wrapper.find('[data-hmi-component="example.custom-dashboard"]').exists()).toBe(true)
    expect(wrapper.find('[data-hmi-component-version="1.0.0"]').exists()).toBe(true)
    expect(wrapper.text()).toContain('Demo dashboard')
    expect(wrapper.text()).toContain('Primary metric')
    expect(wrapper.text()).toContain('Realtime')
    expect(wrapper.find('[data-hmi-primitive="value"]').text()).toContain('42.3 bar · Good')
    expect(wrapper.emitted('lifecycle')?.flat().map(item => item.phase)).toContain('mounted')
    expect(wrapper.emitted('lifecycle')?.flat().map(item => item.phase)).toContain('subscription-start')
  })

  it('shows placeholders for missing or bad-quality values and tracks theme changes', async () => {
    const node = createHmiComponentNode(pkg)
    node.componentBindings = [{ key: 'primary', tagId: 1 }]
    const wrapper = mount(HmiComponentRenderer, {
      props: {
        manifest, node, locale: 'zh-CN', themeMode: 'dark',
        values: { 1: { tagId: 1, value: 1, quality: 'Uncertain', ts: Date.now() } },
        tagMeta: { 1: { name: 'Tag', unit: '' } }
      }
    })
    expect(wrapper.find('[data-hmi-primitive="value"]').text()).toBe('--')
    await wrapper.setProps({ themeMode: 'light' })
    await nextTick()
    expect(wrapper.find('[data-hmi-component]').attributes('data-hmi-theme')).toBe('light')
    expect(wrapper.emitted('lifecycle')?.flat().map(item => item.phase)).toContain('theme-changed')
    wrapper.unmount()
  })
})
