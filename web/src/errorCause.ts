import { tr } from './i18n'

// 运维故障三分类的统一文案：通讯错误 / 网关队列满 / 配置不一致（存储、其他兜底）。
// 与后端 DeviceErrorClassifier 的 NameOf 值一一对应。
export function errorCauseLabel(cause?: string | null): string {
  switch (cause) {
    case 'communication': return tr('errorCause.communication')
    case 'gateway_queue_full': return tr('errorCause.gatewayQueueFull')
    case 'configuration_mismatch': return tr('errorCause.configurationMismatch')
    case 'storage': return tr('errorCause.storage')
    case 'other': return tr('errorCause.other')
    default: return ''
  }
}

export function errorCauseTagType(cause?: string | null): 'danger' | 'warning' | 'info' {
  if (cause === 'configuration_mismatch') return 'warning'
  if (cause === 'gateway_queue_full' || cause === 'storage') return 'warning'
  return cause === 'communication' ? 'danger' : 'info'
}