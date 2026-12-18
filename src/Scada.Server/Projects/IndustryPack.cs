using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Security;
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
    public List<IndustryPackDependency> Dependencies { get; set; } = [];
    public string Checksum { get; set; } = "";
    public ProjectPackage? Payload { get; set; }
}

public sealed class IndustryPackDependency
{
    public string PackId { get; set; } = "";
    public string Version { get; set; } = "";
}

public sealed class IndustryPackService(ProjectService projects, IDbContextFactory<ConfigDbContext> factory)
{
    private static readonly Regex PackIdPattern = new("^[a-z][a-z0-9-]{2,63}$", RegexOptions.Compiled);

    public static string Checksum(ProjectPackage payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, ProjectFormat.Json))));

    public static string? Validate(IndustryPackManifest manifest)
    {
        if (manifest.Format != 1) return "资源包格式版本不支持";
        if (!PackIdPattern.IsMatch(manifest.PackId)) return "资源包 ID 须为 3～64 位小写字母、数字或连字符";
        if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 100) return "资源包名称须为 1～100 个字符";
        if (!Regex.IsMatch(manifest.Version, @"^\d+\.\d+\.\d+$")) return "资源包版本须为 x.y.z";
        if (manifest.Payload is null || manifest.Payload.Sections.Count == 0) return "资源包没有可安装内容";
        if (manifest.Dependencies.Any(x => string.IsNullOrWhiteSpace(x.PackId) || string.IsNullOrWhiteSpace(x.Version))) return "依赖项须填写包 ID 和版本";
        return null;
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
        return await db.InstalledIndustryPacks.AsNoTracking().OrderByDescending(x => x.Id)
            .Select(x => (object)new { x.PackId, x.Name, x.Version, x.Checksum, x.InstalledTs, x.InstalledBy }).ToListAsync(ct);
    }

    public async Task<ProjectApplyResult> PreviewAsync(IndustryPackManifest manifest, AccessContext access, int? userId, string userName, CancellationToken ct)
    {
        if (Validate(manifest) is string error) throw new ProjectException(error);
        if (await CheckDependenciesAsync(manifest, ct) is string dependencyError) throw new ProjectException(dependencyError);
        if (!string.IsNullOrWhiteSpace(manifest.Checksum) && !manifest.Checksum.Equals(Checksum(manifest.Payload!), StringComparison.OrdinalIgnoreCase))
            throw new ProjectException("资源包校验和不匹配，文件可能已损坏");
        return await projects.RunAsync(manifest.Payload!, false, ConflictResolution.Skip, null, null, null, true,
            access, userId, userName, $"预览资源包 {manifest.Name} {manifest.Version}", ct);
    }

    public async Task<ProjectApplyResult> InstallAsync(IndustryPackManifest manifest, string? expectedBaseSha,
        string? previewToken, AccessContext access, int? userId, string userName, CancellationToken ct)
    {
        if (Validate(manifest) is string error) throw new ProjectException(error);
        if (await CheckDependenciesAsync(manifest, ct) is string dependencyError) throw new ProjectException(dependencyError);
        var checksum = Checksum(manifest.Payload!);
        if (!string.IsNullOrWhiteSpace(manifest.Checksum) && !manifest.Checksum.Equals(checksum, StringComparison.OrdinalIgnoreCase))
            throw new ProjectException("资源包校验和不匹配，文件可能已损坏");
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
        return result;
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