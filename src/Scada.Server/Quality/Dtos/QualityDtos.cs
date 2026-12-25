using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Server.Endpoints;

namespace Scada.Server.Quality.Dtos;

public sealed record QualityDefectCodeRequest(string Code, string Name, string? Category, string? Description, bool Enabled = true);

public sealed record QualityInspectionItemRequest(
    int? StandardItemId, string? Name, string? Unit, double? Nominal,
    double? LowerTolerance, double? UpperTolerance, double? MeasuredValue, string? Note, int? Seq = null,
    string? Instrument = null, double? RawReading = null);

public sealed record QualityInspectionRequest(
    string? Sn, string? BatchNo, string? Product, int AreaId, int? DeviceId, int? TagId,
    QualityResult? Result, int? DefectCodeId, string? Inspector, long? Ts, string? Note,
    string? AmendmentReason = null, long? ExpectedVersion = null,
    int? ProductId = null, int? ProcessUnitId = null, int? StandardId = null, int? StandardVersion = null,
    string? MatchSource = null, int? SnBindingId = null, int? RecheckOfId = null,
    IReadOnlyList<QualityInspectionItemRequest>? Items = null,
    string? Instrument = null, double? RawReading = null);

public sealed record QualityDeleteRequest(string? Reason, long? ExpectedVersion = null);

public sealed record QualityRevisionView(long Id, int InspectionId, long Ts, string User, string Reason, string Action,
    string? BeforeJson, string? AfterJson);

public sealed record QualityDefectCodeView(int Id, string Code, string Name, string Category, bool Enabled, string Description);

public sealed record QualityInspectionItemView(
    long Id, int? StandardItemId, int? TagId, int Seq, string Name, string Unit,
    double? Nominal, double? LowerTolerance, double? UpperTolerance, double? MeasuredValue, bool Passed, string Note,
    bool Required, bool Measured, string Instrument = "", double? RawReading = null);

public sealed record QualityInspectionView(
    int Id, string Sn, string BatchNo, string Product, int AreaId, int? DeviceId, int? TagId,
    QualityResult Result, int? DefectCodeId, string? DefectCode, string? DefectName, string? DefectCategory,
    string Inspector, long Ts, string Note, string CreatedBy, string? DeviceName, string? TagName,
    long CreatedTs, long UpdatedTs, string UpdatedBy, string AmendmentReason, long? DeletedTs, string? DeletedBy,
    string? DeleteReason, long Version, int? RecheckOfId, int? ProductId, string? ProductName,
    int? ProcessUnitId, string? ProcessUnitName, int? StandardId, int? StandardVersion, string MatchSource,
    int? SnBindingId, QualityDispositionStatus? DispositionStatus, int? DispositionId,
    IReadOnlyList<QualityInspectionItemView> Items, string Instrument = "", string? StandardName = null);

public sealed record QualityInspectionPageResponse(int Total, int Page, int PageSize, IReadOnlyList<QualityInspectionView> Items,
    string? NextCursor = null, bool HasMore = false);

public sealed record QualityDayPoint(string Date, int Total, int Passed, int Failed, int Rework, int Scrap,
    double? Yield, long StartTs, long EndTs);

public sealed record QualityDefectPoint(int? DefectCodeId, string Code, string Name, string Category, int Count, int UniqueUnits = 0);
public sealed record QualityAreaPoint(int AreaId, string AreaName, int Total, int Passed, int Failed, double? Yield);
public sealed record QualityDevicePoint(int DeviceId, string DeviceName, int Total, int Passed, int Failed, double? Yield);
public sealed record QualityProcessUnitPoint(int ProcessUnitId, string ProcessUnitName, int Total, int Passed, int Failed, double? Yield);

public sealed record QualitySummaryView(
    int Total, int Passed, int Failed, int Rework, int Scrap,
    double? Yield, double? FirstPassYield, double? FinalYield, double? ScrapRate, double? ReworkRate, double? DefectRate,
    int PendingDispositions, int OverdueDispositions,
    int OpenDispositionsAll, int OverdueDispositionsAll,
    int FirstPassPassed, int FirstPassTotal,
    int FinalProductPassed, int FinalProductSettled, double? FinalProductYield, int PendingUnits,
    long FromTs, long ToTs,
    IReadOnlyList<QualityDayPoint> ByDay, IReadOnlyList<QualityDefectPoint> ByDefect,
    IReadOnlyList<QualityAreaPoint> ByArea, IReadOnlyList<QualityDevicePoint> ByDevice,
    IReadOnlyList<QualityProcessUnitPoint> ByProcessUnit,
    int ProductionUnits = 0, int FirstPassFailed = 0, int FinalProductFailed = 0);

public sealed record QualityTraceEventView(
    string Kind, long Ts, string Title, int? InspectionId, int? DispositionId,
    string? Result, string? Note, string? Actor, int? StandardId, int? StandardVersion, string? StandardName,
    IReadOnlyList<QualityInspectionItemView>? Items);

public sealed record QualitySnTraceView(
    string Sn, string? Product, string? BatchNo, string FinalStatus,
    bool FirstPassed, int FirstPassCount, int RecheckCount, int DispositionCount,
    IReadOnlyList<QualityTraceEventView> Timeline,
    IReadOnlyList<QualityInspectionView> Inspections,
    IReadOnlyList<QualityDispositionView> Dispositions);

public sealed record QualityRecipeContextView(string BatchNo, string RecipeName, int RecipeVersion, string Status, long? StartedTs, long? EndedTs);
public sealed record QualityAlarmContextView(long Id, string Message, AlarmLevel Level, string Category, long StartTs, long? EndTs, string State);
public sealed record QualityInspectionContextView(int InspectionId, string Sn, long Ts, int? ProcessUnitId, string? ProcessUnitName,
    string? DefectCode, string? DefectName, QualityRecipeContextView? Recipe, IReadOnlyList<QualityAlarmContextView> Alarms,
    int? TrendTagId, long TrendFrom, long TrendTo);
