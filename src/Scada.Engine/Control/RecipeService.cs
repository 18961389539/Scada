using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Data;

namespace Scada.Engine.Control;

public sealed record RecipeCheckRefusal(string Code, string Message);
public sealed record RecipeLastDownload(int Id, int Version, long Ts);
public sealed record RecipeParameterCheck(string Key, string Name, int TagId, string TagName, string? Unit, double Target, double? Current, double CurrentTolerance, long CheckedTs, IReadOnlyList<string> Refusals, bool DualApproval, IReadOnlyList<RecipeCheckRefusal>? RefusalItems = null, double? LastValue = null);
public sealed record RecipeCheck(int RecipeId, int Version, bool DualApproval, IReadOnlyList<RecipeParameterCheck> Parameters, RecipeLastDownload? LastDownload = null,
    bool Staging = false, int? StagingApplyTagId = null, string? StagingApplyTagName = null, IReadOnlyList<RecipeCheckRefusal>? StagingApplyRefusals = null)
{
    public IEnumerable<string> Refusals => Parameters.SelectMany(p => p.Refusals.Select(r => $"{p.Name}：{r}"))
        .Concat((StagingApplyRefusals ?? []).Select(r => $"整组生效信号：{r.Message}"));
    public bool Ok => Parameters.All(p => p.Refusals.Count == 0) && (StagingApplyRefusals?.Count ?? 0) == 0;
}

// 配方下发：整体预检查（全部参数通过才开始）→ 双人复核（按模板或参数测点策略，整批一次复核）→ 逐个经控制闭环写入并回读核对 →
// 任一参数失败立即停止，其余参数记为未下发，结果明确标记“部分下发”并列出已写入的参数及原值，不静默部分生效、不自动重发。
public sealed class RecipeService(IDbContextFactory<ConfigDbContext> factory, IDbContextFactory<RuntimeDbContext> runtimeFactory, ControlCommandService commands, IConfigSnapshot config, IRealtimeCache cache, ILogger<RecipeService> logger, INodeRole? role = null) : BackgroundService
{
    public const string RestartInterruptPrefix = "服务重启，配方下发中断（不会自动续发）；";
    public const string TakeoverUnknownPrefix = "主备接管，配方下发结果未知，不会自动续发；";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly INodeRole _role = role ?? new StandaloneNodeRole();
    private long _reconciledGeneration = long.MinValue;
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _running = new();
    private readonly ConcurrentDictionary<int, Task> _tasks = new();
    // 同一时刻只允许一个“检查是否有正在下发 → 开始下发”的过程，避免同一模板并发下发。
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static List<RecipeParameter> Parameters(RecipeTemplate t) => JsonSerializer.Deserialize<List<RecipeParameter>>(t.ParametersJson, Json) ?? [];
    public static List<RecipeParameter> Parameters(RecipeVersion v, RecipeTemplate? fallback = null)
    {
        var snapshot = JsonSerializer.Deserialize<List<RecipeParameter>>(v.ParametersJson, Json);
        return snapshot is { Count: > 0 } ? snapshot : fallback is null ? [] : Parameters(fallback);
    }
    public static List<RecipeValue> Values(RecipeVersion v) => JsonSerializer.Deserialize<List<RecipeValue>>(v.ValuesJson, Json) ?? [];
    public static List<RecipeParameterResult> Results(RecipeDownload d) => JsonSerializer.Deserialize<List<RecipeParameterResult>>(d.ResultsJson, Json) ?? [];

