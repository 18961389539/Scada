using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
using Scada.Core.Versioning;
using Scada.Data;

namespace Scada.Server.Projects;

public sealed class IndustryPackManifest
{
    public int Format { get; set; } = 1;
    public string PackId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public int SchemaVersion { get; set; } = 1;
    public string MinProductVersion { get; set; } = "";
    // 交付来源标识，格式为 "<来源>/<名称>@<版本>"，版本段必须与包版本一致。
    public string Source { get; set; } = "";
    // 行业归类与模板说明，用于“新建项目选择行业模板”列表展示。
    public string Industry { get; set; } = "";
    public string Description { get; set; } = "";
    // 模板参数：payload 中用 {{key}} 或 {{key+N}} 占位，安装/预览时按现场值渲染。
    public List<IndustryPackParameter> Parameters { get; set; } = [];
    public List<IndustryPackDependency> Dependencies { get; set; } = [];
    public List<IndustryPackAttachment> Attachments { get; set; } = [];
    public string Checksum { get; set; } = "";
    public ProjectPackage? Payload { get; set; }
}

public sealed class IndustryPackParameter
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    // string | number
    public string Type { get; set; } = "string";
    public string? Default { get; set; }
    public bool Required { get; set; } = true;
    public string? Pattern { get; set; }
    public int? MaxLength { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public string? Description { get; set; }
}

public sealed class IndustryPackDependency
{
    public string PackId { get; set; } = "";
    public string Version { get; set; } = "";
}

// 随包附件：模拟点表、演示画面、报警触发说明、自检清单等。内容内联在清单里，安装前按 sha256 校验。
public sealed class IndustryPackAttachment
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string MediaType { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Content { get; set; } = "";
    // 源文件相对路径，仅打包工具使用，服务端忽略。
    public string? File { get; set; }
}

public sealed record IndustryPackAttachmentStatus(string Key, string Name, string Kind, string MediaType, bool Verified, long Bytes, string Sha256);
public sealed record IndustryPackVerification(string PackId, string Name, string Version, string Source, int SchemaVersion,
    string MinProductVersion, string ProductVersion, bool SourceVerified, bool VersionCompatible, bool ChecksumVerified,
    string Checksum, IReadOnlyList<IndustryPackAttachmentStatus> Attachments);

public sealed class IndustryPackService(ProjectService projects, IDbContextFactory<ConfigDbContext> factory)
{
    private static readonly Regex PackIdPattern = new("^[a-z][a-z0-9-]{2,63}$", RegexOptions.Compiled);
    private static readonly Regex SourcePattern = new("^[a-z0-9][a-z0-9._/-]{1,80}@\\d+\\.\\d+\\.\\d+$", RegexOptions.Compiled);
    private static readonly Regex AttachmentKeyPattern = new("^[a-z][a-z0-9-]{1,63}$", RegexOptions.Compiled);
    private static readonly Regex AttachmentKindPattern = new("^[a-zA-Z][a-zA-Z0-9]{0,39}$", RegexOptions.Compiled);
    private static readonly Regex ParameterKeyPattern = new("^[a-zA-Z][a-zA-Z0-9_]{0,31}$", RegexOptions.Compiled);
    private static readonly Regex PlaceholderPattern = new("\\{\\{\\s*([A-Za-z][A-Za-z0-9_]*)(?:\\s*([+-])\\s*(\\d+))?\\s*\\}\\}", RegexOptions.Compiled);

