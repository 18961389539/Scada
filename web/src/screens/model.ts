import { tr } from '../i18n'
import { substituteTextParams } from './templateParams'
import { EMPTY_COLLECTION_FIELDS, EMPTY_OBJECT_FIELDS, FALSEY_NODE_FLAGS, FONT_SIZE_ORDER, NODE_SPECS, NODE_TYPES, NULLABLE_NODE_FIELDS, PALETTE_ORDER, typesWith, type NodeType } from './nodeSpecs'
export type { NodeType } from './nodeSpecs'
export interface ScreenPoint { x: number; y: number }
export interface ScreenState { value: number; label: string; color: string }
// 仪表色带：在量程弧线上按数值区间着色，最多 6 条。
export interface ScreenGaugeBand { from: number; to: number; color: string }
// 图表目标线：用于折线/面积/柱状图显示设定值或阈值。
export interface ScreenTargetLine { value: number; color: string; label?: string | null }
export interface ScreenChartOptions {
  legend?: boolean | null
  grid?: boolean | null
  dataLabels?: boolean | null
  yUnit?: string | null
  targetLines?: ScreenTargetLine[] | null
}
export interface ScreenPort { nodeId: string; port: 'left' | 'right' | 'top' | 'bottom' }
export interface ScreenPanelCommand { key: string; label: string; tagId: number | null; bind?: string | null; value: number }
export interface ScreenAction { type: 'none' | 'navigate' | 'popup' | 'command' | 'sequence' | 'recipe' | 'script'; screenId: number | null; tagId: number | null; value: number; sequenceId?: number | null; recipeId?: number | null; jobId?: number | null; bind?: string | null }
export interface ScreenNode {
  id: string; type: NodeType; x: number; y: number; width: number; height: number; rotation: number
  text: string; color: string; activeColor: string; unit: string; decimals: number; min: number; max: number
  activeThreshold: number; tagId: number | null; action: ScreenAction
  // 可选扩展（为空不保存）：图库符号、报警状态测点、模板实例及绑定、模板内占位符、多语言文字、多测点（图表/表格）、统计窗口秒数、OEE 产线。
  symbol?: string | null; alarmTagId?: number | null; templateKey?: string | null; templateVersion?: number | null
  styleClass?: string | null; hideOn?: string[] | null; bindings?: ScreenBinding[] | null
  bind?: string | null; alarmBind?: string | null; texts?: Record<string, string> | null
  tags?: number[] | null; windowSec?: number | null; lineId?: number | null; animation?: ScreenAnimation | null
  points?: ScreenPoint[] | null; states?: ScreenState[] | null; source?: ScreenPort | null; target?: ScreenPort | null; commands?: ScreenPanelCommand[] | null
  // 点动/瞬时按钮：释放值、脉冲宽度（瞬时）与最长保持时间（点动）；复位/消音：模式与时长。
  releaseValue?: number | null; pulseMs?: number | null; maxHoldMs?: number | null
  resetMode?: 'alarms' | 'tag' | null; silenceMinutes?: number | null
  // 配方控件：绑定的配方模板编号。
  recipeTemplateId?: number | null
  // 模板内部占位符：多测点（图表/表格顺序绑定）与动画驱动测点。
  tagBinds?: string[] | null; animationBind?: string | null
  // 主文字字号；为空时使用该控件类型的默认字号。
  fontSize?: number | null
  // 仪表色带与设定值标记。
  gaugeBands?: ScreenGaugeBand[] | null
  setpoint?: number | null
  // 表格显示列（table: name/value/unit；history-table: name/last/min/max/avg）。
  tableColumns?: string[] | null
  // 图表显示选项与目标线。
  chartOptions?: ScreenChartOptions | null
  // 文字与形状样式：对齐、换行/自适应、加粗，以及形状透明度、边框与圆角。
  align?: 'left' | 'center' | 'right' | null; wrap?: boolean | null; autoFit?: boolean | null; bold?: boolean | null
  opacity?: number | null; borderWidth?: number | null; radius?: number | null
  // 模板实例文字参数：键为模板内 ${Key}，值为实例化后的显示文本（如 DeviceId、MotorName）。
  params?: Record<string, string> | null
  // 分辨率适配：横向/纵向锚点（0 左/上、0.5 中、1 右/下）与缩放规则（stretch / proportional / fixed）。
  anchorX?: number | null; anchorY?: number | null; scaleRule?: 'stretch' | 'proportional' | 'fixed' | null
  // 成组、锁定与隐藏；为空表示未成组/未锁定/正常显示。
  groupId?: string | null; locked?: boolean | null; hidden?: boolean | null
  // 仅渲染用：展开后的模板内部图元指向其实例。
  ownerId?: string
  // SDK 组件实例：引用签名组件包，按组件清单声明配置参数、主题与测点绑定。
  componentKey?: string | null; componentVersion?: string | null; componentBindings?: ScreenBinding[] | null
  componentParams?: Record<string, string | number | boolean> | null; componentTheme?: string | null
}
// 各控件类型的主文字默认字号；未设置 fontSize 时保持原有显示。
export const defaultFontSizes: Partial<Record<NodeType, number>> = Object.fromEntries(
  FONT_SIZE_ORDER.map(type => [type, NODE_SPECS[type].defaultFontSize])
) as Partial<Record<NodeType, number>>
export const fontSizeTypes: NodeType[] = [...FONT_SIZE_ORDER]
export function nodeFontSize(node: ScreenNode, fallback: number): number {
  const value = node.fontSize
  return typeof value === 'number' && Number.isFinite(value) && value >= 8 && value <= 96 ? value : fallback
}
// 矢量动画（A 方案）：由测点值或运行态驱动，经 CSS transform/clip-path 呈现。
export type AnimationType = 'rotate' | 'level' | 'flow'
export type AnimationSource = 'value' | 'state'
export interface ScreenAnimation {
  type: AnimationType; source: AnimationSource; tagId: number | null
  from: number; to: number; outFrom: number; outTo: number
}
export interface ScreenBinding { key: string; tagId: number | null }
export interface LibraryPinnedReference { screen: string; version: number; scope: 'draft' | 'published' }
export interface LibraryUsage { draftScreens: string[]; pinnedReferences: LibraryPinnedReference[]; republishScreens: string[]; templateUsers: string[] }
export interface LibraryItem {
  id: number; key: string; name: string; category: string; kind: 'symbol' | 'template'; svg: string | null; width: number; height: number
  revision: number; latestVersion?: number; publishedVersion?: number; hasUnpublishedChanges?: boolean; updatedTs: number; updatedBy: string
  document: ScreenDocument | null; placeholders: string[]; usedBy?: string[]; usage?: LibraryUsage | null
}
export const SEPARATOR = '--'
// 图表类图元（在画面内以 ECharts SVG 输出）。
export const chartTypes: NodeType[] = typesWith('chart')
// 写交互控件（通过控制闭环下发运行期取值）。
export const controlTypes: NodeType[] = typesWith('control')
// 需要绑定多个测点（tags）的图元类型。
const tagTypes: NodeType[] = typesWith('multiTag')
// 需要统计窗口（windowSec）的图元类型。
const windowTypes: NodeType[] = typesWith('window')
// 与服务端 ScreenExpander 相同：模板实例展开为内部图元（编号“实例--内部”），按实例绑定解析占位符；实例自身保留为一个透明框（编辑选取用）。
export function expandNodes(nodes: ScreenNode[], library: LibraryItem[]): ScreenNode[] {
  const out: ScreenNode[] = []
  for (const node of nodes) {
    if (node.type !== 'template') { out.push(node); continue }
    const template = library.find(x => x.kind === 'template' && x.key === node.templateKey)
    if (template?.document) {
      const sx = node.width / template.width, sy = node.height / template.height
      const bound = new Map((node.bindings ?? []).map(b => [b.key, b.tagId]))
      const params = node.params ?? null
      const resolve = (key?: string | null) => (key ? bound.get(key) ?? null : null)
      for (const inner of template.document.nodes) out.push({
        ...inner, id: `${node.id}${SEPARATOR}${inner.id}`, ownerId: node.id, x: node.x + inner.x * sx, y: node.y + inner.y * sy, width: inner.width * sx, height: inner.height * sy,
        // 模板实例文字参数替换 ${Key}；未填写的参数与画面变量/内置变量原样保留，交给运行端继续解析。
        text: substituteTextParams(inner.text, params),
        texts: inner.texts ? Object.fromEntries(Object.entries(inner.texts).map(([lang, value]) => [lang, substituteTextParams(value, params)])) : null,
        tagId: inner.bind ? resolve(inner.bind) : null, alarmTagId: inner.alarmBind ? resolve(inner.alarmBind) : null, bind: null, alarmBind: null,
        tags: inner.tagBinds?.length ? inner.tagBinds.map(resolve).filter((id): id is number => id != null) : inner.tags,
        tagBinds: null, animationBind: null,
        animation: inner.animation ? { ...inner.animation, tagId: inner.animationBind ? resolve(inner.animationBind) : inner.animation.tagId } : null,
        source: inner.source ? { ...inner.source, nodeId: `${node.id}${SEPARATOR}${inner.source.nodeId}` } : null,
        target: inner.target ? { ...inner.target, nodeId: `${node.id}${SEPARATOR}${inner.target.nodeId}` } : null,
        commands: inner.commands?.map(command => ({ ...command, tagId: resolve(command.bind), bind: null })),
        action: { ...inner.action, tagId: inner.action.bind ? resolve(inner.action.bind) : null, bind: null }
      })
    }
    out.push(node)
  }
  return out
}
// 画面保存前去掉空的扩展字段，保持与旧格式一致。
export function cleanNode(node: ScreenNode): ScreenNode {
  const copy: ScreenNode = { ...node, action: { ...node.action } }
  for (const key of NULLABLE_NODE_FIELDS) if (copy[key] == null) delete copy[key]
  for (const key of EMPTY_COLLECTION_FIELDS) if (copy[key] != null && !(copy[key] as unknown[] | null)?.length) delete copy[key]
  for (const key of EMPTY_OBJECT_FIELDS) if (copy[key] != null && !Object.keys(copy[key] as object).length) delete copy[key]
  for (const key of FALSEY_NODE_FLAGS) if (!copy[key]) delete copy[key]
  if (copy.action.bind == null) delete copy.action.bind
  if (copy.action.sequenceId == null) delete copy.action.sequenceId
  if (copy.action.recipeId == null) delete copy.action.recipeId
  if (copy.action.jobId == null) delete copy.action.jobId
  return copy
}
export interface ScreenStyleClass { color?: string | null; activeColor?: string | null; fontSize?: number | null; borderWidth?: number | null; radius?: number | null }
export interface ScreenDocument { schemaVersion: number; width: number; height: number; background: string; nodes: ScreenNode[]; sourceVersions?: Record<string, number> | null; symbolAssets?: Record<string, string> | null; styleClasses?: Record<string, ScreenStyleClass> | null; allowExternalImages?: boolean | null
  // 画面变量：图元文本中的 ${变量名} 在运行时替换为变量值（另有内置变量 date / time）。
  variables?: Record<string, string> | null }
