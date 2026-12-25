import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { areaApi, deviceApi, tagApi } from '../../api'
import { calcJobApi, type CalcJobInfo, type CSharpScriptCapabilities, type ScriptLibrary } from '../../api/calcJobs'
import { errorMessage } from '../../api/http'
import { usePolling } from '../../composables/usePolling'
import { tr } from '../../i18n'
import type { Area, Device, Tag } from '../../types'
import {
  jobSubtitle,
  kindLabels,
  qualityNote,
  resolveToken
} from './calcJobs.mapper'

export interface CalcJobsQueryOptions {
  isEditorOpen: () => boolean
  pollIntervalMs?: number
}

export function useCalcJobsQuery(options: CalcJobsQueryOptions) {
  const rows = ref<CalcJobInfo[]>([])
  const tags = ref<Tag[]>([])
  const devices = ref<Device[]>([])
  const areas = ref<Area[]>([])
  const search = ref('')
  const automatic = ref(true)
  const libraries = ref<ScriptLibrary[]>([])
  const capabilities = ref<CSharpScriptCapabilities | null>(null)
  const loading = ref(false)
  const readError = ref('')
  const areasError = ref('')
  const devicesError = ref('')
  const actionError = ref('')
  const librariesError = ref('')
  const capabilitiesError = ref('')

  let alive = true
  let refreshing = false
  let catalogInFlight: Promise<void> | null = null
  let listInFlight: Promise<CalcJobInfo[]> | null = null

  const areaName = (id: number): string =>
    areas.value.find(area => area.id === id)?.name ?? tr('calcJobsView.area2', [id])
  const resolve = (token: string): number | null => resolveToken(token, tags.value, devices.value)
  const tagName = (id: number | null): string => tags.value.find(tag => tag.id === id)?.name ?? ''
  const tagToken = (id: number): string => {
    const tag = tags.value.find(item => item.id === id)
    if (!tag) return String(id)
    return tags.value.some(item => item.id !== id && item.name === tag.name) ? `#${id}` : tag.name
  }
  const describeTags = (ids: string): string =>
    ids.split(',').map(part => part.trim()).filter(Boolean)
      .map(part => (/^\d+$/.test(part) ? tagToken(Number(part)) : part)).join(', ')

  const filtered = computed(() => rows.value
    .map(row => ({
      ...row,
      subtitle: jobSubtitle(row.job, areaName, resolve),
      quality: qualityNote(row)
    }))
    .filter(item =>
      `${item.job.id} ${item.job.name} ${kindLabels[item.job.kind]}`
        .toLowerCase()
        .includes(search.value.trim().toLowerCase())))

  function fetchList(): Promise<CalcJobInfo[]> {
    if (listInFlight) return listInFlight
    listInFlight = calcJobApi.list().finally(() => { listInFlight = null })
    return listInFlight
  }

  function loadCatalog(): Promise<void> {
    if (catalogInFlight) return catalogInFlight
    catalogInFlight = (async () => {
      const [tagList, deviceList, areaList, scriptCapabilities, libraryList] = await Promise.all([
        tagApi.list(),
        deviceApi.list()
          .then(list => { devicesError.value = ''; return list })
          .catch(error => {
            devicesError.value = errorMessage(error, tr('calcJobsView.devicesLoadFailed'))
            return devices.value
          }),
        areaApi.list()
          .then(list => { areasError.value = ''; return list })
          .catch(error => {
            areasError.value = errorMessage(error, tr('calcJobsView.areasLoadFailed'))
            return areas.value
          }),
        calcJobApi.capabilities()
          .then(result => { capabilitiesError.value = ''; return result })
          .catch(error => {
            capabilitiesError.value = errorMessage(error, tr('calcJobsView.csharpDisabled'))
            return null
          }),
        calcJobApi.libraries()
          .then(list => { librariesError.value = ''; return list })
          .catch(error => {
            librariesError.value = errorMessage(error, tr('calcJobsView.librariesLoadFailed'))
            return libraries.value
          })
      ])
      if (!alive) return
      tags.value = tagList
      devices.value = deviceList
      areas.value = areaList
      capabilities.value = scriptCapabilities
      libraries.value = libraryList
    })().finally(() => { catalogInFlight = null })
    return catalogInFlight
  }

  async function refresh(background = false): Promise<void> {
    if (background && refreshing) return
    refreshing = true
    if (!background) loading.value = true
    try {
      const catalog = background ? Promise.resolve() : loadCatalog()
      const [list] = await Promise.all([fetchList(), catalog])
      if (!alive) return
      rows.value = list
      readError.value = ''
    } catch (error) {
      if (alive) readError.value = errorMessage(error, tr('calcJobsView.failedReadCalculationJobs'))
    } finally {
      refreshing = false
      if (!background) loading.value = false
    }
  }

  // 编辑器打开或正在加载时跳过本轮，避免盖掉未保存的改动；卸载时 usePolling 自动清理定时器。
  const jobsPolling = usePolling(
    () => refresh(true),
    options.pollIntervalMs ?? 3000,
    { enabled: () => automatic.value && !options.isEditorOpen() && !loading.value }
  )
  watch(automatic, on => { if (on) void jobsPolling.run() })
  onMounted(() => { void refresh() })
  onBeforeUnmount(() => { alive = false })

  return {
    rows,
    tags,
    devices,
    areas,
    search,
    automatic,
    libraries,
    capabilities,
    loading,
    readError,
    areasError,
    devicesError,
    actionError,
    librariesError,
    capabilitiesError,
    filtered,
    areaName,
    resolve,
    tagName,
    tagToken,
    describeTags,
    loadCatalog,
    refresh
  }
}
