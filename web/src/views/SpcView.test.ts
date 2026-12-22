import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick } from 'vue'
import { areaApi, deviceApi, spcApi, tagApi } from '../api'
import type { SpcChart, SpcSample } from '../types'
import SpcView from './SpcView.vue'

vi.mock('../api', () => ({
  areaApi: { list: vi.fn() },
  deviceApi: { list: vi.fn() },
  tagApi: { list: vi.fn() },
  spcApi: {
    charts: vi.fn(), chart: vi.fn(), samples: vi.fn(), violations: vi.fn(),
    create: vi.fn(), update: vi.fn(), resetLimits: vi.fn(), remove: vi.fn()
  }
}))
vi.mock('../api/http', () => ({ errorMessage: (_error: unknown, fallback: string) => fallback }))
vi.mock('../components/ShiftTimeZoneBar.vue', () => ({ default: { name: 'ShiftTimeZoneBar', render: () => null } }))
vi.mock('../charts', () => ({
  init: vi.fn((el: HTMLElement) => ({
    getDom: () => el,
    setOption: vi.fn(),
    on: vi.fn(),
    resize: vi.fn(),
    dispose: vi.fn()
  }))
}))
vi.mock('../theme', () => ({
  chartPalette: () => ({ muted: '#000', split: '#000', text: '#000', annotationBg: '#fff', annotationText: '#000', zoom: {} }),
  onThemeChanged: () => () => undefined
}))
vi.mock('../access/policies', async importOriginal => {
  const actual = await importOriginal<typeof import('../access/policies')>()
  return { ...actual, can: () => false }
})
vi.mock('../stores/auth', () => ({ useAuthStore: () => ({ user: null }) }))
vi.mock('vue-router', () => ({ useRoute: () => ({ query: {} }) }))
vi.mock('element-plus', () => ({
  ElMessage: { success: vi.fn(), error: vi.fn() },
  ElMessageBox: { confirm: vi.fn().mockResolvedValue(undefined) }
}))

const SERIES_DEBOUNCE_MS = 200
const AUTO_REFRESH_MS = 30000
let hidden = false

const ElSelectStub = defineComponent({
  name: 'ElSelect',
  props: { modelValue: { type: null, default: undefined } },
  emits: ['update:modelValue', 'change'],
  setup(_props, { slots }) {
    return () => h('div', { class: 'el-select-stub' }, slots.default?.())
  }
})
const ElButtonStub = defineComponent({
  name: 'ElButton',
  emits: ['click'],
  setup(_props, { slots, emit, attrs }) {
    return () => h('button', { ...attrs, onClick: () => emit('click') }, slots.default?.())
  }
})
const ElPopconfirmStub = defineComponent({
  name: 'ElPopconfirm',
  setup(_props, { slots }) {
    return () => h('div', null, slots.reference?.())
  }
})
const ElAlertStub = defineComponent({
  name: 'ElAlert',
  props: { title: { type: String, default: '' } },
  setup(props) {
    return () => h('div', { class: 'el-alert-stub' }, props.title)
  }
})
const stubs = {
  'el-select': ElSelectStub,
  'el-button': ElButtonStub,
  'el-popconfirm': ElPopconfirmStub,
  'el-alert': ElAlertStub,
  'el-option': true,
  'el-empty': true,
  'el-tag': true,
  'el-table': true,
  'el-table-column': true,
  'el-dialog': true,
  'el-form': true,
  'el-form-item': true,
  'el-row': true,
  'el-col': true,
  'el-input': true,
  'el-input-number': true,
  'el-switch': true,
  'el-checkbox': true,
  'router-link': true
}
const loadingDirective = {
  mounted(el: HTMLElement, binding: { value: boolean }) { el.dataset.loading = String(binding.value) },
  updated(el: HTMLElement, binding: { value: boolean }) { el.dataset.loading = String(binding.value) }
}