    public static string Checksum(ProjectPackage payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, ProjectFormat.Json))));

    public static string Sha256(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    public static string? Validate(IndustryPackManifest manifest)
    {
        if (manifest.Format != 1) return "资源包格式版本不支持";
        if (!PackIdPattern.IsMatch(manifest.PackId)) return "资源包 ID 须为 3～64 位小写字母、数字或连字符";
        if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 100) return "资源包名称须为 1～100 个字符";
        if (!Regex.IsMatch(manifest.Version, @"^\d+\.\d+\.\d+$")) return "资源包版本须为 x.y.z";
        if (manifest.SchemaVersion != 1) return "资源包内容格式版本不支持";
        if (string.IsNullOrWhiteSpace(manifest.Source) || !SourcePattern.IsMatch(manifest.Source)) return "资源包须声明来源与版本标识（来源@x.y.z）";
        if (!manifest.Source[(manifest.Source.LastIndexOf('@') + 1)..].Equals(manifest.Version, StringComparison.Ordinal))
            return "资源包来源标识中的版本须与包版本一致";
        if (!string.IsNullOrWhiteSpace(manifest.MinProductVersion))
        {
            if (!AppVersionRule.TryParse(manifest.MinProductVersion, out _)) return "资源包最低产品版本格式无效";
            if (!ProductVersion.IsCompatible(manifest.MinProductVersion))
                return $"资源包需要产品版本 {manifest.MinProductVersion} 或更高，当前为 {ProductVersion.Current}";
        }
        if (manifest.Payload is null || manifest.Payload.Sections is null || manifest.Payload.Sections.Count == 0) return "资源包没有可安装内容";
        if (manifest.Payload.Sections.Any(x => x.Value is null)) return "资源包分区内容无效";
        if (manifest.Description.Length > 1000) return "资源包说明不能超过 1000 个字符";
        if (manifest.Parameters is null || manifest.Parameters.Count > 24) return "资源包参数清单无效";
        var parameterKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in manifest.Parameters)
        {
            if (parameter is null || string.IsNullOrWhiteSpace(parameter.Key) || !ParameterKeyPattern.IsMatch(parameter.Key) || !parameterKeys.Add(parameter.Key))
                return "资源包参数标识无效或重复";
            if (string.IsNullOrWhiteSpace(parameter.Label) || parameter.Label.Length > 60) return "资源包参数名称须为 1～60 个字符";
            if (parameter.Type is not ("string" or "number")) return "资源包参数类型只支持 string 或 number";
            if (parameter.MaxLength is < 1 or > 200) return "资源包参数长度上限须在 1～200 之间";
            if (parameter.Min is double min && parameter.Max is double max && min > max) return "资源包参数的最小值不能大于最大值";
            if (!string.IsNullOrEmpty(parameter.Pattern))
            {
                if (parameter.Type != "string") return "只有文本参数可以设置格式校验";
                try { _ = new Regex(parameter.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)); }
                catch (ArgumentException) { return "资源包参数格式表达式无效"; }
            }
            if (!string.IsNullOrWhiteSpace(parameter.Default))
            {
                if (CheckParameterValue(parameter, parameter.Default) is string defaultError) return defaultError;
            }
            else if (parameter.Required && parameter.Type == "number") return "数值参数须提供默认值";
        }
        var payloadJson = JsonSerializer.Serialize(manifest.Payload, ProjectFormat.Json);
        foreach (Match match in PlaceholderPattern.Matches(payloadJson))
        {
            if (!parameterKeys.Contains(match.Groups[1].Value)) return $"资源包占位符 {match.Groups[1].Value} 未在参数中定义";
            if (match.Groups[2].Success)
            {
                var definition = manifest.Parameters.First(x => x.Key == match.Groups[1].Value);
                if (definition.Type != "number") return $"只有数值参数可以参与地址偏移计算：{definition.Key}";
                if (!long.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) || offset > 65535)
                    return $"资源包占位符偏移量无效：{definition.Key}";
            }
        }
        if (manifest.Dependencies is null || manifest.Dependencies.Any(x => string.IsNullOrWhiteSpace(x.PackId) || string.IsNullOrWhiteSpace(x.Version))) return "依赖项须填写包 ID 和版本";
        if (manifest.Attachments is null || manifest.Attachments.Count > 16) return "资源包附件清单无效";
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach (var attachment in manifest.Attachments)
        {
            if (attachment is null || !AttachmentKeyPattern.IsMatch(attachment.Key) || !keys.Add(attachment.Key)) return "资源包附件标识无效或重复";
            if (string.IsNullOrWhiteSpace(attachment.Name) || attachment.Name.Length > 100) return "资源包附件名称须为 1～100 个字符";
            if (string.IsNullOrWhiteSpace(attachment.Kind) || !AttachmentKindPattern.IsMatch(attachment.Kind)) return "资源包附件类型无效";
            if (string.IsNullOrWhiteSpace(attachment.MediaType) || attachment.MediaType.Length > 100) return "资源包附件媒体类型无效";
            if (attachment.Content is null) return $"资源包附件 {attachment.Key} 缺少内容";
            if (attachment.Content.Length > 2_000_000) return $"资源包附件 {attachment.Key} 过大";
            totalBytes += Encoding.UTF8.GetByteCount(attachment.Content);
            if (totalBytes > 5_000_000) return "资源包附件总大小超过限制";
            if (string.IsNullOrWhiteSpace(attachment.Sha256) || !attachment.Sha256.Equals(Sha256(attachment.Content), StringComparison.OrdinalIgnoreCase))
                return $"资源包附件 {attachment.Key} 校验和不匹配";
        }
        return null;
    }

    public static IndustryPackVerification Verify(IndustryPackManifest manifest)
    {
        var checksum = manifest.Payload is null ? "" : Checksum(manifest.Payload);
        var source = manifest.Source ?? "";
        var at = source.LastIndexOf('@');
        var sourceVerified = SourcePattern.IsMatch(source) && at > 0 && source[(at + 1)..] == manifest.Version;
        var attachments = (manifest.Attachments ?? []).Select(a =>
        {
            var content = a.Content ?? "";
            return new IndustryPackAttachmentStatus(a.Key, a.Name, a.Kind, a.MediaType,
                a.Content is not null && !string.IsNullOrWhiteSpace(a.Sha256) && a.Sha256.Equals(Sha256(content), StringComparison.OrdinalIgnoreCase),
                Encoding.UTF8.GetByteCount(content), a.Sha256 ?? "");
        }).ToList();
        return new IndustryPackVerification(manifest.PackId, manifest.Name, manifest.Version, source, manifest.SchemaVersion,
            manifest.MinProductVersion ?? "", ProductVersion.Current, sourceVerified, ProductVersion.IsCompatible(manifest.MinProductVersion),
            !string.IsNullOrWhiteSpace(manifest.Checksum) && manifest.Checksum.Equals(checksum, StringComparison.OrdinalIgnoreCase),
            checksum, attachments);
    }

    public async Task<string?> CheckDependenciesAsync(IndustryPackManifest manifest, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var installed = await db.InstalledIndustryPacks.AsNoTracking().ToListAsync(ct);
        foreach (var dependency in manifest.Dependencies)
        {
            var match = installed.FirstOrDefault(x => x.PackId == dependency.PackId);
            if (match is null) return $"缺少依赖包 {dependency.PackId} {dependency.Version}";
            if (!VersionAtLeast(match.Version, dependency.Version)) return $"依赖包 {dependency.PackId} 版本过低：需要 {dependency.Version}，已安装 {match.Version}";
        }
        return null;
    }

    public async Task<IReadOnlyList<object>> ListAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.InstalledIndustryPacks.AsNoTracking().OrderByDescending(x => x.Id).ToListAsync(ct);
        return rows.Select(x =>
        {
            IndustryPackManifest? manifest = null;
            try { manifest = JsonSerializer.Deserialize<IndustryPackManifest>(x.ManifestJson, ProjectFormat.Json); }
            catch (JsonException) { }
            return (object)new
            {
                x.PackId, x.Name, x.Version, Source = manifest?.Source ?? "", SchemaVersion = manifest?.SchemaVersion ?? 1,
                MinProductVersion = manifest?.MinProductVersion ?? "", AttachmentCount = manifest?.Attachments?.Count ?? 0,
                x.Checksum, x.InstalledTs, x.InstalledBy
            };
        }).ToList();
    }

    public async Task<ProjectApplyResult> PreviewAsync(IndustryPackManifest manifest, AccessContext access, int? userId, string userName, CancellationToken ct,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        if (Validate(manifest) is string error) throw new ProjectException(error);
        if (await CheckDependenciesAsync(manifest, ct) is string dependencyError) throw new ProjectException(dependencyError);
        if (!string.IsNullOrWhiteSpace(manifest.Checksum) && !manifest.Checksum.Equals(Checksum(manifest.Payload!), StringComparison.OrdinalIgnoreCase))
            throw new ProjectException("资源包校验和不匹配，文件可能已损坏");
        // 校验摘要在工程包差异/应用处理载荷之前计算，避免处理过程中的引用归一化影响交付校验结果。
        var verification = Verify(manifest);
        var values = ResolveParameters(manifest, parameters);
        var payload = RenderPayload(manifest.Payload!, values, manifest.Parameters);
        ValidateRenderedPayload(payload);
        var result = await projects.RunAsync(payload, false, ConflictResolution.Skip, null, null, null, true,
            access, userId, userName, $"预览资源包 {manifest.Name} {manifest.Version}", ct);
        return result with { Pack = verification, TemplateParameters = values };
    }

    public async Task<ProjectApplyResult> InstallAsync(IndustryPackManifest manifest, string? expectedBaseSha,
        string? previewToken, AccessContext access, int? userId, string userName, CancellationToken ct,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        if (Validate(manifest) is string error) throw new ProjectException(error);
        if (await CheckDependenciesAsync(manifest, ct) is string dependencyError) throw new ProjectException(dependencyError);
        var checksum = Checksum(manifest.Payload!);
        if (!string.IsNullOrWhiteSpace(manifest.Checksum) && !manifest.Checksum.Equals(checksum, StringComparison.OrdinalIgnoreCase))
            throw new ProjectException("资源包校验和不匹配，文件可能已损坏");
        var verification = Verify(manifest);
        if (string.IsNullOrWhiteSpace(expectedBaseSha)) throw new ProjectException("请先预览再安装（缺少 baseSha）");
        if (string.IsNullOrWhiteSpace(previewToken)) throw new ProjectException("请先预览再安装（缺少预览凭据）");
        var values = ResolveParameters(manifest, parameters);
        var payload = RenderPayload(manifest.Payload!, values, manifest.Parameters);
        ValidateRenderedPayload(payload);
        var packRecorded = false;
        InstalledIndustryPack NewRecord() => new()
        {
            PackId = manifest.PackId, Name = manifest.Name, Version = manifest.Version, Checksum = checksum,
            ManifestJson = JsonSerializer.Serialize(manifest, ProjectFormat.Json), InstalledTs = ScadaTime.NowMs(), InstalledBy = userName
        };
        // 安装记录与工程配置在同一个事务里提交：任一步失败都整体回滚，不留半套工站或悬空的安装记录。
        var result = await projects.RunAsync(payload, false, ConflictResolution.Skip, null, expectedBaseSha,
            previewToken, false, access, userId, userName, $"安装资源包 {manifest.Name} {manifest.Version}", ct,
            beforeCommit: async (db, token) =>
            {
                if (!await db.InstalledIndustryPacks.AnyAsync(x => x.PackId == manifest.PackId && x.Version == manifest.Version, token))
                    db.InstalledIndustryPacks.Add(NewRecord());
                packRecorded = true;
            });
        if (result.Errors.Count > 0) return result;
        if (!packRecorded)
        {
            // 幂等重装（配置没有任何变化）不会走到提交阶段，但包记录必须存在且唯一。
            await using var db = await factory.CreateDbContextAsync(ct);
            if (!await db.InstalledIndustryPacks.AnyAsync(x => x.PackId == manifest.PackId && x.Version == manifest.Version, ct))
            {
                db.InstalledIndustryPacks.Add(NewRecord());
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException)
                {
                    // 并发安装同一版本时唯一索引会拦下后到的一条，记录已由先到者写入，按幂等成功处理。
                    await using var verify = await factory.CreateDbContextAsync(ct);
                    if (!await verify.InstalledIndustryPacks.AnyAsync(x => x.PackId == manifest.PackId && x.Version == manifest.Version, ct))
                        throw;
                }
            }
        }
        return result with { Pack = verification, TemplateParameters = values };
    }

    public async Task<IReadOnlyList<object>> ListTemplatesAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var installed = await db.InstalledIndustryPacks.AsNoTracking().ToListAsync(ct);
        return BuiltInIndustryPacks.All.Select(manifest =>
        {
            var match = installed.Where(x => x.PackId == manifest.PackId).OrderByDescending(x => x.InstalledTs).FirstOrDefault();
            var sections = manifest.Payload!.Sections.Where(x => x.Value.Count > 0).ToDictionary(x => x.Key, x => x.Value.Count);
            return (object)new
            {
                manifest.PackId, manifest.Name, manifest.Industry, manifest.Description, manifest.Version, manifest.Source,
                manifest.MinProductVersion, Sections = sections, manifest.Parameters,
                Installed = match is not null, InstalledVersion = match?.Version, InstalledTs = match?.InstalledTs
            };
        }).ToList();
    }

    public async Task<IndustryPackManifest> ExportAsync(string packId, string? version, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = db.InstalledIndustryPacks.AsNoTracking().Where(x => x.PackId == packId);
        if (!string.IsNullOrWhiteSpace(version)) query = query.Where(x => x.Version == version);
        var row = await query.OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        if (row is null) throw new ProjectException("资源包尚未安装，无法导出", 404);
        var manifest = JsonSerializer.Deserialize<IndustryPackManifest>(row.ManifestJson, ProjectFormat.Json);
        if (manifest?.Payload is null) throw new ProjectException("已安装资源包记录不完整，无法导出");
        return manifest;
    }

    public static Dictionary<string, string> ResolveParameters(IndustryPackManifest manifest, IReadOnlyDictionary<string, string>? overrides)
    {
        var definitions = manifest.Parameters ?? [];
        var known = definitions.ToDictionary(x => x.Key, StringComparer.Ordinal);
        if (overrides is not null)
            foreach (var key in overrides.Keys)
                if (!known.ContainsKey(key)) throw new ProjectException($"未知模板参数：{key}");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            string? raw = null;
            var provided = overrides is not null && overrides.TryGetValue(definition.Key, out raw);
            var value = (provided ? raw : definition.Default)?.Trim() ?? "";
            if (value.Length == 0)
            {
                if (definition.Required) throw new ProjectException($"请填写模板参数：{definition.Label}");
                values[definition.Key] = "";
                continue;
            }
            if (CheckParameterValue(definition, value) is string error) throw new ProjectException(error);
            values[definition.Key] = NormalizeParameter(definition, value);
        }
        return values;
    }

    private static string? CheckParameterValue(IndustryPackParameter definition, string value)
    {
        value = value.Trim();
        if (value.Length == 0) return definition.Required ? $"请填写模板参数：{definition.Label}" : null;
        if (definition.MaxLength is int max && value.Length > max) return $"模板参数超过长度上限：{definition.Label}";
        if (definition.Type == "number")
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                return $"模板参数须为数字：{definition.Label}";
            if (definition.Min is double min && number < min || definition.Max is double maxValue && number > maxValue)
                return $"模板参数超出允许范围：{definition.Label}";
        }
        else if (!string.IsNullOrEmpty(definition.Pattern))
        {
            try
            {
                if (!Regex.IsMatch(value, definition.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                    return $"模板参数格式无效：{definition.Label}";
            }
            catch (RegexMatchTimeoutException) { return $"模板参数格式无效：{definition.Label}"; }
        }
        return null;
    }

    private static string NormalizeParameter(IndustryPackParameter definition, string value)
    {
        value = (value ?? "").Trim();
        if (definition.Type != "number") return value;
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            throw new ProjectException($"模板参数须为数字：{definition.Label}");
        return number == Math.Floor(number) && number >= long.MinValue && number <= long.MaxValue
            ? ((long)number).ToString(CultureInfo.InvariantCulture)
            : number.ToString("R", CultureInfo.InvariantCulture);
    }

    // 渲染后的再次校验：占位符替换后可能出现空键、重复键或空内容，统一转成 400 业务错误而不是让数据库抛 500。
    private static void ValidateRenderedPayload(ProjectPackage payload)
    {
        if (payload.Sections is null) throw new ProjectException("工程包格式无效：缺少分区内容");
        foreach (var (section, items) in payload.Sections)
        {
            if (!ProjectFormat.Sections.Contains(section)) throw new ProjectException($"未知分区：{section}");
            var label = ProjectFormat.SectionLabels.GetValueOrDefault(section, section);
            if (items is null) throw new ProjectException($"{label} 内容无效");
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (item is null) throw new ProjectException($"{label} 缺少内容");
                if (string.IsNullOrWhiteSpace(item.Key)) throw new ProjectException($"{label} 键不能为空");
                if (!keys.Add(item.Key)) throw new ProjectException($"{label} 键重复：{item.Key}");
                if (item.Data is null) throw new ProjectException($"{label} {item.Key} 缺少内容");
            }
        }
    }

    // 占位符渲染：{{key}} 替换为参数值；数值参数独占字段时输出 JSON 数字；{{key+N}} / {{key-N}} 计算地址偏移。
    public static ProjectPackage RenderPayload(ProjectPackage payload, IReadOnlyDictionary<string, string> values, IReadOnlyList<IndustryPackParameter> definitions)
    {
        var clone = JsonSerializer.Deserialize<ProjectPackage>(JsonSerializer.Serialize(payload, ProjectFormat.Json), ProjectFormat.Json)!;
        var parameters = definitions.ToDictionary(x => x.Key, StringComparer.Ordinal);
        var raw = JsonSerializer.Serialize(payload, ProjectFormat.Json);
        if (!PlaceholderPattern.IsMatch(raw) && values.Count == 0) return clone;
        clone.Sections ??= new Dictionary<string, List<ProjectItem>>();
        foreach (var (section, items) in clone.Sections)
        {
            if (items is null) throw new ProjectException($"资源包分区 {section} 内容无效");
            foreach (var item in items)
            {
                if (item is null) throw new ProjectException($"资源包分区 {section} 存在空项");
                item.Key = RenderText(item.Key);
                item.Areas = item.Areas.Select(RenderText).ToArray();
                if (item.Data is not null) item.Data = (JsonObject)RenderNode(item.Data)!;
            }
        }
        return clone;

        string RenderText(string text) => PlaceholderPattern.Replace(text, match => EvaluateToken(match, parameters, values).Text);

        JsonNode? RenderNode(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    var rendered = new JsonObject();
                    foreach (var pair in obj) rendered[pair.Key] = RenderNode(pair.Value);
                    return rendered;
                case JsonArray array:
                    var list = new JsonArray();
                    foreach (var child in array) list.Add(RenderNode(child));
                    return list;
                case JsonValue value when value.TryGetValue<string>(out var text):
                    var matches = PlaceholderPattern.Matches(text);
                    if (matches.Count == 0) return JsonValue.Create(text);
                    if (matches.Count == 1 && matches[0].Index == 0 && matches[0].Length == text.Length)
                    {
                        var token = EvaluateToken(matches[0], parameters, values);
                        if (token.Numeric && parameters.TryGetValue(token.Key, out var definition) && definition.Type == "number")
                        {
                            if (long.TryParse(token.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)) return JsonValue.Create(integer);
                            if (double.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var floating)) return JsonValue.Create(floating);
                        }
                        return JsonValue.Create(token.Text);
                    }
                    return JsonValue.Create(PlaceholderPattern.Replace(text, match => EvaluateToken(match, parameters, values).Text));
                default:
                    return node?.DeepClone();
            }
        }
    }

    private static (string Key, string Text, bool Numeric) EvaluateToken(Match match, IReadOnlyDictionary<string, IndustryPackParameter> parameters, IReadOnlyDictionary<string, string> values)
    {
        var key = match.Groups[1].Value;
        if (!parameters.TryGetValue(key, out var definition)) throw new ProjectException($"模板占位符引用了未定义参数：{key}");
        if (!values.TryGetValue(key, out var value)) value = definition.Default ?? "";
        value = (value ?? "").Trim();
        if (value.Length == 0)
        {
            if (definition.Type == "number") throw new ProjectException($"模板参数须为数字：{definition.Label}");
            if (definition.Required) throw new ProjectException($"请填写模板参数：{definition.Label}");
            return (key, "", false);
        }
        if (!match.Groups[2].Success)
            return (key, NormalizeParameter(definition, value), definition.Type == "number");
        if (definition.Type != "number" || !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            throw new ProjectException($"模板占位符偏移只能用于数值参数：{key}");
        if (number != Math.Floor(number) || number is < 0 or > 65535)
            throw new ProjectException($"模板占位符偏移参数须为 0～65535 的整数：{key}");
        if (!long.TryParse(match.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var magnitude) || magnitude > 65535)
            throw new ProjectException($"模板占位符偏移量超出范围：{key}");
        var offset = match.Groups[2].Value == "-" ? -magnitude : magnitude;
        decimal result = (decimal)number + offset;
        if (result is < 0 or > 65535) throw new ProjectException($"模板占位符偏移结果超出范围：{key}");
        return (key, ((long)result).ToString(CultureInfo.InvariantCulture), true);
    }

    private static bool VersionAtLeast(string actual, string required)
    {
        var a = actual.Split('.'); var b = required.Split('.');
        for (var i = 0; i < 3; i++)
        {
            var av = i < a.Length && int.TryParse(a[i], out var x) ? x : 0;
            var bv = i < b.Length && int.TryParse(b[i], out var y) ? y : 0;
            if (av != bv) return av > bv;
        }
        return true;
    }
}

