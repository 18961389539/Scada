using Scada.Core.Entities;
using Scada.Server.Oee.Dtos;

namespace Scada.Server.Oee.Mappers;

public static class OeeMapper
{
    public static object LineView(ProductionLine x, string? freezeReason = null) => new
    {
        x.Id, x.Name, x.AreaId, x.Description, x.StateTagId, x.StateMapJson, x.StateMapStrict, x.StateFreshnessSec, x.CountFreshnessSec, x.CounterModulus,
        x.GoodCountTagId, x.RejectCountTagId, x.TotalCountTagId,
        x.ProductId, x.IdealCycleSec, x.RatedUnitsPerHour, x.TargetUnitsPerHour, x.Enabled, x.Revision, x.UpdatedTs, x.UpdatedBy,
        freezeReason
    };

    public static CounterResetView CounterResetViewOf(OeeCounterReset x, string? lineName) =>
        new(x.Id, x.LineId, lineName, x.DeclaredTs, x.DeclaredBy, x.Note, x.ConsumedTs, x.PrevValue, x.NewValue);

    public static object ProductView(ProductionProduct x) => new
    {
        x.Id, x.Name, x.Code, x.AreaId, x.IdealCycleSec, x.RatedUnitsPerHour, x.Description, x.Revision, x.UpdatedTs, x.UpdatedBy
    };

    public static object ShiftView(ProductionShift x) => new
    {
        x.Id, x.Name, x.AreaId, x.StartMinute, x.EndMinute, x.Days, x.Enabled, x.Revision, x.UpdatedTs, x.UpdatedBy
    };

    public static object ReasonView(DowntimeReason x) => new
    {
        x.Id, x.Code, x.Name, x.AreaId, category = x.Category.ToString(), x.IsPlanned, x.Enabled, x.Revision, x.UpdatedTs, x.UpdatedBy
    };

    public static object DowntimeView(DowntimeEvent e, string? lineName) => new
    {
        e.Id, e.LineId, lineName, startTs = e.StartTs, endTs = e.EndTs, e.ReasonId, state = e.State.ToString(), e.Source, e.RawCode,
        e.AlarmEventId, e.Note, e.Confirmed, e.CreatedBy, e.CreatedTs, e.UpdatedBy, e.UpdatedTs
    };

    public static CounterEventView CounterEventViewOf(OeeCounterEvent x, string? lineName) =>
        new(x.Id, x.LineId, lineName, x.Ts, x.Counter, x.Kind, x.PrevValue, x.CurValue, x.Delta, x.Note);

    public static CountCorrectionView CountCorrectionViewOf(ProductionCountCorrection x, string? lineName) =>
        new(x.Id, x.LineId, lineName, x.ProductId, x.PeriodFrom, x.PeriodTo, x.GoodDelta, x.RejectDelta,
            x.ScrapDelta, x.Reason, x.CreatedBy, x.CreatedTs, x.ReasonCode, x.Status, x.RequiresApproval,
            x.ApprovedBy, x.ApprovedTs, x.ApprovalNote, x.RuleVersionId);
}
