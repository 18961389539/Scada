// 编译期门禁：手写的前端类型必须和 OpenAPI 生成物（contract.ts）对得上，只做类型检查，不被任何模块引用。
// 生成物不能直接当前端类型用：响应实体没有标 required，所有字段都是可选；数字允许从字符串读，
// 所以一律是 number | string。这里先归一化再比对，报错信息里的字符串就是漂移的字段名。
// 只登记接口确实按该 schema 返回或接收的类型：很多 GET 返回匿名投影（如 /api/alarm-shelves 多带 tagId），
// 拿同名实体去比只会误报。
import type { components } from './contract'
import type { AnnunciatorPanelInput } from './annunciators'
import type { CalcJobExecution, ScriptPreviewSample } from './calcJobs'
import type { SpcSamplingMode } from '../types'
import type {
  CalculationAbnormalImpact, CalculationAbnormalWindow, CalculationCompareResult, CalculationDownstreamEffect,
  CalculationExplanation, CalculationExplanationDetail, CalculationInputTrace, CalculationNodeTrace,
  CalculationOutputDiff, ShiftOutputDifference, ShiftSettlement, ShiftSettlementCompareResult,
  ShiftSettlementRecomputeResult
} from './calculationInsight'
import type {
  AlarmDeviceTrendBucket, AlarmIncidentEvent, AlarmIncidentGroup, AlarmIncidentReport, AlarmReviewCluster, AlarmReviewResult,
  AlarmRootCauseHint, AlarmTimelineActivity, AlarmTimelineEvent
} from './alarmAnalytics'
import type {
  GatewayBackfillProgress, GatewayCommandJournalStatus, GatewayFacet, GatewayHostHealth, GatewayImpactDevice, GatewayImpactInfo,
  GatewayPauseInterval, GatewayQuarantineStatus, GatewayRecoveryReport, GatewayStorageReport, GatewayUploadBudgetStatus,
  GatewayUploadLaneStats
} from './gateways'
import type { HandoverChecklist, HandoverChecklistItem, HandoverChecklistSource } from './handover'
import type {
  HmiLayoutDeleteImpactStation, HmiLayoutDocument, HmiLayoutManifest, HmiManifestArea, HmiManifestBoundObjects,
  HmiManifestCounts, HmiManifestDevice, HmiManifestLayout, HmiManifestLibraryItem, HmiManifestScreen,
  HmiManifestScreenSymbol, HmiManifestScreenTemplate, HmiManifestTag, HmiMonitor, HmiMonitorMapping, HmiRegion,
  HmiReportedDisplay
} from './hmiLayouts'
import type {
  RealtimeFreshness, SiteInfo, TagDeleteCheck, TagDeleteCheckItem, TagDeleteCheckReference,
  TagRebindResult, TagUsageComponent, TagUsageLayoutRef, TagUsageRef
} from './index'
import type { KioskPlaylistRequest } from './kioskPlaylists'
import type {
  ProjectAcceptanceBinding, ProjectAcceptanceDeviceAction, ProjectAcceptanceDeviceActionAuthorization,
  ProjectAcceptanceSiteConditions, ProjectAcceptanceWriteTestRequest
} from './projectAcceptance'
import type {
  SystemHealthIssue, SystemHealthMetric, SystemHealthModule, SystemHealthOverview, SystemHealthReport
} from './systemHealth'
import type { ScreenSearchTermRow, ScreenTagIndexRow } from './screens'
import type {
  ScreenAction, ScreenAnimation, ScreenBinding, ScreenChartOptions, ScreenDocument, ScreenGaugeBand,
  ScreenIssue, ScreenNode, ScreenPanelCommand, ScreenPoint, ScreenPort, ScreenState, ScreenStyleClass, ScreenTargetLine
} from '../screens/model'
import type {
  SerialPortOwner, SerialPortScan, SerialProfileInfo, SerialProfileInput, SerialProfileList,
  SerialProfileReferences, SerialProfileReferenceTask
} from './serialProfiles'
import type { ObjectTemplateDocument } from './objectTemplates'
import type {
  TagDiagnosticsAlarmState, TagDiagnosticsArchiveState, TagDiagnosticsExport, TagDiagnosticsFaultItem,
  TagDiagnosticsFaultKind, TagDiagnosticsFaultSummary, TagDiagnosticsSample, TagDiagnosticsSession,
  TagDiagnosticsSnapshot, TagDiagnosticsStage, TagDiagnosticsTrackRequest, TagDiagnosticsWebPush
} from './tagDiagnostics'
import type { CommandApprovalInfo, CommandFeedbackEntry, CommandTrackingStatus } from './commandTypes'
import type { ControlCheck } from './control'
import type {
  HaControlPermissionFacet, HaEvent, HaHostQualification, HaLease, HaPendingFacet, HaPreflightCheck,
  HaPreflightReport, HaReplicationLagFacet, HaStatus, HaTakeoverRecord, HaUnreplayedHistoryFacet, HaVerifyCommandResponse
} from './ops'
import type { OeeThresholds } from './oee'
import type {
  DeviceErrorCause, HistoryAnalysisResult, HistoryGap, HistoryGapKind, HistoryHoldEvidence, HistoryQualityInterval, HistorySnapshotItem,
  HistoryTagAnalysis, NotificationShiftSwitch, ReportPoint, ReportResult, ReportSeries, TagValue
} from '../types'
import type { ProjectPackage } from './project'
import type {
  ProjectSyncChangeRow, ProjectSyncDependency, ProjectSyncPublishResult, ProjectSyncRisk, ProjectSyncSummary
} from './projectSync'
import type {
  ProjectLocalizationImportPreview, ProjectLocalizationImportRow, ProjectLocalizationRuntimeEntry
} from './projectLocalization'
import type { RecipeParameter, RecipeValue } from './recipes'
import type { ReportColumn, ReportDiff, ReportDiffCell, ReportDiffRow, ReportGeneratePreview, ReportRevisionResult } from './reports'
import type {
  TraceabilityAttemptKind, TraceabilityDiagnosis, TraceabilityDiagnosisFact, TraceabilityFailureKind, TraceabilityField, TraceabilityHistoryBatch,
  TraceabilityHistoryBinding, TraceabilityHistoryEvent, TraceabilityHistoryPage, TraceabilityHistoryResponse,
  TraceabilityPendingScan, TraceabilityRunKind, TraceabilityScannerOptions, TraceabilityStatus,
  TraceabilityProductOverview, TraceabilityBatchView, TraceabilityParameterView, TraceabilityInspectionItemView,
  TraceabilityInspectionView, TraceabilityCurvePoint, TraceabilityCurveView, TraceabilityTestDataView,
  TraceabilityOperatorView, TraceabilityRecipeView, TraceabilityAlarmView, TraceabilityReworkRetestView,
  TraceabilityManualRecordView, TraceabilityDispositionEventView, TraceabilityDispositionView,
  TraceabilityMaterialLotView, TraceabilityMaterialBindingView, TraceabilityMaterialLotPage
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
  WorkOrderCompletionReviewView,
  WorkOrderConsumableView,
  WorkOrderInput,
  WorkOrderRecurrenceView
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
  NoDrift<Drift<ProjectSyncChangeRow, Schema['ProjectSyncChangeRow']>>,
  NoDrift<Drift<ProjectSyncRisk, Schema['ProjectSyncRisk']>>,
  NoDrift<Drift<ProjectSyncDependency, Schema['ProjectSyncDependency']>>,
  NoDrift<Drift<ProjectSyncSummary, Schema['ProjectSyncSummary']>>,
  NoDrift<Drift<ProjectSyncPublishResult, Schema['ProjectSyncPublishResult']>>,
  NoDrift<Drift<ProjectLocalizationImportRow, Schema['ProjectLocalizationImportRow']>>,
  NoDrift<Drift<ProjectLocalizationImportPreview, Schema['ProjectLocalizationImportPreview']>>,
  NoDrift<Drift<ProjectLocalizationRuntimeEntry, Schema['ProjectLocalizationRuntimeEntry']>>,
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
  NoDrift<Drift<HmiLayoutManifest, Schema['HmiLayoutManifest']>>,
  NoDrift<Drift<HmiManifestLayout, Schema['HmiManifestLayout']>>,
  NoDrift<Drift<HmiManifestScreen, Schema['HmiManifestScreen']>>,
  NoDrift<Drift<HmiManifestScreenSymbol, Schema['HmiManifestScreenSymbol']>>,
  NoDrift<Drift<HmiManifestScreenTemplate, Schema['HmiManifestScreenTemplate']>>,
  NoDrift<Drift<HmiManifestLibraryItem, Schema['HmiManifestLibraryItem']>>,
  NoDrift<Drift<HmiManifestBoundObjects, Schema['HmiManifestBoundObjects']>>,
  NoDrift<Drift<HmiManifestTag, Schema['HmiManifestTag']>>,
  NoDrift<Drift<HmiManifestDevice, Schema['HmiManifestDevice']>>,
  NoDrift<Drift<HmiManifestArea, Schema['HmiManifestArea']>>,
  NoDrift<Drift<HmiManifestCounts, Schema['HmiManifestCounts']>>,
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
  NoDrift<Drift<TraceabilityAttemptKind, Schema['TraceabilityAttemptKind']>>,
  NoDrift<Drift<TraceabilityFailureKind, Schema['TraceabilityFailureKind']>>,
  NoDrift<Drift<TraceabilityHistoryBinding, Schema['TraceabilityHistoryBinding']>>,
  NoDrift<Drift<TraceabilityHistoryBatch, Schema['TraceabilityHistoryBatch']>>,
  NoDrift<Drift<TraceabilityHistoryEvent, Schema['TraceabilityHistoryEvent']>>,
  NoDrift<Drift<TraceabilityDiagnosis, Schema['TraceabilityDiagnosis']>>,
  NoDrift<Drift<TraceabilityDiagnosisFact, Schema['TraceabilityDiagnosisFact']>>,
  NoDrift<Drift<TraceabilityHistoryPage, Schema['TraceabilityHistoryPage']>>,
  NoDrift<Drift<TraceabilityHistoryResponse, Schema['TraceabilityHistoryResponse']>>,
  NoDrift<Drift<TraceabilityPendingScan, Schema['TraceabilityPendingScanResponse']>>,
  NoDrift<Drift<TraceabilityProductOverview, Schema['TraceabilityProductOverview']>>,
  NoDrift<Drift<TraceabilityBatchView, Schema['TraceabilityBatchView']>>,
  NoDrift<Drift<TraceabilityParameterView, Schema['TraceabilityParameterView']>>,
  NoDrift<Drift<TraceabilityInspectionItemView, Schema['TraceabilityInspectionItemView']>>,
  NoDrift<Drift<TraceabilityInspectionView, Schema['TraceabilityInspectionView']>>,
  NoDrift<Drift<TraceabilityCurvePoint, Schema['TraceabilityCurvePoint']>>,
  NoDrift<Drift<TraceabilityCurveView, Schema['TraceabilityCurveView']>>,
  NoDrift<Drift<TraceabilityTestDataView, Schema['TraceabilityTestDataView']>>,
  NoDrift<Drift<TraceabilityOperatorView, Schema['TraceabilityOperatorView']>>,
  NoDrift<Drift<TraceabilityRecipeView, Schema['TraceabilityRecipeView']>>,
  NoDrift<Drift<TraceabilityAlarmView, Schema['TraceabilityAlarmView']>>,
  NoDrift<Drift<TraceabilityReworkRetestView, Schema['TraceabilityReworkRetestView']>>,
  NoDrift<Drift<TraceabilityManualRecordView, Schema['TraceabilityManualRecordView']>>,
  NoDrift<Drift<TraceabilityDispositionEventView, Schema['TraceabilityDispositionEventView']>>,
  NoDrift<Drift<TraceabilityDispositionView, Schema['TraceabilityDispositionView']>>,
  NoDrift<Drift<TraceabilityMaterialLotView, Schema['TraceabilityMaterialLotView']>>,
  NoDrift<Drift<TraceabilityMaterialBindingView, Schema['TraceabilityMaterialBindingView']>>,
  NoDrift<Drift<TraceabilityMaterialLotPage, Schema['TraceabilityMaterialLotPage']>>,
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
  NoDrift<Drift<GatewayPauseInterval, Schema['GatewayPauseInterval']>>,
  NoDrift<Drift<GatewayCommandJournalStatus, Schema['GatewayCommandJournalStatus']>>,
  NoDrift<Drift<GatewayStorageReport, Schema['GatewayStorageReport']>>,
  NoDrift<Drift<GatewayUploadBudgetStatus, Schema['GatewayUploadBudgetStatus']>>,
  NoDrift<Drift<GatewayUploadLaneStats, Schema['GatewayUploadLaneStats']>>,
  NoDrift<Drift<GatewayBackfillProgress, Schema['GatewayBackfillProgress']>>,
  NoDrift<Drift<GatewayQuarantineStatus, Schema['GatewayQuarantineStatus']>>,
  NoDrift<Drift<GatewayRecoveryReport, Schema['GatewayRecoveryReport']>>,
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
  NoDrift<Drift<WorkOrderConsumableView, Schema['WorkOrderConsumableView']>>,
  NoDrift<Drift<WorkOrderRecurrenceView, Schema['WorkOrderRecurrenceView']>>,
  NoDrift<Drift<WorkOrderCompletionReviewView, Schema['WorkOrderCompletionReviewView']>>,
  NoDrift<Drift<ReportDiffCell, Schema['ReportDiffCell']>>,
  NoDrift<Drift<ReportDiffRow, Schema['ReportDiffRow']>>,
  NoDrift<Drift<ReportDiff, Schema['ReportDiff']>>,
  NoDrift<Drift<ReportRevisionResult, Schema['ReportRevisionResult']>>,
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
  NoDrift<Drift<SerialProfileInput, Schema['SerialProfileRequest']>>,

  // 评审项 33 补齐常用端点显式响应类型后进入 OpenAPI 的既有手写 DTO；新增分页/历史响应包装仍由 contract.ts 生成别名使用。
  NoDrift<Drift<NotificationShiftSwitch, Schema['NotificationShiftSwitch']>>,
  NoDrift<Drift<TagValue, Schema['TagValue']>>,
  NoDrift<Drift<HistorySnapshotItem, Schema['HistorySnapshotItem']>>,
  NoDrift<Drift<HistoryGapKind, Schema['HistoryGapKind']>>,
  NoDrift<Drift<HistoryGap, Schema['HistoryGap']>>,
  NoDrift<Drift<HistoryQualityInterval, Schema['HistoryQualityInterval']>>,
  NoDrift<Drift<HistoryTagAnalysis, Schema['HistoryTagAnalysis']>>,
  NoDrift<Drift<HistoryAnalysisResult, Schema['HistoryAnalysisResult']>>,
  NoDrift<Drift<ReportPoint, Schema['ReportPoint']>>,
  NoDrift<Drift<ReportSeries, Schema['ReportSeries']>>,
  NoDrift<Drift<ReportResult, Schema['ReportResult']>>,
  NoDrift<Drift<DeviceErrorCause, Schema['DeviceErrorCause']>>,
  NoDrift<Drift<ScreenIssue, Schema['ScreenIssue']>>,
  NoDrift<Drift<CommandApprovalInfo, Schema['CommandApprovalInfo']>>,
  NoDrift<Drift<CommandFeedbackEntry, Schema['CommandFeedbackEntry']>>,
  NoDrift<Drift<CommandTrackingStatus, Schema['CommandTrackingStatus']>>,
  NoDrift<Drift<ControlCheck, Schema['ControlCheck']>>,
  NoDrift<Drift<HaLease, Schema['HaLease']>>,
  NoDrift<Drift<HaEvent, Schema['HaEvent']>>,
  NoDrift<Drift<HaHostQualification, Schema['HaHostQualification']>>,
  NoDrift<Drift<HaControlPermissionFacet, Schema['HaControlPermissionFacet']>>,
  NoDrift<Drift<HaReplicationLagFacet, Schema['HaReplicationLagFacet']>>,
  NoDrift<Drift<HaPendingFacet, Schema['HaPendingFacet']>>,
  NoDrift<Drift<HaUnreplayedHistoryFacet, Schema['HaUnreplayedHistoryFacet']>>,
  NoDrift<Drift<HaTakeoverRecord, Schema['HaTakeoverRecord']>>,
  NoDrift<Drift<HaPreflightCheck, Schema['HaPreflightCheck']>>,
  NoDrift<Drift<HaPreflightReport, Schema['HaPreflightReport']>>,
  NoDrift<Drift<HaVerifyCommandResponse, Schema['HaVerifyCommandResponse']>>,
  NoDrift<Drift<HaStatus, Schema['HaStatus']>>,
  NoDrift<Drift<AlarmTimelineEvent, Schema['AlarmTimelineEvent']>>,
  NoDrift<Drift<AlarmTimelineActivity, Schema['AlarmTimelineActivity']>>,
  NoDrift<Drift<AlarmDeviceTrendBucket, Schema['AlarmDeviceTrendBucket']>>,
  NoDrift<Drift<AlarmReviewCluster, Schema['AlarmReviewCluster']>>,
  NoDrift<Drift<AlarmReviewResult, Schema['AlarmReviewResult']>>,
  NoDrift<Drift<GatewayFacet, Schema['GatewayFacet']>>,
  NoDrift<Drift<GatewayHostHealth, Schema['GatewayHostHealth']>>,
  NoDrift<Drift<HandoverChecklistItem, Schema['HandoverChecklistItem']>>,
  NoDrift<Drift<HandoverChecklistSource, Schema['HandoverChecklistSource']>>,
  NoDrift<Drift<HandoverChecklist, Schema['HandoverChecklist']>>,
  NoDrift<Drift<HistoryHoldEvidence, Schema['HistoryHoldEvidence']>>,
  NoDrift<Drift<CalculationInputTrace, Schema['CalculationInputTrace']>>,
  NoDrift<Drift<CalculationNodeTrace, Schema['CalculationNodeTrace']>>,
  NoDrift<Drift<CalculationExplanation, Schema['CalculationExplanation']>>,
  NoDrift<Drift<CalculationExplanationDetail, Schema['CalculationExplanationDetail']>>,
  NoDrift<Drift<CalculationAbnormalWindow, Schema['CalculationAbnormalWindow']>>,
  NoDrift<Drift<CalculationDownstreamEffect, Schema['CalculationDownstreamEffect']>>,
  NoDrift<Drift<CalculationAbnormalImpact, Schema['CalculationAbnormalImpact']>>,
  NoDrift<Drift<CalculationOutputDiff, Schema['CalculationOutputDiff']>>,
  NoDrift<Drift<CalculationCompareResult, Schema['CalculationCompareResult']>>,
  NoDrift<Drift<ShiftSettlement, Schema['ShiftSettlement']>>,
  NoDrift<Drift<ShiftOutputDifference, Schema['ShiftOutputDifference']>>,
  NoDrift<Drift<ShiftSettlementRecomputeResult, Schema['ShiftSettlementRecomputeResult']>>,
  NoDrift<Drift<ShiftSettlementCompareResult, Schema['ShiftSettlementCompareResult']>>,
  NoDrift<Drift<CalcJobExecution, Schema['CalcJobExecution']>>,
  NoDrift<Drift<SpcSamplingMode, Schema['SpcSamplingMode']>>,
  NoDrift<Drift<TagDiagnosticsFaultKind, Schema['TagDiagnosticsFaultKind']>>,
  NoDrift<Drift<TagDiagnosticsSample, Schema['TagDiagnosticsSample']>>,
  NoDrift<Drift<TagDiagnosticsStage, Schema['TagDiagnosticsStage']>>,
  NoDrift<Drift<TagDiagnosticsSession, Schema['TagDiagnosticsSession']>>,
  NoDrift<Drift<TagDiagnosticsWebPush, Schema['TagDiagnosticsWebPush']>>,
  NoDrift<Drift<TagDiagnosticsArchiveState, Schema['TagDiagnosticsArchiveState']>>,
  NoDrift<Drift<TagDiagnosticsAlarmState, Schema['TagDiagnosticsAlarmState']>>,
  NoDrift<Drift<TagDiagnosticsFaultItem, Schema['TagDiagnosticsFaultItem']>>,
  NoDrift<Drift<TagDiagnosticsFaultSummary, Schema['TagDiagnosticsFaultSummary']>>,
  NoDrift<Drift<TagDiagnosticsSnapshot, Schema['TagDiagnosticsSnapshot']>>,
  NoDrift<Drift<TagDiagnosticsTrackRequest, Schema['TagDiagnosticsTrackRequest']>>,
  NoDrift<Drift<TagDiagnosticsExport, Schema['TagDiagnosticsExport']>>,
  NoDrift<Drift<SystemHealthMetric, Schema['SystemHealthMetric']>>,
  NoDrift<Drift<SystemHealthIssue, Schema['SystemHealthIssue']>>,
  NoDrift<Drift<SystemHealthModule, Schema['SystemHealthModule']>>,
  NoDrift<Drift<SystemHealthOverview, Schema['SystemHealthOverview']>>,
  NoDrift<Drift<SystemHealthReport, Schema['SystemHealthReport']>>,
  NoDrift<Drift<ProjectAcceptanceBinding, Schema['ProjectAcceptanceBinding']>>,
  NoDrift<Drift<ProjectAcceptanceDeviceAction, Schema['ProjectAcceptanceDeviceAction']>>,
  NoDrift<Drift<ProjectAcceptanceDeviceActionAuthorization, Schema['ProjectAcceptanceDeviceActionAuthorization']>>,
  NoDrift<Drift<ProjectAcceptanceSiteConditions, Schema['ProjectAcceptanceSiteConditions']>>,
  NoDrift<Drift<ProjectAcceptanceWriteTestRequest, Schema['ProjectAcceptanceWriteTestRequest']>>,
]
