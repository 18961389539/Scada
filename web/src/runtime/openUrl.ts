import { ElMessage, ElMessageBox } from 'element-plus'
import { tr } from '../i18n'

/** 打开新窗口；被桌面 WebView 或浏览器拦截时，提示在当前窗口打开或复制地址。 */
export async function openUrl(url: string, target = '_blank', features = 'noopener'): Promise<boolean> {
  if (!url) return false
  try {
    const opened = window.open(url, target, features)
    if (opened && !opened.closed) return true
  } catch {
    // 继续走回退提示
  }
  try {
    await ElMessageBox.confirm(tr('popupBlocked.body', [url]), tr('popupBlocked.title'), {
      type: 'warning',
      confirmButtonText: tr('popupBlocked.openHere'),
      cancelButtonText: tr('popupBlocked.copy'),
      distinguishCancelAndClose: true,
    })
    window.location.assign(url)
    return true
  } catch (action) {
    if (action === 'cancel') {
      try {
        if (navigator.clipboard?.writeText) await navigator.clipboard.writeText(url)
        else {
          const field = document.createElement('textarea')
          field.value = url
          field.setAttribute('readonly', '')
          field.style.position = 'fixed'
          field.style.left = '-9999px'
          document.body.appendChild(field)
          field.select()
          document.execCommand('copy')
          field.remove()
        }
        ElMessage.success(tr('popupBlocked.copied'))
      } catch {
        ElMessage.error(tr('popupBlocked.copyFailed'))
      }
    }
    return false
  }
}
