import type { ReportTableData } from '../api/reports'

// 同一模板、同一周期的两个归档版本对比：归档件不可修改，前端用两份 DataJson 快照做纯计算即可，
// 不需要额外后端接口。对比只回答三件事——模板列怎么变、缺口补没补上、数值动了多少。
export interface ReportColumnRef { key: string; title: string }
export interface ReportColumnChange { key: string; title: string; base: string; current: string }
export interface ReportCoverageChange { key: string; title: string; baseRatio: number; currentRatio: number }
export interface ReportValueChange { from: number; label: string; columnKey: string; columnTitle: string; decimals: number; base: number | string | null; current: number | string | null }
export interface ReportDiff {
  columnAdded: ReportColumnRef[]
  columnRemoved: ReportColumnRef[]
  columnChanged: ReportColumnChange[]
  coverageResolved: ReportCoverageChange[]
  coverageNew: ReportCoverageChange[]
  baseRatio: number | null
  currentRatio: number | null
  valueChanges: ReportValueChange[]
}

export function diffReportTables(base: ReportTableData, current: ReportTableData): ReportDiff {
  const baseByKey = new Map(base.columns.map(c => [c.key, c]))
  const currentByKey = new Map(current.columns.map(c => [c.key, c]))
  const columnAdded = current.columns.filter(c => !baseByKey.has(c.key)).map(c => ({ key: c.key, title: c.title }))
  const columnRemoved = base.columns.filter(c => !currentByKey.has(c.key)).map(c => ({ key: c.key, title: c.title }))
  const columnChanged: ReportColumnChange[] = []
  for (const c of current.columns) {
    const b = baseByKey.get(c.key)
    if (!b) continue
    // 只比较会改变读数含义的定义：标题、单位、小数位。仅内部重排不算变化。
    if (b.title !== c.title) columnChanged.push({ key: c.key, title: c.title, base: b.title, current: c.title })
    else if ((b.unit ?? '') !== (c.unit ?? '')) columnChanged.push({ key: c.key, title: c.title, base: b.unit ?? '', current: c.unit ?? '' })
    else if (b.decimals !== c.decimals) columnChanged.push({ key: c.key, title: c.title, base: String(b.decimals), current: String(c.decimals) })
  }
  // 覆盖：按列 key 对齐 incomplete 状态，区分“补齐”（旧缺新全）和“新不完整”（旧全新缺）。
  const baseCov = new Map((base.coverage?.columns ?? []).map(c => [c.key, c]))
  const curCov = new Map((current.coverage?.columns ?? []).map(c => [c.key, c]))
  const titleOf = (key: string) => currentByKey.get(key)?.title ?? baseByKey.get(key)?.title ?? key
  const coverageResolved: ReportCoverageChange[] = []
  const coverageNew: ReportCoverageChange[] = []
  for (const [key, cov] of curCov) {
    const b = baseCov.get(key)
    if (!b) continue
    if (b.incomplete && !cov.incomplete) coverageResolved.push({ key, title: titleOf(key), baseRatio: b.ratio, currentRatio: cov.ratio })
    else if (!b.incomplete && cov.incomplete) coverageNew.push({ key, title: titleOf(key), baseRatio: b.ratio, currentRatio: cov.ratio })
  }
  // 数值：按行（周期起点 ts）与列 key 对齐，只记录发生变化的单元格；新增列没有基准值，不参与数值对比。
  const baseRowByFrom = new Map(base.rows.map(r => [r.from, r]))
  const baseIndex = new Map(base.columns.map((c, i) => [c.key, i]))
  const valueChanges: ReportValueChange[] = []
  for (const row of current.rows) {
    const b = baseRowByFrom.get(row.from)
    if (!b) continue
    current.columns.forEach((c, i) => {
      const bi = baseIndex.get(c.key)
      if (bi === undefined) return
      const bv = b.values[bi] ?? null
      const cv = row.values[i] ?? null
      if (bv === cv) return
      valueChanges.push({ from: row.from, label: row.label, columnKey: c.key, columnTitle: c.title, decimals: c.decimals, base: bv, current: cv })
    })
  }
  return { columnAdded, columnRemoved, columnChanged, coverageResolved, coverageNew, baseRatio: base.coverage?.ratio ?? null, currentRatio: current.coverage?.ratio ?? null, valueChanges }
}
