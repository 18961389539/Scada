using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Models;
using Scada.Core.Options;

namespace Scada.Server.Hmi;

/// <summary>
/// 外部 HMI 组件包目录与生命周期管理：包只包含签名 manifest.json 与合法签名，
/// 安装到 packages/&lt;id&gt;/&lt;version&gt;；支持预检、安装、升级、回滚和按版本解析。
/// </summary>
public sealed class HmiComponentCatalog
{
    private sealed record LifecycleFile(int FormatVersion, Dictionary<string, HmiComponentLifecycleEntry> Components);
    private sealed record ParsedPackage(byte[] ManifestBytes, string ManifestJson, string? SignatureText, string? SignatureSha256, bool SignatureVerified);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private readonly object _gate = new();
    private readonly ILogger<HmiComponentCatalog> _logger;
    private readonly string _root;
    private readonly bool _requireSignature;
    private readonly string[] _trustedKeys;
    private readonly Dictionary<string, HmiComponentLifecycleEntry> _lifecycle = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _statePath;

    public HmiComponentCatalog(IOptions<ScadaSettings> settings, ILogger<HmiComponentCatalog> logger)
    {
        _logger = logger;
        var value = settings.Value;
        _root = string.IsNullOrWhiteSpace(value.HmiComponentRoot)
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(value.ConfigDbPath)) ?? Path.GetTempPath(), "hmi-components")
            : Path.GetFullPath(value.HmiComponentRoot);
        _requireSignature = value.HmiComponentRequireSignature;
        _trustedKeys = value.HmiComponentTrustedPublicKeys ?? [];
        _statePath = Path.Combine(_root, "component-lifecycle.json");
        Directory.CreateDirectory(_root);
        LoadState();
    }

    public string Root => _root;
    public bool RequireSignature => _requireSignature;
    public event Action? Changed;

    public IReadOnlyList<HmiComponentLifecycleEntry> Lifecycle()
    {
        lock (_gate) return _lifecycle.Values.OrderBy(x => x.ComponentKey, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public HmiComponentCatalogSnapshot Snapshot()
    {
        lock (_gate)
            return new(ScadaTime.NowMs(), _root, _requireSignature, ListPackagesLocked(), Lifecycle());
    }

    public IReadOnlyList<HmiComponentPackageView> ListPackages()
    {
        lock (_gate) return ListPackagesLocked();
    }

    public HmiComponentPackageView? Resolve(string componentKey, string? version = null)
    {
        lock (_gate)
        {
            if (!_lifecycle.TryGetValue(componentKey, out var entry) || !entry.Enabled) return null;
            var target = string.IsNullOrWhiteSpace(version) ? entry.ActiveVersion : version.Trim();
            if (string.IsNullOrWhiteSpace(target)) return null;
            var installed = entry.InstalledVersions.FirstOrDefault(x => string.Equals(x.Version, target, StringComparison.OrdinalIgnoreCase));
            if (installed is null) return null;
            var manifest = ReadInstalledManifest(entry.ComponentKey, installed);
            return manifest is null ? null
                : new HmiComponentPackageView(entry.ComponentKey, installed.Version, installed.ManifestSha256, installed.SignatureSha256,
                    installed.SignatureVerified, string.Equals(entry.ActiveVersion, installed.Version, StringComparison.OrdinalIgnoreCase), installed.InstalledTs, manifest);
        }
    }

    /// <summary>从 zip 字节流预检包；不写磁盘、不改变活动组件。</summary>
    public HmiComponentPrecheckResult PrecheckZip(byte[] zipBytes)
    {
        try
        {
            var package = ParseZip(zipBytes);
            return InspectParsed(package);
        }
        catch (HmiComponentPackageException ex)
        {
            return new(false, null, null, false, [new(ex.Code, ex.Message)]);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return new(false, null, null, false, [new("hmi.package_invalid", "组件包不是有效的 ZIP 或无法读取：" + ex.Message)]);
        }
    }

    public HmiComponentPrecheckResult PrecheckDirectory(string directory)
    {
        try { return InspectParsed(ParseDirectory(directory)); }
        catch (HmiComponentPackageException ex) { return new(false, null, null, false, [new(ex.Code, ex.Message)]); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(false, null, null, false, [new("hmi.package_invalid", "读取组件包目录失败：" + ex.Message)]);
        }
    }

    public HmiComponentOperationResult InstallZip(byte[] zipBytes) => InstallOrUpgrade(zipBytes, upgrade: false);
    public HmiComponentOperationResult UpgradeZip(byte[] zipBytes) => InstallOrUpgrade(zipBytes, upgrade: true);

    public HmiComponentOperationResult InstallDirectory(string directory) => InstallOrUpgrade(directory, upgrade: false);
    public HmiComponentOperationResult UpgradeDirectory(string directory) => InstallOrUpgrade(directory, upgrade: true);

    public HmiComponentOperationResult Rollback(string componentKey)
    {
        if (string.IsNullOrWhiteSpace(componentKey)) return Failed("rollback", "", "组件键不能为空");
        HmiComponentOperationResult result;
        lock (_gate)
        {
            if (!_lifecycle.TryGetValue(componentKey, out var entry))
                result = Failed("rollback", componentKey, "组件未安装");
            else if (string.IsNullOrWhiteSpace(entry.PreviousVersion)
                     || !entry.InstalledVersions.Any(x => string.Equals(x.Version, entry.PreviousVersion, StringComparison.OrdinalIgnoreCase)))
                result = Failed("rollback", componentKey, "没有可回滚的上一版本", entry);
            else
            {
                var previous = entry.PreviousVersion!;
                var old = entry.ActiveVersion;
                var manifest = ReadInstalledManifest(entry.ComponentKey, entry.InstalledVersions.First(x => x.Version == previous));
                if (manifest is null)
                {
                    result = Failed("rollback", componentKey, $"上一版本 {previous} 的清单文件缺失", entry);
                }
                else
                {
                    var updated = entry with
                    {
                        ActiveVersion = previous, PreviousVersion = old, Enabled = true, Status = "active",
                        LastError = null, UpdatedTs = ScadaTime.NowMs()
                    };
                    _lifecycle[entry.ComponentKey] = updated;
                    try
                    {
                        SaveStateLocked();
                        result = new(true, "rollback", entry.ComponentKey, updated.ActiveVersion, updated.PreviousVersion,
                            $"已回滚到版本 {previous}", [], updated, PackageView(updated, previous));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _lifecycle[entry.ComponentKey] = entry;
                        result = Failed("rollback", entry.ComponentKey, "回滚状态持久化失败：" + ex.Message, entry);
                    }
                }
            }
        }
        if (result.Ok) Changed?.Invoke();
        return result;
    }

    /// <summary>对画面中的 SDK 组件节点执行包存在性、参数和绑定校验；forPublish 时要求版本已固定。</summary>
    public IReadOnlyList<HmiComponentIssue> ValidateNode(ScreenNode node, IReadOnlyDictionary<int, Tag>? tags = null)
    {
        var issues = new List<HmiComponentIssue>();
        if (node.Type != "component") return issues;
        var key = node.ComponentKey?.Trim() ?? "";
        if (key.Length == 0) { issues.Add(new("hmi.component_key_missing", "SDK 组件缺少 componentKey")); return issues; }
        HmiComponentPackageView? package;
        lock (_gate)
        {
            if (!_lifecycle.TryGetValue(key, out var entry) || !entry.Enabled)
            {
                issues.Add(new("hmi.component_missing", $"SDK 组件 {key} 未安装或已停用"));
                return issues;
            }
            var version = string.IsNullOrWhiteSpace(node.ComponentVersion) ? entry.ActiveVersion : node.ComponentVersion!.Trim();
            if (string.IsNullOrWhiteSpace(version) || entry.InstalledVersions.All(x => !string.Equals(x.Version, version, StringComparison.OrdinalIgnoreCase)))
            {
                var versionLabel = string.IsNullOrWhiteSpace(version) ? "-" : version;
                issues.Add(new("hmi.component_version_missing", $"SDK 组件 {key} 的版本 {versionLabel} 未安装"));
                return issues;
            }
            package = Resolve(key, version);
        }
        if (package is null) { issues.Add(new("hmi.component_unreadable", $"SDK 组件 {key} 的清单无法读取")); return issues; }
        var manifest = package.Manifest;
        ValidateNodeParams(node, manifest, issues);
        ValidateNodeBindings(node, manifest, tags, issues);
        return issues.Select(x => x with { NodeId = node.Id }).ToList();
    }

    /// <summary>发布时把未固定版本的组件节点固定到当前活动版本，并返回解析后的问题。</summary>
    public IReadOnlyList<HmiComponentIssue> PinVersions(ScreenDocument document, IReadOnlyDictionary<int, Tag>? tags = null)
    {
        var issues = new List<HmiComponentIssue>();
        foreach (var node in document.Nodes ?? [])
        {
            if (node is null || node.Type != "component") continue;
            lock (_gate)
            {
                if (!_lifecycle.TryGetValue(node.ComponentKey ?? "", out var entry) || !entry.Enabled)
                {
                    issues.Add(new("hmi.component_missing", $"SDK 组件 {node.ComponentKey} 未安装或已停用", node.Id));
                    continue;
                }
                if (string.IsNullOrWhiteSpace(node.ComponentVersion))
                {
                    if (string.IsNullOrWhiteSpace(entry.ActiveVersion))
                    {
                        issues.Add(new("hmi.component_version_missing", $"SDK 组件 {node.ComponentKey} 没有活动版本", node.Id));
                        continue;
                    }
                    node.ComponentVersion = entry.ActiveVersion;
                }
            }
            issues.AddRange(ValidateNode(node, tags));
        }
        return issues.Distinct().ToList();
    }

    private HmiComponentOperationResult InstallOrUpgrade(byte[] zipBytes, bool upgrade)
    {
        HmiComponentPrecheckResult precheck;
        try { precheck = PrecheckZip(zipBytes); }
        catch (Exception ex) { return Failed(upgrade ? "upgrade" : "install", "", ex.Message); }
        if (!precheck.Ok || precheck.Manifest is null || precheck.ManifestSha256 is null)
            return Failed(upgrade ? "upgrade" : "install", precheck.Manifest?.Id ?? "", "组件包预检失败", issues: precheck.Issues);
        var parsed = ParseZip(zipBytes);
        return Commit(parsed, upgrade ? "upgrade" : "install", upgrade);
    }

    private HmiComponentOperationResult InstallOrUpgrade(string directory, bool upgrade)
    {
        HmiComponentPrecheckResult precheck;
        try { precheck = PrecheckDirectory(directory); }
        catch (Exception ex) { return Failed(upgrade ? "upgrade" : "install", "", ex.Message); }
        if (!precheck.Ok || precheck.Manifest is null || precheck.ManifestSha256 is null)
            return Failed(upgrade ? "upgrade" : "install", precheck.Manifest?.Id ?? "", "组件包预检失败", issues: precheck.Issues);
        var parsed = ParseDirectory(directory);
        return Commit(parsed, upgrade ? "upgrade" : "install", upgrade);
    }

    private HmiComponentOperationResult Commit(ParsedPackage package, string action, bool upgrade)
    {
        var manifest = JsonSerializer.Deserialize<HmiComponentManifest>(package.ManifestJson, Json)!;
        var candidateSha = Sha256(package.ManifestBytes);
        HmiComponentOperationResult? result = null;
        lock (_gate)
        {
            _lifecycle.TryGetValue(manifest.Id, out var existing);
            var existingActive = existing?.Enabled == true ? existing.ActiveVersion : null;
            var existingInstalled = existing?.InstalledVersions.FirstOrDefault(x =>
                string.Equals(x.Version, manifest.Version, StringComparison.OrdinalIgnoreCase));
            if (existingActive is not null)
            {
                if (!upgrade)
                {
                    result = string.Equals(existingActive, manifest.Version, StringComparison.OrdinalIgnoreCase)
                             && existingInstalled?.ManifestSha256 == candidateSha
                        ? new(true, action, manifest.Id, existing!.ActiveVersion, existing.PreviousVersion,
                            "组件版本已安装且内容一致", [], existing, PackageView(existing, existing.ActiveVersion))
                        : Failed(action, manifest.Id, $"组件 {manifest.Id} 已安装版本 {existingActive}；升级请使用升级接口", existing);
                }
                else if (string.Equals(existingActive, manifest.Version, StringComparison.OrdinalIgnoreCase)
                    && existingInstalled?.ManifestSha256 == candidateSha)
                {
                    result = new(true, action, manifest.Id, existing!.ActiveVersion, existing.PreviousVersion,
                        "目标版本已是当前活动版本", [], existing, PackageView(existing, existing.ActiveVersion));
                }
                else if (HmiComponentVersions.Compare(manifest.Version, existingActive) <= 0)
                {
                    result = Failed(action, manifest.Id, $"升级版本 {manifest.Version} 必须高于当前版本 {existingActive}；回退请使用回滚", existing);
                }
                else if (existingInstalled is not null && !string.Equals(existingInstalled.ManifestSha256, candidateSha, StringComparison.OrdinalIgnoreCase))
                {
                    result = Failed(action, manifest.Id, $"版本 {manifest.Version} 已存在且内容不一致，拒绝覆盖", existing);
                }
            }
            else if (upgrade)
            {
                result = Failed(action, manifest.Id, $"组件 {manifest.Id} 尚未安装，无法升级");
            }

            if (result is null)
            {
                var sourceDir = PackageDirectory(manifest.Id, manifest.Version);
                var existedBefore = Directory.Exists(sourceDir);
                try
                {
                    if (!existedBefore) WritePackage(sourceDir, package.ManifestBytes, package.SignatureText);
                    var installedVersions = (existing?.InstalledVersions ?? []).ToList();
                    installedVersions.RemoveAll(x => string.Equals(x.Version, manifest.Version, StringComparison.OrdinalIgnoreCase));
                    installedVersions.Add(new HmiComponentInstalledVersion(manifest.Version, candidateSha,
                        package.SignatureSha256, package.SignatureVerified, ScadaTime.NowMs()));
                    var previous = existingActive;
                    if (string.Equals(previous, manifest.Version, StringComparison.OrdinalIgnoreCase)) previous = existing?.PreviousVersion;
                    var updated = new HmiComponentLifecycleEntry(manifest.Id, manifest.Version, previous, true, "active",
                        installedVersions.OrderByDescending(x => x.Version, Comparer<string?>.Create(HmiComponentVersions.Compare)).ToList(), null, ScadaTime.NowMs());
                    _lifecycle[manifest.Id] = updated;
                    SaveStateLocked();
                    var successMessage = upgrade
                        ? $"{manifest.Id} {manifest.Version} 已升级"
                        : $"{manifest.Id} {manifest.Version} 已安装";
                    result = new(true, action, manifest.Id, updated.ActiveVersion, updated.PreviousVersion,
                        successMessage, [], updated, PackageView(updated, manifest.Version));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    if (existing is null) _lifecycle.Remove(manifest.Id);
                    else _lifecycle[manifest.Id] = existing;
                    if (!existedBefore) TryDeleteDirectory(sourceDir);
                    try { SaveStateLocked(); } catch { }
                    result = Failed(action, manifest.Id, "组件安装持久化失败：" + ex.Message, existing);
                }
            }
        }
        if (result.Ok) Changed?.Invoke();
        return result;
    }

    private ParsedPackage ParseZip(byte[] zipBytes)
    {
        if (zipBytes.Length is 0 or > HmiComponentSdk.MaxManifestBytes + 128 * 1024)
            throw new HmiComponentPackageException("hmi.package_too_large", "组件包超过大小上限");
        using var stream = new MemoryStream(zipBytes, writable: false);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        if (archive.Entries.Count > 8) throw new HmiComponentPackageException("hmi.package_too_many_files", "组件包文件过多");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[]? manifest = null, signature = null;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue;
            if (name.Contains("..", StringComparison.Ordinal) || name.StartsWith('/') || name.Contains(':'))
                throw new HmiComponentPackageException("hmi.package_path_invalid", $"组件包路径不安全：{entry.FullName}");
            if (!names.Add(name)) throw new HmiComponentPackageException("hmi.package_duplicate_entry", $"组件包条目重复：{name}");
            if (name == HmiComponentSdk.ManifestFileName)
                manifest = ReadEntry(entry, HmiComponentSdk.MaxManifestBytes, "manifest");
            else if (name == HmiComponentSdk.SignatureFileName)
                signature = ReadEntry(entry, 16 * 1024, "signature");
            else if (name is not ("README.md" or "LICENSE"))
                throw new HmiComponentPackageException("hmi.package_unexpected_file", $"组件包包含不支持的条目：{name}");
        }
        if (manifest is null) throw new HmiComponentPackageException("hmi.manifest_missing", "组件包缺少 manifest.json");
        return BuildParsed(manifest, signature is null ? null : Encoding.UTF8.GetString(signature));
    }

    private ParsedPackage ParseDirectory(string directory)
    {
        var root = Path.GetFullPath(directory);
        if (!Directory.Exists(root)) throw new HmiComponentPackageException("hmi.package_missing", "组件包目录不存在");
        var manifestPath = Path.Combine(root, HmiComponentSdk.ManifestFileName);
        if (!File.Exists(manifestPath)) throw new HmiComponentPackageException("hmi.manifest_missing", "组件包缺少 manifest.json");
        var manifest = File.ReadAllBytes(manifestPath);
        if (manifest.Length > HmiComponentSdk.MaxManifestBytes) throw new HmiComponentPackageException("hmi.package_too_large", "组件清单超过大小上限");
        var signaturePath = Path.Combine(root, HmiComponentSdk.SignatureFileName);
        var signature = File.Exists(signaturePath) ? File.ReadAllText(signaturePath) : null;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative is not (HmiComponentSdk.ManifestFileName or HmiComponentSdk.SignatureFileName or "README.md" or "LICENSE"))
                throw new HmiComponentPackageException("hmi.package_unexpected_file", $"组件包包含不支持的条目：{relative}");
        }
        return BuildParsed(manifest, signature);
    }

    private ParsedPackage BuildParsed(byte[] manifestBytes, string? signatureText)
    {
        var manifestJson = Encoding.UTF8.GetString(manifestBytes);
        var signature = signatureText?.Trim();
        var verified = HmiComponentSignature.Verify(manifestBytes, signature, _trustedKeys);
        var signatureSha = string.IsNullOrWhiteSpace(signature) ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature))).ToLowerInvariant();
        return new ParsedPackage(manifestBytes, manifestJson, signature, signatureSha, verified);
    }

    private HmiComponentPrecheckResult InspectParsed(ParsedPackage package)
    {
        var issues = new List<HmiComponentIssue>();
        HmiComponentManifest? manifest;
        try { manifest = JsonSerializer.Deserialize<HmiComponentManifest>(package.ManifestJson, Json); }
        catch (JsonException ex)
        {
            return new(false, null, Sha256(package.ManifestBytes), false, [new("hmi.manifest_invalid", "manifest.json 无法解析：" + ex.Message)]);
        }
        issues.AddRange(HmiComponentManifestValidator.Validate(manifest));
        if (_requireSignature && !package.SignatureVerified)
            issues.Add(new("hmi.signature_invalid",
                _trustedKeys.Length == 0 ? "未配置 HMI 组件信任公钥，且组件包未通过签名校验"
                : "组件包签名缺失、无效、密钥不受信任或清单被修改"));
        var sha = Sha256(package.ManifestBytes);
        return new(issues.Count == 0, manifest, sha, package.SignatureVerified, issues.Distinct().ToList());
    }

    private HmiComponentPackageView? PackageView(HmiComponentLifecycleEntry entry, string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        var installed = entry.InstalledVersions.FirstOrDefault(x => string.Equals(x.Version, version, StringComparison.OrdinalIgnoreCase));
        if (installed is null) return null;
        var manifest = ReadInstalledManifest(entry.ComponentKey, installed);
        return manifest is null ? null : new HmiComponentPackageView(entry.ComponentKey, installed.Version,
            installed.ManifestSha256, installed.SignatureSha256, installed.SignatureVerified,
            string.Equals(entry.ActiveVersion, installed.Version, StringComparison.OrdinalIgnoreCase), installed.InstalledTs, manifest);
    }

    private IReadOnlyList<HmiComponentPackageView> ListPackagesLocked()
    {
        var list = new List<HmiComponentPackageView>();
        foreach (var entry in _lifecycle.Values.OrderBy(x => x.ComponentKey, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var installed in entry.InstalledVersions.OrderByDescending(x => x.Version, Comparer<string?>.Create(HmiComponentVersions.Compare)))
            {
                var manifest = ReadInstalledManifest(entry.ComponentKey, installed);
                if (manifest is null) continue;
                list.Add(new HmiComponentPackageView(entry.ComponentKey, installed.Version, installed.ManifestSha256,
                    installed.SignatureSha256, installed.SignatureVerified, string.Equals(entry.ActiveVersion, installed.Version, StringComparison.OrdinalIgnoreCase),
                    installed.InstalledTs, manifest));
            }
        }
        return list;
    }

    private HmiComponentManifest? ReadInstalledManifest(string key, HmiComponentInstalledVersion installed)
    {
        try
        {
            var path = Path.Combine(PackageDirectory(key, installed.Version), HmiComponentSdk.ManifestFileName);
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (!string.Equals(Sha256(bytes), installed.ManifestSha256, StringComparison.OrdinalIgnoreCase)) return null;
            return JsonSerializer.Deserialize<HmiComponentManifest>(bytes, Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void WritePackage(string targetDirectory, byte[] manifestBytes, string? signature)
    {
        Directory.CreateDirectory(targetDirectory);
        var manifestPath = Path.Combine(targetDirectory, HmiComponentSdk.ManifestFileName);
        var signaturePath = Path.Combine(targetDirectory, HmiComponentSdk.SignatureFileName);
        var tempManifest = manifestPath + ".tmp";
        var tempSignature = signaturePath + ".tmp";
        File.WriteAllBytes(tempManifest, manifestBytes);
        File.WriteAllText(tempSignature, (signature ?? "").Trim() + "\n", Encoding.UTF8);
        File.Move(tempManifest, manifestPath, true);
        File.Move(tempSignature, signaturePath, true);
    }

    private string PackageDirectory(string id, string version)
    {
        if (!IsSafeSegment(id) || !IsSafeSegment(version)) throw new HmiComponentPackageException("hmi.package_path_invalid", "组件标识或版本包含非法路径字符");
        var path = Path.GetFullPath(Path.Combine(_root, "packages", id, version));
        var root = _root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new HmiComponentPackageException("hmi.package_path_invalid", "组件包路径越界");
        return path;
    }

    private static bool IsSafeSegment(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    private void LoadState()
    {
        try
        {
            if (!File.Exists(_statePath)) return;
            var file = JsonSerializer.Deserialize<LifecycleFile>(File.ReadAllText(_statePath), Json);
            if (file?.Components is null) return;
            foreach (var (key, entry) in file.Components)
                if (entry is not null) _lifecycle[key] = entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "读取 HMI 组件生命周期状态失败，按空状态启动");
        }
    }

    private void SaveStateLocked()
    {
        Directory.CreateDirectory(_root);
        var temp = _statePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new LifecycleFile(1, _lifecycle), Json), new UTF8Encoding(false));
        File.Move(temp, _statePath, true);
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int maxBytes, string what)
    {
        if (entry.Length < 0 || entry.Length > maxBytes) throw new HmiComponentPackageException("hmi.package_too_large", $"{what} 超过大小上限");
        using var input = entry.Open();
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > maxBytes) throw new HmiComponentPackageException("hmi.package_too_large", $"{what} 超过大小上限");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static HmiComponentOperationResult Failed(string action, string key, string message,
        HmiComponentLifecycleEntry? lifecycle = null, IReadOnlyList<HmiComponentIssue>? issues = null) =>
        new(false, action, key, lifecycle?.ActiveVersion, lifecycle?.PreviousVersion, message, issues ?? [], lifecycle, null);

    private static void ValidateNodeParams(ScreenNode node, HmiComponentManifest manifest, List<HmiComponentIssue> issues)
    {
        var values = node.ComponentParams ?? [];
        var declared = manifest.Params.ToDictionary(x => x.Key, StringComparer.Ordinal);
        foreach (var key in values.Keys)
            if (!declared.ContainsKey(key)) issues.Add(new("hmi.param_unknown", $"组件参数 {key} 未在清单中声明"));
        foreach (var param in manifest.Params)
        {
            var value = values.TryGetValue(param.Key, out var actual) ? actual : param.Default;
            if (value is null)
            {
                if (param.Required) issues.Add(new("hmi.param_required", $"组件参数 {param.Key} 为必填项"));
                continue;
            }
            var valid = param.Type switch
            {
                "string" => value.Value.ValueKind == JsonValueKind.String
                            && (value.Value.GetString()?.Length ?? 0) <= 500
                            && (param.MinLength is not int minLen || (value.Value.GetString()?.Length ?? 0) >= minLen)
                            && (param.MaxLength is not int maxLen || (value.Value.GetString()?.Length ?? 0) <= maxLen),
                "number" => value.Value.ValueKind == JsonValueKind.Number && value.Value.TryGetDouble(out var number)
                            && double.IsFinite(number)
                            && (param.Min is not double min || number >= min)
                            && (param.Max is not double max || number <= max),
                "boolean" => value.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "color" => value.Value.ValueKind == JsonValueKind.String
                           && System.Text.RegularExpressions.Regex.IsMatch(value.Value.GetString() ?? "", "^#[0-9a-fA-F]{6}([0-9a-fA-F]{2})?$"),
                "enum" => value.Value.ValueKind == JsonValueKind.String && (param.Options?.Contains(value.Value.GetString() ?? "", StringComparer.Ordinal) ?? false),
                _ => false
            };
            if (!valid) issues.Add(new("hmi.param_value_invalid", $"组件参数 {param.Key} 取值不符合类型或范围约束"));
        }
    }

    private static void ValidateNodeBindings(ScreenNode node, HmiComponentManifest manifest, IReadOnlyDictionary<int, Tag>? tags, List<HmiComponentIssue> issues)
    {
        var bindings = (node.ComponentBindings ?? []).Where(x => x is not null).GroupBy(x => x.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().TagId);
        var declared = manifest.Bindings.ToDictionary(x => x.Key, StringComparer.Ordinal);
        foreach (var key in bindings.Keys)
            if (!declared.ContainsKey(key)) issues.Add(new("hmi.binding_unknown", $"组件绑定 {key} 未在清单中声明"));
        foreach (var binding in manifest.Bindings)
        {
            bindings.TryGetValue(binding.Key, out var tagId);
            if (tagId is null or <= 0)
            {
                if (binding.Required) issues.Add(new("hmi.binding_required", $"组件绑定 {binding.Key} 为必填项"));
                continue;
            }
            if (tags is null) continue;
            if (!tags.TryGetValue(tagId.Value, out var tag)) issues.Add(new("hmi.binding_tag_missing", $"组件绑定 {binding.Key} 的测点 #{tagId} 不存在"));
            else if (binding.DataTypes is { Count: > 0 } && !binding.DataTypes.Contains(tag.DataType.ToString(), StringComparer.Ordinal))
                issues.Add(new("hmi.binding_data_type_mismatch", $"组件绑定 {binding.Key} 测点类型 {tag.DataType} 不在支持列表"));
        }
    }

    private sealed class HmiComponentPackageException(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }
}
