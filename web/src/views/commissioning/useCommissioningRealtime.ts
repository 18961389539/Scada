import { onBeforeUnmount, watch } from 'vue'

export interface CommissioningRealtimeOptions {
  /** 只有监控中的会话才轮询。 */
  active: () => boolean
  /** 有保存/评估等前台操作时跳过本轮，避免与按钮 loading 重叠。 */
  canPoll: () => boolean
  poll: () => unknown | Promise<unknown>
  intervalMs?: number
}

export interface CommissioningRealtime {
  sync: () => void
  stop: () => void
  isRunning: () => boolean
}

/**
 * 调试会话监控轮询的生命周期管理。
 * 状态离开 monitoring、页面卸载或显式 stop 时都会清除定时器，迟到的回调不会再触发请求。
 */
export function useCommissioningRealtime(options: CommissioningRealtimeOptions): CommissioningRealtime {
  const intervalMs = options.intervalMs ?? 3000
  let timer: number | undefined
  let disposed = false

  function stop(): void {
    if (timer === undefined) return
    window.clearInterval(timer)
    timer = undefined
  }

  function sync(): void {
    if (disposed) {
      stop()
      return
    }
    const shouldRun = options.active()
    if (shouldRun && timer === undefined) {
      timer = window.setInterval(() => {
        if (disposed || !options.active() || !options.canPoll()) return
        void options.poll()
      }, intervalMs)
    } else if (!shouldRun) {
      stop()
    }
  }

  watch(options.active, sync, { immediate: true })

  onBeforeUnmount(() => {
    disposed = true
    stop()
  })

  return {
    sync,
    stop,
    isRunning: () => timer !== undefined
  }
}
