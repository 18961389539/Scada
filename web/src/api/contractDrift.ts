// 编译期门禁：手写的前端类型必须和 OpenAPI 生成物（contract.ts）对得上，只做类型检查，不被任何模块引用。
// 生成物不能直接当前端类型用：响应实体没有标 required，所有字段都是可选；数字允许从字符串读，
// 所以一律是 number | string。这里先归一化再比对，报错信息里的字符串就是漂移的字段名。
// 只登记接口确实按该 schema 返回或接收的类型：很多 GET 返回匿名投影（如 /api/alarm-shelves 多带 tagId），
// 拿同名实体去比只会误报。
import type { components } from './contract'
import type { AnnunciatorPanelInput } from './annunciators'
import type { TagRebindResult, TagUsageRef } from './index'
import type {
  AlarmRule,
  AlarmRuleInput,
  AssetInput,
  Device,
  DeviceInput,
  DutyShift,
  HistoryPoint,
  HistorySeries,
  ImportResult,
  NotificationChannelInput,
  NotificationChannelSettings,
  QualityDefectCodeInput,
  QualityInspectionInput,
  SparePartInput,
  SpcChartInput,
  Tag,
  TagInput,
  WorkOrderInput
} from '../types'

type Schema = components['schemas']

// 两边都去掉 null/undefined、字段一律视为必填后再比：可空性与可选性对不齐太常见，只关心改名、删字段和类型种类变化。
type Wire<T> = [number] extends [T] ? ([string] extends [T] ? Exclude<T, string> : T) : T
type Loose<T> = LooseInner<Wire<NonNullable<T>>>
type LooseInner<T> = T extends readonly (infer U)[]
  ? Loose<U>[]
  : T extends object ? { [K in keyof T]-?: Loose<T[K]> } : T

// 前端可以把服务端的 string 收窄成字面量联合，这不算漂移；双向都不可赋值（number 对 string、对象对数组、枚举值改名）才算。
type Comparable<A, B> = [A] extends [B] ? true : [B] extends [A] ? true : false
type Mismatched<Local, Remote> = {
  [K in keyof Local & keyof Remote]-?: Comparable<Loose<Local[K]>, Loose<Remote[K]>> extends true ? never : K
}[keyof Local & keyof Remote]
type Drift<Local, Remote> = Exclude<keyof Local, keyof Remote> | Mismatched<Local, Remote>
type NoDrift<T extends never> = T

export type ContractDrift = [
  NoDrift<Drift<Device, Schema['Device']>>,
  NoDrift<Drift<Tag, Schema['Tag']>>,
  NoDrift<Drift<AlarmRule, Schema['AlarmRule']>>,
  NoDrift<Drift<NotificationChannelSettings, Schema['NotificationChannelSettings']>>,
  NoDrift<Drift<HistoryPoint, Schema['HistoryPoint']>>,
  NoDrift<Drift<HistorySeries, Schema['HistorySeries']>>,
  NoDrift<Drift<ImportResult, Schema['ImportResult']>>,
  NoDrift<Drift<TagUsageRef, Schema['TagUsageRef']>>,
  NoDrift<Drift<TagRebindResult, Schema['TagRebindResult']>>,

  NoDrift<Drift<DeviceInput, Schema['DeviceRequest']>>,
  NoDrift<Drift<TagInput, Schema['TagRequest']>>,
  NoDrift<Drift<AlarmRuleInput, Schema['AlarmRuleRequest']>>,
  NoDrift<Drift<NotificationChannelInput, Schema['NotificationChannelRequest']>>,
  NoDrift<Drift<AssetInput, Schema['AssetRequest']>>,
  NoDrift<Drift<WorkOrderInput, Schema['WorkOrderRequest']>>,
  NoDrift<Drift<SparePartInput, Schema['SparePartRequest']>>,
  NoDrift<Drift<SpcChartInput, Schema['SpcChartRequest']>>,
  NoDrift<Drift<QualityDefectCodeInput, Schema['QualityDefectCodeRequest']>>,
  NoDrift<Drift<QualityInspectionInput, Schema['QualityInspectionRequest']>>,
  NoDrift<Drift<Omit<DutyShift, 'id'>, Schema['DutyShiftRequest']>>,
  NoDrift<Drift<AnnunciatorPanelInput, Schema['AnnunciatorPanelInput']>>
]