export const CURRENT_SCREEN_SCHEMA_VERSION = 1
export interface ScreenDocumentMigration {
  document: ScreenDocument
  fromVersion: number
  toVersion: number
  steps: string[]
}
export interface ScreenRect { x: number; y: number; width: number; height: number }
export interface ScreenRefs {
  workstations: string[]; workstationCount: number
  screens: string[]; screenCount: number
  objects: string[]; objectCount: number
  unreadable?: boolean
}
export interface ScreenSummary { id: number; name: string; areaId?: number | null; folderId?: number | null; revision: number; publishedRevision: number | null; updatedTs: number; updatedBy: string; hasDraftChanges: boolean; layoutCount?: number; layoutNames?: string[]; publishedBy?: string | null; publishedTs?: number | null; refs?: ScreenRefs | null }
export interface ScreenDetail extends ScreenSummary { document: ScreenDocument; requiresRepublish?: boolean; message?: string | null }
export interface ScreenIssue { nodeId: string; message: string; category?: string | null }
// 发布前检查的单条结果（与服务端 ScreenValidationItem 对应）：ruleId 稳定、severity 为 error / warning。
export interface ScreenValidationItem { ruleId: string; ruleTitle: string; severity: 'error' | 'warning'; nodeId: string; message: string; category?: string | null }
export interface ScreenMigrationInfo { fromVersion: number; toVersion: number; steps: string[]; changed?: boolean }
export interface ScreenValidationResponse { issues: ScreenIssue[]; warnings?: ScreenIssue[]; results?: ScreenValidationItem[]; durationMs?: number; schemaVersion?: number; migration?: ScreenMigrationInfo }
export const palette: { type: NodeType; label: string }[] = PALETTE_ORDER.map(type => ({ type, label: tr(NODE_SPECS[type].labelKey) }))
export function emptyDocument(): ScreenDocument { return { schemaVersion: 1, width: 1200, height: 720, background: '#101b2d', nodes: [] } }

