import { onBeforeUnmount, watch } from 'vue'
import { getLocalWorkstation, hmiLayoutApi } from '../api/hmiLayouts'

/** 控制台在绑定本机工作站时上报在线心跳，与桌面心跳共用同一时限。 */
export function useWorkstationHeartbeat(): void {
  let timer: ReturnType<typeof setInterval> | undefined
  async function beat(): Promise<void> {
    const id = getLocalWorkstation().id
    if (id == null) return
    try { await hmiLayoutApi.heartbeat(id) } catch { /* 在线状态失败不打断组态。 */ }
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
}
