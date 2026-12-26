using Microsoft.EntityFrameworkCore;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Licensing;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Core.Scripting;
using Scada.Data;
using Scada.Engine.Calculations;
using Scada.Server.Auth;
using Scada.Server.Licensing;
using Scada.Server.Services;

namespace Scada.Server.Endpoints;

/// <summary>Reports the explicitly configured C# Worker limits, execution policy and deployment authorization.</summary>
public sealed record CSharpScriptCapabilitiesResponse(bool Enabled, int TimeoutMs, int CompileTimeoutMs, int WorkerCount, bool Licensed = true, int MaxSourceLength = 16384, int MaxInputs = 64, int MaxWrites = 16,
    string PolicyVersion = "", string ExecutorVersion = "", string IdentityKind = "service-account", bool RequireRestrictedIdentity = false,
    string WorkingDirectoryRoot = "", string[]? AuthorizedSerialProfiles = null, int[]? AuthorizedWriteTags = null, string[]? DeniedTypes = null,
    int CpuTimeMs = 0, int MaxOutputBytes = 0, int MemoryLimitMb = 0, int MaxChildProcesses = 0,
    bool AllowNetwork = false, string[]? AllowedDirectories = null, bool RequireScriptSignature = false,
    string IsolationMode = "process");

/// <summary>Contains compilation diagnostics or a snapshot-only preview with deferred write intentions.</summary>
public sealed record CSharpScriptCheckResponse(bool Success, string[] OutputNames, Dictionary<string, double> Outputs, Dictionary<int, double> Writes, string[] Diagnostics, string? Error, double ElapsedMs, string[] Logs, string[] Trace, ScriptDiagnostic[] Spans, ScriptPreviewSample[] Inputs, ScriptError? ErrorDetail = null);
public sealed record ScriptLibraryCompileRequest(string? Source);

