import { mount, type VueWrapper } from '@vue/test-utils'
import { nextTick } from 'vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { systemHealthApi, type SystemHealthOverview } from '../api/systemHealth'
import { i18n } from '../i18n'
import SystemHealthOverviewView from './SystemHealthOverview.vue'

vi.mock('vue-router', () => ({ useRouter: () => ({ push: vi.fn() }) }))
vi.mock('../api/systemHealth', () => ({
  systemHealthApi: { overview: vi.fn(), exportReport: vi.fn() }
}))

let hidden = false
let wrapper: VueWrapper | null = null
let nowMs = new Date(2026, 0, 1, 12, 0, 0).getTime()

function okOverview(): SystemHealthOverview {
  return {
    status: 'ok',
    generatedAt: nowMs,
    refreshIntervalSeconds: 5,
    moduleTimeoutMs: 1200,
    redacted: false,
    viewerScope: 'system',
    modules: [
      {
        module: 'service',
        status: 'ok',
        sampledAt: nowMs,
        durationMs: 4,
        timedOut: false,
        detailPath: '/system',
        metrics: [{ key: 'uptimeSeconds', kind: 'seconds', value: 100 }],
        issues: []
      }
    ],
    issues: []
  }
}

async function flush(): Promise<void> {
  for (let index = 0; index < 6; index++) await Promise.resolve()
  await nextTick()
  await Promise.resolve()
}

function mountView(): VueWrapper {
  wrapper = mount(SystemHealthOverviewView, {
    global: {
      plugins: [i18n],
      stubs: {
        'el-tag': { props: ['type'], template: '<span class="el-tag" :data-type="type"><slot /></span>' },
        'el-select': { template: '<div><slot /></div>' },
        'el-option': true,
        'el-button': {
          props: ['disabled', 'loading'],
          emits: ['click'],
          template: '<button :disabled="disabled" @click="$emit(\'click\')"><slot /></button>'
        },
        'el-alert': {
          props: ['title', 'description', 'type'],
          template: '<div class="el-alert" :data-type="type"><span class="title">{{ title }}</span><span class="desc">{{ description }}</span></div>'
        },
        HealthIssueTable: { template: '<div class="issues-stub" />' }
      }
    }
  })
  return wrapper
}

function overviewMock() {
  return vi.mocked(systemHealthApi.overview)
}

beforeEach(() => {
  vi.useFakeTimers()
  nowMs = new Date(2026, 0, 1, 12, 0, 0).getTime()
  vi.setSystemTime(nowMs)
  localStorage.clear()
  hidden = false
  Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden })
  overviewMock().mockReset()
  overviewMock().mockResolvedValue(okOverview())
})

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  vi.clearAllTimers()
  vi.useRealTimers()
})

