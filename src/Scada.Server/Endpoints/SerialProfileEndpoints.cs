using System.IO.Ports;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Protocols;
using Scada.Core.Scripting;
using Scada.Data;
using Scada.Data.Infrastructure;
using Scada.Engine.Calculations;
using Scada.Server.Auth;

namespace Scada.Server.Endpoints;

public sealed record SerialProfileRequest(string Name, string? Description, bool Enabled, string Port, int BaudRate, int DataBits,
    SerialParity Parity, SerialStopBits StopBits, string Encoding, string NewLine, int ReadTimeoutMs, int MaxReplyChars,
    bool DtrEnable, bool RtsEnable, long Revision = 0);

public sealed record SerialProfileResponse(int? Id, string Name, string Source, bool Editable, string Description, bool Enabled,
    string Port, int BaudRate, int DataBits, SerialParity Parity, SerialStopBits StopBits, string Encoding, string NewLine,
    int ReadTimeoutMs, int MaxReplyChars, bool DtrEnable, bool RtsEnable, long Revision,
    string? Conflict = null, long? LastUsedAt = null, bool? LastOk = null, string? LastError = null, double? LastElapsedMs = null,
    long? LastRevision = null, bool? LastStale = null,
    int PublishedReferences = 0, int DraftReferences = 0, bool ReferencesUncertain = false);

public sealed record SerialProfileListResponse(IReadOnlyList<SerialProfileResponse> Items, int WorkerCount, int EffectiveWorkerCount, bool SerialReady);

public sealed record SerialPortOwnerResponse(string Kind, string Name, string Port, int? Id = null);

public sealed record SerialPortScanResponse(string[] Ports, string Status, string? Error, SerialPortOwnerResponse[] Owners);

public static class SerialPortScanStatuses
{
    public const string Discovered = "discovered";
    public const string None = "none";
    public const string Failed = "failed";
}

