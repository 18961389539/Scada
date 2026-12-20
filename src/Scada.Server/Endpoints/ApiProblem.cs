using Microsoft.AspNetCore.Mvc;
using Scada.Core.Models;

namespace Scada.Server.Endpoints;

/// <summary>
/// 统一的 API 错误响应：RFC 9457 ProblemDetails（type/title/status/detail）+ 稳定错误码（code）、
/// 错误大类（category）与追踪号（traceId）。
/// 同时保留历史字段 message / issues：前端 serverMessage 与既有测试按它们读取，旧调用方无需同步升级。
/// </summary>
public static class ApiProblem
{
    public const string ContentType = "application/problem+json";
    public const string VersionHeader = "X-Scada-Api-Version";
    public const string CurrentApiVersion = "1";

    public static IResult Create(
        int status,
        string code,
        string message,
        ScadaErrorCategory category,
        object? issues = null,
        string? traceId = null)
    {
        var problem = new ProblemDetails
        {
            Type = "about:blank",
            Title = message,
            Status = status,
            Detail = message,
        };
        problem.Extensions["code"] = code;
        problem.Extensions["category"] = ScadaError.NameOf(category);
        problem.Extensions["message"] = message;
        if (issues is not null) problem.Extensions["issues"] = issues;
        if (!string.IsNullOrWhiteSpace(traceId)) problem.Extensions["traceId"] = traceId;
        return Results.Json(problem, statusCode: status, contentType: ContentType);
    }

    public static IResult BadRequest(string message, string code = "bad_request") =>
        Create(StatusCodes.Status400BadRequest, code, message, ScadaErrorCategory.Business);

    public static IResult ValidationFailed(object issues, string message) =>
        Create(StatusCodes.Status400BadRequest, "validation_failed", message, ScadaErrorCategory.Business, issues);

    public static IResult Conflict(string message, object? issues = null, string code = "conflict") =>
        Create(StatusCodes.Status409Conflict, code, message, ScadaErrorCategory.Business, issues);
}