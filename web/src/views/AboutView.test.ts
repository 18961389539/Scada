import { mount, type VueWrapper } from '@vue/test-utils'
import { nextTick } from 'vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { i18n } from '../i18n'
import { systemApi } from '../api/system'
import AboutView from './AboutView.vue'

vi.mock('../api/system', () => ({
  systemApi: { buildInfo: vi.fn() }
}))

let wrapper: VueWrapper | null = null

async function flush(): Promise<void> {
  for (let index = 0; index < 6; index++) await Promise.resolve()
  await nextTick()
}

function mountView(): VueWrapper {
  wrapper = mount(AboutView, {
    global: {
      plugins: [i18n],
      stubs: {
        'el-button': { props: ['loading'], template: '<button :disabled="loading"><slot /></button>' },
        'el-alert': { props: ['title', 'type'], template: '<div class="alert-stub">{{ title }}</div>' },
        'router-link': { props: ['to'], template: '<a><slot /></a>' }
      }
    }
  })
  return wrapper
}

beforeEach(() => {
  vi.mocked(systemApi.buildInfo).mockReset()
})

afterEach(() => {
  wrapper?.unmount()
  wrapper = null
})

describe('AboutView', () => {
  it('显示后端返回的版本、提交号、构建时间与数据库 schema', async () => {
    vi.mocked(systemApi.buildInfo).mockResolvedValue({
      product: 'Scada',
      version: '0.1.0',
      commit: 'd8379bd',
      buildTime: '2026-12-25T23:18:00+08:00',
      schema: { config: '31', runtime: '31', history: '1' }
    })
    const view = mountView()
    await flush()

    expect(view.find('[data-test="about-product"]').text()).toBe('Scada')
    expect(view.find('[data-test="about-version"]').text()).toBe('0.1.0')
    expect(view.find('[data-test="about-commit"]').text()).toBe('d8379bd')
    expect(view.find('[data-test="about-build-time"]').text()).toBe('2026-12-25T23:18:00+08:00')
    expect(view.find('[data-test="about-schema"]').text()).toContain('31')
    expect(view.find('[data-test="about-schema"]').text()).toContain('1')
  })

  it('读取失败时明确提示而不是显示空版本', async () => {
    vi.mocked(systemApi.buildInfo).mockRejectedValue(new Error('network down'))
    const view = mountView()
    await flush()

    expect(view.find('[data-test="about-error"]').exists()).toBe(true)
    expect(view.find('[data-test="about-info"]').exists()).toBe(false)
  })
})
