import { onBeforeUnmount, ref } from 'vue'
import { errorMessage } from '../../api/http'
import type { TraceabilityJob, TraceabilityPendingScan } from '../../api/traceability'
import { tr } from '../../i18n'
import type { Device, Tag } from '../../types'
import { traceabilityGateway, type TraceabilityGateway } from './traceability.gateway'

export interface TraceabilityMetaOptions {
  gateway?: TraceabilityGateway
}

export function useTraceabilityMeta(options: TraceabilityMetaOptions = {}) {
  const gateway = options.gateway ?? traceabilityGateway
  const jobs = ref<TraceabilityJob[]>([])
  const devices = ref<Device[]>([])
  const tags = ref<Tag[]>([])
  const pendingScans = ref<TraceabilityPendingScan[]>([])
  const loading = ref(false)
  const error = ref('')
  let disposed = false
  let metaInFlight: Promise<void> | null = null
  let pendingInFlight: Promise<void> | null = null

  async function loadPendingScans(): Promise<void> {
    if (disposed) return
    if (pendingInFlight) return pendingInFlight
    pendingInFlight = (async () => {
      try {
        const result = await gateway.pendingScans()
        if (!disposed) pendingScans.value = result
      } catch {
        if (!disposed) pendingScans.value = []
      } finally {
        pendingInFlight = null
      }
    })()
    return pendingInFlight
  }

  function loadMeta(): Promise<void> {
    if (disposed) return Promise.resolve()
    if (metaInFlight) return metaInFlight
    loading.value = true
    metaInFlight = (async () => {
      try {
        const [nextJobs, nextDevices, nextTags] = await Promise.all([
          gateway.jobs(),
          gateway.devices(),
          gateway.tags()
        ])
        if (disposed) return
        jobs.value = nextJobs
        devices.value = nextDevices
        tags.value = nextTags
        error.value = ''
        void loadPendingScans()
      } catch (requestError) {
        if (!disposed) error.value = errorMessage(requestError, tr('traceability.loadFailed'))
      } finally {
        if (!disposed) loading.value = false
        metaInFlight = null
      }
    })()
    return metaInFlight
  }

  async function refreshJobs(): Promise<void> {
    if (disposed) return
    try {
      const nextJobs = await gateway.jobs()
      if (disposed) return
      jobs.value = nextJobs
      error.value = ''
    } catch (requestError) {
      if (!disposed) error.value = errorMessage(requestError, tr('traceability.loadFailed'))
    }
  }

  function dispose(): void {
    disposed = true
    metaInFlight = null
    pendingInFlight = null
  }

  onBeforeUnmount(dispose)

  return {
    jobs,
    devices,
    tags,
    pendingScans,
    loading,
    error,
    loadMeta,
    refreshJobs,
    loadPendingScans,
    dispose
  }
}
