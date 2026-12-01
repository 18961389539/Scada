import { describe, expect, it, vi } from 'vitest'
import { nextTick, ref } from 'vue'
import { whenMounted } from './whenMounted'

describe('whenMounted', () => {
  it('resolves immediately when the ref is already set', async () => {
    const target = ref<{ open: () => void } | null>({ open: () => {} })
    await expect(whenMounted(target)).resolves.toBe(target.value)
  })

  it('waits until the ref is assigned', async () => {
    const target = ref<string | null>(null)
    const pending = whenMounted(target)
    target.value = 'mounted'
    await nextTick()
    await expect(pending).resolves.toBe('mounted')
  })

  it('gives up with null after the timeout', async () => {
    vi.useFakeTimers()
    try {
      const pending = whenMounted(ref<string | null>(null), 100)
      vi.advanceTimersByTime(100)
      await expect(pending).resolves.toBeNull()
    } finally {
      vi.useRealTimers()
    }
  })
})