function makeChart(id: number, name: string): SpcChart {
  return {
    id, name, enabled: true, areaId: 1, tagId: 10 + id, tagName: `T${id}`, unit: 'mm',
    chartType: 'Individuals', subgroupSize: 1, samplingMode: 'Timer', samplingIntervalSec: 60,
    productId: null, deviceId: null, processVersion: '', baselineSubgroups: 25, autoLimits: true,
    centerLine: null, upperControlLimit: null, lowerControlLimit: null, rangeCenter: null,
    rangeUpperControlLimit: null, rangeLowerControlLimit: null, limitsEstablishedTs: null, limitsProvisional: false,
    specUpperLimit: null, specLowerLimit: null, ruleBeyond3Sigma: true, ruleTwoOfThreeBeyond2Sigma: true,
    ruleFourOfFiveBeyond1Sigma: true, ruleEightOnOneSide: true, ruleRangeBeyondLimit: true,
    alarmDuringBaseline: false, formalAlarmLevel: null, description: '', revision: 1,
    validSubgroups: 0, latestSample: null, skipReason: null, activeRules: []
  }
}
function makeSample(id: number, mean: number): SpcSample {
  return {
    id, ts: 1_700_000_000_000 + id * 1000, mean, range: 0, subgroupSize: 1, valuesJson: `[${mean}]`,
    centerLine: 0, upperControlLimit: 10, lowerControlLimit: -10, rangeCenter: 0,
    rangeUpperControlLimit: 5, rangeLowerControlLimit: 0, ruleCodes: '', cp: null, cpk: null,
    gapBefore: false, rangeValid: true, limitsProvisional: false
  }
}

async function flushMicrotasks(rounds = 40): Promise<void> {
  for (let i = 0; i < rounds; i++) await Promise.resolve()
  await nextTick()
}

const wrappers: VueWrapper[] = []
function mountView(): VueWrapper {
  const wrapper = mount(SpcView, {
    global: {
      stubs,
      directives: { loading: loadingDirective },
      mocks: { $t: (key: string, args?: unknown[]) => (Array.isArray(args) ? `${key}:${args.join(',')}` : key) }
    }
  })
  wrappers.push(wrapper)
  return wrapper
}
function selects(wrapper: VueWrapper) {
  return wrapper.findAllComponents(ElSelectStub)
}
async function pickChart(wrapper: VueWrapper, id: number | undefined): Promise<void> {
  selects(wrapper)[0].vm.$emit('update:modelValue', id)
  await flushMicrotasks()
}
async function pickRange(wrapper: VueWrapper, hours: number): Promise<void> {
  selects(wrapper)[1].vm.$emit('update:modelValue', hours)
  await flushMicrotasks()
}
async function advance(ms: number): Promise<void> {
  await vi.advanceTimersByTimeAsync(ms)
  await flushMicrotasks()
}
async function mountLoaded(): Promise<VueWrapper> {
  const wrapper = mountView()
  await flushMicrotasks()
  await advance(SERIES_DEBOUNCE_MS)
  return wrapper
}
function clearSeriesCalls(): void {
  vi.mocked(spcApi.samples).mockClear()
  vi.mocked(spcApi.violations).mockClear()
  vi.mocked(spcApi.chart).mockClear()
}
function seriesCallIds(): number[] {
  return vi.mocked(spcApi.samples).mock.calls.map(call => call[0])
}

beforeEach(() => {
  vi.useFakeTimers()
  hidden = false
  Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden })
  vi.mocked(areaApi.list).mockResolvedValue([])
  vi.mocked(deviceApi.list).mockResolvedValue([])
  vi.mocked(tagApi.list).mockResolvedValue([])
  vi.mocked(spcApi.charts).mockResolvedValue([makeChart(1, 'C1'), makeChart(2, 'C2')])
  vi.mocked(spcApi.chart).mockImplementation(async (id: number) => makeChart(id, `C${id}`))
  vi.mocked(spcApi.samples).mockResolvedValue([])
  vi.mocked(spcApi.violations).mockResolvedValue([])
})
afterEach(() => {
  while (wrappers.length) wrappers.pop()?.unmount()
  vi.clearAllTimers()
  vi.useRealTimers()
})

