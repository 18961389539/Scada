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