import { onBeforeUnmount, watch } from 'vue'
import { getLocalWorkstation, hmiLayoutApi, type HmiWorkstationHeartbeat } from '../api/hmiLayouts'

/** 控制台在绑定本机工作站时上报在线心跳与实际加载版本，与桌面心跳共用同一时限。 */
export function useWorkstationHeartbeat(snapshot?: () => HmiWorkstationHeartbeat | null): { beatNow: () => void } {
  let timer: ReturnType<typeof setInterval> | undefined
  async function beat(): Promise<void> {
    const id = getLocalWorkstation().id
    if (id == null) return
    try {
      const payload = snapshot?.() ?? null
      if (payload) await hmiLayoutApi.heartbeat(id, payload)
      else await hmiLayoutApi.heartbeat(id)
    } catch { /* 在线状态失败不打断组态。 */ }
  }
  function start(): void {
    if (timer) clearInterval(timer)
    const id = getLocalWorkstation().id
    if (id == null) return
    void beat()
    timer = setInterval(() => { void beat() }, 15_000)
  }
  start()
  const onStorage = (event: StorageEvent): void => {
    if (event.key === 'scada_workstation_id' || event.key === 'scada_workstation') start()
  }
  window.addEventListener('storage', onStorage)
  onBeforeUnmount(() => {
    if (timer) clearInterval(timer)
    window.removeEventListener('storage', onStorage)
  })
  watch(() => getLocalWorkstation().id, () => start())
  return { beatNow: () => { void beat() } }
}