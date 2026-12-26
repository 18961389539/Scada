using Scada.Engine.Oee;
using Scada.Server.Auth;
using Scada.Server.Endpoints;
using Scada.Server.Oee.Commands;
using Scada.Server.Oee.Dtos;
using Scada.Server.Oee.Queries;
using Scada.Server.Services;

namespace Scada.Server.Oee;

public static class OeeEndpointRegistration
{
    public static void MapOeeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/oee").RequireAuthorization().AddEndpointFilter<AuditFailuresFilter>();

        // ---- 配置：产线 / 产品 / 班次 / 原因 ----
        group.MapGet("/lines", OeeConfigurationQueries.ListLinesAsync);
        group.MapPost("/lines", OeeConfigurationCommands.CreateLineAsync).MarkConfigurationWrite();
        group.MapPut("/lines/{id:int}", OeeConfigurationCommands.UpdateLineAsync).MarkConfigurationWrite();
        group.MapDelete("/lines/{id:int}", OeeConfigurationCommands.DeleteLineAsync).MarkConfigurationWrite();
        group.MapGet("/products", OeeConfigurationQueries.ListProductsAsync);
        group.MapPost("/products", OeeConfigurationCommands.CreateProductAsync).MarkConfigurationWrite();
        group.MapPut("/products/{id:int}", OeeConfigurationCommands.UpdateProductAsync).MarkConfigurationWrite();
        group.MapDelete("/products/{id:int}", OeeConfigurationCommands.DeleteProductAsync).MarkConfigurationWrite();
        group.MapGet("/shifts", OeeConfigurationQueries.ListShiftsAsync);
        group.MapPost("/shifts", OeeConfigurationCommands.CreateShiftAsync).MarkConfigurationWrite();
        group.MapPut("/shifts/{id:int}", OeeConfigurationCommands.UpdateShiftAsync).MarkConfigurationWrite();
        group.MapDelete("/shifts/{id:int}", OeeConfigurationCommands.DeleteShiftAsync).MarkConfigurationWrite();
        group.MapGet("/reasons", OeeConfigurationQueries.ListReasonsAsync);
        group.MapPost("/reasons", OeeConfigurationCommands.CreateReasonAsync).MarkConfigurationWrite();
        group.MapPut("/reasons/{id:int}", OeeConfigurationCommands.UpdateReasonAsync).MarkConfigurationWrite();
        group.MapDelete("/reasons/{id:int}", OeeConfigurationCommands.DeleteReasonAsync).MarkConfigurationWrite();

        // ---- 停机事件 / 产量修正 ----
        group.MapGet("/downtimes", OeeConfigurationQueries.ListDowntimesAsync);
        group.MapPost("/downtimes", OeeOperationCommands.CreateDowntimeAsync).RequireControlSession();
        group.MapPut("/downtimes/{id:long}", OeeOperationCommands.UpdateDowntimeAsync).RequireControlSession();
        group.MapPost("/downtimes/{id:long}/confirm", OeeOperationCommands.ConfirmDowntimeAsync).RequireControlSession();
        group.MapDelete("/downtimes/{id:long}", OeeOperationCommands.DeleteDowntimeAsync).RequireControlSession();
        group.MapPost("/downtimes/import-alarms", OeeOperationCommands.ImportAlarmCandidatesAsync).MarkConfigurationWrite();
        group.MapPost("/corrections", OeeOperationCommands.CreateCorrectionAsync).RequireControlSession()
            .Produces<CountCorrectionView>();
        group.MapPost("/corrections/{id:long}/approve", OeeOperationCommands.ApproveCorrectionAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CountCorrectionView>();
        group.MapPost("/corrections/{id:long}/reject", OeeOperationCommands.RejectCorrectionAsync)
            .RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite()
            .Produces<CountCorrectionView>();
        group.MapPost("/counters/reset", OeeOperationCommands.DeclareCounterResetAsync).RequireControlSession();
        group.MapGet("/counters/events", OeeConfigurationQueries.ListCounterEventsAsync)
            .Produces<List<CounterEventView>>();
        group.MapGet("/corrections", OeeConfigurationQueries.ListCorrectionsAsync)
            .Produces<List<CountCorrectionView>>();

        // ---- 分析 / 导出 / 阈值 / 预聚合 ----
        group.MapGet("/analytics", OeeAnalyticsQueries.AnalyticsAsync)
            .WithQueryBudget(QueryBudgetLane.Mes);
        group.MapGet("/loss-analysis", OeeAnalyticsQueries.LossAnalysisAsync)
            .WithQueryBudget(QueryBudgetLane.Mes).Produces<OeeLossReport>();
        group.MapGet("/export", OeeAnalyticsQueries.ExportAsync)
            .WithQueryBudget(QueryBudgetLane.Export)
            .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
            .Produces(StatusCodes.Status200OK, contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
            .ProducesProblems(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable, StatusCodes.Status504GatewayTimeout);
        group.MapGet("/shift-timezone", OeeAnalyticsQueries.GetShiftTimeZone);
        group.MapPut("/shift-timezone", OeeOperationCommands.UpdateShiftTimeZoneAsync)
            .RequireAuthorization(AccessPolicies.GlobalConfigure).MarkConfigurationWrite();
        group.MapGet("/thresholds", OeeAnalyticsQueries.GetThresholdsAsync);
        group.MapPut("/thresholds", OeeOperationCommands.UpdateThresholdsAsync).MarkConfigurationWrite();
        group.MapGet("/rollups", OeeAnalyticsQueries.GetRollupsAsync);
        group.MapPost("/rollups/rebuild", OeeOperationCommands.RebuildRollupsAsync).MarkConfigurationWrite();
    }
}
