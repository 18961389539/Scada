import { getCurrentInstance, onBeforeUnmount, ref } from 'vue'
import { controlApi, type ControlLockout } from '../api/control'
import { errorMessage } from '../api/http'
import { tr } from '../i18n'

const LOCKOUT_POLL_MS = 5000

const lockouts = ref<ControlLockout[]>([])
const loaded = ref(false)
const error = ref('')
let inflight: Promise<void> | null = null
let subscribers = 0
let timer: ReturnType<typeof setInterval> | undefined
let generation = 0

export function activeLockoutsFrom(list: ControlLockout[]): ControlLockout[] {
  return list.filter(item => item.removedTs == null)
}

export async function refreshControlLockouts(): Promise<void> {
  if (inflight) return inflight
  const run = (async () => {
    try {
      const page = await controlApi.lockouts(false)
      lockouts.value = activeLockoutsFrom(page.items)
      loaded.value = true
      error.value = ''
    } catch (e) {
      error.value = errorMessage(e, tr('controlView.failedLoad'))
      throw e
    } finally {
      inflight = null
    }
  })()
  inflight = run
  return run
}

function startPolling(): void {
  if (timer !== undefined) return
  const current = ++generation
  void refreshControlLockouts().catch(() => undefined)
  timer = setInterval(() => {
    if (current !== generation) return
    void refreshControlLockouts().catch(() => undefined)
  }, LOCKOUT_POLL_MS)
}

function stopPolling(): void {
  if (timer === undefined) return
  clearInterval(timer)
  timer = undefined
  generation++
}

function subscribe(): void {
  subscribers++
  if (subscribers === 1) startPolling()
}

function unsubscribe(): void {
  subscribers = Math.max(0, subscribers - 1)
  if (subscribers === 0) stopPolling()
}

export function resetControlLockoutsForTests(): void {
  subscribers = 0
  stopPolling()
  lockouts.value = []
  loaded.value = false
  error.value = ''
  inflight = null
}

export function useActiveLockouts() {
  let subscribed = false
  const on = () => {
    if (!subscribed) { subscribe(); subscribed = true }
  }
  const off = () => {
    if (subscribed) { unsubscribe(); subscribed = false }
  }
  on()
  if (getCurrentInstance()) onBeforeUnmount(off)
  return { lockouts, loaded, error, refresh: refreshControlLockouts, dispose: off }
}

/** 测点自身挂牌或所属设备挂牌，都作用于该测点的控制入口。 */
export function lockoutsFor(tag: { id: number; deviceId?: number | null }, list: ControlLockout[]): ControlLockout[] {
  return list.filter(item => item.tagId === tag.id || (item.deviceId != null && item.deviceId === tag.deviceId))
}

export function lockoutKindLabel(kind: ControlLockout['kind'] | string): string {
  return kind === 'NoOperate' ? tr('controlView.doNotOperate') : tr('controlView.underMaintenance')
}

/** 禁止操作牌拒绝任何人；检修牌只允许挂牌人本人操作。 */
export function lockoutBlocks(item: ControlLockout, userId: number | null | undefined): boolean {
  return item.kind === 'NoOperate' || item.placedByUserId == null || item.placedByUserId !== userId
}

export function lockoutTooltip(item: ControlLockout): string {
  return `${lockoutKindLabel(item.kind)}（${item.placedBy}：${item.reason}）`
}
