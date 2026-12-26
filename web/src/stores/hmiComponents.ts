import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { hmiComponentApi } from '../api/hmiComponents'
import { errorMessage } from '../api/http'
import { tr } from '../i18n'
import type { HmiComponentPackageView } from '../screens/hmiComponents'

export const useHmiComponentsStore = defineStore('hmiComponents', () => {
  const packages = ref<HmiComponentPackageView[]>([])
  const loaded = ref(false)
  const error = ref('')
  let loading: Promise<void> | null = null

  async function reload(): Promise<void> {
    try {
      packages.value = await hmiComponentApi.list()
      loaded.value = true
      error.value = ''
    } catch (e) {
      error.value = errorMessage(e, tr('hmiComponent.loadFailed'))
      throw e
    }
  }
  function ensure(): Promise<void> {
    if (loaded.value && !error.value) return Promise.resolve()
    loading ??= reload().catch(() => undefined).finally(() => { loading = null })
    return loading
  }
  const active = computed(() => packages.value.filter(item => item.active))
  function resolve(key: string | null | undefined, version?: string | null): HmiComponentPackageView | undefined {
    if (!key) return undefined
    if (version) return packages.value.find(item => item.id === key && item.version === version)
    return packages.value.find(item => item.id === key && item.active)
  }
  function versionsOf(key: string | null | undefined): HmiComponentPackageView[] {
    return key ? packages.value.filter(item => item.id === key) : []
  }
  return { packages, active, loaded, error, reload, ensure, resolve, versionsOf }
})
