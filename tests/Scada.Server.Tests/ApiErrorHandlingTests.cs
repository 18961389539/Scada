using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Scada.Core.Configuration;
using Scada.Core.Licensing;
using Scada.Core.Models;
using Scada.Engine.Control;
using Scada.Server.Endpoints;
using Scada.Server.Middleware;

namespace Scada.Server.Tests;

/// <summary>
/// P1-2 统一错误处理：统一错误体、异常映射、traceId 与设备超时/业务拒绝分类。
/// </summary>
public sealed class ApiErrorHandlingTests
{
    [Fact]
    public async Task ApiProblemCarriesStableCodeDetailsRetryableAndLegacyFields()
    {
        var http = new DefaultHttpContext();
        http.Response.Body = new MemoryStream();
        http.Request.Path = "/api/test/errors";
        var traceId = RequestTrace.Resolve(http);
        using var scope = RequestTrace.Begin(traceId);
        var result = ApiProblem.Create(
            StatusCodes.Status409Conflict,
            ApiErrorCodes.StateConflict,
            "当前状态不允许该操作",
            ScadaErrorCategory.Business,
            issues: new[] { new { code = "state.changed", field = "state", message = "状态已变化" } },
            details: new Dictionary<string, object?> { ["deviceId"] = 12, ["interlock"] = "EmergencyStop" },
            extra: [("currentVersion", 7)]);

        await result.ExecuteAsync(http);

        Assert.Equal(StatusCodes.Status409Conflict, http.Response.StatusCode);
        Assert.StartsWith(ApiProblem.ContentType, http.Response.ContentType);
        http.Response.Body.Position = 0;
        using var doc = await JsonDocument.ParseAsync(http.Response.Body);
        var root = doc.RootElement;
        Assert.Equal("state_conflict", root.GetProperty("code").GetString());
        Assert.Equal("business", root.GetProperty("category").GetString());
        Assert.Equal("当前状态不允许该操作", root.GetProperty("message").GetString());
        Assert.Equal(traceId, root.GetProperty("traceId").GetString());
        Assert.False(root.GetProperty("retryable").GetBoolean());
        Assert.Equal(12, root.GetProperty("details").GetProperty("deviceId").GetInt32());
        Assert.Equal("EmergencyStop", root.GetProperty("details").GetProperty("interlock").GetString());
        Assert.Equal(7, root.GetProperty("currentVersion").GetInt32());
        Assert.Equal("state.changed", root.GetProperty("issues")[0].GetProperty("code").GetString());
    }

    [Fact]
    public async Task ConfigRevisionConflictGetsDedicatedStableCode()
    {
        var http = new DefaultHttpContext();
        http.Response.Body = new MemoryStream();
        var issue = EndpointHelpers.Issue(ConfigRevision.ConflictCode, ConfigRevision.Field, ConfigRevision.ConflictMessage);
        var result = ApiProblem.Conflict(ConfigRevision.ConflictMessage, new[] { issue });

        await result.ExecuteAsync(http);

        http.Response.Body.Position = 0;
        using var doc = await JsonDocument.ParseAsync(http.Response.Body);
        var root = doc.RootElement;
        Assert.Equal(ApiErrorCodes.ConfigRevisionConflict, root.GetProperty("code").GetString());
        Assert.False(root.GetProperty("retryable").GetBoolean());
        Assert.Equal(ConfigRevision.ConflictCode, root.GetProperty("issues")[0].GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Object, root.GetProperty("details").ValueKind);
    }

    [Fact]
    public async Task ExceptionHandlerMapsDatabaseConcurrencyTimeoutAndUnknownErrors()
    {
        var concurrency = await HandleAsync(new DbUpdateConcurrencyException("stale row"));
        Assert.Equal(StatusCodes.Status409Conflict, concurrency.Status);
        Assert.Equal(ApiErrorCodes.ConcurrencyConflict, concurrency.Code);
        Assert.Equal("business", concurrency.Category);
        Assert.False(concurrency.Retryable);
        Assert.Equal(JsonValueKind.Object, concurrency.DetailsKind);

        var database = await HandleAsync(new DbUpdateException("write failed"));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, database.Status);
        Assert.Equal(ApiErrorCodes.DatabaseUnavailable, database.Code);
        Assert.Equal("communication", database.Category);
        Assert.True(database.Retryable);

