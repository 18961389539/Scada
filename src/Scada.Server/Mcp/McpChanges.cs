using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using Scada.Core.Models;

namespace Scada.Server.Mcp;

public sealed record McpChangeObject(string Type, string? Id, string Version);

public sealed record McpChangePreview(
    bool RequiresConfirmation,
    string PreviewId,
    string ConfirmToken,
    string Tool,
    string Authorization,
    string Caller,
    McpChangeObject Object,
    long IssuedTs,
    long ExpiresTs,
    string Summary,
    JsonElement Impact,
    JsonElement Diff,
    string Message);

// 预览与确认的边界：第一次调用变更工具只生成预览（绑定调用方、工具、参数指纹、对象类型/主键/版本、有效期），
// 不执行任何变更；第二次带 confirmToken 的调用重新校验授权、有效期和对象版本后才真正执行。
// 同一个令牌重复确认（包括并发重试与成功后的重复提交）只执行一次，后续返回首次结果。
public sealed class McpChangeService
{
    private const int MaxTickets = 4096;
    private readonly ConcurrentDictionary<string, Ticket> _tickets = new(StringComparer.Ordinal);
    private readonly McpOptions _options;

    public McpChangeService(IOptions<McpOptions> options) => _options = options.Value;

    public int PendingCount => _tickets.Count;

    // 授权被撤销时同步作废该调用方的全部旧预览；即使之后重新恢复权限，旧令牌也不能再确认。
    public void InvalidateCaller(string callerStableId)
    {
        foreach (var (key, ticket) in _tickets)
            if (string.Equals(ticket.CallerStableId, callerStableId, StringComparison.Ordinal))
                _tickets.TryRemove(new KeyValuePair<string, Ticket>(key, ticket));
    }

    // 调用方仍存在但已缺少该工具授权项时，作废它手里的对应预览。
    public void InvalidateOwned(string token, string tool, McpCallerIdentity caller)
    {
        if (_tickets.TryGetValue(token, out var ticket)
            && ticket.Tool == tool && ticket.CallerStableId == caller.StableId)
            _tickets.TryRemove(token, out _);
    }

    public async Task<McpChangePreview> PreviewAsync(
        IServiceProvider services, string tool, JsonObject args, McpCallerIdentity caller,
        McpAuthorizationItem required, CancellationToken ct)
    {
        McpToolTiers.AssertChangeEligible(tool);
        var plan = await McpChangePlanner.PlanAsync(services, tool, args, ct);
        var now = ScadaTime.NowMs();
        var ttlMs = Math.Clamp(_options.PreviewTtlSeconds, 1, 3600) * 1000L;
        Prune(now);
        if (_tickets.Count >= MaxTickets)
            throw new McpToolException(McpErrorCodes.QueryBusy, "Too many pending change previews; retry later.", true);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var ticket = new Ticket
        {
            Token = token,
            Tool = tool,
            ArgsJson = args.ToJsonString(),
            ArgsFingerprint = McpChangePlanner.HashJson(args),
            CallerStableId = caller.StableId,
            CallerName = caller.SourceLabel,
            AuthorizationItem = required,
            Plan = plan,
            IssuedTs = now,
            ExpiresTs = now + ttlMs
        };
        _tickets[token] = ticket;
        return PreviewOf(ticket);
    }

    public async Task<CallToolResult> ConfirmAsync(
        IServiceProvider services, string tool, JsonObject args, string token, McpCallerIdentity caller,
        McpAuthorizationItem required, Func<ValueTask<CallToolResult>> invoke, CancellationToken ct)
    {
        McpToolTiers.AssertChangeEligible(tool);
        if (!_tickets.TryGetValue(token, out var ticket))
            throw new McpToolException(McpErrorCodes.PreviewInvalid,
                "Preview token is unknown, or its preview was already invalidated; preview the change again.");
        var now = ScadaTime.NowMs();
        if (ticket.Tool != tool || ticket.CallerStableId != caller.StableId || ticket.AuthorizationItem != required)
        {
            // 令牌被另一个调用方/工具/授权项拿到：不泄露预览内容，直接判无效。
            throw new McpToolException(McpErrorCodes.PreviewInvalid,
                "Preview token does not belong to this caller/tool/authorization item; preview the change again.");
        }
        if (!string.Equals(ticket.ArgsFingerprint, McpChangePlanner.HashJson(args), StringComparison.Ordinal))
            throw new McpToolException(McpErrorCodes.PreviewInvalid,
                "Arguments differ from the previewed request; preview the change again with these arguments.");
        // 已成功的确认令牌是重放凭据：重复提交返回首次结果，不再执行也不再受版本/有效期影响。
        lock (ticket.Gate)
        {
            if (ticket.State == TicketState.Completed) return ticket.Result!;
            if (ticket.State == TicketState.Executing)
                throw new McpToolException(McpErrorCodes.IdempotencyInProgress,
                    "A confirmation with this preview token is still running; retry later to receive the same result.", true);
        }
        if (now > ticket.ExpiresTs)
        {
            _tickets.TryRemove(token, out _);
            throw new McpToolException(McpErrorCodes.PreviewExpired,
                "Preview token has expired; preview the change again.");
        }
        // 权限撤销/缩减在进入确认前已由调用过滤器按当前密钥权限判定；这里再兜底一次。
        if ((caller.Scopes & required) != required)
        {
            _tickets.TryRemove(token, out _);
            throw new McpToolException(McpErrorCodes.Forbidden,
                $"Caller no longer holds authorization item {McpAuthorization.Describe(required)}; the preview is void.");
        }
        // 重新读取对象当前版本；对象被删除、改过或依赖状态变化都让旧预览作废。
        McpChangePlan current;
        try
        {
            current = await McpChangePlanner.PlanAsync(services, tool, args, ct);
        }
        catch (McpToolException ex) when (ex.Code is McpErrorCodes.NotFound or McpErrorCodes.InvalidArgument or McpErrorCodes.Unsupported)
        {
            _tickets.TryRemove(token, out _);
            throw new McpToolException(McpErrorCodes.PreviewStale,
                "The target object changed or disappeared after the preview; preview the change again.");
        }
        if (current.TargetType != ticket.Plan.TargetType || current.TargetId != ticket.Plan.TargetId
            || !string.Equals(current.ObjectVersion, ticket.Plan.ObjectVersion, StringComparison.Ordinal))
        {
            _tickets.TryRemove(token, out _);
            throw new McpToolException(McpErrorCodes.PreviewStale,
                "The target object version changed after the preview; the old preview is no longer valid. Preview the change again.");
        }

        lock (ticket.Gate)
        {
            if (ticket.State == TicketState.Completed) return ticket.Result!;
            if (ticket.State == TicketState.Executing)
                throw new McpToolException(McpErrorCodes.IdempotencyInProgress,
                    "A confirmation with this preview token is still running; retry later to receive the same result.", true);
            ticket.State = TicketState.Executing;
        }

        try
        {
            var result = await invoke();
            lock (ticket.Gate)
            {
                ticket.State = TicketState.Completed;
                ticket.Result = result;
            }
            return result;
        }
        catch
        {
            lock (ticket.Gate) ticket.State = TicketState.Pending;
            throw;
        }
    }