describe('SystemHealthOverview 数据失效状态', () => {
  it('刷新成功时展示正常颜色，并按刷新周期自动刷新', async () => {
    const view = mountView()
    await flush()

    expect(overviewMock()).toHaveBeenCalledTimes(1)
    expect(view.find('[data-test="health-overall"]').text()).toBe('正常')
    expect(view.find('[data-test="health-overall"]').attributes('data-snapshot-state')).toBe('live')
    expect(view.find('[data-test="health-snapshot-state"]').attributes('data-state')).toBe('live')
    expect(view.find('[data-test="health-stale-banner"]').exists()).toBe(false)
    expect(view.find('[data-test="health-module-service"]').attributes('data-snapshot-state')).toBe('live')
    expect(view.find('[data-test="health-module-status-service"]').text()).toBe('正常')
    expect(view.find('[data-test="health-last-success"]').text()).toContain('2026-01-01 12:00:00')
    expect(view.find('[data-test="health-data-age"]').text()).toContain('0 秒')

    await vi.advanceTimersByTimeAsync(5000)
    await flush()
    expect(overviewMock()).toHaveBeenCalledTimes(2)
    expect(view.find('[data-test="health-overall"]').text()).toBe('正常')
  })

  it('请求失败后保留最后数据并明确标记连接中断，断网 15 秒后不再显示绿色健康', async () => {
    let failing = false
    overviewMock().mockImplementation(async () => {
      if (failing) throw new Error('network down')
      return okOverview()
    })
    const view = mountView()
    await flush()
    expect(view.find('[data-test="health-overall"]').text()).toBe('正常')

    failing = true
    await vi.advanceTimersByTimeAsync(5000)
    await flush()
    expect(overviewMock()).toHaveBeenCalledTimes(2)

    expect(view.find('[data-test="health-overall"]').text()).toBe('连接中断')
    expect(view.find('[data-test="health-overall"]').attributes('data-snapshot-state')).toBe('disconnected')
    expect(view.find('[data-test="health-snapshot-state"]').attributes('data-state')).toBe('disconnected')
    const banner = view.find('[data-test="health-stale-banner"]')
    expect(banner.exists()).toBe(true)
    expect(banner.attributes('data-state')).toBe('disconnected')
    expect(banner.text()).toContain('已连续 1 次刷新失败')
    expect(banner.text()).toContain('最后成功更新')
    expect(view.find('[data-test="health-load-error"]').exists()).toBe(true)
    expect(view.find('[data-test="health-retry-countdown"]').text()).toContain('5 秒后自动重试')
    // 最后一次成功数据仍保留，但卡片不再显示绿色状态
    expect(view.find('[data-test="health-module-service"]').exists()).toBe(true)
    expect(view.find('[data-test="health-module-service"]').attributes('data-snapshot-state')).toBe('disconnected')
    expect(view.find('[data-test="health-module-service"]').classes()).toContain('is-snapshot-disconnected')
    expect(view.find('[data-test="health-module-status-service"]').text()).toBe('连接中断')
    expect(view.find('[data-test="health-last-success"]').text()).toContain('2026-01-01 12:00:00')

    // 距最后成功 15 秒：仍保留旧数据，但状态为连接中断而非正常
    await vi.advanceTimersByTimeAsync(10000)
    await flush()
    expect(view.find('[data-test="health-overall"]').text()).toBe('连接中断')
    expect(view.find('[data-test="health-data-age"]').text()).toContain('15 秒')
    expect(view.find('[data-test="health-overall"]').text()).not.toBe('正常')
    expect(view.find('[data-test="health-module-service"]').exists()).toBe(true)
  })

  it('连续失败后按退避间隔重试，恢复成功后回到正常周期', async () => {
    let failing = false
    overviewMock().mockImplementation(async () => {
      if (failing) throw new Error('down')
      return okOverview()
    })
    const view = mountView()
    await flush()
    const calls = () => overviewMock().mock.calls.length

    failing = true
    await vi.advanceTimersByTimeAsync(5000)
    await flush()
    expect(calls()).toBe(2) // t=5 第 1 次失败，5 秒后重试

    await vi.advanceTimersByTimeAsync(5000)
    await flush()
    expect(calls()).toBe(3) // t=10 第 2 次失败，10 秒后重试

    await vi.advanceTimersByTimeAsync(9000)
    await flush()
    expect(calls()).toBe(3)
    await vi.advanceTimersByTimeAsync(1000)
    await flush()
    expect(calls()).toBe(4) // t=20 第 3 次失败，20 秒后重试

    await vi.advanceTimersByTimeAsync(19000)
    await flush()
    expect(calls()).toBe(4)
    await vi.advanceTimersByTimeAsync(1000)
    await flush()
    expect(calls()).toBe(5) // t=40 第 4 次失败，40 秒后重试

    await vi.advanceTimersByTimeAsync(39000)
    await flush()
    expect(calls()).toBe(5)
    await vi.advanceTimersByTimeAsync(1000)
    await flush()
    expect(calls()).toBe(6) // t=80 第 5 次失败，封顶 60 秒后重试

    await vi.advanceTimersByTimeAsync(59000)
    await flush()
    expect(calls()).toBe(6)
    await vi.advanceTimersByTimeAsync(1000)
    await flush()
    expect(calls()).toBe(7) // t=140 第 6 次失败

    failing = false
    await vi.advanceTimersByTimeAsync(60000)
    await flush()
    expect(calls()).toBe(8) // t=200 恢复成功
    expect(view.find('[data-test="health-overall"]').text()).toBe('正常')
    expect(view.find('[data-test="health-stale-banner"]').exists()).toBe(false)
    expect(view.find('[data-test="health-module-status-service"]').text()).toBe('正常')
    expect(view.find('[data-test="health-retry-countdown"]').exists()).toBe(false)

    await vi.advanceTimersByTimeAsync(5000)
    await flush()
    expect(calls()).toBe(9) // 恢复后按 5 秒正常周期刷新
  })

  it('慢接口在途时不累积并发请求；延迟超过 2 个周期变黄，超过 3 个周期变灰，恢复后重新计算', async () => {
    let call = 0
    let resolveSecond!: (value: SystemHealthOverview) => void
    overviewMock().mockImplementation(() => {
      call += 1
      if (call === 1) return Promise.resolve(okOverview())
      if (call === 2) return new Promise<SystemHealthOverview>(resolve => { resolveSecond = resolve })
      return Promise.resolve(okOverview())
    })
    const view = mountView()
    await flush()
    expect(call).toBe(1)

    await vi.advanceTimersByTimeAsync(5000)
    await flush()
    expect(call).toBe(2)
    expect(view.find('[data-test="health-refresh-now"]').attributes('disabled')).toBeDefined()

    // t=11 距上次成功 11 秒（>2 个周期）：延迟，黄色预警
    await vi.advanceTimersByTimeAsync(6000)
    await flush()
    expect(call).toBe(2)
    expect(view.find('[data-test="health-snapshot-state"]').attributes('data-state')).toBe('delayed')
    expect(view.find('[data-test="health-overall"]').text()).toBe('数据延迟')
    expect(view.find('[data-test="health-module-service"]').classes()).toContain('is-snapshot-delayed')
    expect(view.find('[data-test="health-module-status-service"]').text()).toBe('数据延迟')

    // t=17 距上次成功 17 秒（>3 个周期）：过期，灰色处理
    await vi.advanceTimersByTimeAsync(6000)
    await flush()
    expect(call).toBe(2)
    expect(view.find('[data-test="health-snapshot-state"]').attributes('data-state')).toBe('expired')
    expect(view.find('[data-test="health-overall"]').text()).toBe('数据已过期')
    expect(view.find('[data-test="health-module-service"]').classes()).toContain('is-snapshot-expired')
    expect(view.find('[data-test="health-module-status-service"]').text()).toBe('数据已过期')
    expect(view.find('[data-test="health-stale-banner"]').attributes('data-state')).toBe('expired')

    // 慢请求持续 30 秒仍未返回，请求数始终为 2
    await vi.advanceTimersByTimeAsync(30000)
    await flush()
    expect(call).toBe(2)

    resolveSecond(okOverview())
    await flush()
    expect(view.find('[data-test="health-snapshot-state"]').attributes('data-state')).toBe('live')
    expect(view.find('[data-test="health-overall"]').text()).toBe('正常')
    expect(view.find('[data-test="health-module-service"]').classes()).not.toContain('is-snapshot-expired')
    expect(view.find('[data-test="health-stale-banner"]').exists()).toBe(false)
    expect(view.find('[data-test="health-refresh-now"]').attributes('disabled')).toBeUndefined()

    await vi.advanceTimersByTimeAsync(5000)
    await flush()
    expect(call).toBe(3)
  })

  it('页面隐藏期间停止轮询，回到前台后立即补刷', async () => {
    const view = mountView()
    await flush()
    expect(overviewMock()).toHaveBeenCalledTimes(1)

    hidden = true
    document.dispatchEvent(new Event('visibilitychange'))
    await vi.advanceTimersByTimeAsync(60000)
    await flush()
    expect(overviewMock()).toHaveBeenCalledTimes(1)

    hidden = false
    document.dispatchEvent(new Event('visibilitychange'))
    await flush()
    expect(overviewMock()).toHaveBeenCalledTimes(2)
    expect(view.find('[data-test="health-overall"]').text()).toBe('正常')

    await vi.advanceTimersByTimeAsync(5000)
    await flush()
    expect(overviewMock()).toHaveBeenCalledTimes(3)
  })

  it('网络恢复事件触发立即刷新并重新计算健康状态', async () => {
    let failing = false
    overviewMock().mockImplementation(async () => {
      if (failing) throw new Error('offline')
      return okOverview()
    })
    const view = mountView()
    await flush()

    failing = true
    await vi.advanceTimersByTimeAsync(5000)
    await flush()
    expect(view.find('[data-test="health-overall"]').text()).toBe('连接中断')
    expect(overviewMock()).toHaveBeenCalledTimes(2)

    // 原本下一次退避重试在 t=10，t=6 收到 online 事件后立即重试
    failing = false
    await vi.advanceTimersByTimeAsync(1000)
    window.dispatchEvent(new Event('online'))
    await flush()
    expect(overviewMock()).toHaveBeenCalledTimes(3)
    expect(view.find('[data-test="health-overall"]').text()).toBe('正常')
    expect(view.find('[data-test="health-stale-banner"]').exists()).toBe(false)
    expect(view.find('[data-test="health-module-status-service"]').text()).toBe('正常')
    expect(view.find('[data-test="health-retry-countdown"]').exists()).toBe(false)

    // 恢复后下一次按基础周期刷新，而不是继续旧的退避计时
    await vi.advanceTimersByTimeAsync(5000)
    await flush()
    expect(overviewMock()).toHaveBeenCalledTimes(4)
  })
})