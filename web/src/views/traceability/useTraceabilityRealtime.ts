import { onBeforeUnmount, onMounted, ref, type Ref } from 'vue'

export interface TraceabilityRealtimeOptions {
  /** 当前页面是否需要刷新后台状态；默认只在非查询页签刷新。 */
  active: () => boolean
  /** 只刷新任务状态，不重复拉取设备/测点目录。 */
  pollJobs: () => unknown | Promise<unknown>
  pollIntervalMs?: number
  clockIntervalMs?: number
}

export interface TraceabilityRealtime {
  clock: Ref<number>
  poll: () => Promise<void>
  start: () => void
  stop: () => void
  isDisposed: () => boolean
}

/**
 * 追溯页的后台刷新与倒计时。
 * 定时器、页面可见性监听和进行中的轮询都归本 composable 管理：
 * 页面卸载或显式 stop 后不会再调度下一轮，也不会有迟到的刷新写回页面。
 */
export function useTraceabilityRealtime(options: TraceabilityRealtimeOptions): TraceabilityRealtime {
  const pollIntervalMs = options.pollIntervalMs ?? 2000
  const clockIntervalMs = options.clockIntervalMs ?? 1000
  const clock = ref(Date.now())
  let pollTimer: ReturnType<typeof setInterval> | undefined
  let clockTimer: ReturnType<typeof setInterval> | undefined
  let polling = false
  let disposed = false
  let lastFinished = 0

  function clearTimers(): void {
    if (pollTimer !== undefined) {
      clearInterval(pollTimer)
      pollTimer = undefined
    }
    if (clockTimer !== undefined) {
      clearInterval(clockTimer)
      clockTimer = undefined
    }
  }

  async function poll(): Promise<void> {
    if (disposed || polling) return
    if (typeof document !== 'undefined' && document.hidden) return
    if (!options.active()) return
    polling = true
    try {
      await options.pollJobs()
    } catch {
      // 页面刷新逻辑自行展示错误；轮询只保证节拍不被单次异常打断。
    } finally {
      polling = false
      lastFinished = Date.now()
    }
  }

  function onVisibilityChange(): void {
    if (disposed || (typeof document !== 'undefined' && document.hidden)) return
    if (Date.now() - lastFinished >= pollIntervalMs) void poll()
  }

  function start(): void {
    if (disposed) return
    clearTimers()
    clock.value = Date.now()
    pollTimer = setInterval(() => { void poll() }, pollIntervalMs)
    clockTimer = setInterval(() => { clock.value = Date.now() }, clockIntervalMs)
    if (typeof document !== 'undefined') document.addEventListener('visibilitychange', onVisibilityChange)
  }

  function stop(): void {
    if (disposed) return
    disposed = true
    clearTimers()
    if (typeof document !== 'undefined') document.removeEventListener('visibilitychange', onVisibilityChange)
  }

  onMounted(start)
  onBeforeUnmount(stop)

  return {
    clock,
    poll,
    start,
    stop,
    isDisposed: () => disposed
  }
}
