import { computed, onBeforeUnmount, ref, watch, type ComputedRef, type Ref } from 'vue'

export interface VirtualWindowOptions {
  scrollTop: number
  viewportHeight: number
  rowHeight: number
  /** 视口上下各多渲染几行，快速滚动时不露白 */
  overscan?: number
}

export interface VirtualWindow {
  /** 首个渲染行下标（含） */
  start: number
  /** 末个渲染行下标（不含） */
  end: number
  /** 首行相对画布的偏移（像素） */
  offset: number
  total: number
  /** 画布总高度（像素），用于撑开滚动条 */
  totalHeight: number
}

/** 纯函数：按滚动位置计算可视区行窗口，只渲染落在视口（含 overscan）内的行。 */
export function computeVirtualWindow(total: number, options: VirtualWindowOptions): VirtualWindow {
  const rowHeight = Math.max(1, options.rowHeight)
  const overscan = Math.max(0, Math.floor(options.overscan ?? 4))
  const count = Math.max(0, Math.floor(total))
  if (!count) return { start: 0, end: 0, offset: 0, total: 0, totalHeight: 0 }
  const viewport = Math.max(0, options.viewportHeight)
  const firstVisible = Math.floor(Math.max(0, options.scrollTop) / rowHeight)
  const visibleCount = Math.max(1, Math.ceil(viewport / rowHeight))
  const start = Math.max(0, Math.min(count, firstVisible - overscan))
  const end = Math.max(start, Math.min(count, firstVisible + visibleCount + overscan))
  return { start, end, offset: start * rowHeight, total: count, totalHeight: count * rowHeight }
}

export interface UseVirtualRowsOptions {
  rowHeight: number
  overscan?: number
  /** 容器尚未挂载或不可测量（如 jsdom）时的视口高度回退值 */
  fallbackViewportHeight?: number
}

export interface UseVirtualRows {
  containerRef: Ref<HTMLElement | null>
  window: ComputedRef<VirtualWindow>
  scrollTop: Ref<number>
  onScroll: () => void
  reset: () => void
}

/**
 * 大表可视区渲染：监听滚动容器位置，按固定行高返回应渲染的行窗口。
 * 数据本身仍是服务端分页（每页上限 500 行）；行数超过阈值时用它保证 DOM 里只有视口附近的几十行。
 */
export function useVirtualRows(total: Ref<number> | (() => number), options: UseVirtualRowsOptions): UseVirtualRows {
  const containerRef = ref<HTMLElement | null>(null)
  const scrollTop = ref(0)
  const viewportHeight = ref(options.fallbackViewportHeight ?? 560)
  const count = typeof total === 'function' ? computed(total) : computed(() => total.value)
  const window = computed(() => computeVirtualWindow(count.value, {
    scrollTop: scrollTop.value,
    viewportHeight: viewportHeight.value,
    rowHeight: options.rowHeight,
    overscan: options.overscan
  }))

  function measure(): void {
    const element = containerRef.value
    if (element && element.clientHeight > 0) viewportHeight.value = element.clientHeight
  }
  function onScroll(): void {
    scrollTop.value = containerRef.value?.scrollTop ?? 0
  }
  function reset(): void {
    scrollTop.value = 0
    if (containerRef.value) containerRef.value.scrollTop = 0
  }

  // 容器可能 `v-if` 后才挂载（例如大页模式切换）：跟随 ref 出现/消失重新测量并挂 ResizeObserver。
  let observer: ResizeObserver | undefined
  watch(containerRef, (element) => {
    observer?.disconnect()
    observer = undefined
    if (!element) return
    measure()
    if (typeof ResizeObserver !== 'undefined') {
      observer = new ResizeObserver(() => measure())
      observer.observe(element)
    }
  }, { flush: 'post' })
  onBeforeUnmount(() => observer?.disconnect())

  return { containerRef, window, scrollTop, onScroll, reset }
}