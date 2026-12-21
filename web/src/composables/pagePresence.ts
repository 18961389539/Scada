import { onBeforeUnmount, onMounted, ref, type Ref } from 'vue'

/**
 * 统一的页面存在态（评审项 30）：空数据、失联、未授权、过期、后台刷新用同一套判定与文案。
 * - loading：首次加载、尚无数据
 * - forbidden：401/403（未授权/登录过期）
 * - disconnected：失联（浏览器离线或实时长连接断开）
 * - stale：保留旧数据，但刷新失败或数据已过期
 * - refreshing：已有数据，正在后台刷新（不遮罩、不清空）
 * - empty：加载成功但没有数据
 * - ready：正常
 */
export type PagePresence = 'loading' | 'ready' | 'empty' | 'error' | 'forbidden' | 'disconnected' | 'stale' | 'refreshing'

export interface PagePresenceFacts {
  loading?: boolean
  refreshing?: boolean
  hasData?: boolean
  empty?: boolean
  error?: unknown
  forbidden?: boolean
  disconnected?: boolean
  stale?: boolean
}

interface ErrorWithStatus {
  response?: { status?: number }
  status?: number
}

/** 取 HTTP 状态码；网络错误/取消请求返回 undefined。 */
export function errorStatus(error: unknown): number | undefined {
  if (!error || typeof error !== 'object') return undefined
  const carrier = error as ErrorWithStatus
  if (typeof carrier.response?.status === 'number') return carrier.response.status
  return typeof carrier.status === 'number' ? carrier.status : undefined
}

/** 未授权：401（登录失效）或 403（无权限）。 */
export function isForbiddenError(error: unknown): boolean {
  const status = errorStatus(error)
  return status === 401 || status === 403
}

/** 是否像「网络不可达/超时」类失败（没有 HTTP 响应的请求错误），用来提示失联而非服务端报错。 */
export function isNetworkFailure(error: unknown): boolean {
  if (!error || errorStatus(error) !== undefined) return false
  if (error instanceof Error) return true
  return typeof error === 'object' && ('code' in error || 'message' in error)
}

/**
 * 状态优先级：未授权 > 首次加载 > 无数据时失败 > 失联 > 过期 > 后台刷新 > 空数据 > 正常。
 * 失联/过期/后台刷新都只在已有数据时出现，保证弱网下不清空用户正在看的内容。
 */
export function derivePagePresence(facts: PagePresenceFacts): PagePresence {
  const hasData = facts.hasData === true
  if (facts.forbidden) return 'forbidden'
  if (facts.loading && !hasData) return 'loading'
  if (facts.error && !hasData) return 'error'
  if (facts.disconnected && hasData) return 'disconnected'
  if (facts.stale && hasData) return 'stale'
  if (facts.refreshing && hasData) return 'refreshing'
  if (facts.empty || !hasData) return 'empty'
  return 'ready'
}

/**
 * 浏览器在线状态（navigator.onLine + online/offline 事件）。
 * 从离线恢复时调用一次 onOnline，让页面无需整页刷新即可补拉数据。
 */
export function useBrowserOnline(onOnline?: () => void): Ref<boolean> {
  const online = ref(typeof navigator === 'undefined' ? true : navigator.onLine !== false)
  const handleOnline = (): void => {
    online.value = true
    onOnline?.()
  }
  const handleOffline = (): void => { online.value = false }
  onMounted(() => {
    online.value = navigator.onLine !== false
    window.addEventListener('online', handleOnline)
    window.addEventListener('offline', handleOffline)
  })
  onBeforeUnmount(() => {
    window.removeEventListener('online', handleOnline)
    window.removeEventListener('offline', handleOffline)
  })
  return online
}