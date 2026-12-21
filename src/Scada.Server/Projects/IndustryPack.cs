using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    public List<IndustryPackDependency> Dependencies { get; set; } = [];
    public List<IndustryPackAttachment> Attachments { get; set; } = [];
    public string Checksum { get; set; } = "";
    public ProjectPackage? Payload { get; set; }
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
        if (manifest.Payload is null || manifest.Payload.Sections.Count == 0) return "资源包没有可安装内容";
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

    public async Task<ProjectApplyResult> PreviewAsync(IndustryPackManifest manifest, AccessContext access, int? userId, string userName, CancellationToken ct)
    {
        if (Validate(manifest) is string error) throw new ProjectException(error);
        if (await CheckDependenciesAsync(manifest, ct) is string dependencyError) throw new ProjectException(dependencyError);
        if (!string.IsNullOrWhiteSpace(manifest.Checksum) && !manifest.Checksum.Equals(Checksum(manifest.Payload!), StringComparison.OrdinalIgnoreCase))
            throw new ProjectException("资源包校验和不匹配，文件可能已损坏");
        // 校验摘要在工程包差异/应用处理载荷之前计算，避免处理过程中的引用归一化影响交付校验结果。
        var verification = Verify(manifest);
        var result = await projects.RunAsync(manifest.Payload!, false, ConflictResolution.Skip, null, null, null, true,
            access, userId, userName, $"预览资源包 {manifest.Name} {manifest.Version}", ct);
        return result with { Pack = verification };
    }

    public async Task<ProjectApplyResult> InstallAsync(IndustryPackManifest manifest, string? expectedBaseSha,
        string? previewToken, AccessContext access, int? userId, string userName, CancellationToken ct)
    {
        if (Validate(manifest) is string error) throw new ProjectException(error);
        if (await CheckDependenciesAsync(manifest, ct) is string dependencyError) throw new ProjectException(dependencyError);
        var checksum = Checksum(manifest.Payload!);
        if (!string.IsNullOrWhiteSpace(manifest.Checksum) && !manifest.Checksum.Equals(checksum, StringComparison.OrdinalIgnoreCase))
            throw new ProjectException("资源包校验和不匹配，文件可能已损坏");
        var verification = Verify(manifest);
        if (string.IsNullOrWhiteSpace(expectedBaseSha)) throw new ProjectException("请先预览再安装（缺少 baseSha）");
        if (string.IsNullOrWhiteSpace(previewToken)) throw new ProjectException("请先预览再安装（缺少预览凭据）");
        var result = await projects.RunAsync(manifest.Payload!, false, ConflictResolution.Skip, null, expectedBaseSha,
            previewToken, false, access, userId, userName, $"安装资源包 {manifest.Name} {manifest.Version}", ct);
        if (result.Errors.Count > 0) return result;
        await using var db = await factory.CreateDbContextAsync(ct);
        var existing = await db.InstalledIndustryPacks.FirstOrDefaultAsync(x => x.PackId == manifest.PackId && x.Version == manifest.Version, ct);
        if (existing is null)
            db.InstalledIndustryPacks.Add(new InstalledIndustryPack
            {
                PackId = manifest.PackId, Name = manifest.Name, Version = manifest.Version, Checksum = checksum,
                ManifestJson = JsonSerializer.Serialize(manifest, ProjectFormat.Json), InstalledTs = ScadaTime.NowMs(), InstalledBy = userName
            });
        await db.SaveChangesAsync(ct);
        return result with { Pack = verification };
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