        var databaseTimeout = await HandleAsync(new DbUpdateException("write timed out", new TimeoutException("socket timeout")));
        Assert.Equal(StatusCodes.Status504GatewayTimeout, databaseTimeout.Status);
        Assert.Equal(ApiErrorCodes.DatabaseTimeout, databaseTimeout.Code);
        Assert.True(databaseTimeout.Retryable);

        var deviceTimeout = await HandleAsync(new TimeoutException("plc did not answer"));
        Assert.Equal(StatusCodes.Status504GatewayTimeout, deviceTimeout.Status);
        Assert.Equal(ApiErrorCodes.ExternalDeviceTimeout, deviceTimeout.Code);
        Assert.Equal("communication", deviceTimeout.Category);
        Assert.True(deviceTimeout.Retryable);
        Assert.Equal(JsonValueKind.Object, deviceTimeout.DetailsKind);

        var quota = await HandleAsync(new LicenseQuotaException("授权测点数已用尽"));
        Assert.Equal(StatusCodes.Status400BadRequest, quota.Status);
        Assert.Equal(ApiErrorCodes.LicenseQuotaExceeded, quota.Code);
        Assert.StartsWith(ApiProblem.ContentType, quota.ContentType);

        var unknown = await HandleAsync(new InvalidOperationException("database password=secret-value"));
        Assert.Equal(StatusCodes.Status500InternalServerError, unknown.Status);
        Assert.Equal(ApiErrorCodes.InternalError, unknown.Code);
        Assert.DoesNotContain("secret-value", unknown.RawBody, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(unknown.TraceId));
    }

    [Theory]
    [InlineData("control.feedback_timeout", "control.feedback_timeout", "communication", true, true, true)]
    [InlineData("permit.condition", "control_interlock_failed", "business", false, false, false)]
    [InlineData("device.local", "control.device_local", "business", false, false, false)]
    [InlineData("lockout.noOperate", "control.lockout_no_operate", "business", false, false, false)]
    [InlineData("control.emergency_stop", "control_interlock_failed", "business", false, false, false)]
    [InlineData("control.command.result_unknown", "control.command.result_unknown", "communication", true, true, false)]
    public void ControlErrorClassifierSeparatesDeviceTimeoutFromBusinessRejection(
        string raw, string code, string category, bool retryable, bool reconcile, bool timeout)
    {
        var result = ControlErrorClassifier.Classify(raw);

        Assert.Equal(code, result.Code);
        Assert.Equal(category, result.CategoryName);
        Assert.Equal(retryable, result.Retryable);
        Assert.Equal(reconcile, result.RequiresReconciliation);
        Assert.Equal(timeout, result.IsDeviceTimeout);
        Assert.Equal(category == "business", result.IsBusinessRejection);
    }

    [Fact]
    public void EveryCoreErrorCodeHasAnOnsiteDocumentationEntry()
    {
        var docs = File.ReadAllText(Path.Combine(FindRoot(), "docs", "api-errors.md"));
        foreach (var definition in ApiErrorCatalog.All.Values)
            Assert.Contains($"`{definition.Code}`", docs, StringComparison.Ordinal);
    }

    private static string FindRoot([CallerFilePath] string source = "")
    {
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(source) ?? "."); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Scada.sln"))) return dir.FullName;
        throw new InvalidOperationException("repo root not found");
    }

    private static async Task<CapturedProblem> HandleAsync(Exception exception)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.Path = "/api/test/failure";
        http.Response.Body = new MemoryStream();
        var traceId = RequestTrace.Resolve(http);
        using var scope = RequestTrace.Begin(traceId);
        var handler = new UnhandledExceptionHandler(NullLogger<UnhandledExceptionHandler>.Instance);
        Assert.True(await handler.TryHandleAsync(http, exception, CancellationToken.None));
        http.Response.Body.Position = 0;
        var raw = await new StreamReader(http.Response.Body).ReadToEndAsync();
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        return new CapturedProblem(
            http.Response.StatusCode,
            http.Response.ContentType ?? "",
            root.GetProperty("code").GetString() ?? "",
            root.GetProperty("category").GetString() ?? "",
            root.GetProperty("retryable").GetBoolean(),
            root.GetProperty("traceId").GetString() ?? "",
            root.GetProperty("details").ValueKind,
            raw);
    }

    private sealed record CapturedProblem(
        int Status, string ContentType, string Code, string Category, bool Retryable, string TraceId,
        JsonValueKind DetailsKind, string RawBody);
}
