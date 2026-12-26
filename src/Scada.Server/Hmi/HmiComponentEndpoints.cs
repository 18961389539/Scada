using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Data;
using Scada.Server.Auth;
using Scada.Server.Endpoints;

namespace Scada.Server.Hmi;

public static class HmiComponentEndpoints
{
    private const int MaxPackageUploadBytes = HmiComponentSdk.MaxManifestBytes + 160 * 1024;

    public static void MapHmiComponentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/hmi/components").RequireAuthorization();

        // 运行端与设计器读取已安装组件清单（含每个版本完整定义，固定版本组件在回滚后仍可直接渲染）。
        group.MapGet("", (HmiComponentCatalog catalog) => Results.Ok(catalog.ListPackages()))
            .Produces<IReadOnlyList<HmiComponentPackageView>>().MarkReadOnlyQuery();
        group.MapGet("/lifecycle", (HmiComponentCatalog catalog) => Results.Ok(catalog.Snapshot()))
            .Produces<HmiComponentCatalogSnapshot>().RequireAuthorization(AccessPolicies.GlobalConfigure).MarkReadOnlyQuery();
        group.MapGet("/{key}/versions/{version}", (string key, string version, HmiComponentCatalog catalog) =>
        {
            var package = catalog.Resolve(key, version);
            return package is null ? Results.NotFound() : Results.Ok(package);
        }).Produces<HmiComponentPackageView>().ProducesProblems(StatusCodes.Status404NotFound).MarkReadOnlyQuery();

        group.MapPost("/precheck", async (HttpContext http, HmiComponentCatalog catalog, CancellationToken ct) =>
        {
            var bytes = await ReadPackageAsync(http, ct);
            return bytes is null
                ? EndpointHelpers.BadRequest("请上传组件包（multipart file 或 application/zip 请求体，最大约 640KB）")
                : Results.Ok(catalog.PrecheckZip(bytes));
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).Produces<HmiComponentPrecheckResult>().MarkReadOnlyQuery();

        group.MapPost("/install", async (HttpContext http, HmiComponentCatalog catalog,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var bytes = await ReadPackageAsync(http, ct);
            if (bytes is null) return EndpointHelpers.BadRequest("请上传组件包（multipart file 或 application/zip 请求体，最大约 640KB）");
            var result = catalog.InstallZip(bytes);
            await AuditAsync(http, runtimeFactory, "安装 HMI 组件", result, ct);
            return Results.Ok(result);
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).Produces<HmiComponentOperationResult>().MarkConfigurationWrite();

        group.MapPost("/upgrade", async (HttpContext http, HmiComponentCatalog catalog,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, CancellationToken ct) =>
        {
            var bytes = await ReadPackageAsync(http, ct);
            if (bytes is null) return EndpointHelpers.BadRequest("请上传组件包（multipart file 或 application/zip 请求体，最大约 640KB）");
            var result = catalog.UpgradeZip(bytes);
            await AuditAsync(http, runtimeFactory, "升级 HMI 组件", result, ct);
            return Results.Ok(result);
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).Produces<HmiComponentOperationResult>().MarkConfigurationWrite();

        group.MapPost("/{key}/rollback", async (string key, HmiComponentCatalog catalog,
            IDbContextFactory<RuntimeDbContext> runtimeFactory, HttpContext http, CancellationToken ct) =>
        {
            var result = catalog.Rollback(key);
            await AuditAsync(http, runtimeFactory, "回滚 HMI 组件", result, ct);
            return result.Ok ? Results.Ok(result) : EndpointHelpers.BadRequest(result.Message);
        }).RequireAuthorization(AccessPolicies.GlobalConfigure).Produces<HmiComponentOperationResult>()
            .ProducesProblems(StatusCodes.Status400BadRequest).MarkConfigurationWrite();
    }

    private static async Task<byte[]?> ReadPackageAsync(HttpContext http, CancellationToken ct)
    {
        if (http.Request.HasFormContentType)
        {
            var form = await http.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null || file.Length <= 0 || file.Length > MaxPackageUploadBytes) return null;
            await using var input = file.OpenReadStream();
            return await ReadLimitedAsync(input, MaxPackageUploadBytes, ct);
        }
        if (http.Request.ContentLength is > MaxPackageUploadBytes) return null;
        return await ReadLimitedAsync(http.Request.Body, MaxPackageUploadBytes, ct);
    }

    private static async Task<byte[]?> ReadLimitedAsync(Stream input, int limit, CancellationToken ct)
    {
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await input.ReadAsync(buffer, ct);
            if (read == 0) break;
            if (output.Length + read > limit) return null;
            output.Write(buffer, 0, read);
        }
        return output.Length == 0 ? null : output.ToArray();
    }

    private static async Task AuditAsync(HttpContext http, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        string action, HmiComponentOperationResult result, CancellationToken ct)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
            runtime.OperationLogs.Add(new OperationLog
            {
                UserId = http.User.GetUserId(),
                UserName = http.User.GetUserName(),
                Ts = ScadaTime.NowMs(),
                Action = action,
                Result = $"{(result.Ok ? "成功" : "失败")}：{result.ComponentKey} {result.ActiveVersion ?? result.PreviousVersion ?? "-"}；{result.Message}",
                TargetType = "HmiComponent",
                TargetId = result.ComponentKey,
                Details = result.Issues.Count > 0
                    ? System.Text.Json.JsonSerializer.Serialize(result.Issues, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
                    : null
            });
            await runtime.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 审计写入失败不能把已安装/回滚结果伪装成失败，但保留日志。
            http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("HmiComponentEndpoints")
                .LogWarning(ex, "写入 HMI 组件审计失败");
        }
    }
}
