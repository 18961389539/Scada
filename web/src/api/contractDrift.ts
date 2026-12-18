// 编译期门禁：手写的前端类型必须和 OpenAPI 生成物（contract.ts）对得上，只做类型检查，不被任何模块引用。
// 生成物不能直接当前端类型用：响应实体没有标 required，所有字段都是可选；数字允许从字符串读，
// 所以一律是 number | string。这里先归一化再比对，报错信息里的字符串就是漂移的字段名。
// 只登记接口确实按该 schema 返回或接收的类型：很多 GET 返回匿名投影（如 /api/alarm-shelves 多带 tagId），
// 拿同名实体去比只会误报。
import type { components } from './contract'
import type { AnnunciatorPanelInput } from './annunciators'
import type { ScriptPreviewSample } from './calcJobs'
import type { AlarmIncidentEvent, AlarmIncidentGroup, AlarmIncidentReport, AlarmRootCauseHint } from './alarmAnalytics'
import type { GatewayImpactDevice, GatewayImpactInfo } from './gateways'
import type { HmiLayoutDeleteImpactStation, HmiLayoutDocument, HmiMonitor, HmiMonitorMapping, HmiRegion, HmiReportedDisplay } from './hmiLayouts'
import type {
  RealtimeFreshness, SiteInfo, TagDeleteCheck, TagDeleteCheckItem, TagDeleteCheckReference,
  TagRebindResult, TagUsageComponent, TagUsageLayoutRef, TagUsageRef
} from './index'
import type { KioskPlaylistRequest } from './kioskPlaylists'
import type { ScreenSearchTermRow, ScreenTagIndexRow } from './screens'
import type {
  ScreenAction, ScreenAnimation, ScreenBinding, ScreenChartOptions, ScreenDocument, ScreenGaugeBand,
  ScreenNode, ScreenPanelCommand, ScreenPoint, ScreenPort, ScreenState, ScreenStyleClass, ScreenTargetLine
} from '../screens/model'
import type {
  SerialPortOwner, SerialPortScan, SerialProfileInfo, SerialProfileInput, SerialProfileList,
  SerialProfileReferences, SerialProfileReferenceTask
} from './serialProfiles'
import type { ObjectTemplateDocument } from './objectTemplates'
import type { OeeThresholds } from './oee'
import type { ProjectPackage } from './project'
import type { RecipeParameter, RecipeValue } from './recipes'
import type { ReportColumn, ReportGeneratePreview } from './reports'
import type {
  TraceabilityDiagnosis, TraceabilityDiagnosisFact, TraceabilityFailureKind, TraceabilityField, TraceabilityHistoryBatch,
  TraceabilityHistoryBinding, TraceabilityHistoryEvent, TraceabilityHistoryPage, TraceabilityHistoryResponse,
  TraceabilityPendingScan, TraceabilityRunKind, TraceabilityScannerOptions, TraceabilityStatus
} from './traceability'
import type {
  AlarmRule,
  AlarmRuleInput,
  AlarmShelve,
  Asset,
  AssetInput,
  AssetMaintenanceView,
  AssetPartUsage,
  Device,
  DeviceAcquisitionPathDraft,
  DeviceBusPeer,
  DeviceDeleteBlocker,
  DeviceDeleteImpact,
  DeviceInput,
  DutyShift,
  GeneratedWorkOrder,
  HistoryPoint,
  HistorySeries,
  ImportResult,
  MaintenancePlan,
  MaintenanceWorkOrder,
  NotificationChannel,
  NotificationChannelInput,
  NotificationChannelSettings,
  NotificationRoute,
  QualityAreaPoint,
  QualityDayPoint,
  QualityDefectCodeInput,
  QualityDefectPoint,
  QualityDevicePoint,
  QualityInspectionInput,
  QualityProcessUnitPoint,
  SparePart,
  SparePartInput,
  SparePartMovement,
  SpcChartInput,
  Tag,
  TagInput,
  TrendAdvisory,
  TrendBaselineBatch,
  TrendDriftReport,
  TrendDriftTag,
  TrendDriftValidationReport,
  TrendDriftValidationWindow,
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
  NoDrift<Drift<Asset, Schema['Asset']>>,
  NoDrift<Drift<MaintenanceWorkOrder, Schema['MaintenanceWorkOrder']>>,
  NoDrift<Drift<MaintenancePlan, Schema['MaintenancePlan']>>,
  NoDrift<Drift<AssetPartUsage, Schema['AssetPartUsage']>>,
  NoDrift<Drift<AssetMaintenanceView, Schema['AssetMaintenanceView']>>,
  NoDrift<Drift<GeneratedWorkOrder, Schema['GeneratedWorkOrder']>>,
  NoDrift<Drift<SparePart, Schema['SparePart']>>,
  NoDrift<Drift<SparePartMovement, Schema['SparePartMovement']>>,
  NoDrift<Drift<DutyShift, Schema['DutyShift']>>,
  NoDrift<Drift<NotificationRoute, Schema['NotificationRoute']>>,
  NoDrift<Drift<Tag, Schema['Tag']>>,
  NoDrift<Drift<AlarmRule, Schema['AlarmRule']>>,
  NoDrift<Drift<AlarmIncidentEvent, Schema['AlarmIncidentEvent']>>,
  NoDrift<Drift<AlarmRootCauseHint, Schema['AlarmRootCauseHint']>>,
  NoDrift<Drift<AlarmIncidentGroup, Schema['AlarmIncidentGroup']>>,
  NoDrift<Drift<AlarmIncidentReport, Schema['AlarmIncidentReport']>>,
  NoDrift<Drift<NotificationChannel, Schema['NotificationChannelView']>>,
  NoDrift<Drift<NotificationChannelSettings, Schema['NotificationChannelSettings']>>,
  NoDrift<Drift<HistoryPoint, Schema['HistoryPoint']>>,
  NoDrift<Drift<HistorySeries, Schema['HistorySeries']>>,
  NoDrift<Drift<ImportResult, Schema['ImportResult']>>,
  NoDrift<Drift<TagUsageRef, Schema['TagUsageRef']>>,
  NoDrift<Drift<TagRebindResult, Schema['TagRebindResult']>>,
  NoDrift<Drift<TagDeleteCheck, Schema['TagDeleteCheckView']>>,
  NoDrift<Drift<TagDeleteCheckItem, Schema['TagDeleteCheckItem']>>,
  NoDrift<Drift<TagDeleteCheckReference, Schema['TagDeleteCheckReference']>>,
  // 列表接口在搁置实体上额外关联了 tagId；这里只比对实体本身，避免把有意的投影字段当成漂移。
  NoDrift<Drift<Omit<AlarmShelve, 'tagId'>, Schema['AlarmShelve']>>,
  NoDrift<Drift<HmiLayoutDocument, Schema['HmiLayoutDocument']>>,
  NoDrift<Drift<HmiLayoutDeleteImpactStation, Schema['HmiLayoutDeleteImpactStation']>>,
  NoDrift<Drift<HmiMonitor, Schema['HmiMonitor']>>,
  NoDrift<Drift<HmiMonitorMapping, Schema['HmiMonitorMapping']>>,
  NoDrift<Drift<HmiRegion, Schema['HmiRegion']>>,
  NoDrift<Drift<HmiReportedDisplay, Schema['HmiReportedDisplay']>>,
  NoDrift<Drift<KioskPlaylistRequest, Schema['KioskPlaylistRequest']>>,
  NoDrift<Drift<ObjectTemplateDocument, Schema['ObjectTemplateDocument']>>,
  NoDrift<Drift<OeeThresholds, Schema['OeeThresholds']>>,
  // 工程包允许透传任意键（本地有索引签名），只比对控制台固定使用的元数据字段。
  NoDrift<Drift<Pick<ProjectPackage, 'exportedTs' | 'exportedBy' | 'partial'>, Pick<Schema['ProjectPackage'], 'exportedTs' | 'exportedBy' | 'partial'>>>,
  NoDrift<Drift<RecipeParameter, Schema['RecipeParameter']>>,
  NoDrift<Drift<RecipeValue, Schema['RecipeValue']>>,
  NoDrift<Drift<ReportColumn, Schema['ReportColumn']>>,
  NoDrift<Drift<ReportGeneratePreview, Schema['ReportGeneratePreview']>>,
  NoDrift<Drift<ScriptPreviewSample, Schema['ScriptPreviewSample']>>,
  NoDrift<Drift<TraceabilityField, Schema['TraceabilityField']>>,
  NoDrift<Drift<TraceabilityScannerOptions, Schema['TraceabilityScannerOptions']>>,
  NoDrift<Drift<TraceabilityStatus, Schema['TraceabilityStatus']>>,
  NoDrift<Drift<TraceabilityRunKind, Schema['TraceabilityRunKind']>>,
  NoDrift<Drift<TraceabilityFailureKind, Schema['TraceabilityFailureKind']>>,
  NoDrift<Drift<TraceabilityHistoryBinding, Schema['TraceabilityHistoryBinding']>>,
  NoDrift<Drift<TraceabilityHistoryBatch, Schema['TraceabilityHistoryBatch']>>,
  NoDrift<Drift<TraceabilityHistoryEvent, Schema['TraceabilityHistoryEvent']>>,
  NoDrift<Drift<TraceabilityDiagnosis, Schema['TraceabilityDiagnosis']>>,
  NoDrift<Drift<TraceabilityDiagnosisFact, Schema['TraceabilityDiagnosisFact']>>,
  NoDrift<Drift<TraceabilityHistoryPage, Schema['TraceabilityHistoryPage']>>,
  NoDrift<Drift<TraceabilityHistoryResponse, Schema['TraceabilityHistoryResponse']>>,
  NoDrift<Drift<TraceabilityPendingScan, Schema['TraceabilityPendingScanResponse']>>,
  NoDrift<Drift<TrendBaselineBatch, Schema['TrendBaselineBatch']>>,
  NoDrift<Drift<TrendDriftTag, Schema['TrendDriftTag']>>,
  NoDrift<Drift<TrendAdvisory, Schema['TrendAdvisory']>>,
  NoDrift<Drift<TrendDriftReport, Schema['TrendDriftReport']>>,
  NoDrift<Drift<TrendDriftValidationWindow, Schema['TrendDriftValidationWindow']>>,
  NoDrift<Drift<TrendDriftValidationReport, Schema['TrendDriftValidationReport']>>,
  NoDrift<Drift<RealtimeFreshness, Schema['RealtimeFreshness']>>,
  NoDrift<Drift<TagUsageComponent, Schema['TagUsageComponent']>>,
  NoDrift<Drift<TagUsageLayoutRef, Schema['TagUsageLayoutRef']>>,
  NoDrift<Drift<SiteInfo, Schema['SiteInfoResponse']>>,
  NoDrift<Drift<SerialProfileInfo, Schema['SerialProfileResponse']>>,
  NoDrift<Drift<SerialProfileList, Schema['SerialProfileListResponse']>>,
  NoDrift<Drift<SerialPortOwner, Schema['SerialPortOwnerResponse']>>,
  NoDrift<Drift<SerialPortScan, Schema['SerialPortScanResponse']>>,
  NoDrift<Drift<SerialProfileReferences, Schema['SerialProfileReferencesResponse']>>,
  NoDrift<Drift<SerialProfileReferenceTask, Schema['SerialProfileReferenceTask']>>,
  NoDrift<Drift<GatewayImpactDevice, Schema['GatewayImpactDevice']>>,
  NoDrift<Drift<GatewayImpactInfo, Schema['GatewayImpactInfo']>>,
  NoDrift<Drift<DeviceAcquisitionPathDraft, Schema['DevicePathDraft']>>,
  NoDrift<Drift<DeviceBusPeer, Schema['DeviceBusPeerInfo']>>,
  NoDrift<Drift<DeviceDeleteBlocker, Schema['DeviceDeleteBlocker']>>,
  NoDrift<Drift<DeviceDeleteImpact, Schema['DeviceDeleteImpact']>>,
  NoDrift<Drift<ScreenTagIndexRow, Schema['ScreenTagIndexEntry']>>,
  NoDrift<Drift<ScreenSearchTermRow, Schema['ScreenSearchTermRow']>>,
  NoDrift<Drift<ScreenDocument, Schema['ScreenDocument']>>,
  NoDrift<Drift<ScreenStyleClass, Schema['ScreenStyleClass']>>,
  // ownerId 是面板模板展开后前端用来关联内部节点的临时字段，保存前会被剥离，不属于传输契约。
  NoDrift<Drift<Omit<ScreenNode, 'ownerId'>, Schema['ScreenNode']>>,
  NoDrift<Drift<ScreenAction, Schema['ScreenAction']>>,
  NoDrift<Drift<ScreenAnimation, Schema['ScreenAnimation']>>,
  NoDrift<Drift<ScreenBinding, Schema['ScreenBinding']>>,
  NoDrift<Drift<ScreenChartOptions, Schema['ScreenChartOptions']>>,
  NoDrift<Drift<ScreenGaugeBand, Schema['ScreenGaugeBand']>>,
  NoDrift<Drift<ScreenPanelCommand, Schema['ScreenPanelCommand']>>,
  NoDrift<Drift<ScreenPoint, Schema['ScreenPoint']>>,
  NoDrift<Drift<ScreenPort, Schema['ScreenPort']>>,
  NoDrift<Drift<ScreenState, Schema['ScreenState']>>,
  NoDrift<Drift<ScreenTargetLine, Schema['ScreenTargetLine']>>,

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
  NoDrift<Drift<QualityDayPoint, Schema['QualityDayPoint']>>,
  NoDrift<Drift<QualityDefectPoint, Schema['QualityDefectPoint']>>,
  NoDrift<Drift<QualityAreaPoint, Schema['QualityAreaPoint']>>,
  NoDrift<Drift<QualityDevicePoint, Schema['QualityDevicePoint']>>,
  NoDrift<Drift<QualityProcessUnitPoint, Schema['QualityProcessUnitPoint']>>,

  NoDrift<Drift<Omit<DutyShift, 'id'>, Schema['DutyShiftRequest']>>,
  NoDrift<Drift<AnnunciatorPanelInput, Schema['AnnunciatorPanelInput']>>,
  NoDrift<Drift<SerialProfileInput, Schema['SerialProfileRequest']>>
]
