import { computed, defineComponent, h, onBeforeUnmount, onMounted, watch, type PropType, type VNode } from 'vue'
import type { TagValue } from '../types'
import type { ScreenNode } from '../screens/model'
import {
  effectiveHmiParams, interpolateHmiText, resolveHmiBindings, resolveHmiColor, resolveHmiTheme,
  type HmiComponentManifest, type HmiComponentViewNode, type HmiResolvedBinding, type HmiThemeTokens
} from '../screens/hmiComponents'

type LifecyclePhase = 'mounted' | 'updated' | 'unmounted' | 'subscription-start' | 'subscription-release' | 'theme-changed' | 'locale-changed'

function alignValue(value: string | null | undefined, fallback: string): string {
  if (value === 'start') return 'flex-start'
  if (value === 'end') return 'flex-end'
  if (value === 'between') return 'space-between'
  return value === 'center' ? 'center' : fallback
}

function variantStyle(variant: string | null | undefined): Record<string, string | number> {
  switch (variant) {
    case 'title': return { fontSize: '16px', fontWeight: 700 }
    case 'metric': return { fontSize: '28px', fontWeight: 700, lineHeight: 1.1 }
    case 'caption': return { fontSize: '11px', letterSpacing: '.02em' }
    case 'small': return { fontSize: '11px' }
    default: return { fontSize: '13px' }
  }
}