// 串口配置是全局资源：一个 COM 口只能有一个启用中的归属（采集通道、设备、追溯扫码或脚本配置）。
public static class SerialProfileEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapSerialProfileEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/serial-profiles").RequireAuthorization(AccessPolicies.GlobalConfigure).AddEndpointFilter<AuditFailuresFilter>();

        group.MapGet("", async (IDbContextFactory<ConfigDbContext> factory, IOptions<CSharpScriptOptions> options,
            SerialProfileTelemetry telemetry, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var rows = await db.SerialProfiles.AsNoTracking().OrderBy(row => row.Name).ToListAsync(ct);
            var configured = options.Value.SerialProfiles ?? new();
            var references = await SerialProfileReferenceSnapshot.LoadAsync(db, ct);
            var items = rows.Select(Map).ToList();
            foreach (var (name, profile) in configured)
                if (SerialProfileRules.Validate(name, profile) is null && !rows.Any(row => string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase)))
                    items.Add(MapConfig(name, profile));

            var channels = await db.Channels.AsNoTracking().Where(row => row.Enabled).ToListAsync(ct);
            var serial = ChannelProtocols.SerialCandidates;
            var devices = (await db.Devices.AsNoTracking()
                .Where(row => row.Enabled && row.ChannelId == null && serial.Contains(row.Protocol))
                .ToListAsync(ct)).Where(SoftElementByteOrder.OccupiesSerialPort)
                .Select(row => new { row.Name, row.SerialPort });
            var jobs = await db.TraceabilityJobs.AsNoTracking()
                .Where(row => row.Enabled && row.SnSource == TraceabilitySnSource.Serial)
                .Select(row => new { row.Name, row.ScannerOptionsJson }).ToListAsync(ct);
            var scannerPorts = new List<(string Name, string Port)>();
            foreach (var job in jobs)
            {
                try
                {
                    var scanner = JsonSerializer.Deserialize<TraceabilityScannerOptions>(job.ScannerOptionsJson, Json);
                    if (scanner is not null) scannerPorts.Add((job.Name, scanner.SerialPort));
                }
                catch (JsonException) { }
            }

            string? ConflictOf(string name, string port, bool active)
            {
                if (!active) return null;
                var other = rows.FirstOrDefault(row => row.Enabled && !string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase)
                    && SerialProfileRules.SamePort(row.Port, port));
                if (other is not null) return $"与串口配置「{other.Name}」共用 {port.Trim()}";
                foreach (var (configName, configProfile) in configured)
                    if (!string.Equals(configName, name, StringComparison.OrdinalIgnoreCase) && SerialProfileRules.SamePort(configProfile.Port, port))
                        return $"与配置文件「{configName}」共用 {port.Trim()}";
                var channel = channels.FirstOrDefault(row => ChannelProtocols.UsesSerial(row.Protocol) && SerialProfileRules.SamePort(row.SerialPort, port));
                if (channel is not null) return $"与采集通道「{channel.Name}」共用 {port.Trim()}";
                var device = devices.FirstOrDefault(row => SerialProfileRules.SamePort(row.SerialPort, port));
                if (device is not null) return $"与设备「{device.Name}」共用 {port.Trim()}";
                var scanner = scannerPorts.FirstOrDefault(row => SerialProfileRules.SamePort(row.Port, port));
                return scanner.Name is null ? null : $"与追溯扫码「{scanner.Name}」共用 {port.Trim()}";
            }

            var versions = new Dictionary<string, SerialProfileVersion>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows) versions[row.Name.Trim()] = SerialProfileVersioning.Database(row.Id, row.Revision);
            foreach (var item in items.Where(item => item.Source == "config")) versions[item.Name.Trim()] = SerialProfileVersioning.Config;

            var usages = telemetry.Snapshot();
            items = items.Select(item =>
            {
                var usage = usages.TryGetValue(item.Name, out var last) ? last : null;
                var version = versions.GetValueOrDefault(item.Name.Trim());
                var stale = usage is null ? (bool?)null
                    : usage.ConfigVersion is null || version is null || !string.Equals(usage.ConfigVersion, version.Token, StringComparison.Ordinal);
                var summary = references.SummaryFor(item.Name);
                return item with
                {
                    Conflict = ConflictOf(item.Name, item.Port, item.Enabled),
                    LastUsedAt = usage?.AtTs,
                    LastOk = usage?.Ok,
                    LastError = usage?.Error,
                    LastElapsedMs = usage?.ElapsedMs,
                    LastRevision = usage?.Revision,
                    LastStale = stale,
                    PublishedReferences = summary.PublishedReferences,
                    DraftReferences = summary.DraftReferences,
                    ReferencesUncertain = summary.Uncertain
                };
            }).ToList();
            items.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));

            var requested = Math.Clamp(options.Value.WorkerCount, 1, 4);
            var effective = configured.Count > 0 ? 1 : requested;
            return Results.Ok(new SerialProfileListResponse(items, requested, effective, effective == 1));
        }).Produces<SerialProfileListResponse>();

        group.MapGet("/ports", async (IDbContextFactory<ConfigDbContext> factory, IConfiguredSerialProfiles serialProfiles,
            int? exceptProfileId, string? exceptConfigName, CancellationToken ct) =>
        {
            string[] ports;
            string status;
            string? error = null;
            try
            {
                ports = SerialPort.GetPortNames()
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Select(name => name.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                status = ports.Length > 0 ? SerialPortScanStatuses.Discovered : SerialPortScanStatuses.None;
            }
            catch (Exception ex)
            {
                ports = [];
                status = SerialPortScanStatuses.Failed;
                error = ex.Message;
            }
            await using var db = await factory.CreateDbContextAsync(ct);
            var owners = await SerialPortOccupancyQuery.LoadAsync(db, serialProfiles, ct,
                exceptProfileId: exceptProfileId, exceptConfigName: exceptConfigName);
            var ownerItems = owners
                .Where(owner => !string.IsNullOrWhiteSpace(owner.Port))
                .Select(owner => new SerialPortOwnerResponse(owner.Kind, owner.Name, owner.Port.Trim(), owner.Id))
                .ToArray();
            return Results.Ok(new SerialPortScanResponse(ports, status, error, ownerItems));
        }).Produces<SerialPortScanResponse>();

        group.MapPost("", async (SerialProfileRequest request, IDbContextFactory<ConfigDbContext> factory,
            IOptions<CSharpScriptOptions> options, IConfiguredSerialProfiles serialProfiles, ISerialProfileCatalog catalog,
            SerialProfileTelemetry telemetry, CancellationToken ct) =>
        {
            var error = await ValidateAsync(request, null, factory, options, serialProfiles, ct);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            await using var db = await factory.CreateDbContextAsync(ct);
            var entity = new SerialProfileConfig();
            Apply(entity, request);
            db.SerialProfiles.Add(entity);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return EndpointHelpers.BadRequest("串口配置名称已存在"); }
            telemetry.Remove(entity.Name);
            catalog.Invalidate();
            return Results.Ok(Map(entity));
        }).Produces<SerialProfileResponse>().MarkConfigurationWrite();

        group.MapPut("/{id:int}", async (int id, SerialProfileRequest request, IDbContextFactory<ConfigDbContext> factory,
            IOptions<CSharpScriptOptions> options, IConfiguredSerialProfiles serialProfiles, ISerialProfileCatalog catalog,
            SerialProfileTelemetry telemetry, CancellationToken ct) =>
        {
            var error = await ValidateAsync(request, id, factory, options, serialProfiles, ct);
            if (error is not null) return EndpointHelpers.BadRequest(error);
            await using var db = await factory.CreateDbContextAsync(ct);
            var entity = await db.SerialProfiles.FirstOrDefaultAsync(row => row.Id == id, ct);
            if (entity is null) return Results.NotFound();
            if (request.Revision != 0 && request.Revision != entity.Revision) return Results.Conflict(new { message = "配置已被修改，请刷新后重试" });
            var newName = request.Name?.Trim() ?? "";
            var renamed = !string.Equals(entity.Name, newName, StringComparison.OrdinalIgnoreCase);
            if (renamed)
            {
                var references = await SerialProfileReferenceSnapshot.LoadAsync(db, ct);
                var refs = references.For(entity.Name);
                if (refs.PublishedReferenced)
                    return Results.Conflict(new { message = BlockedMessage(entity.Name, "改名", refs), references = refs });
            }
            Apply(entity, request);
            entity.Revision++;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { message = "配置已被修改，请刷新后重试" }); }
            catch (DbUpdateException) { return EndpointHelpers.BadRequest("串口配置名称已存在"); }
            if (renamed) telemetry.Remove(entity.Name);
            catalog.Invalidate();
            return Results.Ok(Map(entity));
        }).Produces<SerialProfileResponse>().MarkConfigurationWrite();

        group.MapDelete("/{id:int}", async (int id, IDbContextFactory<ConfigDbContext> factory,
            ISerialProfileCatalog catalog, SerialProfileTelemetry telemetry, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var entity = await db.SerialProfiles.FirstOrDefaultAsync(row => row.Id == id, ct);
            if (entity is null) return Results.NotFound();
            var references = await SerialProfileReferenceSnapshot.LoadAsync(db, ct);
            var refs = references.For(entity.Name);
            if (refs.PublishedReferenced)
                return Results.Conflict(new { message = BlockedMessage(entity.Name, "删除", refs), references = refs });
            db.SerialProfiles.Remove(entity);
            await db.SaveChangesAsync(ct);
            telemetry.Remove(entity.Name);
            catalog.Invalidate();
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).MarkConfigurationWrite();

        group.MapGet("/{id:int}/references", async (int id, IDbContextFactory<ConfigDbContext> factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var entity = await db.SerialProfiles.AsNoTracking().FirstOrDefaultAsync(row => row.Id == id, ct);
            if (entity is null) return Results.NotFound();
            var snapshot = await SerialProfileReferenceSnapshot.LoadAsync(db, ct);
            return Results.Ok(snapshot.For(entity.Name));
        }).Produces<SerialProfileReferencesResponse>();
    }

    private static string BlockedMessage(string name, string action, SerialProfileReferencesResponse refs)
    {
        var published = refs.Tasks.Where(task => task.Published || task.PublishedUncertain).ToArray();
        var names = string.Join("、", published.Take(8).Select(task => task.JobName)) + (published.Length > 8 ? " 等" : "");
        var confirmed = published.Any(task => task.Published);
        var uncertain = published.Any(task => task.PublishedUncertain);
        if (confirmed && uncertain)
            return $"串口配置「{name}」仍被已发布脚本引用，且部分脚本使用动态名称无法完整确认，不能{action}：{names}。请先修改并发布这些任务。";
        if (uncertain)
            return $"存在使用动态名称的已发布脚本，无法确认是否引用串口配置「{name}」，不能{action}：{names}。请先将脚本中的串口配置名改为常量字符串。";
        return $"串口配置「{name}」仍被已发布脚本引用，不能{action}：{names}。请先修改并发布这些任务。";
    }

    private static async Task<string?> ValidateAsync(SerialProfileRequest request, int? id, IDbContextFactory<ConfigDbContext> factory,
        IOptions<CSharpScriptOptions> options, IConfiguredSerialProfiles serialProfiles, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        var profile = new SerialProfile
        {
            Port = request.Port?.Trim() ?? "", BaudRate = request.BaudRate, DataBits = request.DataBits,
            Parity = request.Parity, StopBits = request.StopBits, Encoding = request.Encoding?.Trim() ?? "",
            NewLine = request.NewLine ?? "", ReadTimeoutMs = request.ReadTimeoutMs, MaxReplyChars = request.MaxReplyChars,
            DtrEnable = request.DtrEnable, RtsEnable = request.RtsEnable
        };
        if (SerialProfileRules.Validate(name, profile) is { } error) return error;
        var configured = options.Value.SerialProfiles ?? new();
        if (configured.Keys.Any(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase)))
            return $"名称与配置文件中的串口配置「{name}」重复";
        if (configured.Any(item => SerialProfileRules.SamePort(item.Value.Port, profile.Port)))
            return $"串口 {profile.Port} 已被配置文件中的串口配置占用";
        if (request.Enabled)
        {
            var requested = Math.Clamp(options.Value.WorkerCount, 1, 4);
            var effective = configured.Count > 0 ? 1 : requested;
            if (effective != 1) return "启用串口配置需要 Scada:CSharpScripts:WorkerCount=1，修改后重启服务";
        }

        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.SerialProfiles.AsNoTracking().ToListAsync(ct);
        if (rows.Any(row => row.Id != id && string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase)))
            return $"串口配置名称「{name}」已存在";
        if (!request.Enabled) return null;
        var busy = rows.FirstOrDefault(row => row.Enabled && row.Id != id && SerialProfileRules.SamePort(row.Port, profile.Port));
        if (busy is not null) return $"串口 {profile.Port} 已被串口配置「{busy.Name}」占用";

        var owners = await SerialPortOccupancyQuery.LoadAsync(db, serialProfiles, ct, exceptProfileId: id, exceptConfigName: name);
        return SerialPortOccupancy.Conflict(owners, profile.Port);
    }

    private static void Apply(SerialProfileConfig entity, SerialProfileRequest request)
    {
        entity.Name = request.Name.Trim(); entity.Description = request.Description?.Trim() ?? "";
        entity.Enabled = request.Enabled; entity.Port = request.Port.Trim();
        entity.BaudRate = request.BaudRate; entity.DataBits = request.DataBits;
        entity.Parity = request.Parity; entity.StopBits = request.StopBits;
        entity.Encoding = NormalizeEncoding(request.Encoding); entity.NewLine = NormalizeNewLine(request.NewLine);
        entity.ReadTimeoutMs = request.ReadTimeoutMs; entity.MaxReplyChars = request.MaxReplyChars;
        entity.DtrEnable = request.DtrEnable; entity.RtsEnable = request.RtsEnable;
    }

    private static string NormalizeEncoding(string? value) => (value ?? "").Trim().ToLowerInvariant() is "ascii" or "us-ascii" ? "ascii" : "utf-8";
    private static string NormalizeNewLine(string? value) => string.IsNullOrEmpty(value) ? "\r\n" : value;

    private static SerialProfileResponse Map(SerialProfileConfig entity) => new(entity.Id, entity.Name, "database", true,
        entity.Description, entity.Enabled, entity.Port, entity.BaudRate, entity.DataBits, entity.Parity, entity.StopBits,
        NormalizeEncoding(entity.Encoding), NormalizeNewLine(entity.NewLine), entity.ReadTimeoutMs, entity.MaxReplyChars, entity.DtrEnable, entity.RtsEnable, entity.Revision);

    private static SerialProfileResponse MapConfig(string name, SerialProfile profile) => new(null, name, "config", false, "",
        true, profile.Port, profile.BaudRate, profile.DataBits, profile.Parity, profile.StopBits, NormalizeEncoding(profile.Encoding),
        NormalizeNewLine(profile.NewLine), profile.ReadTimeoutMs, profile.MaxReplyChars, profile.DtrEnable, profile.RtsEnable, 0);
}
