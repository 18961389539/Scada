import { nextTick, onBeforeUnmount, onMounted, ref } from 'vue'
import * as echarts from '../../charts'
import { errorMessage } from '../../api/http'
import { qualityApi } from '../../api'
import { tr } from '../../i18n'
import { chartPalette, onThemeChanged } from '../../theme'
import type { QualitySummary } from '../../types'
import { formatPercent } from './quality.mapper'

export interface QualityDashboardFilterSnapshot {
  days: number
  areaId: number | null
  productId: number | null
  batchNo: string
  deviceId: number | null
}

export interface QualityChartsOptions {
  getFilters: () => QualityDashboardFilterSnapshot
  onDefectDrill: (defectCodeId: number) => void
  onDayDrill: (startTs: number, endTs: number) => void
}

/**
 * 质量看板汇总、ECharts 实例与窗口/主题监听。
 * 页面卸载时统一释放图表和监听，迟到的汇总响应不会再写回已离开的页面。
 */
export function useQualityCharts(options: QualityChartsOptions) {
  const summary = ref<QualitySummary | null>(null)
  const summaryError = ref('')
  const trendChartRef = ref<HTMLDivElement>()
  const paretoChartRef = ref<HTMLDivElement>()
  let trendChart: echarts.ECharts | null = null
  let paretoChart: echarts.ECharts | null = null
  let summarySeq = 0
  let disposeTheme: (() => void) | undefined
  let disposed = false

  function renderSummary(): void {
    if (!summary.value) return
    if (trendChartRef.value && !trendChart) trendChart = echarts.init(trendChartRef.value)
    if (paretoChartRef.value && !paretoChart) paretoChart = echarts.init(paretoChartRef.value)
    const data = summary.value
    const palette = chartPalette()
    const tooltip = {
      backgroundColor: palette.annotationBg,
      borderColor: palette.split,
      textStyle: { color: palette.annotationText }
    }
    const split = { lineStyle: { color: palette.split } }
    const trendTooltip = {
      trigger: 'axis',
      ...tooltip,
      formatter: (params: unknown) => {
        const list = Array.isArray(params)
          ? params as Array<{ dataIndex?: number }>
          : [params as { dataIndex?: number }]
        const day = list[0]?.dataIndex == null ? null : data.byDay[list[0].dataIndex]
        if (!day) return ''
        if (day.total === 0) return `${day.date}<br/>${tr('quality.noInspectionRecord')}`
        return `${day.date}<br/>${tr('quality.passed')} ${day.passed} / ${tr('quality.total')} ${day.total}<br/>${tr('quality.yield')} ${formatPercent(day.yield)}`
      }
    }
    trendChart?.setOption({
      textStyle: { color: palette.text },
      tooltip: trendTooltip,
      grid: { left: 50, right: 20, top: 20, bottom: 34 },
      xAxis: {
        type: 'category',
        data: data.byDay.map(day => day.date),
        axisLabel: { color: palette.muted },
        splitLine: split
      },
      yAxis: {
        type: 'value',
        min: 0,
        max: 100,
        axisLabel: { formatter: '{value}%', color: palette.muted },
        splitLine: split
      },
      series: [{
        name: tr('quality.yield'),
        type: 'line',
        smooth: true,
        showSymbol: true,
        connectNulls: false,
        data: data.byDay.map(day => day.yield == null ? null : Number((day.yield * 100).toFixed(2)))
      }]
    }, true)

    const totalDefects = data.byDefect.reduce((sum, point) => sum + point.count, 0)
    let running = 0
    paretoChart?.setOption({
      textStyle: { color: palette.text },
      tooltip: { trigger: 'axis', axisPointer: { type: 'shadow' }, ...tooltip },
      grid: { left: 50, right: 50, top: 20, bottom: 60 },
      xAxis: {
        type: 'category',
        data: data.byDefect.map(point => point.name),
        axisLabel: { interval: 0, rotate: 25, color: palette.muted },
        splitLine: split
      },
      yAxis: [
        {
          type: 'value',
          name: tr('quality.defectCount'),
          nameTextStyle: { color: palette.muted },
          axisLabel: { color: palette.muted },
          splitLine: split
        },
        {
          type: 'value',
          min: 0,
          max: 100,
          axisLabel: { formatter: '{value}%', color: palette.muted },
          splitLine: split
        }
      ],
      series: [
        {
          name: tr('quality.defectCount'),
          type: 'bar',
          data: data.byDefect.map(point => point.count),
          barMaxWidth: 28
        },
        {
          name: tr('quality.cumulative'),
          type: 'line',
          yAxisIndex: 1,
          smooth: false,
          showSymbol: true,
          data: data.byDefect.map(point => {
            running += point.count
            return totalDefects > 0 ? Number((running / totalDefects * 100).toFixed(2)) : 0
          })
        }
      ]
    }, true)

    type ChartClickParams = { componentType?: string; seriesType?: string; dataIndex?: number }
    paretoChart?.off('click')
    paretoChart?.on('click', params => {
      const event = params as ChartClickParams
      if (event.componentType !== 'series' || event.seriesType !== 'bar' || event.dataIndex == null) return
      const point = data.byDefect[event.dataIndex]
      if (point?.defectCodeId) options.onDefectDrill(point.defectCodeId)
    })
    trendChart?.off('click')
    trendChart?.on('click', params => {
      const event = params as ChartClickParams
      if (event.componentType !== 'series' || event.dataIndex == null) return
      const day = data.byDay[event.dataIndex]
      if (!day || day.total === 0) return
      const start = Math.max(day.startTs, data.fromTs)
      const end = Math.min(day.endTs, data.toTs)
      if (start > end) return
      options.onDayDrill(start, end)
    })
  }

  async function loadSummary(): Promise<void> {
    if (disposed) return
    const seq = ++summarySeq
    try {
      const filters = options.getFilters()
      const to = Date.now()
      const from = to - filters.days * 24 * 3600_000
      const result = await qualityApi.summary({
        from,
        to,
        areaId: filters.areaId ?? undefined,
        productId: filters.productId ?? undefined,
        batchNo: filters.batchNo.trim() || undefined,
        deviceId: filters.deviceId ?? undefined
      })
      if (disposed || seq !== summarySeq) return
      summary.value = result
      summaryError.value = ''
      await nextTick()
      if (disposed || seq !== summarySeq) return
      renderSummary()
    } catch (error) {
      if (disposed || seq !== summarySeq) return
      summaryError.value = errorMessage(error, tr('quality.loadFailed'))
    }
  }

  function resize(): void {
    trendChart?.resize()
    paretoChart?.resize()
  }

  onMounted(() => {
    window.addEventListener('resize', resize)
    disposeTheme = onThemeChanged(() => renderSummary())
  })

  onBeforeUnmount(() => {
    disposed = true
    summarySeq++
    disposeTheme?.()
    disposeTheme = undefined
    window.removeEventListener('resize', resize)
    trendChart?.dispose()
    paretoChart?.dispose()
    trendChart = null
    paretoChart = null
  })

  return {
    summary,
    summaryError,
    trendChartRef,
    paretoChartRef,
    loadSummary,
    renderSummary,
    resize
  }
}