    private void Prune(long now)
    {
        foreach (var (key, ticket) in _tickets)
            if (now > ticket.ExpiresTs) _tickets.TryRemove(new KeyValuePair<string, Ticket>(key, ticket));
    }

    private static McpChangePreview PreviewOf(Ticket ticket)
    {
        var impact = JsonSerializer.SerializeToElement(ticket.Plan.Impact, McpEndpoints.Json);
        var diff = JsonSerializer.SerializeToElement(ticket.Plan.Diff, McpEndpoints.Json);
        return new McpChangePreview(
            RequiresConfirmation: true,
            PreviewId: ticket.Token,
            ConfirmToken: ticket.Token,
            Tool: ticket.Tool,
            Authorization: McpAuthorization.Describe(ticket.AuthorizationItem),
            Caller: ticket.CallerName,
            Object: new McpChangeObject(ticket.Plan.TargetType, ticket.Plan.TargetId, ticket.Plan.ObjectVersion),
            IssuedTs: ticket.IssuedTs,
            ExpiresTs: ticket.ExpiresTs,
            Summary: ticket.Plan.Summary,
            Impact: impact,
            Diff: diff,
            Message: $"No change applied. Repeat this call with the same arguments and \"confirmToken\": \"{ticket.Token}\" before {ticket.ExpiresTs} (UTC ms). " +
                     "The token is bound to the caller, tool, arguments, target object version and expiry; permission revocation or any target change invalidates it.");
    }

    private enum TicketState { Pending, Executing, Completed }

    private sealed class Ticket
    {
        public object Gate { get; } = new();
        public string Token { get; init; } = "";
        public string Tool { get; init; } = "";
        public string ArgsJson { get; init; } = "";
        public string ArgsFingerprint { get; init; } = "";
        public string CallerStableId { get; init; } = "";
        public string CallerName { get; init; } = "";
        public McpAuthorizationItem AuthorizationItem { get; init; }
        public McpChangePlan Plan { get; init; } = null!;
        public long IssuedTs { get; init; }
        public long ExpiresTs { get; init; }
        public TicketState State { get; set; }
        public CallToolResult? Result { get; set; }
    }
}

public static class McpToolArgs
{
    public static JsonObject Copy(IDictionary<string, JsonElement>? arguments)
    {
        var obj = new JsonObject();
        if (arguments is null) return obj;
        foreach (var (key, value) in arguments)
            obj[key] = JsonSerializer.SerializeToNode(value, McpEndpoints.Json);
        return obj;
    }

    public static IDictionary<string, JsonElement> ToDictionary(JsonObject args)
    {
        var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (key, value) in args)
            dict[key] = value is null
                ? JsonSerializer.SerializeToElement<object?>(null, McpEndpoints.Json)
                : JsonSerializer.SerializeToElement(value, McpEndpoints.Json);
        return dict;
    }

    public static string? String(JsonObject args, string name)
    {
        if (!args.TryGetPropertyValue(name, out var node) || node is null) return null;
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }
}

public static class McpChangeResults
{
    public static CallToolResult Preview(McpChangePreview preview)
    {
        var element = JsonSerializer.SerializeToElement(preview, McpEndpoints.Json);
        return new CallToolResult
        {
            IsError = false,
            Content = [new TextContentBlock { Text = element.GetRawText() }],
            StructuredContent = element
        };
    }
}