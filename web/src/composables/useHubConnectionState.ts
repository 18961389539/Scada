import { onBeforeUnmount, ref, type Ref } from 'vue'
import { hubState, onHubStateChange, type HubState } from '../realtime/hub'

/** 响应式读取共享实时连接状态（失联/重连中/已连接）；不注册消费者，不会单独触发建连。 */
export function useHubConnectionState(): Ref<HubState> {
  const state = ref<HubState>(hubState().value)
  const stop = onHubStateChange(next => { state.value = next })
  onBeforeUnmount(stop)
  return state
}