// 计算任务（累计器/运行小时/能耗/受限脚本）。区域规则：
// - 查看：任务所在区域的 View；
// - 新建/修改/删除：任务区域（修改时新旧区域）的 Configure，且能查看全部输入/可读测点；
// - 脚本可写测点：保存人须对每个可写测点有 Control（运行时还会以保存人身份复核）；
// - 手动复位、维护确认：任务区域的 Control。全部写操作记差分审计，拒绝也记审计。
public static class CalcJobEndpoints
{
    public static void MapCalcJobEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/calc-jobs").RequireAuthorization();
        group.MapGet("/csharp/capabilities", (ICSharpScriptRunner runner, Microsoft.Extensions.Options.IOptions<CSharpScriptOptions> options, LicenseService license, ScriptIsolationPolicyService isolation) =>
        {
            var value = options.Value;
            return TypedResults.Ok(new CSharpScriptCapabilitiesResponse(runner.Enabled, Math.Clamp(value.TimeoutMs, 100, 10000),
                Math.Clamp(value.CompileTimeoutMs, 1000, 60000), Math.Clamp(value.WorkerCount, 1, 4),
                license.Current.Features.Contains(LicenseFeatures.CSharpScripts),
                PolicyVersion: isolation.PolicyVersion, ExecutorVersion: runner.ExecutorVersion ?? "",
                IdentityKind: value.RequireSystemdSandbox ? "systemd-sandbox"
                    : string.IsNullOrWhiteSpace(value.RunAsUser) ? "service-account" : "restricted",
                RequireRestrictedIdentity: value.RequireRestrictedIdentity,
                WorkingDirectoryRoot: string.IsNullOrWhiteSpace(value.WorkingDirectoryRoot) ? "" : Path.GetFullPath(value.WorkingDirectoryRoot),
                AuthorizedSerialProfiles: value.AuthorizedSerialProfiles, AuthorizedWriteTags: value.AuthorizedWriteTags,
                DeniedTypes: value.DeniedTypes,
                CpuTimeMs: Math.Clamp(value.CpuTimeMs, Scada.Core.Scripting.CSharpScriptLimits.MinCpuTimeMs, Scada.Core.Scripting.CSharpScriptLimits.MaxCpuTimeMs),
                MaxOutputBytes: Math.Clamp(value.MaxOutputBytes, Scada.Core.Scripting.CSharpScriptLimits.MinMaxOutputBytes, Scada.Core.Scripting.CSharpScriptLimits.MaxMaxOutputBytes),
                MemoryLimitMb: isolation.MemoryLimitMb, MaxChildProcesses: isolation.MaxChildProcesses,
                AllowNetwork: isolation.AllowNetwork, AllowedDirectories: isolation.AllowedDirectories,
                RequireScriptSignature: isolation.RequireScriptSignature, IsolationMode: isolation.IsolationMode));
        })
            .WithName("GetCSharpScriptCapabilities").WithSummary("Get C# script availability, execution limits, policy version and deployment authorization");
        foreach (var preview in new[] { false, true })
        {
            var isPreview = preview;
            group.MapPost(isPreview ? "/csharp/preview" : "/csharp/compile", (CalcJobRequest request, CalcJobConfiguration service, LicenseService license, HttpContext http, CancellationToken ct) => Run(http, async () =>
            {
                if (CSharpLicense(license) is { } unlicensed) return unlicensed;
                if (await CheckAsync(http, service, null, request, isPreview ? "Preview C# script" : "Compile C# script", ct) is { } denied) return denied;
                var result = await service.CheckCSharpAsync(request, isPreview, ct);
                return TypedResults.Ok(CheckResponse(result.Reply, result.Inputs));
            })).RequireAuthorization(AccessPolicies.Configure)
                .WithCostControl(CostLane.Script)
                .WithName(isPreview ? "PreviewCSharpScript" : "CompileCSharpScript")
                .WithSummary(isPreview ? "Preview a snapshot without submitting control commands or saving configuration" : "Compile a C# script without executing it")
                .Produces<CSharpScriptCheckResponse>().Produces(400).Produces(403).Produces(503).Produces(504).MarkReadOnlyQuery();
        }
        group.MapPost("/csharp/compile-library", (ScriptLibraryCompileRequest request, CalcJobConfiguration service, LicenseService license, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            if (CSharpLicense(license) is { } unlicensed) return unlicensed;
            return TypedResults.Ok(CheckResponse(await service.CompileLibraryAsync(request.Source, ct)));
        })).RequireAuthorization(AccessPolicies.Configure)
            .WithName("CompileCSharpLibrary").WithSummary("Compile a script library without saving it")
            .Produces<CSharpScriptCheckResponse>().Produces(400).Produces(403).Produces(503).Produces(504).MarkConfigurationWrite();
        group.MapGet("/libraries", (CalcJobConfiguration service, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.View) && !(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return Results.Forbid();
            return Results.Ok(await service.LibrariesAsync(ct));
        }));
        group.MapPost("/libraries", (ScriptLibraryInput request, CalcJobConfiguration service, LicenseService license, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            if (CSharpLicense(license) is { } unlicensed) return unlicensed;
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, "保存脚本库", "完整 C# 脚本需要全部区域的配置权限", "ScriptLibrary", null);
            return Results.Ok(await service.SaveLibraryAsync(null, request, http.User.GetUserName(), ct));
        })).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPut("/libraries/{id:int}", (int id, ScriptLibraryInput request, CalcJobConfiguration service, LicenseService license, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            if (CSharpLicense(license) is { } unlicensed) return unlicensed;
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, $"保存脚本库 #{id}", "完整 C# 脚本需要全部区域的配置权限", "ScriptLibrary", id);
            return Results.Ok(await service.SaveLibraryAsync(id, request, http.User.GetUserName(), ct));
        })).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/libraries/{id:int}/publish", (int id, long revision, CalcJobConfiguration service, LicenseService license, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            if (CSharpLicense(license) is { } unlicensed) return unlicensed;
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, $"发布脚本库 #{id}", "完整 C# 脚本需要全部区域的配置权限", "ScriptLibrary", id);
            return Results.Ok(await service.PublishLibraryAsync(id, revision, http.User.GetUserName(), ct));
        })).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapDelete("/libraries/{id:int}", (int id, long revision, CalcJobConfiguration service, LicenseService license, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            if (CSharpLicense(license) is { } unlicensed) return unlicensed;
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, $"删除脚本库 #{id}", "完整 C# 脚本需要全部区域的配置权限", "ScriptLibrary", id);
            await service.DeleteLibraryAsync(id, revision, ct);
            return Results.NoContent();
        })).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapGet("/libraries/{id:int}/references", (int id, CalcJobConfiguration service, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            if (!(await http.GetAccessAsync()).HasGlobal(Permission.View) && !(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return Results.Forbid();
            return Results.Ok(await service.LibraryReferencesAsync(id, ct));
        }));
        group.MapGet("", (CalcJobConfiguration service, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var access = await http.GetAccessAsync();
            return Results.Ok((await service.ListAsync(ct)).Where(x => access.Has(Permission.View, x.Job.AreaId)).ToList());
        }));
        group.MapGet("/{id:int}/snapshots", (int id, int? take, CalcJobConfiguration service, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var job = await service.GetAsync(id, ct); if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.View, job.AreaId)) return Results.Forbid();
            return Results.Ok(await service.SnapshotsAsync(id, take ?? 100, ct));
        }));
        group.MapPost("", (CalcJobRequest request, CalcJobConfiguration service, ConfigReloader reloader, IDbContextFactory<ConfigDbContext> factory, LicenseService license, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            if (request.Kind == CalcJobKind.CSharp && CSharpLicense(license) is { } unlicensed) return unlicensed;
            if (await CheckAsync(http, service, null, request, $"创建计算任务：{request.Name}", ct) is { } denied) return denied;
            var job = await service.SaveAsync(null, request, http.User.GetUserId()!.Value, http.User.GetUserName(), ct);
            await reloader.ReloadAsync(CancellationToken.None); return Results.Created($"/api/calc-jobs/{job.Id}", job);
        })).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPut("/{id:int}", (int id, CalcJobRequest request, CalcJobConfiguration service, ConfigReloader reloader, LicenseService license, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            if (request.Kind == CalcJobKind.CSharp && CSharpLicense(license) is { } unlicensed) return unlicensed;
            if (await CheckAsync(http, service, id, request, $"修改计算任务 #{id}", ct) is { } denied) return denied;
            var job = await service.SaveAsync(id, request, http.User.GetUserId()!.Value, http.User.GetUserName(), ct);
            await reloader.ReloadAsync(CancellationToken.None); return Results.Ok(job);
        })).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapDelete("/{id:int}", (int id, long revision, CalcJobConfiguration service, ConfigReloader reloader, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var job = await service.GetAsync(id, ct); if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, job.AreaId))
                return await Audit.ForbidAsync(http, $"删除计算任务 #{id}", "无权配置该区域的计算任务", "CalcJob", id);
            await service.DeleteAsync(id, revision, http.User.GetUserId()!.Value, http.User.GetUserName(), ct);
            await reloader.ReloadAsync(CancellationToken.None); return Results.NoContent();
        })).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/{id:int}/reset", (int id, CalcJobConfiguration service, CalcJobEngine engine, HttpContext http, CancellationToken ct) =>
            Operate(http, service, id, "手动复位计算任务", job => engine.ResetAsync(job.Id, "手动复位", ct), ct)).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapPost("/{id:int}/maintenance-done", (int id, CalcJobConfiguration service, CalcJobEngine engine, HttpContext http, CancellationToken ct) =>
            Operate(http, service, id, "确认设备维护", job => engine.MaintenanceDoneAsync(job.Id, ct), ct)).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapGet("/{id:int}/references", (int id, CalcJobConfiguration service, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var job = await service.GetAsync(id, ct); if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.View, job.AreaId)) return Results.Forbid();
            return Results.Ok(await service.ReferencesAsync(id, ct));
        }));
        group.MapGet("/{id:int}/publications", (int id, CalcJobConfiguration service, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var job = await service.GetAsync(id, ct); if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.View, job.AreaId)) return Results.Forbid();
            return Results.Ok(await service.PublicationsAsync(id, ct));
        }));
        group.MapGet("/{id:int}/executions", (int id, int? take, CalcJobConfiguration service, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var job = await service.GetAsync(id, ct); if (job is null) return Results.NotFound();
            if (!(await http.GetAccessAsync()).Has(Permission.View, job.AreaId)) return Results.Forbid();
            return Results.Ok(await service.ExecutionsAsync(id, take ?? 20, ct));
        })).WithName("ListCalcJobExecutions").WithSummary("List recent script executions with script version, termination reason, elapsed time and error")
            .Produces<IReadOnlyList<CalcJobExecution>>().Produces(403).Produces(404);
        group.MapPost("/{id:int}/publish", (int id, long revision, string? approver, CalcJobConfiguration service, LicenseService license, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var job = await service.GetAsync(id, ct); if (job is null) return Results.NotFound();
            if (job.Kind == CalcJobKind.CSharp && CSharpLicense(license) is { } unlicensed) return unlicensed;
            if (job.Kind == CalcJobKind.CSharp && !(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, $"发布计算任务 #{id}", "完整 C# 脚本需要全部区域的配置权限", "CalcJob", id);
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, job.AreaId))
                return await Audit.ForbidAsync(http, $"发布计算任务 #{id}", "无权配置该区域的计算任务", "CalcJob", id);
            return Results.Ok(await service.PublishAsync(id, revision, http.User.GetUserId()!.Value, http.User.GetUserName(), ct, approver));
        })).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/{id:int}/rollback", (int id, long publicationId, long revision, CalcJobConfiguration service, LicenseService license, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var job = await service.GetAsync(id, ct); if (job is null) return Results.NotFound();
            if (job.Kind == CalcJobKind.CSharp && CSharpLicense(license) is { } unlicensed) return unlicensed;
            if (job.Kind == CalcJobKind.CSharp && !(await http.GetAccessAsync()).HasGlobal(Permission.Configure))
                return await Audit.ForbidAsync(http, $"回退计算任务 #{id}", "完整 C# 脚本需要全部区域的配置权限", "CalcJob", id);
            if (!(await http.GetAccessAsync()).Has(Permission.Configure, job.AreaId))
                return await Audit.ForbidAsync(http, $"回退计算任务 #{id}", "无权配置该区域的计算任务", "CalcJob", id);
            return Results.Ok(await service.RollbackAsync(id, publicationId, revision, http.User.GetUserId()!.Value, http.User.GetUserName(), ct));
        })).RequireAuthorization(AccessPolicies.Configure).MarkConfigurationWrite();
        group.MapPost("/compare", (int? id, long? from, long? to, CalcJobRequest request, CalcJobConfiguration service, CalculationReplayService replay, IDbContextFactory<ConfigDbContext> factory, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            if (request.Kind == CalcJobKind.CSharp) return EndpointHelpers.BadRequest("C# 脚本不支持历史样本离线对比");
            if (await CheckAsync(http, service, id, request, "历史样本对比计算任务", ct) is { } denied) return denied;
            await using var db = await factory.CreateDbContextAsync(ct);
            var candidate = CalcJobConfiguration.Map(request, id ?? 0);
            await service.ValidateAsync(db, candidate, ct);
            var existing = id is int existingId ? await service.GetAsync(existingId, ct) : null;
            var now = ScadaTime.NowMs();
            var fromTs = from is > 0 ? from.Value : now - 3_600_000L;
            var toTs = to is > 0 ? to.Value : now;
            return Results.Ok(await replay.CompareJobAsync(existing, candidate, fromTs, toTs, ct));
        })).RequireAuthorization(AccessPolicies.Configure).MarkReadOnlyQuery()
            .WithName("CompareCalcJobHistory").WithSummary("Compare old vs candidate calculation job outputs over historical samples and separately report abnormal input downstream impact")
            .Produces<CalculationCompareResult>().Produces(400).Produces(403).Produces(404);
        group.MapPost("/{id:int}/invoke", (int id, double? argument, CalcJobConfiguration service, CalcJobEngine engine, LicenseService license, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var job = await service.GetAsync(id, ct); if (job is null) return Results.NotFound();
            if (job.Kind == CalcJobKind.CSharp && CSharpLicense(license) is { } unlicensed) return unlicensed;
            if (!(await http.GetAccessAsync()).Has(Permission.Control, job.AreaId))
                return await Audit.ForbidAsync(http, $"运行计算任务 #{id}", "无权控制该区域的计算任务", "CalcJob", id);
            await engine.InvokeAsync(id, argument, ct);
            await service.AuditAsync(job, "从画面运行已发布脚本", http.User.GetUserId()!.Value, http.User.GetUserName(), ct);
            return Results.NoContent();
        })).RequireAuthorization(AccessPolicies.Control).RequireControlSession();
        group.MapPost("/{id:int}/acknowledge-writes", (int id, CalcJobConfiguration service, CalcJobEngine engine, HttpContext http, CancellationToken ct) => Run(http, async () =>
        {
            var job = await service.GetAsync(id, ct); if (job is null) return TypedResults.NotFound();
            var access = await http.GetAccessAsync();
            var pending = (await engine.StatusAsync(ct)).SingleOrDefault(status => status.JobId == id)?.PendingWrites;
            if (!access.Has(Permission.Control, job.AreaId) || (pending?.Keys ?? []).Any(tagId => !access.CanTag(Permission.Control, tagId)))
                return await Audit.ForbidAsync(http, "确认脚本未知命令", "无权控制任务区域或待确认测点", "CalcJob", id);
            if (!await engine.AcknowledgeWritesAsync(id, ct, tagId => access.CanTag(Permission.Control, tagId))) return EndpointHelpers.BadRequest("任务正在运行或该任务类型不支持确认命令，请先停止任务后重试");
            await service.AuditAsync(job, "确认已核实脚本未知命令并保留原目标值不重发", http.User.GetUserId()!.Value, http.User.GetUserName(), ct);
            return TypedResults.NoContent();
        }))
            .RequireAuthorization(AccessPolicies.Control).WithName("AcknowledgeScriptWrites").WithSummary("Acknowledge physically verified unknown commands without resending their values").RequireControlSession();
    }

    private static IResult? CSharpLicense(LicenseService license) =>
        license.Current.Blocked ? ApiProblem.FromStatus(403, string.IsNullOrWhiteSpace(license.Current.Message) ? "授权已锁定，不能运行 C# 脚本" : license.Current.Message)
        : license.Current.Features.Contains(LicenseFeatures.CSharpScripts) ? null : ApiProblem.FromStatus(403, "授权未包含 C# 脚本");

    private static Task<IResult> Operate(HttpContext http, CalcJobConfiguration service, int id, string action, Func<CalcJob, Task<bool>> operation, CancellationToken ct) => Run(http, async () =>
    {
        var job = await service.GetAsync(id, ct); if (job is null) return Results.NotFound();
        if (!(await http.GetAccessAsync()).Has(Permission.Control, job.AreaId))
            return await Audit.ForbidAsync(http, $"{action} #{id}", "无权操作该区域的计算任务", "CalcJob", id);
        if (!await operation(job)) return EndpointHelpers.BadRequest($"任务 #{id} 未运行，或该任务类型不支持此操作");
        await service.AuditAsync(job, action, http.User.GetUserId()!.Value, http.User.GetUserName(), ct);
        return Results.NoContent();
    });

    private static async Task<IResult?> CheckAsync(HttpContext http, CalcJobConfiguration service, int? id, CalcJobRequest request, string action, CancellationToken ct)
    {
        var access = await http.GetAccessAsync();
        if (request.Kind == CalcJobKind.CSharp && !access.HasGlobal(Permission.Configure))
            return await Audit.ForbidAsync(http, action, "完整 C# 脚本需要全部区域的配置权限", "CalcJob", id);
        if (id is int existing)
        {
            var current = await service.GetAsync(existing, ct);
            if (current is null) return Results.NotFound();
            if (!access.Has(Permission.Configure, current.AreaId))
                return await Audit.ForbidAsync(http, action, "无权配置该区域的计算任务", "CalcJob", existing);
        }
        if (!access.Has(Permission.Configure, request.AreaId))
            return await Audit.ForbidAsync(http, action, $"无权配置区域 #{request.AreaId}", "Area", request.AreaId);
        IReadOnlySet<int> reads, writes;
        try
        {
            if (request.Kind is CalcJobKind.Script or CalcJobKind.CSharp)
            {
                var normalized = await service.NormalizeScriptTagsAsync(request.ReadTags, request.WriteTags, ct);
                reads = CalcScript.ParseIds(normalized.Reads);
                writes = CalcScript.ParseIds(normalized.Writes);
            }
            else
            {
                reads = request.InputTagId is int input ? new HashSet<int> { input } : new HashSet<int>();
                writes = new HashSet<int>();
            }
        }
        catch (TagExpressionException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        var hidden = reads.Where(x => !access.CanTag(Permission.View, x)).ToArray();
        if (hidden.Length > 0) return await Audit.ForbidAsync(http, action, $"引用了无权查看的测点：{string.Join(",", hidden)}", "CalcJob", id);
        var uncontrolled = writes.Where(x => !access.CanTag(Permission.Control, x)).ToArray();
        if (uncontrolled.Length > 0) return await Audit.ForbidAsync(http, action, $"无权控制可写测点：{string.Join(",", uncontrolled)}", "CalcJob", id);
        return null;
    }

    private static CSharpScriptCheckResponse CheckResponse(CSharpScriptReply result, ScriptPreviewSample[]? inputs = null) => new(result.Success, result.OutputNames, result.Outputs, result.Writes, result.Diagnostics, result.Error, result.ElapsedMs, result.Logs ?? [], result.Trace ?? [], result.Spans ?? [], inputs ?? [], result.ErrorDetail);

    private static async Task<IResult> Run(HttpContext http, Func<Task<IResult>> action)
    {
        http.Response.Headers.CacheControl = "no-store";
        try { return await action(); }
        catch (CalculationRequestException ex) { return ApiProblem.FromStatus(ex.Status, ex.Message); }
        catch (TagExpressionException ex) { return EndpointHelpers.BadRequest(ex.Message); }
        catch (CSharpScriptException ex) { return ApiProblem.FromStatus(ex.Code == "timeout" ? 504 : 503, ex.Message, code: ex.Code); }
        catch (DbUpdateException) { return ApiProblem.FromStatus(409, "名称、引用或版本已变化，请重新读取后核对"); }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            EndpointHelpers.LogFailure(http, "Scada.Server.Endpoints.CalcJobEndpoints", ex);
            return ApiProblem.FromStatus(503, "配置数据库暂不可用，请核对实际状态后重试");
        }
    }
}
