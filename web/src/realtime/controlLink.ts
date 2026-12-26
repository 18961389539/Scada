import { computed, ref } from 'vue'
import { tr } from '../i18n'
import { hubState, onHubStateChange } from './hub'

/**
 * 弱网/断线期间的控制安全闸：
 * - 浏览器离线（navigator.onLine=false / offline 事件）：立即禁止危险控制；
 * - 共享实时连接曾经连上后进入 reconnecting/disconnected：在重新对齐快照前同样禁止危险控制；
 * - 恢复 online 且 hub 重新 connected 后自动解除，无需刷新页面。
 * 该状态同时被 API 层（commandApi/screenApi/controlApi）与 UI 层（按钮禁用 + 提示）使用，
 * 保证断线时即使绕过按钮也不会发出危险控制 HTTP 请求。
 */
export type ControlBlockReason = '' | 'offline' | 'realtime'

export class ControlLinkBlockedError extends Error {
  readonly code = 'control_link_blocked'
  readonly reason: Exclude<ControlBlockReason, ''>
  constructor(reason: Exclude<ControlBlockReason, ''>) {
    super(controlBlockedMessage(reason))
    this.name = 'ControlLinkBlockedError'
    this.reason = reason
  }
}

const browserOnline = ref(typeof navigator === 'undefined' ? true : navigator.onLine !== false)
const hubLost = ref(false)
let hadHubConnection = false
let bound = false

function bind(): void {
  if (bound) return
  bound = true
  if (typeof window !== 'undefined') {
    window.addEventListener('online', () => { browserOnline.value = true })
    window.addEventListener('offline', () => { browserOnline.value = false })
  }
  if (hubState().value === 'connected') hadHubConnection = true
  onHubStateChange(next => {
    if (next === 'connected') {
      hadHubConnection = true
      hubLost.value = false
    } else if (hadHubConnection) {
      hubLost.value = true
    }
  })
}
bind()

export function controlBlockReason(): ControlBlockReason {
  if (typeof navigator !== 'undefined' && navigator.onLine === false) return 'offline'
  if (!browserOnline.value) return 'offline'
  return hubLost.value ? 'realtime' : ''
}

export function isControlLinkBlocked(): boolean {
  return controlBlockReason() !== ''
}

export function controlBlockedMessage(reason: Exclude<ControlBlockReason, ''> = 'offline'): string {
  return reason === 'realtime' ? tr('controlLink.blockedRealtime') : tr('controlLink.blockedOffline')
}

/** 危险控制请求发出前的最后一道客户端闸门；断线时同步抛出，不产生任何 HTTP 请求。 */
export function assertControlLinkOpen(): void {
  const reason = controlBlockReason()
  if (reason) throw new ControlLinkBlockedError(reason)
}

export function useControlLink() {
  return {
    reason: computed<ControlBlockReason>(() => controlBlockReason()),
    blocked: computed(() => controlBlockReason() !== ''),
    message: computed(() => {
      const reason = controlBlockReason()
      return reason ? controlBlockedMessage(reason) : ''
    })
  }
}
