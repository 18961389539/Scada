// 区域、设备、测点目录被二十多个页面挂载时各拉一遍全量。会话内共享一份：并发请求合并，TTL 内复用，
// 本客户端的写请求完成后整体失效（见 http.ts 响应拦截器）。服务端不推送配置变更，
// 其他客户端做的修改最多晚一个 TTL 才可见。
export const CATALOG_TTL_MS = 30_000

interface Slot {
  value?: unknown
  loadedAt: number
  pending: Promise<unknown> | null
}

const slots = new Map<string, Slot>()

// 调用方普遍把结果放进 ref 后原地改字段或排序，共享同一份对象会把改动带进缓存和别的页面。
function copy<T>(value: T): T {
  return structuredClone(value)
}

export function cachedCatalog<T>(key: string, load: () => Promise<T>): Promise<T> {
  let slot = slots.get(key)
  if (slot && slot.value !== undefined && Date.now() - slot.loadedAt < CATALOG_TTL_MS) {
    return Promise.resolve(copy(slot.value as T))
  }
  if (!slot) {
    slot = { loadedAt: 0, pending: null }
    slots.set(key, slot)
  }
  let pending = slot.pending
  if (!pending) {
    const current = slot
    // 失败不缓存：页面的“重试”必须真的再请求一次。失效后旧请求的结果也不能写回。
    pending = current.pending = load()
      .then((value) => {
        if (slots.get(key) === current) {
          current.value = value
          current.loadedAt = Date.now()
        }
        return value
      })
      .finally(() => { current.pending = null })
  }
  return pending.then(value => copy(value as T))
}

export function invalidateCatalogs(): void {
  slots.clear()
}

// 定时或高频的运行期写请求不改目录，不能让它们把缓存一直冲掉（工作站心跳每 15 秒一次）。
const RUNTIME_WRITES = [/\/heartbeat$/, /^\/?auth\//, /^\/?commands\b/, /^\/?alarms\//, /^\/?control\/check$/]

export function writeInvalidatesCatalogs(method: string | undefined, url: string | undefined): boolean {
  if (!method || method.toLowerCase() === 'get' || method.toLowerCase() === 'head') return false
  const path = (url ?? '').split('?')[0]
  return !RUNTIME_WRITES.some(pattern => pattern.test(path))
}
