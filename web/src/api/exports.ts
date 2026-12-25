import { tr } from '../i18n'

export interface ExportAccepted {
  jobId: string
  statusUrl: string
  state?: string
}

export interface ExportJobStatus {
  jobId: string
  state: 'Queued' | 'Running' | 'Completed' | 'Failed'
  processedRows: number
  totalRows: number | null
  error: string | null
}

function authHeaders(token?: string): HeadersInit {
  return token ? { Authorization: `Bearer ${token}` } : {}
}

async function readError(response: Response): Promise<string> {
  const body = await response.text().catch(() => '')
  try {
    const parsed = JSON.parse(body) as { message?: string }
    return (parsed.message ?? body).slice(0, 200)
  } catch {
    return body.slice(0, 200)
  }
}

/**
 * 统一导出下载：小导出直接返回文件；大导出由服务端转后台任务（202），
 * 轮询任务状态完成后再下载结果，避免 10 万条导出卡住浏览器与普通查询。
 */
export async function downloadExport(
  url: string,
  fileName: string,
  token?: string,
  options: { pollIntervalMs?: number; timeoutMs?: number } = {}
): Promise<void> {
  const pollIntervalMs = options.pollIntervalMs ?? 500
  const deadline = Date.now() + (options.timeoutMs ?? 10 * 60 * 1000)
  const { downloadBlob } = await import('../utils')

  let response = await fetch(url, { headers: authHeaders(token) })
  if (response.status === 202) {
    const accepted = (await response.json()) as ExportAccepted
    const statusUrl = accepted.statusUrl ?? `/api/exports/${accepted.jobId}`
    while (Date.now() < deadline) {
      const statusResponse = await fetch(statusUrl, { headers: authHeaders(token) })
      if (!statusResponse.ok) throw new Error(await readError(statusResponse))
      const status = (await statusResponse.json()) as ExportJobStatus
      if (status.state === 'Completed') {
        response = await fetch(`${statusUrl}/download`, { headers: authHeaders(token) })
        break
      }
      if (status.state === 'Failed') throw new Error(status.error || tr('exportJob.failed'))
      await new Promise(resolve => setTimeout(resolve, pollIntervalMs))
    }
    if (response.status === 202) throw new Error(tr('exportJob.timeout'))
  }
  if (!response.ok) throw new Error(await readError(response))
  downloadBlob(await response.blob(), fileName)
}