describe('SpcView 查询调度', () => {
  it('初次加载和切换一次控制图都只发一组请求', async () => {
    const wrapper = mountView()
    await flushMicrotasks()
    // 防抖窗口内不请求
    expect(spcApi.samples).not.toHaveBeenCalled()
    await advance(SERIES_DEBOUNCE_MS)
    expect(spcApi.samples).toHaveBeenCalledTimes(1)
    expect(spcApi.violations).toHaveBeenCalledTimes(1)
    expect(spcApi.chart).toHaveBeenCalledTimes(1)
    expect(seriesCallIds()).toEqual([1])
    expect(wrapper.text()).toContain('T1')

    clearSeriesCalls()
    await pickChart(wrapper, 2)
    expect(spcApi.samples).not.toHaveBeenCalled()
    await advance(SERIES_DEBOUNCE_MS)
    expect(spcApi.samples).toHaveBeenCalledTimes(1)
    expect(spcApi.violations).toHaveBeenCalledTimes(1)
    expect(spcApi.chart).toHaveBeenCalledTimes(1)
    expect(seriesCallIds()).toEqual([2])
    expect(wrapper.text()).toContain('T2')
    // 不会出现 @change + watch 的第二组请求
    await advance(1000)
    expect(spcApi.samples).toHaveBeenCalledTimes(1)
  })

  it('控制图与时间范围同时变化合并为一组请求', async () => {
    const wrapper = await mountLoaded()
    clearSeriesCalls()
    await pickChart(wrapper, 2)
    await pickRange(wrapper, 24)
    await advance(SERIES_DEBOUNCE_MS)
    expect(spcApi.samples).toHaveBeenCalledTimes(1)
    expect(spcApi.violations).toHaveBeenCalledTimes(1)
    expect(spcApi.chart).toHaveBeenCalledTimes(1)
    expect(seriesCallIds()).toEqual([2])
    const params = vi.mocked(spcApi.samples).mock.calls[0][1]
    expect(params?.to! - params?.from!).toBe(24 * 3600_000)
    expect(params?.take).toBe(2000)
  })

  it('连续切换 10 次只请求并展示最后一次选择', async () => {
    vi.mocked(spcApi.charts).mockResolvedValue(Array.from({ length: 11 }, (_, index) => makeChart(index + 1, `C${index + 1}`)))
    const wrapper = await mountLoaded()
    clearSeriesCalls()
    for (let id = 2; id <= 11; id++) {
      await pickChart(wrapper, id)
      await advance(50)
      expect(spcApi.samples).not.toHaveBeenCalled()
    }
    await advance(SERIES_DEBOUNCE_MS)
    expect(seriesCallIds()).toEqual([11])
    expect(spcApi.violations).toHaveBeenCalledTimes(1)
    expect(vi.mocked(spcApi.violations).mock.calls[0][0]).toBe(11)
    expect(spcApi.chart).toHaveBeenCalledTimes(1)
    expect(vi.mocked(spcApi.chart).mock.calls[0][0]).toBe(11)
    expect(wrapper.text()).toContain('T11')
  })

  it('切换时主动取消上一次请求，过期响应不会覆盖最终结果', async () => {
    vi.mocked(spcApi.charts).mockResolvedValue([makeChart(1, 'C1'), makeChart(2, 'C2'), makeChart(3, 'C3')])
    const wrapper = await mountLoaded()
    clearSeriesCalls()
    let staleSignal: AbortSignal | undefined
    let resolveStale!: (rows: SpcSample[]) => void
    vi.mocked(spcApi.samples).mockImplementation((id, _params, signal) => {
      if (id === 2) {
        staleSignal = signal
        return new Promise<SpcSample[]>(resolve => { resolveStale = resolve })
      }
      return Promise.resolve([])
    })

    await pickChart(wrapper, 2)
    await advance(SERIES_DEBOUNCE_MS)
    expect(seriesCallIds()).toEqual([2])
    expect(staleSignal?.aborted).toBe(false)
    expect(wrapper.find('.spc-page').attributes('aria-busy')).toBe('true')

    // 切到第三张图后，上一张图在途请求立即被取消（不必等防抖结束）
    await pickChart(wrapper, 3)
    expect(staleSignal?.aborted).toBe(true)
    await advance(SERIES_DEBOUNCE_MS)
    expect(seriesCallIds()).toEqual([2, 3])
    expect(wrapper.find('.spc-page').attributes('aria-busy')).toBe('false')
    expect(wrapper.text()).toContain('T3')
    expect(wrapper.text()).toContain('spc.samplesCount:0')

    // 过期响应即便晚到也不能覆盖第三次选择的结果
    resolveStale([makeSample(1, 1), makeSample(2, 2), makeSample(3, 3)])
    await flushMicrotasks()
    expect(wrapper.text()).toContain('T3')
    expect(wrapper.text()).not.toContain('T2')
    expect(wrapper.text()).toContain('spc.samplesCount:0')
  })

  it('无选中控制图时取消在途请求、清空数据并复位加载状态', async () => {
    vi.mocked(spcApi.charts).mockResolvedValue([makeChart(1, 'C1'), makeChart(2, 'C2')])
    const wrapper = await mountLoaded()
    clearSeriesCalls()
    let pendingSignal: AbortSignal | undefined
    let resolvePending!: (rows: SpcSample[]) => void
    vi.mocked(spcApi.samples).mockImplementation((id, _params, signal) => {
      if (id === 2) {
        pendingSignal = signal
        return new Promise<SpcSample[]>(resolve => { resolvePending = resolve })
      }
      return Promise.resolve([])
    })

    await pickChart(wrapper, 2)
    await advance(SERIES_DEBOUNCE_MS)
    expect(pendingSignal?.aborted).toBe(false)
    expect(wrapper.find('.spc-page').attributes('aria-busy')).toBe('true')

    await pickChart(wrapper, undefined)
    expect(pendingSignal?.aborted).toBe(true)
    expect(wrapper.find('.spc-page').attributes('aria-busy')).toBe('false')
    expect(wrapper.find('[data-test="spc-charts"]').exists()).toBe(false)

    // 清空后重新选择第一张图，旧请求的结果依然不能串入
    await pickChart(wrapper, 1)
    await advance(SERIES_DEBOUNCE_MS)
    expect(seriesCallIds()).toEqual([2, 1])
    resolvePending([makeSample(1, 1), makeSample(2, 2)])
    await flushMicrotasks()
    expect(wrapper.text()).toContain('T1')
    expect(wrapper.text()).toContain('spc.samplesCount:0')
  })

  it('页面隐藏后暂停 30 秒自动刷新，恢复可见时补刷一次', async () => {
    await mountLoaded()
    clearSeriesCalls()
    hidden = true
    document.dispatchEvent(new Event('visibilitychange'))
    await advance(AUTO_REFRESH_MS * 2)
    expect(spcApi.samples).not.toHaveBeenCalled()
    expect(spcApi.violations).not.toHaveBeenCalled()
    expect(spcApi.chart).not.toHaveBeenCalled()

    hidden = false
    document.dispatchEvent(new Event('visibilitychange'))
    await flushMicrotasks()
    expect(spcApi.samples).toHaveBeenCalledTimes(1)
    expect(spcApi.violations).toHaveBeenCalledTimes(1)
    expect(spcApi.chart).toHaveBeenCalledTimes(1)

    clearSeriesCalls()
    await advance(AUTO_REFRESH_MS)
    expect(spcApi.samples).toHaveBeenCalledTimes(1)
  })

  it('手动刷新只通过 watch 发一组请求', async () => {
    const wrapper = await mountLoaded()
    clearSeriesCalls()
    vi.mocked(spcApi.charts).mockClear()
    await wrapper.find('[data-test="spc-refresh"]').trigger('click')
    await flushMicrotasks()
    expect(spcApi.charts).toHaveBeenCalledTimes(1)
    expect(spcApi.samples).not.toHaveBeenCalled()
    await advance(SERIES_DEBOUNCE_MS)
    expect(spcApi.samples).toHaveBeenCalledTimes(1)
    expect(spcApi.violations).toHaveBeenCalledTimes(1)
    expect(spcApi.chart).toHaveBeenCalledTimes(1)
  })
})