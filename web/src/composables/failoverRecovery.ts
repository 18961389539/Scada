import { ElMessage } from 'element-plus'
import { tr } from '../i18n'
import { refreshPendingApprovals } from './pendingApprovals'

/** 与 src/Scada.Desktop/Configuration/FrontendContract.cs 的 FailoverKey 保持一致。 */
export const FAILOVER_MARKER_KEY = '__scada_desktop_failover'

export interface FailoverMarker {
  from?: string
  to?: string
  at?: number
}

/**
 * 桌面客户端在主备切换后的新文档创建前把标记写进 sessionStorage。
 * 标记只消费一次，避免后续普通刷新重复提示。
 */
export function consumeFailoverMarker(storage: Pick<Storage, 'getItem' | 'removeItem'> = sessionStorage): FailoverMarker | null {
  try {
    const raw = storage.getItem(FAILOVER_MARKER_KEY)
    if (!raw) return null
    storage.removeItem(FAILOVER_MARKER_KEY)
    if (raw === '1') return {}
    const parsed = JSON.parse(raw) as FailoverMarker
    return parsed && typeof parsed === 'object' ? parsed : {}
  } catch {
    return null
  }
}

export interface FailoverRecoveryOptions {
  refreshPending?: () => Promise<void>
  canQueryPending?: () => boolean
  notify?: (message: string) => void
}

/**
 * 主备切换后从服务器重新查询待处理控制：只发只读查询（GET /control/requests），
 * 不重放任何控制提交，因此服务端记录的操作提交次数不会增加。
 */
export async function recoverAfterFailover(options: FailoverRecoveryOptions = {}): Promise<boolean> {
  const marker = consumeFailoverMarker()
  if (!marker) return false
  if (options.canQueryPending && !options.canQueryPending()) return true
  const refresh = options.refreshPending ?? refreshPendingApprovals
  const notify = options.notify ?? ((message: string) => { ElMessage.info({ message, duration: 6000, showClose: true }) })
  try {
    await refresh()
    notify(tr('failoverRecovery.requeried'))
  } catch {
    notify(tr('failoverRecovery.requeryFailed'))
  }
  return true
}

/** 与 src/Scada.Desktop/Runtime/RecoveryGuard.cs 的 MarkerKey 保持一致。 */
export const RECOVERY_MARKER_KEY = '__scada_desktop_recovery'

export interface RecoveryMarker {
  at?: number
  reason?: string
  attempt?: number
  strategy?: string
  submitBlocked?: boolean
}

/**
 * 桌面客户端在页面自动恢复（重新加载页面/重建 WebView2）后的新文档创建前把标记写进 sessionStorage。
 * 标记只消费一次，避免后续普通刷新重复提示。
 */
export function consumeRecoveryMarker(storage: Pick<Storage, 'getItem' | 'removeItem'> = sessionStorage): RecoveryMarker | null {
  try {
    const raw = storage.getItem(RECOVERY_MARKER_KEY)
    if (!raw) return null
    storage.removeItem(RECOVERY_MARKER_KEY)
    const parsed = JSON.parse(raw) as RecoveryMarker
    return parsed && typeof parsed === 'object' ? parsed : {}
  } catch {
    return null
  }
}

/**
 * 页面自动恢复后：只读重查待处理控制并提示操作员，不重放也不自动提交任何未完成的设备操作。
 * 桌面端注入的恢复守卫还会在恢复后 15 秒内拦截无用户手势的控制写请求（/api/commands、/api/control 写接口等），
 * 操作员核对现场后主动点击操作（navigator.userActivation.isActive 为 true）不受影响。
 */
export async function recoverAfterPageRecovery(options: FailoverRecoveryOptions = {}): Promise<boolean> {
  const marker = consumeRecoveryMarker()
  if (!marker) return false
  const notify = options.notify ?? ((message: string) => { ElMessage.warning({ message, duration: 10000, showClose: true }) })
  if (options.canQueryPending && !options.canQueryPending()) {
    notify(tr('desktopRecovery.recovered'))
    return true
  }
  const refresh = options.refreshPending ?? refreshPendingApprovals
  try {
    await refresh()
    notify(tr('desktopRecovery.recovered'))
  } catch {
    notify(tr('desktopRecovery.queryFailed'))
  }
  return true
}