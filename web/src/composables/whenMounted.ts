import { watch, type Ref } from 'vue'

/**
 * 等模板 ref 指向的组件挂载好再用。异步组件（defineAsyncComponent）在 chunk 下载完之前 ref 一直是 null，
 * 直接 `ref.value?.open()` 会让用户的第一次点击悄无声息地失效。超时或组件一直没渲染时返回 null。
 */
export function whenMounted<T>(target: Ref<T | null | undefined>, timeoutMs = 15_000): Promise<T | null> {
  if (target.value) return Promise.resolve(target.value)
  return new Promise(resolve => {
    const timer = setTimeout(() => { stop(); resolve(target.value ?? null) }, timeoutMs)
    const stop = watch(target, value => {
      if (!value) return
      clearTimeout(timer); stop(); resolve(value)
    }, { flush: 'post' })
  })
}