// 服务端存的 document 是一段可演进的 JSON。缺 nodes 时若原样塞进画布，
// 模板里第一处 document.nodes.length 就会抛错，设计器整页变成空白且没有任何提示。
// 这里先判可读性：读不了就交给调用方报错，绝不返回一个「空画布」——
// 否则用户会以为画面本来没有元素，一保存就把原内容覆盖掉。
const legacyNodeAction: ScreenAction = { type: 'none', screenId: null, tagId: null, value: 0 }
function migrateLegacyNode(value: Partial<ScreenNode> | null | undefined, fallbackId: string): ScreenNode {
  const raw = value && typeof value === 'object' ? value : {}
  const defaults: ScreenNode = {
    id: fallbackId, type: 'text', x: 0, y: 0, width: 120, height: 80, rotation: 0, text: '',
    color: '#7394b8', activeColor: '#34d399', unit: '', decimals: 1, min: 0, max: 100,
    activeThreshold: .5, tagId: null, action: { ...legacyNodeAction }
  }
  return {
    ...defaults,
    ...raw,
    id: typeof raw.id === 'string' && raw.id ? raw.id : fallbackId,
    action: { ...legacyNodeAction, ...(raw.action && typeof raw.action === 'object' ? raw.action : {}) }
  } as ScreenNode
}