export default defineComponent({
  name: 'HmiComponentRenderer',
  props: {
    manifest: { type: Object as PropType<HmiComponentManifest>, required: true },
    node: { type: Object as PropType<ScreenNode>, required: true },
    values: { type: Object as PropType<Record<number, TagValue>>, default: () => ({}) },
    tagMeta: { type: Object as PropType<Record<number, { name: string; unit: string }>>, default: () => ({}) },
    locale: { type: String, default: 'zh-CN' },
    themeMode: { type: String as PropType<'light' | 'dark'>, default: 'dark' },
    editing: { type: Boolean, default: false }
  },
  emits: { lifecycle: (_payload: { key: string; version: string; phase: LifecyclePhase; ts: number }) => true },
  setup(props, { emit }) {
    const tokens = computed(() => resolveHmiTheme(props.manifest, props.node, props.themeMode))
    const bindings = computed(() => resolveHmiBindings(props.node, props.manifest, props.values, props.tagMeta))
    const params = computed(() => effectiveHmiParams(props.node, props.manifest))
    const label = computed(() => interpolateHmiText(props.node.text || '{{i18n.name}}', props.manifest, props.node,
      props.values, props.tagMeta, props.locale, props.themeMode) || props.manifest.name)
    const emitLifecycle = (phase: LifecyclePhase) => emit('lifecycle', {
      key: props.manifest.id, version: props.manifest.version, phase, ts: Date.now()
    })
    onMounted(() => {
      emitLifecycle('mounted')
      if (props.manifest.bindings.length > 0 && props.manifest.lifecycle.mount === 'subscribe') emitLifecycle('subscription-start')
    })
    watch(() => [JSON.stringify(props.node.componentBindings), JSON.stringify(props.node.componentParams)], () => emitLifecycle('updated'))
    watch(() => [props.locale, props.themeMode], (value, previous) => {
      if (value[1] !== previous[1]) emitLifecycle('theme-changed')
      if (value[0] !== previous[0]) emitLifecycle('locale-changed')
      emitLifecycle('updated')
    })
    onBeforeUnmount(() => {
      emitLifecycle('unmounted')
      if (props.manifest.bindings.length > 0 && props.manifest.lifecycle.unmount === 'release') emitLifecycle('subscription-release')
    })

    const bindingFor = (node: HmiComponentViewNode): HmiResolvedBinding | undefined =>
      node.binding ? bindings.value[node.binding] : undefined
    const formatValue = (node: HmiComponentViewNode, binding: HmiResolvedBinding, t: HmiThemeTokens): string => {
      if (!binding.value || !binding.good) return '--'
      let decimals = node.decimals ?? 2
      if (node.precisionParam) {
        const value = params.value[node.precisionParam]
        if (typeof value === 'number' && Number.isFinite(value)) decimals = Math.max(0, Math.min(6, Math.round(value)))
      }
      const unit = node.showUnit === false ? '' : binding.unit
      const quality = node.showQuality ? ` · ${binding.value.quality}` : ''
      return `${binding.value.value.toFixed(decimals)}${unit ? ` ${unit}` : ''}${quality}`
    }
    const renderNode = (node: HmiComponentViewNode, t: HmiThemeTokens, key: string): VNode => {
      const tone = node.tone ? interpolateHmiText(node.tone, props.manifest, props.node, props.values, props.tagMeta, props.locale, props.themeMode).trim() : ''
      const baseColor = resolveHmiColor(node.color, tone ? resolveHmiColor(tone, t.text, t) : t.text, t)
      if (node.type === 'stack' || node.type === 'row') {
        const children = (node.children ?? []).map((child, index) => renderNode(child, t, `${key}-${index}`))
        return h('div', {
          key, 'data-hmi-primitive': node.type,
          style: {
            display: 'flex', flexDirection: node.type === 'row' ? 'row' : 'column',
            gap: `${Math.max(0, node.gap ?? 6)}px`, padding: `${Math.max(0, node.padding ?? 10)}px`,
            width: '100%', height: '100%', boxSizing: 'border-box', overflow: 'hidden',
            background: resolveHmiColor(node.background, t.surface, t),
            border: `1px solid ${resolveHmiColor(node.border, t.border, t)}`,
            borderRadius: `${Math.max(0, node.radius ?? 8)}px`, color: baseColor,
            alignItems: alignValue(node.align, 'stretch'), justifyContent: alignValue(node.justify, 'flex-start')
          }
        }, children.length ? children : [h('span', { style: { color: t.muted, fontSize: '11px' } }, label.value)])
      }
      if (node.type === 'divider') return h('div', { key, 'data-hmi-primitive': 'divider', style: { height: '1px', width: '100%', background: t.border, flex: '0 0 auto' } })
      if (node.type === 'badge') {
        const text = interpolateHmiText(node.text, props.manifest, props.node, props.values, props.tagMeta, props.locale, props.themeMode)
        return h('span', {
          key, 'data-hmi-primitive': 'badge',
          style: {
            alignSelf: 'flex-start', display: 'inline-flex', padding: '2px 8px', borderRadius: '999px',
            fontSize: '11px', fontWeight: 600, color: baseColor, background: t.surfaceAlt,
            border: `1px solid ${resolveHmiColor(node.border, t.border, t)}`
          }
        }, text || label.value)
      }
      if (node.type === 'value') {
        const binding = bindingFor(node)
        const text = binding ? formatValue(node, binding, t) : '--'
        return h('div', {
          key, 'data-hmi-primitive': 'value',
          style: { ...variantStyle(node.variant ?? 'metric'), color: binding?.good ? baseColor : t.muted, fontVariantNumeric: 'tabular-nums' }
        }, text)
      }
      if (node.type === 'bar') {
        const binding = bindingFor(node)
        const min = node.min ?? 0, max = node.max ?? 100
        const value = binding?.good ? binding.value?.value ?? min : min
        const ratio = max > min ? Math.max(0, Math.min(1, (value - min) / (max - min))) : 0
        return h('div', {
          key, 'data-hmi-primitive': 'bar',
          style: { width: '100%', height: '8px', borderRadius: '4px', background: t.surfaceAlt, overflow: 'hidden', flex: '0 0 auto' }
        }, [
          h('div', { style: { width: `${ratio * 100}%`, height: '100%', borderRadius: '4px', background: baseColor, transition: 'width .25s ease' } })
        ])
      }
      const text = interpolateHmiText(node.text, props.manifest, props.node, props.values, props.tagMeta, props.locale, props.themeMode)
      return h('div', {
        key, 'data-hmi-primitive': 'text',
        style: {
          ...variantStyle(node.variant), color: baseColor, whiteSpace: 'pre-wrap',
          textAlign: node.align === 'center' ? 'center' : node.align === 'end' ? 'right' : 'left', overflow: 'hidden'
        }
      }, text)
    }

    return () => h('div', {
      class: 'hmi-sdk-component', 'data-hmi-component': props.manifest.id,
      'data-hmi-component-version': props.manifest.version,
      'data-hmi-theme': props.node.componentTheme || props.themeMode,
      style: { width: '100%', height: '100%', overflow: 'hidden' },
      'aria-label': label.value
    }, [renderNode(props.manifest.view, tokens.value, 'root')])
  }
})