// 内置行业模板目录：由 tools/industry-pack/build.py --all 生成 packs/builtin-index.json 并嵌入程序集，
// 部署到另一台电脑时无需携带 packs 目录也能在“新建项目/行业模板”里直接选择。
public static class BuiltInIndustryPacks
{
    public const string ResourceName = "Scada.Server.builtin-packs.json";
    private static readonly string[] PreferredOrder =
    [
        "test-bench", "vacuum-cleaner-test", "assembly-line", "vision-inspection", "tightening", "leak-test", "burn-in-test", "pump-station"
    ];
    private static readonly Lazy<IReadOnlyList<IndustryPackManifest>> LazyAll = new(Load);

    public static IReadOnlyList<IndustryPackManifest> All => LazyAll.Value;

    public static IndustryPackManifest? Find(string packId) =>
        All.FirstOrDefault(x => string.Equals(x.PackId, packId, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<IndustryPackManifest> Load()
    {
        using var stream = typeof(BuiltInIndustryPacks).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null) return [];
        var manifests = JsonSerializer.Deserialize<List<IndustryPackManifest>>(stream, ProjectFormat.Json) ?? [];
        return manifests.Where(x => x.Payload is not null)
            .OrderBy(x => Array.IndexOf(PreferredOrder, x.PackId) is var index && index >= 0 ? index : int.MaxValue)
            .ThenBy(x => x.PackId, StringComparer.Ordinal).ToList();
    }
}