export function migrateScreenDocument(value: unknown): ScreenDocumentMigration | null {
  if (!value || typeof value !== 'object') return null
  const candidate = value as Partial<ScreenDocument>
  if (!Array.isArray(candidate.nodes)) return null
  const fromVersion = typeof candidate.schemaVersion === 'number' && Number.isInteger(candidate.schemaVersion)
    ? candidate.schemaVersion : 0
  const base = emptyDocument()
  if (fromVersion === 0) {
    const document: ScreenDocument = {
      ...base,
      ...candidate,
      schemaVersion: CURRENT_SCREEN_SCHEMA_VERSION,
      width: candidate.width ?? base.width,
      height: candidate.height ?? base.height,
      background: candidate.background ?? base.background,
      nodes: candidate.nodes.map((node, index) => migrateLegacyNode(node, `node_${index + 1}`))
    }
    return {
      document,
      fromVersion,
      toVersion: CURRENT_SCREEN_SCHEMA_VERSION,
      steps: [tr('screenDocumentMigration.schemaVersionStep'), tr('screenDocumentMigration.canvasAndNodeDefaultsStep')]
    }
  }
  const document: ScreenDocument = {
    ...base,
    ...candidate,
    schemaVersion: fromVersion,
    width: candidate.width ?? base.width,
    height: candidate.height ?? base.height,
    background: candidate.background ?? base.background,
    nodes: candidate.nodes
  }
  return { document, fromVersion, toVersion: fromVersion, steps: [] }
}

