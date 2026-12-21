// 高频实时值按动画帧合并刷新。
// 画面订阅可能在极短时间内收到数百个测点值：如果每个值都立刻写入响应式对象，
// 会触发同样数量的依赖通知与渲染调度。这里先把值攒起来，在下一帧只刷新一次，
// 同一帧内重复的测点由调用方保留最新值；隐藏页 rAF 暂停时用定时器兜底，避免数据停更。
export interface FrameBatcherOptions {
  /** 测试或非浏览器环境可注入帧调度；默认使用 requestAnimationFrame（不存在时退化为定时器），传 null 可强制退化。 */
  requestFrame?: ((callback: () => void) => number) | null
  cancelFrame?: (handle: number) => void
  setTimer?: (callback: () => void, ms: number) => number
  clearTimer?: (handle: number) => void
  /** 隐藏页 rAF 暂停时的兜底刷新间隔（毫秒）。 */
  hiddenFlushMs?: number
  /** 没有 rAF 可用时的退化刷新间隔（毫秒）。 */
  fallbackFlushMs?: number
}

export interface FrameBatcher<T> {
  /** 追加一条待刷新数据并安排下一帧刷新。 */
  push(item: T): void
  /** 立即刷新全部待处理数据（已安排的帧/定时器会被取消）。 */
  flush(): void
  /** 丢弃尚未刷新的数据但保留调度器，用于画面切换后避免旧值回填。 */
  clear(): void
  /** 丢弃待处理数据并停止调度，卸载后不可再用。 */
  dispose(): void
  readonly pending: number
}

export function createFrameBatcher<T = void>(
  flush: (items: T[]) => void,
  options: FrameBatcherOptions = {}
): FrameBatcher<T> {
  const hiddenFlushMs = options.hiddenFlushMs ?? 250
  const fallbackFlushMs = options.fallbackFlushMs ?? 16
  const setTimer = options.setTimer ?? ((callback: () => void, ms: number) => globalThis.setTimeout(callback, ms) as unknown as number)
  const clearTimer = options.clearTimer ?? ((handle: number) => globalThis.clearTimeout(handle))
  const nativeFrame = options.requestFrame === null
    ? undefined
    : (options.requestFrame ?? (typeof globalThis.requestAnimationFrame === 'function'
      ? (callback: () => void) => globalThis.requestAnimationFrame(callback)
      : undefined))
  const cancelFrame = options.cancelFrame ?? (typeof globalThis.cancelAnimationFrame === 'function'
    ? (handle: number) => globalThis.cancelAnimationFrame(handle)
    : undefined)

  let pending: T[] = []
  let frame: number | undefined
  let timer: number | undefined
  let disposed = false

  function cancelScheduled(): void {
    if (frame !== undefined) {
      cancelFrame?.(frame)
      frame = undefined
    }
    if (timer !== undefined) {
      clearTimer(timer)
      timer = undefined
    }
  }

  function flushNow(): void {
    cancelScheduled()
    if (!pending.length) return
    const items = pending
    pending = []
    flush(items)
  }

  function schedule(): void {
    if (disposed || frame !== undefined || timer !== undefined) return
    if (nativeFrame) {
      frame = nativeFrame(() => {
        frame = undefined
        // 帧回调已触发，兜底定时器不再需要。
        if (timer !== undefined) {
          clearTimer(timer)
          timer = undefined
        }
        flushNow()
      })
      // 页面隐藏时浏览器会暂停 rAF；保留一个低频兜底，让数据新鲜度判断仍能推进。
      timer = setTimer(flushNow, hiddenFlushMs)
      return
    }
    timer = setTimer(flushNow, fallbackFlushMs)
  }

  return {
    push(item: T): void {
      if (disposed) return
      pending.push(item)
      schedule()
    },
    flush: flushNow,
    clear(): void {
      pending = []
      cancelScheduled()
    },
    dispose(): void {
      disposed = true
      pending = []
      cancelScheduled()
    },
    get pending(): number {
      return pending.length
    }
  }
}