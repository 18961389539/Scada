import { ref, type Ref } from 'vue'
import { useRouter } from 'vue-router'
import { errorMessage } from '../api/http'
import { loadPublishedScreenIndex } from '../screens/screenTagIndex'
import type { AlarmEvent } from '../types'
import { tr } from '../i18n'
import { readLastNumber, rememberNumber } from './lastChoice'

function screenChoiceKey(tagId: number): string {
  return `alarm_screen_${tagId}`
}

/**
 * 报警 → 画面下钻：按测点索引已发布画面，单个命中直接跳转，多个命中交给选择器。
 * 索引只建一次，一次请求取回。解析不了的画面由服务端跳过。
 */
export function useAlarmScreenLocator(actionError: Ref<string>) {
  const router = useRouter()
  const screenPicker = ref(false)
  const screenMatches = ref<{ id: number; name: string }[]>([])
  const pickedScreenId = ref<number | null>(null)
  let screenPickTagId: number | null = null
  let screenIndex: Map<number, { id: number; name: string }[]> | null = null
  let screenIndexPromise: Promise<void> | null = null

  async function ensureScreenIndex(): Promise<void> {
    if (screenIndex) return
    if (!screenIndexPromise) screenIndexPromise = loadPublishedScreenIndex()
      .then(index => { screenIndex = index })
      .catch(error => { screenIndexPromise = null; throw error })
    await screenIndexPromise
  }

  function preferScreen(tagId: number, matches: { id: number; name: string }[]): number {
    const last = readLastNumber(screenChoiceKey(tagId))
    return matches.find(item => item.id === last)?.id ?? matches[0].id
  }

  async function openAlarmScreen(alarm: AlarmEvent): Promise<void> {
    actionError.value = ''
    if (!alarm.tagId) { actionError.value = tr('alarmUx.noScreen'); return }
    try { await ensureScreenIndex() }
    catch (error) { actionError.value = errorMessage(error, tr('alarmUx.screenLookupFailed')); return }
    const matches = screenIndex?.get(alarm.tagId) ?? []
    if (!matches.length) { actionError.value = tr('alarmUx.noScreen'); return }
    if (matches.length === 1) {
      rememberNumber(screenChoiceKey(alarm.tagId), matches[0].id)
      await router.push(`/screens/${matches[0].id}`)
      return
    }
    screenPickTagId = alarm.tagId
    screenMatches.value = matches
    pickedScreenId.value = preferScreen(alarm.tagId, matches)
    screenPicker.value = true
  }

  function goScreen(id: number): void {
    if (screenPickTagId != null) rememberNumber(screenChoiceKey(screenPickTagId), id)
    screenPicker.value = false
    screenPickTagId = null
    void router.push(`/screens/${id}`)
  }

  return { screenPicker, screenMatches, pickedScreenId, ensureScreenIndex, openAlarmScreen, goScreen }
}