    // 仅在主机上收口滞留下发：备机不把复制来的 Running 写成失败。提升后再按结果未知收口，不自动续发。
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            if (_role.IsActive && _reconciledGeneration != _role.Generation)
            {
                await ReconcileOrphanDownloadsAsync(_role.Generation > 0, stoppingToken);
                _reconciledGeneration = _role.Generation;
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    internal async Task ReconcileOrphanDownloadsAsync(bool takeover, CancellationToken stoppingToken)
    {
        try
        {
            await using var runtime = await runtimeFactory.CreateDbContextAsync(stoppingToken);
            var prefix = takeover ? TakeoverUnknownPrefix : RestartInterruptPrefix;
            foreach (var d in await runtime.RecipeDownloads.Where(x => x.Status == RecipeDownloadStatus.Running).ToListAsync(stoppingToken))
            {
                if (_running.ContainsKey(d.Id)) continue;
                var results = Results(d);
                foreach (var r in results.Where(x => x.Status == "pending")) r.Status = "skipped";
                d.ResultsJson = JsonSerializer.Serialize(results, Json);
                d.Status = d.Written > 0 || results.Any(x => x.Status is "done" or "unknown" or "staged") ? RecipeDownloadStatus.PartiallyApplied : RecipeDownloadStatus.Failed;
                if (d.StagingApplyTagId is not null && d.StagingApplyStatus == "pending") d.StagingApplyStatus = "unknown";
                d.EndedTs = ScadaTime.NowMs(); d.Message = Trim(prefix + Summary(results, d) + "；请核对现场后重新下发");
                runtime.OperationLogs.Add(Audit(d.RequestedByUserId, "system", $"配方下发中断 {d.RecipeName} v{d.Version}", d.Message, d.Id));
            }
            await runtime.SaveChangesAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "恢复配方下发状态失败"); }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var cts in _running.Values) cts.Cancel();
        try { await Task.WhenAll(_tasks.Values).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken); } catch (Exception ex) { logger.LogWarning(ex, "等待配方下发结束超时"); }
        await base.StopAsync(cancellationToken);
    }

    // 校验配方值：每个参数都必须有值、在模板上下限内、且能按测点编码。
    public static List<string> Validate(IReadOnlyList<RecipeParameter> parameters, IReadOnlyList<RecipeValue> values, IReadOnlyDictionary<int, Tag> tags)
    {
        var errors = new List<string>();
        var map = new Dictionary<string, double>();
        foreach (var v in values)
        {
            if (!map.TryAdd(v.Key, v.Value)) errors.Add($"参数 {v.Key} 重复");
            if (!double.IsFinite(v.Value)) errors.Add($"参数 {v.Key} 的值无效");
        }
        foreach (var k in map.Keys.Where(k => parameters.All(p => p.Key != k))) errors.Add($"模板中没有参数 {k}");
        foreach (var p in parameters)
        {
            if (!map.TryGetValue(p.Key, out var value)) { errors.Add($"参数 {p.Name} 缺少值"); continue; }
            if (p.Min is double min && value < min || p.Max is double max && value > max) errors.Add($"参数 {p.Name} 的值 {Fmt(value)} 超出范围 [{Fmt(p.Min)}, {Fmt(p.Max)}]");
            if (tags.TryGetValue(p.TagId, out var tag) && !CommandValuePolicy.TryGetRawValue(tag, value, out _, out var error)) errors.Add($"参数 {p.Name}：{error}");
        }
        return errors;
    }

    // 预检查：每个参数走控制闭环的完整检查（控制权、挂牌、限幅、变化率、许可），另加模板上下限。
    public async Task<RecipeCheck> CheckAsync(RecipeTemplate template, Recipe recipe, RecipeVersion version, ControlActor actor, CancellationToken ct)
    {
        var values = Values(version).ToDictionary(x => x.Key, x => x.Value);
        var parameters = Parameters(version, template);
        var applyTagId = version.StagingApplyTagId;
        var staging = applyTagId is int && parameters.Count > 0 && parameters.All(p => p.StagingTagId is int);
        var last = await LastDownloadAsync(recipe.Id, ct);
        var lastValues = new Dictionary<string, double>();
        if (last is not null)
            foreach (var result in Results(last))
                if ((result.Status is "done" or "unknown" or "staged") && (result.ReadBack ?? result.Before) is double value)
                    lastValues[result.Key] = value;
        var list = new List<RecipeParameterCheck>();
        var checkedTs = ScadaTime.NowMs();
        var stagingDual = false;
        List<RecipeCheckRefusal>? applyRefusals = null;
        string? applyTagName = null;
        if (staging)
        {
            var applyCheck = await commands.CheckAsync(applyTagId!.Value, 1, actor, ct);
            applyTagName = applyCheck?.TagName ?? (config.TryGetTag(applyTagId.Value, out var at) ? at.Name : $"#{applyTagId.Value}");
            applyRefusals = [];
            if (applyCheck is null) applyRefusals.Add(new("staging.applyNotFound", $"测点 #{applyTagId.Value} 不存在"));
            else
            {
                applyRefusals.AddRange(applyCheck.RefusalItems.Select(x => new RecipeCheckRefusal("staging." + x.Code, x.Message)));
                stagingDual = applyCheck.DualApproval;
            }
        }
        foreach (var p in parameters)
        {
            var refusals = new List<string>();
            var items = new List<RecipeCheckRefusal>();
            void Refuse(string code, string message) { items.Add(new(code, message)); refusals.Add(message); }
            var has = values.TryGetValue(p.Key, out var target);
            if (!has) Refuse("recipe.valueMissing", "配方中缺少该参数的值");
            if (has && (p.Min is double min && target < min || p.Max is double max && target > max))
                Refuse("recipe.outOfRange", $"超出配方范围 [{Fmt(p.Min)}, {Fmt(p.Max)}]");
            var check = has ? await commands.CheckAsync(p.TagId, target, actor, ct) : null;
            if (has && check is null) Refuse("tag.notFound", $"测点 #{p.TagId} 不存在");
            if (check is not null)
            {
                refusals.AddRange(check.Refusals);
                items.AddRange(check.RefusalItems.Select(x => new RecipeCheckRefusal(x.Code, x.Message)));
            }
            if (staging && p.StagingTagId is int stagingTagId)
            {
                var stageCheck = has ? await commands.CheckAsync(stagingTagId, target, actor, ct) : null;
                if (has && stageCheck is null) Refuse("staging.notFound", $"暂存区测点 #{stagingTagId} 不存在");
                if (stageCheck is not null)
                {
                    refusals.AddRange(stageCheck.Refusals.Select(x => $"暂存区：{x}"));
                    items.AddRange(stageCheck.RefusalItems.Select(x => new RecipeCheckRefusal("staging." + x.Code, "暂存区：" + x.Message)));
                    if (stageCheck.DualApproval) stagingDual = true;
                }
            }
            var tolerance = CurrentTolerance(p.TagId);
            list.Add(new(p.Key, p.Name, p.TagId, check?.TagName ?? (config.TryGetTag(p.TagId, out var t) ? t.Name : $"#{p.TagId}"),
                p.Unit, target, check?.Current, tolerance, checkedTs, refusals, check?.DualApproval ?? false, items,
                lastValues.TryGetValue(p.Key, out var lastValue) ? lastValue : null));
        }
        return new(recipe.Id, version.Version, template.DualApproval || stagingDual || list.Any(x => x.DualApproval), list,
            last is null ? null : new RecipeLastDownload(last.Id, last.Version, last.CreatedTs),
            staging, staging ? applyTagId : null, applyTagName, applyRefusals);
    }

    private async Task<RecipeDownload?> LastDownloadAsync(int recipeId, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        return await runtime.RecipeDownloads.AsNoTracking()
            .Where(x => x.RecipeId == recipeId && (x.Status == RecipeDownloadStatus.Completed || x.Status == RecipeDownloadStatus.PartiallyApplied))
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
    }

    // 发起下发：预检查不通过直接拒绝（不写任何参数）；需要复核时生成整批复核请求，否则立即开始。
    public async Task<RecipeDownload> RequestAsync(int recipeId, int versionNo, ControlActor actor, CancellationToken ct, string? confirmedObservation = null)
    {
        var correlationId = CorrelationContext.Current ?? CorrelationContext.NewId();
        using var correlationScope = CorrelationContext.With(correlationId);
        await _gate.WaitAsync(ct);
        try { return await RequestCoreAsync(recipeId, versionNo, actor, ct, confirmedObservation); }
        finally { _gate.Release(); }
    }

    private async Task<RecipeDownload> RequestCoreAsync(int recipeId, int versionNo, ControlActor actor, CancellationToken ct, string? confirmedObservation)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var (template, recipe, version) = await LoadAsync(db, recipeId, versionNo, ct);
        if (await runtime.RecipeDownloads.AnyAsync(x => x.TemplateId == template.Id && (x.Status == RecipeDownloadStatus.Running), ct))
            throw new ControlWorkflowException("同一模板的配方正在下发，请等待结束", 409);
        var check = await CheckAsync(template, recipe, version, actor, ct);
        var download = New(template, recipe, version, actor, check);
        if (!check.Ok)
        {
            download.Status = RecipeDownloadStatus.Rejected; download.EndedTs = ScadaTime.NowMs();
            download.Message = Trim("预检查未通过，未下发任何参数：" + string.Join("；", check.Refusals));
            runtime.RecipeDownloads.Add(download);
            runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"配方下发被拒绝 {recipe.Name} v{version.Version}", download.Message, null));
            await runtime.SaveChangesAsync(ct);
            return download;
        }
        var observedChanges = ObservationDifferences(confirmedObservation, check);
        if (observedChanges.Count > 0)
        {
            var stale = Results(download);
            foreach (var r in stale) { r.Status = "skipped"; r.Message = "确认后核对结果已变化，未下发"; }
            download.ResultsJson = JsonSerializer.Serialize(stale, Json);
            download.Status = RecipeDownloadStatus.Rejected; download.EndedTs = ScadaTime.NowMs();
            download.Message = Trim("核对结果已变化，未下发任何参数：" + string.Join("；", observedChanges) + "；请重新检查并确认");
            runtime.RecipeDownloads.Add(download);
            runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"配方下发确认过期 {recipe.Name} v{version.Version}", download.Message, null));
            await runtime.SaveChangesAsync(ct);
            return download;
        }
        runtime.RecipeDownloads.Add(download);
        await runtime.SaveChangesAsync(ct);
        if (check.DualApproval)
        {
            if (actor.UserId is not int user) throw new ControlWorkflowException("双人复核需要登录用户发起");
            var request = new ControlRequest
            {
                Id = Guid.NewGuid(), Kind = "recipe", RecipeDownloadId = download.Id, Source = $"配方 {recipe.Name} v{version.Version}", RequestedByUserId = user, RequestedBy = actor.UserName,
                RequestedTs = ScadaTime.NowMs(), ExpiresTs = ScadaTime.NowMs() + 300_000, Status = ControlRequestStatus.Pending,
                CorrelationId = CorrelationContext.Current
            };
            runtime.ControlRequests.Add(request);
            download.ApprovalId = request.Id; download.Message = "等待另一位有权限的用户复核";
            runtime.OperationLogs.Add(Audit(user, actor.UserName, $"申请下发配方 {recipe.Name} v{version.Version}（待双人复核）", $"待复核，编号 {request.Id}", download.Id));
            await runtime.SaveChangesAsync(ct);
            return download;
        }
        await StartAsync(download.Id, actor, null, ct);
        await using var fresh = await runtimeFactory.CreateDbContextAsync(ct);
        return await fresh.RecipeDownloads.AsNoTracking().SingleAsync(x => x.Id == download.Id, ct);
    }

    // 复核结束（批准/驳回/撤回/超时）后由控制复核流程调用。
    public async Task<RecipeDownload?> DecidedAsync(int downloadId, bool approved, ControlActor requester, string? approvedBy, string reason, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var download = await runtime.RecipeDownloads.SingleOrDefaultAsync(x => x.Id == downloadId, ct);
        if (download is null || download.Status != RecipeDownloadStatus.Pending) return download;
        if (!approved)
        {
            download.Status = RecipeDownloadStatus.Rejected; download.EndedTs = ScadaTime.NowMs(); download.Message = Trim($"{reason}，未下发任何参数");
            var results = Results(download); foreach (var r in results) r.Status = "skipped"; download.ResultsJson = JsonSerializer.Serialize(results, Json);
            await runtime.SaveChangesAsync(ct);
            return download;
        }
        download.ApprovedBy = approvedBy; await runtime.SaveChangesAsync(ct);
        await _gate.WaitAsync(ct);
        try
        {
            if (await runtime.RecipeDownloads.AnyAsync(x => x.TemplateId == download.TemplateId && x.Status == RecipeDownloadStatus.Running, ct))
            {
                download.Status = RecipeDownloadStatus.Failed; download.EndedTs = ScadaTime.NowMs(); download.Message = "批准时同一模板的另一配方正在下发，未下发任何参数；请稍后重新发起";
                var results = Results(download); foreach (var r in results) r.Status = "skipped"; download.ResultsJson = JsonSerializer.Serialize(results, Json);
                await runtime.SaveChangesAsync(ct);
                throw new ControlWorkflowException(download.Message, 409);
            }
            await StartAsync(download.Id, requester, approvedBy, ct);
        }
        finally { _gate.Release(); }
        return download;
    }

    private async Task StartAsync(int downloadId, ControlActor actor, string? approvedBy, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var download = await runtime.RecipeDownloads.SingleAsync(x => x.Id == downloadId, ct);
        download.Status = RecipeDownloadStatus.Running; download.StartedTs = ScadaTime.NowMs(); download.Message = null;
        runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"开始下发配方 {download.RecipeName} v{download.Version}", approvedBy is null ? $"下发 #{download.Id}" : $"下发 #{download.Id}，复核人 {approvedBy}", download.Id));
        await runtime.SaveChangesAsync(ct);
        var cts = new CancellationTokenSource(); _running[download.Id] = cts;
        _tasks[download.Id] = Task.Run(() => RunAsync(download.Id, actor, approvedBy, cts.Token));
    }

    public async Task<bool> AbortAsync(int downloadId, ControlActor actor, CancellationToken ct)
    {
        if (!_running.TryGetValue(downloadId, out var cts)) return false;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync(ct))
        {
            runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"中止配方下发 #{downloadId}", "已请求中止（当前参数写完后停止）", downloadId));
            await runtime.SaveChangesAsync(ct);
        }
        cts.Cancel();
        return true;
    }

    public Task WaitAsync(int downloadId) => _tasks.TryGetValue(downloadId, out var task) ? task : Task.CompletedTask;

    private async Task RunAsync(int downloadId, ControlActor actor, string? approvedBy, CancellationToken ct)
    {
        RecipeDownload download; List<RecipeParameterResult> results;
        await using (var runtime = await runtimeFactory.CreateDbContextAsync())
        {
            download = await runtime.RecipeDownloads.AsNoTracking().SingleAsync(x => x.Id == downloadId);
            results = Results(download);
        }
        foreach (var r in results)
        {
            r.ConfirmedBy ??= actor.UserName;
            r.ApprovedBy = approvedBy;
            r.Tolerance ??= CurrentTolerance(r.TagId);
        }
        var staged = download.StagingApplyTagId is int && results.Count > 0 && results.All(x => x.StagingTagId is int);
        var status = RecipeDownloadStatus.Completed; string? failure = null;
        try
        {
            // 复核等待期间现场可能变化：开始写入前对全部参数再做一次整体检查，任何一项不通过则一个都不写。
            var refusals = new List<string>();
            foreach (var r in results)
                if (await commands.CheckAsync(r.TagId, r.Target, actor, CancellationToken.None) is not { } check) refusals.Add($"{r.Name}：测点不存在");
                else refusals.AddRange(check.Refusals.Select(x => $"{r.Name}：{x}"));
            if (staged)
            {
                if (await commands.CheckAsync(download.StagingApplyTagId!.Value, 1, actor, CancellationToken.None) is not { } applyCheck)
                    refusals.Add($"整组生效信号：测点 #{download.StagingApplyTagId} 不存在");
                else refusals.AddRange(applyCheck.Refusals.Select(x => $"整组生效信号：{x}"));
                foreach (var r in results)
                    if (await commands.CheckAsync(r.StagingTagId!.Value, r.Target, actor, CancellationToken.None) is not { } stageCheck)
                        refusals.Add($"{r.Name}（暂存区）：测点 #{r.StagingTagId} 不存在");
                    else refusals.AddRange(stageCheck.Refusals.Select(x => $"{r.Name}（暂存区）：{x}"));
            }
            if (refusals.Count > 0)
            {
                status = RecipeDownloadStatus.Failed; failure = "下发前复查未通过，未下发任何参数：" + string.Join("；", refusals);
                foreach (var r in results) r.Status = "skipped";
            }
            else if (staged)
            {
                var n = 0;
                foreach (var r in results)
                {
                    n++;
                    if (ct.IsCancellationRequested) { status = RecipeDownloadStatus.Aborted; failure = $"在第 {n} 个参数之前中止"; break; }
                    r.Before = cache.Get(r.TagId) is { Quality: TagQuality.Good } v ? v.Value : null;
                    var commandId = Guid.NewGuid();
                    r.CommandId = commandId.ToString();
                    var result = await commands.SubmitAsync(new ControlSubmission(r.StagingTagId!.Value, r.Target, actor, ControlOrigin.Recipe,
                        $"配方 {download.RecipeName} v{download.Version} 暂存参数 {r.Name}", Confirmed: true, RequestId: commandId, PreApproved: approvedBy is not null, ApprovedBy: approvedBy), CancellationToken.None);
                    r.CommandId = (result.CommandId ?? commandId).ToString();
                    r.CheckedTs = ScadaTime.NowMs();
                    r.ReadBack = result.ReadBack;
                    if (result.Success && !ReadBackMatches(r.TagId, r.Target, result.ReadBack))
                        result = result with { Success = false, Outcome = GatewayCommandOutcome.Unknown, Message = $"暂存区回读值 {Fmt(result.ReadBack)} 与目标 {Fmt(r.Target)} 不一致" };
                    if (result.Success) { r.Status = "staged"; r.Message = Trim(result.Message); download.Written++; }
                    else
                    {
                        r.Status = result.Outcome == GatewayCommandOutcome.Unknown ? "unknown" : "failed";
                        r.Message = Trim(result.Message); status = RecipeDownloadStatus.Failed;
                        failure = $"暂存参数“{r.Name}”{(r.Status == "unknown" ? "结果未知" : "失败")}：{result.Message}";
                    }
                    await SaveAsync(downloadId, results, download.Written, null, null);
                    if (status != RecipeDownloadStatus.Completed) break;
                }
                if (status == RecipeDownloadStatus.Completed)
                {
                    var applyCommandId = Guid.NewGuid();
                    var applyResult = await commands.SubmitAsync(new ControlSubmission(download.StagingApplyTagId!.Value, 1, actor, ControlOrigin.Recipe,
                        $"配方 {download.RecipeName} v{download.Version} 整组生效", Confirmed: true, RequestId: applyCommandId, PreApproved: approvedBy is not null, ApprovedBy: approvedBy), CancellationToken.None);
                    download.StagingApplyCommandId = (applyResult.CommandId ?? applyCommandId).ToString();
                    download.StagingApplyReadBack = applyResult.ReadBack;
                    if (applyResult.Success && !ReadBackMatches(download.StagingApplyTagId.Value, 1, applyResult.ReadBack))
                        applyResult = applyResult with { Success = false, Outcome = GatewayCommandOutcome.Unknown, Message = $"生效信号回读值 {Fmt(applyResult.ReadBack)} 与目标 1 不一致" };
                    if (applyResult.Success)
                    {
                        download.StagingApplyStatus = "done"; download.StagingApplyMessage = Trim(applyResult.Message);
                        foreach (var r in results.Where(x => x.Status == "staged")) { r.Status = "done"; r.Message = Trim("暂存区核对一致，整组生效信号已确认"); }
                    }
                    else
                    {
                        download.StagingApplyStatus = applyResult.Outcome == GatewayCommandOutcome.Unknown ? "unknown" : "failed";
                        download.StagingApplyMessage = Trim(applyResult.Message);
                        status = RecipeDownloadStatus.Failed;
                        failure = $"整组生效信号{(download.StagingApplyStatus == "unknown" ? "结果未知" : "失败")}：{applyResult.Message}；参数已写入暂存区但未确认生效";
                    }
                }
            }
            else
            {
                var n = 0;
                foreach (var r in results)
                {
                    n++;
                    if (ct.IsCancellationRequested) { status = RecipeDownloadStatus.Aborted; failure = $"在第 {n} 个参数之前中止"; break; }
                    r.Before = cache.Get(r.TagId) is { Quality: TagQuality.Good } v ? v.Value : null;
                    var commandId = Guid.NewGuid();
                    r.CommandId = commandId.ToString();
                    var result = await commands.SubmitAsync(new ControlSubmission(r.TagId, r.Target, actor, ControlOrigin.Recipe, $"配方 {download.RecipeName} v{download.Version} 参数 {r.Name}",
                        Confirmed: true, RequestId: commandId, PreApproved: approvedBy is not null, ApprovedBy: approvedBy), CancellationToken.None);
                    r.CommandId = (result.CommandId ?? commandId).ToString();
                    r.CheckedTs = ScadaTime.NowMs();
                    r.ReadBack = result.ReadBack;
                    if (result.Success && !ReadBackMatches(r.TagId, r.Target, result.ReadBack))
                        result = result with { Success = false, Outcome = GatewayCommandOutcome.Unknown, Message = $"回读值 {Fmt(result.ReadBack)} 与目标 {Fmt(r.Target)} 不一致" };
                    if (result.Success) { r.Status = "done"; r.Message = Trim(result.Message); download.Written++; }
                    else
                    {
                        r.Status = result.Outcome == GatewayCommandOutcome.Unknown ? "unknown" : "failed";
                        r.Message = Trim(result.Message); status = RecipeDownloadStatus.Failed; failure = $"参数“{r.Name}”{(r.Status == "unknown" ? "结果未知" : "失败")}：{result.Message}";
                    }
                    await SaveAsync(downloadId, results, download.Written, null, null);
                    if (status != RecipeDownloadStatus.Completed) break;
                }
            }
        }
        catch (Exception ex) { status = RecipeDownloadStatus.Failed; failure = "配方下发异常：" + ex.Message; logger.LogError(ex, "配方 {Name} 下发异常", download.RecipeName); }
        foreach (var r in results.Where(x => x.Status == "pending")) r.Status = "skipped";
        var touched = results.Any(x => x.Status is "done" or "unknown" or "staged");
        if (status is RecipeDownloadStatus.Failed or RecipeDownloadStatus.Aborted && touched) status = RecipeDownloadStatus.PartiallyApplied;
        var message = status == RecipeDownloadStatus.Completed
            ? (staged ? $"全部 {results.Count} 个参数已写入暂存区核对一致，整组生效信号已确认" : $"全部 {results.Count} 个参数已下发并回读一致")
            : status == RecipeDownloadStatus.PartiallyApplied
                ? (staged
                    ? $"部分下发：{failure}；{Summary(results, download)}；暂存区流程未确认整组生效，现场仍为原配方，请核对后处理（不会自动重发或回退）"
                    : $"部分下发：{failure}；{Summary(results, download)}；现场处于新旧配方混合状态，请核对后处理（不会自动重发或回退）")
                : failure;
        try
        {
            await SaveAsync(downloadId, results, download.Written, status, message, download);
            await using var runtime = await runtimeFactory.CreateDbContextAsync();
            runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"配方下发结束 {download.RecipeName} v{download.Version}", $"{Label(status)}：{message}", downloadId));
            await runtime.SaveChangesAsync();
        }
        finally { _running.TryRemove(downloadId, out var cts); cts?.Dispose(); }
    }

    // 只读重新核对：读取当前实时值并记录核对人/时间，不改变原下发结果、不重发任何参数。
    public async Task<RecipeDownload?> RecheckAsync(int downloadId, ControlActor actor, CancellationToken ct)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync(ct);
        var d = await runtime.RecipeDownloads.SingleOrDefaultAsync(x => x.Id == downloadId, ct);
        if (d is null) return null;
        var results = Results(d);
        var now = ScadaTime.NowMs();
        foreach (var r in results)
        {
            var readTagId = r.Status == "staged" && r.StagingTagId is int stagingTagId ? stagingTagId : r.TagId;
            var actual = cache.Get(readTagId) is { Quality: TagQuality.Good } value ? value.Value : (double?)null;
            r.LatestReadBack = actual;
            r.LatestCheckedTs = now;
            r.LatestCheckedBy = actor.UserName;
            var tolerance = Math.Max(r.Tolerance ?? CurrentTolerance(r.TagId), 1e-9 * Math.Abs(r.Target));
            r.LatestMatches = actual is double readBack && Math.Abs(readBack - r.Target) <= tolerance;
        }
        d.ResultsJson = JsonSerializer.Serialize(results, Json);
        if (d.StagingApplyTagId is int applyTagId && cache.Get(applyTagId) is { Quality: TagQuality.Good } applyValue)
            d.StagingApplyReadBack = applyValue.Value;
        runtime.OperationLogs.Add(Audit(actor.UserId, actor.UserName, $"重新核对配方下发 #{downloadId}（只读，不重发）",
            $"已读取 {results.Count} 个参数当前实读值，未重复下发任何参数", downloadId));
        await runtime.SaveChangesAsync(ct);
        return d;
    }

    // 整套配方是否已生效：完成（含整组生效）或人工核对关闭问题后才算生效；部分下发/结果未知在核实前不算生效。
    public static bool IsEffective(RecipeDownload d) =>
        d.Status == RecipeDownloadStatus.Completed
        || (d.VerifyResolvedTs is not null && d.VerifyResult is RecipeVerifyResult.Matched or RecipeVerifyResult.Adjusted);

    // 下发链路已按编码后的原始值做同点回读比对；这里再按工程值核对一次（容差为一个原始量化单位）。
    private bool ReadBackMatches(int tagId, double target, double? readBack)
    {
        if (readBack is not double rb) return true;
        var tolerance = config.TryGetTag(tagId, out var tag) && tag.Scale != 0 ? Math.Abs(tag.Scale) * 0.5 + 1e-9 : 1e-6;
        return Math.Abs(rb - target) <= Math.Max(tolerance, 1e-9 * Math.Abs(target));
    }

    private double CurrentTolerance(int tagId) =>
        config.TryGetTag(tagId, out var tag) && tag.Scale != 0 ? Math.Abs(tag.Scale) * 0.5 + 1e-9 : 1e-6;

    public static string Observation(RecipeCheck check) =>
        string.Join('\u001e', check.Parameters.Select(p => string.Join('\u001f',
            p.Key, p.TagId.ToString(CultureInfo.InvariantCulture),
            p.Target.ToString("R", CultureInfo.InvariantCulture),
            p.Current?.ToString("R", CultureInfo.InvariantCulture) ?? "")));

    public static List<string> ObservationDifferences(string? confirmed, RecipeCheck fresh)
    {
        var differences = new List<string>();
        if (string.IsNullOrEmpty(confirmed)) return differences;
        var before = new Dictionary<string, string[]>();
        foreach (var row in confirmed.Split('\u001e'))
        {
            var parts = row.Split('\u001f');
            if (parts.Length >= 4) before[parts[0]] = parts;
        }
        foreach (var p in fresh.Parameters)
        {
            if (!before.TryGetValue(p.Key, out var parts))
            {
                differences.Add($"{p.Name}：核对参数已变化");
                continue;
            }
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var tagId) || tagId != p.TagId)
                differences.Add($"{p.Name}：绑定测点已变化");
            if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var target) || Math.Abs(target - p.Target) > 1e-9)
                differences.Add($"{p.Name}：目标值已变化");
            var prior = double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : (double?)null;
            if (prior is double a && p.Current is double b)
            {
                var tolerance = Math.Max(p.CurrentTolerance, 1e-9 * Math.Max(Math.Abs(a), Math.Abs(b)));
                if (Math.Abs(a - b) > tolerance) differences.Add($"{p.Name}：现场值 {Fmt(a)} → {Fmt(b)}");
            }
            else if ((prior is null) != (p.Current is null)) differences.Add($"{p.Name}：现场值可用性已变化");
        }
        return differences;
    }

    // 上载：把参数测点的当前实时值存为配方的新版本（或新配方）。任一参数无有效值则拒绝。
    public List<RecipeValue> ReadLive(RecipeTemplate template, out List<string> missing, out List<string> simulated)
    {
        missing = [];
        simulated = [];
        var values = new List<RecipeValue>();
        foreach (var p in Parameters(template))
        {
            if (cache.Get(p.TagId) is { Quality: TagQuality.Good } v && double.IsFinite(v.Value))
            {
                values.Add(new() { Key = p.Key, Value = v.Value });
                if (v.Simulated) simulated.Add(p.Name);
            }
            else missing.Add(p.Name);
        }
        return values;
    }

    public static async Task<(RecipeTemplate, Recipe, RecipeVersion)> LoadAsync(ConfigDbContext db, int recipeId, int versionNo, CancellationToken ct, bool requirePublished = false)
    {
        var recipe = await db.Recipes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == recipeId, ct) ?? throw new ControlWorkflowException("配方不存在", 404);
        var template = await db.RecipeTemplates.AsNoTracking().SingleAsync(x => x.Id == recipe.TemplateId, ct);
        int effective;
        if (versionNo > 0) effective = versionNo;
        else if (!requirePublished) effective = recipe.CurrentVersion;
        else if (recipe.PublishedVersion is int published) effective = published;
        else
        {
            var everPublished = await db.RecipeVersions.AsNoTracking()
                .AnyAsync(x => x.RecipeId == recipeId && x.Status != RecipeVersionStatus.Draft, ct);
            throw new ControlWorkflowException(everPublished ? "配方当前没有已发布版本，不能下装或开批" : "配方尚未发布，不能下装或开批",
                everPublished ? 409 : 400);
        }
        var version = await db.RecipeVersions.AsNoTracking().SingleOrDefaultAsync(x => x.RecipeId == recipeId && x.Version == effective, ct)
            ?? throw new ControlWorkflowException("配方版本不存在", 404);
        if (requirePublished && version.Status != RecipeVersionStatus.Published)
            throw new ControlWorkflowException($"配方 v{version.Version} 未发布或已停用，不能下装或开批", 409);
        return (template, recipe, version);
    }

    private RecipeDownload New(RecipeTemplate template, Recipe recipe, RecipeVersion version, ControlActor actor, RecipeCheck check)
    {
        var parameters = Parameters(version, template);
        var staging = version.StagingApplyTagId is int && parameters.Count > 0 && parameters.All(p => p.StagingTagId is int);
        var definitions = parameters.ToDictionary(p => p.Key);
        return new()
        {
            RecipeId = recipe.Id, RecipeName = recipe.Name, Version = version.Version, TemplateId = template.Id, AreaId = template.AreaId, Status = RecipeDownloadStatus.Pending,
            RequestedByUserId = actor.UserId, RequestedBy = actor.UserName, CreatedTs = ScadaTime.NowMs(),
            StagingApplyTagId = staging ? version.StagingApplyTagId : null,
            StagingApplyStatus = staging ? "pending" : null,
            ResultsJson = JsonSerializer.Serialize(check.Parameters.Select(p => new RecipeParameterResult
            {
                Key = p.Key, Name = p.Name, TagId = p.TagId, Target = p.Target, Before = p.Current,
                Tolerance = p.CurrentTolerance, ConfirmedBy = actor.UserName,
                StagingTagId = staging && definitions.TryGetValue(p.Key, out var definition) ? definition.StagingTagId : null,
                Status = p.Refusals.Count > 0 || !check.Ok ? "failed" : "pending",
                Message = p.Refusals.Count > 0 ? Trim(string.Join("；", p.Refusals)) : !check.Ok ? Trim(string.Join("；", check.Refusals.Take(3))) : null
            }).ToList(), Json)
        };
    }

    private async Task SaveAsync(int id, List<RecipeParameterResult> results, int written, RecipeDownloadStatus? status, string? message, RecipeDownload? staging = null)
    {
        await using var runtime = await runtimeFactory.CreateDbContextAsync();
        var d = await runtime.RecipeDownloads.SingleAsync(x => x.Id == id);
        d.ResultsJson = JsonSerializer.Serialize(results, Json); d.Written = written;
        if (staging is not null)
        {
            d.StagingApplyTagId = staging.StagingApplyTagId; d.StagingApplyCommandId = staging.StagingApplyCommandId;
            d.StagingApplyReadBack = staging.StagingApplyReadBack; d.StagingApplyStatus = staging.StagingApplyStatus;
            d.StagingApplyMessage = staging.StagingApplyMessage;
        }
        if (status is RecipeDownloadStatus s) { d.Status = s; d.EndedTs = ScadaTime.NowMs(); d.Message = message is null ? null : Trim(message); }
        await runtime.SaveChangesAsync();
    }

    private static string Summary(List<RecipeParameterResult> results, RecipeDownload? download = null)
    {
        var done = results.Where(x => x.Status is "done" or "staged").Select(x => $"{x.Name}（原值 {Fmt(x.Before)}→{Fmt(x.Target)}）").ToList();
        var staged = results.Count(x => x.Status == "staged");
        var unknown = results.Where(x => x.Status == "unknown").Select(x => x.Name).ToList();
        var text = $"已写入 {done.Count}/{results.Count}";
        if (staged > 0) text += $"（其中暂存区待生效 {staged} 个）";
        if (done.Count > 0) text += "：" + string.Join("、", done);
        if (unknown.Count > 0) text += $"；结果未知 {string.Join("、", unknown)}";
        var skipped = results.Count(x => x.Status is "skipped" or "failed");
        if (skipped > 0) text += $"；未写入 {skipped} 个";
        if (download?.StagingApplyStatus is "failed" or "unknown")
            text += $"；整组生效信号{(download.StagingApplyStatus == "unknown" ? "结果未知" : "失败")}";
        return text;
    }

    public static string Label(RecipeDownloadStatus s) => s switch
    {
        RecipeDownloadStatus.Completed => "完成", RecipeDownloadStatus.PartiallyApplied => "部分下发", RecipeDownloadStatus.Aborted => "中止",
        RecipeDownloadStatus.Rejected => "未下发", RecipeDownloadStatus.Pending => "待复核", RecipeDownloadStatus.Running => "下发中", _ => "失败"
    };

    public static string Fmt(double? v) => v?.ToString("0.###", CultureInfo.InvariantCulture) ?? "-";
    private static string Trim(string text) => text.Length > 1000 ? text[..1000] : text;

    private static OperationLog Audit(int? userId, string userName, string action, string result, int? downloadId) => new()
    {
        UserId = userId, UserName = userName, Ts = ScadaTime.NowMs(), Action = action.Length > 200 ? action[..200] : action, Result = Trim(result),
        TargetType = "RecipeDownload", TargetId = downloadId?.ToString(CultureInfo.InvariantCulture),
        CorrelationId = CorrelationContext.Current
    };
}