export function readableDocument(value: unknown): ScreenDocument | null {
  return migrateScreenDocument(value)?.document ?? null
}
const nodeSize: Partial<Record<NodeType, readonly [number, number]>> = Object.fromEntries(
  NODE_TYPES.filter(type => NODE_SPECS[type].defaultSize).map(type => [type, NODE_SPECS[type].defaultSize])
) as Partial<Record<NodeType, readonly [number, number]>>
export function createNode(type: NodeType, x = 80, y = 80): ScreenNode {
  if (type === 'symbol') return createSymbolNode('isa:pump', 100, 100, tr('model.centrifugalPump'), x, y)
  const box = nodeSize[type]
  const defaultText = type === 'component' ? tr('hmiComponent.componentLabel') : palette.find(p => p.type === type)?.label ?? type
  return { id: crypto.randomUUID(), type, x, y, width: box ? box[0] : type === 'pipe' ? 200 : 140,
    height: box ? box[1] : ['text', 'value', 'button', 'pipe'].includes(type) ? 48 : 112,
    rotation: 0, text: type === 'image' ? '' : defaultText, color: '#7394b8', activeColor: '#34d399',
    unit: '', decimals: 1, min: 0, max: 100, activeThreshold: 0.5, tagId: null,
    tags: tagTypes.includes(type) ? [] : null,
    points: type === 'polyline' ? [{ x: 0, y: 0 }, { x: 50, y: 0 }, { x: 50, y: 100 }, { x: 100, y: 100 }] : null,
    states: type === 'selector' || type === 'knob' ? [{ value: 0, label: '0', color: '#6b7580' }, { value: 1, label: '1', color: '#34d399' }] : null,
    commands: type === 'equipment-panel' ? [] : null,
    releaseValue: type === 'jog' || type === 'pulse' ? 0 : null,
    pulseMs: type === 'pulse' ? 500 : null,
    maxHoldMs: type === 'jog' ? 5000 : null,
    resetMode: type === 'reset' ? 'alarms' : null,
    silenceMinutes: type === 'silence' ? 5 : null,
    recipeTemplateId: null,
    windowSec: windowTypes.includes(type) ? 300 : null,
    lineId: null, animation: null,
    action: { type: controlTypes.includes(type) ? 'command' : 'none', screenId: null, tagId: null, value: 1 } }
}
export function createSymbolNode(symbol: string, width: number, height: number, text: string, x = 80, y = 80): ScreenNode {
  return { ...createNode('rectangle', x, y), type: 'symbol', symbol, width, height, text, color: '#6b7580', activeColor: '#e9edf1' }
}
export function createTemplateNode(item: LibraryItem, x = 80, y = 80): ScreenNode {
  return { ...createNode('rectangle', x, y), type: 'template', templateKey: item.key, width: item.width, height: item.height, text: item.name,
    bindings: item.placeholders.map(key => ({ key, tagId: null })) }
}
export function pipeGeometry(node: ScreenNode, nodes: ScreenNode[]): ScreenNode {
  if (node.type !== 'polyline') return node
  if (!node.source && !node.target) return node.points ? node : { ...node, points: [{ x: 0, y: 0 }, { x: 100, y: 100 }] }
  let points = (node.points ?? [{ x: 0, y: 0 }, { x: 100, y: 100 }]).map(point => ({ x: node.x + point.x * node.width / 100, y: node.y + point.y * node.height / 100 }))
  const source = portPoint(node.source, nodes), target = portPoint(node.target, nodes)
  if (source && target) {
    const middle = (source.x + target.x) / 2
    points = [source, { x: middle, y: source.y }, { x: middle, y: target.y }, target]
  } else { if (source) points[0] = source; if (target) points[points.length - 1] = target }
  const x = Math.min(...points.map(point => point.x)), y = Math.min(...points.map(point => point.y))
  const width = Math.max(16, Math.max(...points.map(point => point.x)) - x), height = Math.max(16, Math.max(...points.map(point => point.y)) - y)
  return { ...node, x, y, width, height, rotation: 0, points: points.map(point => ({ x: (point.x - x) / width * 100, y: (point.y - y) / height * 100 })) }
}
export function portPoint(connection: ScreenPort | null | undefined, nodes: ScreenNode[]): ScreenPoint | undefined {
  const target = nodes.find(candidate => candidate.id === connection?.nodeId)
  if (!target || !connection) return
  const offsetX = connection.port === 'left' ? -target.width / 2 : connection.port === 'right' ? target.width / 2 : 0
  const offsetY = connection.port === 'top' ? -target.height / 2 : connection.port === 'bottom' ? target.height / 2 : 0
  const angle = target.rotation * Math.PI / 180
  return { x: target.x + target.width / 2 + offsetX * Math.cos(angle) - offsetY * Math.sin(angle), y: target.y + target.height / 2 + offsetX * Math.sin(angle) + offsetY * Math.cos(angle) }
}
export function clampNode(node: ScreenNode, doc: ScreenDocument): ScreenNode {
  const width = Math.min(doc.width, Math.max(16, node.width)), height = Math.min(doc.height, Math.max(16, node.height))
  return { ...node, width, height, x: Math.max(0, Math.min(doc.width - width, node.x)), y: Math.max(0, Math.min(doc.height - height, node.y)) }
}
// 视口裁剪：编辑态与运行端共用；keepIds 中的图元始终保留（选中目标的拖拽/缩放手柄依赖 DOM 元素）。
export function cullNodes(nodes: ScreenNode[], view: ScreenRect | null | undefined, margin: number, keepIds: Iterable<string> = []): ScreenNode[] {
  if (!view || view.width <= 0 || view.height <= 0) return nodes
  const keep = new Set(keepIds)
  return nodes.filter(node => keep.has(node.id)
    || node.x + node.width >= view.x - margin && node.x <= view.x + view.width + margin
    && node.y + node.height >= view.y - margin && node.y <= view.y + view.height + margin)
}
export function translateNodes(nodes: ScreenNode[], doc: ScreenDocument, dx: number, dy: number): ScreenNode[] {  if (!nodes.length) return []
  const offsetX = Math.max(-Math.min(...nodes.map(node => node.x)), Math.min(doc.width - Math.max(...nodes.map(node => node.x + node.width)), dx))
  const offsetY = Math.max(-Math.min(...nodes.map(node => node.y)), Math.min(doc.height - Math.max(...nodes.map(node => node.y + node.height)), dy))
  return nodes.map(node => ({ ...node, x: node.x + offsetX, y: node.y + offsetY }))
}
export type ArrangeOperation = 'left' | 'center-x' | 'right' | 'top' | 'center-y' | 'bottom' | 'space-x' | 'space-y' | 'width' | 'height' | 'size'
export function arrangeNodes(nodes: ScreenNode[], doc: ScreenDocument, operation: ArrangeOperation): ScreenNode[] | null {
  if (nodes.length < 2) return nodes
  const anchor = nodes[0]
  if (operation === 'width' || operation === 'height' || operation === 'size')
    return nodes.map(node => clampNode({ ...node, width: operation === 'height' ? node.width : anchor.width,
      height: operation === 'width' ? node.height : anchor.height }, doc))
  const horizontal = ['left', 'center-x', 'right', 'space-x'].includes(operation)
  const position = horizontal ? 'x' : 'y', size = horizontal ? 'width' : 'height'
  if (operation === 'space-x' || operation === 'space-y') {
    if (nodes.length < 3) return nodes
    const ordered = [...nodes].sort((first, second) => first[position] - second[position])
    const start = ordered[0][position], end = Math.max(...nodes.map(node => node[position] + node[size]))
    const gap = (end - start - nodes.reduce((sum, node) => sum + node[size], 0)) / (nodes.length - 1)
    if (gap < 0) return null
    let cursor = start
    const positions = new Map(ordered.map(node => { const at = cursor; cursor += node[size] + gap; return [node.id, at] }))
    return nodes.map(node => ({ ...node, [position]: positions.get(node.id)! }))
  }
  const fraction = operation.startsWith('center') ? .5 : operation === 'right' || operation === 'bottom' ? 1 : 0
  const largest = Math.max(...nodes.map(node => node[size]))
  const target = Math.max(largest * fraction, Math.min(doc[size] - largest * (1 - fraction), anchor[position] + anchor[size] * fraction))
  return nodes.map(node => ({ ...node, [position]: target - node[size] * fraction }))
}
// Snapshots include the title: undo/redo must restore all editable state, not just node positions.
export class EditHistory {
  private past: string[] = []; private future: string[] = []
  private pastBytes = 0; private futureBytes = 0
  private lastKey = ''; private lastAt = 0
  private readonly maxEntries: number
  private readonly maxBytes: number
  // 大画面一份快照可达数百 KB；只按条数保留 100 份会长期占用大量内存。
  // 同时限制字节数，保留最近的可撤销步骤，至少保留一份快照。
  constructor(maxEntries = 100, maxBytes = 8 * 1024 * 1024) {
    this.maxEntries = Math.max(1, maxEntries)
    this.maxBytes = Math.max(1, maxBytes)
  }
  get canUndo(): boolean { return this.past.length > 0 }
  get canRedo(): boolean { return this.future.length > 0 }
  private size(snapshot: string): number { return snapshot.length * 2 }
  private trimPast(): void {
    while (this.past.length > this.maxEntries || this.pastBytes > this.maxBytes && this.past.length > 1)
      this.pastBytes -= this.size(this.past.shift()!)
  }
  private trimFuture(): void {
    while (this.future.length > this.maxEntries || this.futureBytes > this.maxBytes && this.future.length > 1)
      this.futureBytes -= this.size(this.future.shift()!)
  }
  private clearFuture(): void { this.future = []; this.futureBytes = 0 }
  // key 相同的连续编辑在短时间内合并为一步，避免颜色/步进等字段产生大量撤销项。
  push(snapshot: string, key = ''): void {
    const now = Date.now()
    if (key && key === this.lastKey && now - this.lastAt < 500) { this.lastAt = now; this.clearFuture(); return }
    if (this.past.at(-1) !== snapshot) { this.past.push(snapshot); this.pastBytes += this.size(snapshot) }
    this.trimPast()
    this.clearFuture(); this.lastKey = key; this.lastAt = now
  }
  undo(current: string): string | undefined {
    this.lastKey = ''; this.lastAt = 0
    const previous = this.past.pop()
    if (previous === undefined) return
    this.pastBytes -= this.size(previous)
    this.future.push(current); this.futureBytes += this.size(current); this.trimFuture()
    return previous
  }
  redo(current: string): string | undefined {
    this.lastKey = ''; this.lastAt = 0
    const next = this.future.pop()
    if (next === undefined) return
    this.futureBytes -= this.size(next)
    this.past.push(current); this.pastBytes += this.size(current); this.trimPast()
    return next
  }
  clear(): void { this.past = []; this.future = []; this.pastBytes = 0; this.futureBytes = 0; this.lastKey = ''; this.lastAt = 0 }
}
