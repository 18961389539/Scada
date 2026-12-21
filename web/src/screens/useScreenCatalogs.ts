import { computed, ref, type ComputedRef } from 'vue'
import { deviceApi, realtimeApi, tagApi } from '../api'
import { errorMessage } from '../api/http'
import { tr } from '../i18n'
import { useAuthStore } from '../stores/auth'
import type { Device, Tag } from '../types'
import { can, canGlobal } from '../access/policies'
import { canActOnDevice } from '../utils'
import type { ScreenNode } from './model'

// 设备目录是所有画面共享的只读数据：并发挂载共用同一次请求，短 TTL 容忍区域调整的延迟。
// 缓存按用户区分：同一浏览器切换账号后，不能复用上一个账号可见的设备集合。
let deviceCatalogCache: { key: string; at: number; promise: Promise<Device[]> } | null = null
const DEVICE_CATALOG_TTL_MS = 30_000
function deviceCatalog(key: string): Promise<Device[]> {
  const now = Date.now()
  if (!deviceCatalogCache || deviceCatalogCache.key !== key || now - deviceCatalogCache.at > DEVICE_CATALOG_TTL_MS) {
    const promise = deviceApi.list()
    deviceCatalogCache = { key, at: now, promise }
    promise.catch(() => { if (deviceCatalogCache?.promise === promise) deviceCatalogCache = null })
  }
  return deviceCatalogCache.promise
}

// 运行态测点/设备目录：控制权限判断依赖设备所属区域，故目录加载与权限判定放在一起。
export function useScreenCatalogs(ctx: { isDisposed: () => boolean; monitorMode: () => boolean; runtimeNodes: ComputedRef<ScreenNode[]> }) {
  const auth = useAuthStore()
  const devices = ref<Device[]>([])
  const deviceError = ref('')
  const tagsById = ref(new Map<number, Tag>())
  const tagCatalog = ref<'pending' | 'ready' | 'failed'>('pending')
  const tagError = ref('')
  const freshnessById = ref(new Map<number, number>())
  const freshnessError = ref('')

  function canControlBoundTag(tagId?: number | null): boolean {
    if (ctx.monitorMode()) return false
    if (!can(auth.user, 'Control')) return false
    if (tagId == null) return false
    const tag = tagsById.value.get(tagId)
    if (!tag) return false
    // 写点被改为只读或不再是物理测点后，运行端直接禁用入口，不再发起必然被服务端拒绝的失效操作。
    if (!tag.writable || tag.kind !== 'Physical') return false
    if (tag.areaId != null) return can(auth.user, 'Control', tag.areaId)
    if (tag.deviceId != null) return canActOnDevice(auth.user, 'Control', devices.value, tag.deviceId)
    return canGlobal(auth.user, 'Control')
  }

  const needsDeviceCatalog = computed(() => ctx.runtimeNodes.value.some(node => [node.action.type === 'command' ? node.action.tagId : null, ...(node.commands ?? []).map(command => command.tagId)].some(tagId => {
    const tag = tagId == null ? undefined : tagsById.value.get(tagId)
    return !!tag && tag.areaId == null && tag.deviceId != null
  })))
  // 画面内表格/告警列表需要测点名称与单位。
  const tagMeta = computed(() => {
    const meta: Record<number, { name: string; unit: string }> = {}
    for (const tag of tagsById.value.values()) meta[tag.id] = { name: tag.name, unit: tag.unit ?? '' }
    return meta
  })
  const sampleMaxAge = computed(() => {
    const ages: Record<number, number> = {}
    for (const tag of tagsById.value.values()) {
      const staleAfterMs = freshnessById.value.get(tag.id)
      if (staleAfterMs != null) ages[tag.id] = staleAfterMs
    }
    return ages
  })

  function catalogTagIds(): number[] {
    const ids = new Set<number>()
    const add = (id?: number | null) => { if (typeof id === 'number' && Number.isInteger(id) && id > 0) ids.add(id) }
    for (const node of ctx.runtimeNodes.value) {
      add(node.tagId); add(node.alarmTagId); add(node.action?.tagId); add(node.animation?.tagId)
      node.tags?.forEach(add)
      node.bindings?.forEach(binding => add(binding.tagId))
      node.commands?.forEach(command => add(command.tagId))
    }
    return [...ids]
  }

  async function loadFreshness(tags: Tag[]): Promise<void> {
    if (!tags.length) { freshnessById.value = new Map(); freshnessError.value = ''; return }
    try {
      const rows = []
      for (let offset = 0; offset < tags.length; offset += 200) {
        rows.push(...await realtimeApi.freshness(tags.slice(offset, offset + 200).map(tag => tag.id)))
      }
      if (ctx.isDisposed()) return
      freshnessById.value = new Map(rows.map(row => [row.tagId, row.staleAfterMs]))
      freshnessError.value = ''
    } catch (e) {
      if (ctx.isDisposed()) return
      freshnessById.value = new Map()
      freshnessError.value = errorMessage(e, tr('screenMonitor.freshnessFailed'))
    }
  }

  async function loadTags(): Promise<void> {
    try {
      const ids = catalogTagIds()
      const tags: Tag[] = []
      for (let offset = 0; offset < ids.length; offset += 500) tags.push(...await tagApi.list({ ids: ids.slice(offset, offset + 500) }))
      if (ctx.isDisposed()) return
      tagsById.value = new Map(tags.map(tag => [tag.id, tag]))
      tagCatalog.value = 'ready'; tagError.value = ''
      await loadFreshness(tags)
    } catch (e) {
      if (ctx.isDisposed()) return
      tagsById.value = new Map()
      tagCatalog.value = 'failed'; tagError.value = errorMessage(e, tr('screenMonitor.tagsFailed'))
    }
  }

  async function loadDevices(): Promise<void> {
    try { devices.value = await deviceCatalog(String(auth.user?.id ?? 'anonymous')); deviceError.value = '' }
    catch (e) { deviceError.value = errorMessage(e, tr('screenRuntime.devicesLoadFailed')) }
  }

  function deviceCatalogBlocks(tag: Tag): boolean {
    if (!deviceError.value || tag.areaId != null || tag.deviceId == null || canGlobal(auth.user, 'Control')) return false
    return devices.value.find(d => d.id === tag.deviceId)?.areaId == null
  }

  return { auth, devices, deviceError, tagsById, tagCatalog, tagError, freshnessError, canControlBoundTag, needsDeviceCatalog, tagMeta, sampleMaxAge, loadTags, loadDevices, deviceCatalogBlocks }
}
