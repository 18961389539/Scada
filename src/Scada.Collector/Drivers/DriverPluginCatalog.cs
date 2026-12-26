using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Protocols;

namespace Scada.Collector.Drivers;

/// <summary>
/// 外部驱动插件目录与生命周期管理：
/// - 默认不加载任何外部程序集；配置 DriverPluginRoot 后仍须命中 SHA-256 允许列表并满足签名策略；
/// - 兼容根目录扁平 DLL；同时支持 packages/&lt;pluginId&gt;/&lt;version&gt; 版本化安装、升级、回滚与安全卸载；
/// - 每个插件使用独立 collectible 加载上下文与运行守卫，异常自动隔离、配额受限，卸载在活动实例释放后完成；
/// - 单个插件失败只记录原因，不影响其他插件与主程序启动。
/// </summary>
public sealed class DriverPluginCatalog : IProtocolDriverAvailability
{
    private readonly ILogger<DriverPluginCatalog> _log;
    private readonly DriverHostContext _context;
    private readonly DriverPluginPolicy _policy;
    private readonly DriverPluginResourceQuota _quota;
    private readonly TimeProvider _clock;
    private readonly Dictionary<ProtocolType, PluginEntry> _plugins = [];
    private readonly HashSet<string> _pluginIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DriverPluginLoadFailure> _failures = [];
    private readonly Dictionary<string, DriverPluginLifecycleEntry> _lifecycle = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PluginEntry> _retiredEntries = [];
    private readonly HashSet<PluginLoadContext> _pendingContexts = [];
    private readonly object _gate = new();
    private readonly string? _root;
    private readonly string? _statePath;
    private readonly ScadaSettings _settings;

    private sealed class PluginEntry
    {
        public required IDeviceDriverProvider Provider { get; init; }
        public required string AssemblyPath { get; init; }
        public required string PluginId { get; init; }
        public required int SdkVersion { get; init; }
        public required int ProtocolVersion { get; init; }
        public required string MinimumRuntimeVersion { get; init; }
        public required string Sha256 { get; init; }
        public required bool SignatureVerified { get; init; }
        public required PluginLoadContext Context { get; init; }
        public required DriverPluginRuntimeGuard Guard { get; init; }
        public required IReadOnlyList<DriverPluginDependency> Dependencies { get; init; }
        public int ActiveLeases;
        public bool Retired;
    }

    private sealed class SdkPluginProvider : IDeviceDriverProvider
    {
        private readonly Type _pluginType;
        public SdkPluginProvider(Type pluginType, IScadaDriverPlugin prototype, DriverPluginRuntimeGuard guard)
        {
            _pluginType = pluginType;
            Guard = guard;
            Protocol = Enum.Parse<ProtocolType>(prototype.Protocol, ignoreCase: true);
            Name = prototype.PluginId;
            Version = prototype.Version;
            Capabilities = prototype.Capabilities ?? DriverCapabilities.Default;
            PluginId = prototype.PluginId;
            SdkVersion = prototype.SdkVersion;
            ProtocolVersion = prototype.ProtocolVersion;
            MinimumRuntimeVersion = prototype.MinimumRuntimeVersion;
        }

        public DriverPluginRuntimeGuard Guard { get; }
        public ProtocolType Protocol { get; }
        public string Name { get; }
        public string Version { get; }
        public DriverCapabilities Capabilities { get; }
        public string PluginId { get; }
        public int SdkVersion { get; }
        public int ProtocolVersion { get; }
        public string MinimumRuntimeVersion { get; }

        public IDeviceDriver Create(DriverHostContext context)
        {
            var plugin = Activator.CreateInstance(_pluginType) as IScadaDriverPlugin
                ?? throw new InvalidOperationException($"无法创建驱动插件实例：{_pluginType.FullName}");
            return new ScadaDriverPluginAdapter(plugin, context, Guard);
        }
    }

    private sealed class TrackedDeviceDriver(IDeviceDriver inner, Action release) : IDeviceDriver
    {
        private int _released;
        public bool IsConnected => inner.IsConnected;
        public string? LastError => inner.LastError;
        public Task ConnectAsync(Device device, CancellationToken cancellationToken = default) => inner.ConnectAsync(device, cancellationToken);
        public void Disconnect() => inner.Disconnect();
        public Task<IReadOnlyList<RawTagValue>> ReadAsync(Device device, ReadPlan plan, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(device, plan, cancellationToken);
        public Task WriteAsync(Device device, Tag tag, double value, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(device, tag, value, cancellationToken);

        public async ValueTask DisposeAsync()
        {
            try { await inner.DisposeAsync().ConfigureAwait(false); }
            finally
            {
                if (Interlocked.Exchange(ref _released, 1) == 0) release();
            }
        }
    }

    private sealed record LifecycleFile(int FormatVersion, Dictionary<string, DriverPluginLifecycleEntry> Plugins);
    private static readonly JsonSerializerOptions LifecycleJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public DriverPluginCatalog(IOptions<ScadaSettings> settings, IDeviceCredentials credentials, ILogger<DriverPluginCatalog> log, TimeProvider? clock = null)
    {
        _log = log;
        _settings = settings.Value;
        _clock = clock ?? TimeProvider.System;
        _policy = DriverPluginPolicy.From(_settings, DeviceDriverFactory.BuiltInProtocols);
        _quota = new DriverPluginResourceQuota(
            Math.Max(1, _settings.DriverPluginMaxConcurrentOperations),
            Math.Max(0, _settings.DriverPluginMaxOperationsPerSecond),
            Math.Max(1, _settings.DriverPluginFailureThreshold),
            Math.Max(1, _settings.DriverPluginQuarantineMs));
        _context = new DriverHostContext(credentials, new DriverLoggerAdapter(log), _clock);
        var configured = _settings.DriverPluginRoot?.Trim();
        if (string.IsNullOrEmpty(configured))
        {
            _log.LogDebug("未配置驱动插件目录，仅使用内置驱动");
            return;
        }

        _root = Path.GetFullPath(configured);
        _statePath = Path.Combine(_root, "plugin-lifecycle.json");
        if (!Directory.Exists(_root))
        {
            _failures.Add(new DriverPluginLoadFailure(_root, "插件目录不存在"));
            _log.LogWarning("驱动插件目录 {Root} 不存在，仅使用内置驱动", _root);
            return;
        }
        LoadLifecycleState();
        lock (_gate) ReloadLocked();
    }

    public bool LoadingEnabled => _root is not null;
    public int PendingUnloadContexts { get { lock (_gate) return _pendingContexts.Count; } }
    public event Action? Changed;

    public bool HasPlugin(ProtocolType protocol) { lock (_gate) return _plugins.ContainsKey(protocol); }

    public bool IsDriverAvailable(ProtocolType protocol)
    {
        lock (_gate)
            return DeviceDriverFactory.BuiltInProtocols.Contains(protocol) || _plugins.ContainsKey(protocol);
    }

    public DriverCapabilities Capabilities(ProtocolType protocol)
    {
        lock (_gate)
        {
            DriverCapabilities? declared = _plugins.TryGetValue(protocol, out var entry) ? entry.Provider.Capabilities : null;
            return declared ?? DriverCapabilityCatalog.For(protocol);
        }
    }

    public bool TryCreate(ProtocolType protocol, out IDeviceDriver? driver, out string? providerName)
    {
        driver = null;
        providerName = null;
        PluginEntry? entry;
        lock (_gate)
        {
            if (!_plugins.TryGetValue(protocol, out entry)) return false;
            entry.ActiveLeases++;
            providerName = entry.Provider.Name;
        }
        try
        {
            var created = entry.Provider.Create(_context);
            if (created is ScadaDriverPluginAdapter adapter)
                adapter.RegisterRelease(() => ReleaseLease(entry));
            else
                created = new TrackedDeviceDriver(created, () => ReleaseLease(entry));
            driver = created;
            return true;
        }
        catch
        {
            ReleaseLease(entry);
            throw;
        }
    }

    public DriverPluginCatalogSnapshot Snapshot(IReadOnlyCollection<(ProtocolType Protocol, string Name, string Version)> builtIns)
    {
        lock (_gate)
        {
            var drivers = new List<DriverRegistration>();
            foreach (var (protocol, name, version) in builtIns)
            {
                drivers.Add(_plugins.TryGetValue(protocol, out var plugin)
                    ? Registration(protocol, plugin, overridesBuiltIn: true)
                    : new DriverRegistration(protocol, name, version, false, null, false, DriverCapabilityCatalog.For(protocol)));
            }
            foreach (var (protocol, entry) in _plugins.Where(x => builtIns.All(b => b.Protocol != x.Key)))
                drivers.Add(Registration(protocol, entry, overridesBuiltIn: false));
            return new DriverPluginCatalogSnapshot(
                ScadaTime.NowMs(), _root, LoadingEnabled,
                drivers.OrderBy(x => x.Protocol).ToList(),
                _failures.ToList(),
                _lifecycle.Values.OrderBy(x => x.PluginId, StringComparer.OrdinalIgnoreCase).ToList(),
                _pendingContexts.Count);
        }
    }

    private static DriverRegistration Registration(ProtocolType protocol, PluginEntry entry, bool overridesBuiltIn) =>
        new(protocol, entry.Provider.Name, entry.Provider.Version, true, entry.AssemblyPath, overridesBuiltIn,
            entry.Provider.Capabilities ?? DriverCapabilities.Default)
        {
            PluginId = entry.PluginId,
            SdkVersion = entry.SdkVersion,
            ProtocolVersion = entry.ProtocolVersion,
            MinimumRuntimeVersion = entry.MinimumRuntimeVersion,
            Sha256 = entry.Sha256,
            SignatureVerified = entry.SignatureVerified,
            Dependencies = entry.Dependencies,
            Runtime = entry.Guard.Snapshot(entry.ActiveLeases)
        };

    /// <summary>重新扫描插件根目录与活动版本；旧上下文在活动驱动实例释放后卸载，不打断正在运行的设备。</summary>
    public void Reload()
    {
        if (_root is null) return;
        lock (_gate) ReloadLocked();
        Changed?.Invoke();
    }

    /// <summary>安装前兼容性预检：不修改现有插件与磁盘状态。</summary>
    public DriverPluginPrecheckResult PrecheckPackage(string packageDirectory, bool allowUpgrade = false)
    {
        lock (_gate) return PrecheckPackageLocked(packageDirectory, allowUpgrade);
    }

    /// <summary>安装新插件（首次安装并激活）。已存在同 PluginId 时须使用 UpgradePackage。</summary>
    public DriverPluginOperationResult InstallPackage(string packageDirectory)
    {
        if (_root is null) return OperationFailed("install", "", "未配置 Scada:DriverPluginRoot，不能安装驱动插件");
        DriverPluginOperationResult result;
        lock (_gate)
        {
            var precheck = PrecheckPackageLocked(packageDirectory, allowUpgrade: false);
            if (!precheck.Ok || precheck.Package is null)
            {
                result = new(false, "install", precheck.Package?.PluginId ?? "", null, null,
                    "插件安装预检失败：" + string.Join("；", precheck.Issues.Select(x => x.Message)), precheck);
            }
            else
            {
                var info = precheck.Package;
                if (_lifecycle.TryGetValue(info.PluginId, out var existing) && existing.Enabled && existing.ActiveVersion is not null)
                {
                    var existingVersion = existing.InstalledVersions.FirstOrDefault(x => x.Version == existing.ActiveVersion);
                    result = existing.ActiveVersion == info.Version && existingVersion?.Sha256 == info.Sha256
                        ? new(true, "install", info.PluginId, existing.ActiveVersion, existing.PreviousVersion,
                            "插件版本已安装且内容一致，无需重复安装", precheck, existing)
                        : new(false, "install", info.PluginId, existing.ActiveVersion, existing.PreviousVersion,
                            $"插件 {info.PluginId} 已安装版本 {existing.ActiveVersion}；升级请使用 UpgradePackage", precheck, existing);
                }
                else result = CommitVersionLocked("install", info, existing, existing?.ActiveVersion, precheck);
            }
        }
        Changed?.Invoke();
        return result;
    }

    /// <summary>升级已安装插件：保留旧版本用于回滚，热加载失败自动恢复原版本。</summary>
    public DriverPluginOperationResult UpgradePackage(string packageDirectory)
    {
        if (_root is null) return OperationFailed("upgrade", "", "未配置 Scada:DriverPluginRoot，不能升级驱动插件");
        DriverPluginOperationResult result;
        lock (_gate)
        {
            var precheck = PrecheckPackageLocked(packageDirectory, allowUpgrade: true);
            if (!precheck.Ok || precheck.Package is null)
            {
                result = new(false, "upgrade", precheck.Package?.PluginId ?? "", null, null,
                    "插件升级预检失败：" + string.Join("；", precheck.Issues.Select(x => x.Message)), precheck);
            }
            else
            {
                var info = precheck.Package;
                if (!_lifecycle.TryGetValue(info.PluginId, out var existing) || existing.ActiveVersion is null)
                    result = new(false, "upgrade", info.PluginId, existing?.ActiveVersion, existing?.PreviousVersion,
                        $"插件 {info.PluginId} 尚未安装，无法升级", precheck, existing);
                else
                {
                    var current = existing.InstalledVersions.FirstOrDefault(x => x.Version == existing.ActiveVersion);
                    result = existing.ActiveVersion == info.Version && current?.Sha256 == info.Sha256
                        ? new(true, "upgrade", info.PluginId, existing.ActiveVersion, existing.PreviousVersion,
                            "目标版本已是当前活动版本，无需重复升级", precheck, existing)
                        : CommitVersionLocked("upgrade", info, existing, existing.ActiveVersion, precheck);
                }
            }
        }
        Changed?.Invoke();
        return result;
    }

    /// <summary>回滚到上一活动版本，并热加载切换；失败恢复原状态。</summary>
    public DriverPluginOperationResult RollbackPlugin(string pluginId)
    {
        if (_root is null) return OperationFailed("rollback", pluginId, "未配置 Scada:DriverPluginRoot，不能回滚驱动插件");
        DriverPluginOperationResult result;
        lock (_gate)
        {
            if (!_lifecycle.TryGetValue(pluginId, out var record) || string.IsNullOrWhiteSpace(record.PreviousVersion))
                result = new(false, "rollback", pluginId, record?.ActiveVersion, record?.PreviousVersion,
                    "没有可回滚的上一版本", Lifecycle: record);
            else
            {
                var target = record.InstalledVersions.FirstOrDefault(x => x.Version == record.PreviousVersion);
                if (target is null || !File.Exists(Path.Combine(PackageDirectory(pluginId, target.Version), target.AssemblyFile)))
                    result = new(false, "rollback", pluginId, record.ActiveVersion, record.PreviousVersion,
                        $"上一版本 {record.PreviousVersion} 的安装文件不存在", Lifecycle: record);
                else
                {
                    var rolled = record with
                    {
                        ActiveVersion = record.PreviousVersion,
                        PreviousVersion = record.ActiveVersion,
                        Enabled = true,
                        Status = "active",
                        LastError = null,
                        UpdatedTs = ScadaTime.NowMs()
                    };
                    _lifecycle[pluginId] = rolled;
                    SaveLifecycleState();
                    ReloadLocked();
                    if (!IsLoaded(rolled.ActiveVersion!, pluginId, out var loadError))
                    {
                        _lifecycle[pluginId] = record with { LastError = loadError, UpdatedTs = ScadaTime.NowMs() };
                        SaveLifecycleState();
                        ReloadLocked();
                        result = new(false, "rollback", pluginId, _lifecycle[pluginId].ActiveVersion, _lifecycle[pluginId].PreviousVersion,
                            "回滚加载失败，已恢复原版本：" + loadError, Lifecycle: _lifecycle[pluginId]);
                    }
                    else
                    {
                        result = new(true, "rollback", pluginId, rolled.ActiveVersion, rolled.PreviousVersion,
                            $"已回滚到 {rolled.ActiveVersion}（原版本 {rolled.PreviousVersion} 保留用于再次切换）", Lifecycle: rolled);
                    }
                }
            }
        }
        Changed?.Invoke();
        return result;
    }

    /// <summary>安全卸载：停止新设备创建插件实例；已有实例继续运行到释放后卸载 collectible 上下文。</summary>
    public DriverPluginOperationResult UnloadPlugin(string pluginId)
    {
        if (_root is null) return OperationFailed("unload", pluginId, "未配置 Scada:DriverPluginRoot，不能卸载驱动插件");
        DriverPluginOperationResult result;
        lock (_gate)
        {
            if (!_lifecycle.TryGetValue(pluginId, out var record))
                result = new(false, "unload", pluginId, null, null, "插件未安装", Lifecycle: record);
            else if (!record.Enabled)
                result = new(true, "unload", pluginId, record.ActiveVersion, record.PreviousVersion,
                    "插件已处于卸载状态", Lifecycle: record);
            else
            {
                var updated = record with
                {
                    Enabled = false,
                    Status = "unloaded",
                    LastError = null,
                    UpdatedTs = ScadaTime.NowMs()
                };
                _lifecycle[pluginId] = updated;
                SaveLifecycleState();
                ReloadLocked();
                var pending = _pendingContexts.Count;
                result = new(true, "unload", pluginId, updated.ActiveVersion, updated.PreviousVersion,
                    pending > 0 ? $"插件已停用；尚有 {pending} 个活动加载上下文，待设备实例释放后安全卸载" : "插件已安全卸载",
                    Lifecycle: updated);
            }
        }
        Changed?.Invoke();
        return result;
    }

    /// <summary>重新激活已安装版本（可指定版本），用于卸载后恢复或手动切换版本。</summary>
    public DriverPluginOperationResult ActivatePlugin(string pluginId, string? version = null)
    {
        if (_root is null) return OperationFailed("activate", pluginId, "未配置 Scada:DriverPluginRoot，不能激活驱动插件");
        DriverPluginOperationResult result;
        lock (_gate)
        {
            if (!_lifecycle.TryGetValue(pluginId, out var record))
                result = new(false, "activate", pluginId, null, null, "插件未安装", Lifecycle: record);
            else
            {
                var targetVersion = version ?? record.ActiveVersion ?? record.InstalledVersions.LastOrDefault()?.Version;
                var target = record.InstalledVersions.FirstOrDefault(x => x.Version == targetVersion);
                if (target is null || !File.Exists(Path.Combine(PackageDirectory(pluginId, target.Version), target.AssemblyFile)))
                    result = new(false, "activate", pluginId, record.ActiveVersion, record.PreviousVersion,
                        $"版本 {targetVersion} 的安装文件不存在", Lifecycle: record);
                else
                {
                    var updated = record with
                    {
                        ActiveVersion = target.Version,
                        PreviousVersion = record.Enabled && record.ActiveVersion is not null && record.ActiveVersion != target.Version
                            ? record.ActiveVersion
                            : record.PreviousVersion,
                        Enabled = true,
                        Status = "active",
                        LastError = null,
                        UpdatedTs = ScadaTime.NowMs()
                    };
                    _lifecycle[pluginId] = updated;
                    SaveLifecycleState();
                    ReloadLocked();
                    if (!IsLoaded(updated.ActiveVersion!, pluginId, out var loadError))
                    {
                        _lifecycle[pluginId] = record with { LastError = loadError, UpdatedTs = ScadaTime.NowMs() };
                        SaveLifecycleState();
                        ReloadLocked();
                        result = new(false, "activate", pluginId, _lifecycle[pluginId].ActiveVersion, _lifecycle[pluginId].PreviousVersion,
                            "激活失败，已恢复原状态：" + loadError, Lifecycle: _lifecycle[pluginId]);
                    }
                    else
                    {
                        result = new(true, "activate", pluginId, updated.ActiveVersion, updated.PreviousVersion,
                            $"已激活插件版本 {updated.ActiveVersion}", Lifecycle: updated);
                    }
                }
            }
        }
        Changed?.Invoke();
        return result;
    }

    private DriverPluginOperationResult CommitVersionLocked(
        string action, DriverPluginPackageInfo info, DriverPluginLifecycleEntry? existing,
        string? previousActive, DriverPluginPrecheckResult precheck)
    {
        var targetDir = PackageDirectory(info.PluginId, info.Version);
        var targetMain = Path.Combine(targetDir, info.AssemblyFile);
        var createdDirectory = false;
        try
        {
            if (Directory.Exists(targetDir))
            {
                if (!File.Exists(targetMain) || DriverPluginPolicy.FileSha256(targetMain) != info.Sha256)
                    return new(false, action, info.PluginId, existing?.ActiveVersion, existing?.PreviousVersion,
                        $"版本目录 {info.Version} 已存在但内容不同，已拒绝覆盖", precheck, existing);
            }
            else
            {
                CopyPackageFiles(info.PackageDirectory, targetDir);
                createdDirectory = true;
            }

            var installed = existing?.InstalledVersions
                .Where(x => !string.Equals(x.Version, info.Version, StringComparison.OrdinalIgnoreCase))
                .ToList() ?? [];
            installed.Add(new DriverPluginInstalledVersion(info.Version, info.AssemblyFile, info.Sha256, ScadaTime.NowMs()));
            var record = new DriverPluginLifecycleEntry(
                info.PluginId,
                info.Version,
                previousActive ?? existing?.PreviousVersion,
                true,
                "active",
                installed.OrderBy(x => x.Version, StringComparer.OrdinalIgnoreCase).ToList(),
                null,
                ScadaTime.NowMs());
            _lifecycle[info.PluginId] = record;
            SaveLifecycleState();
            ReloadLocked();
            if (!IsLoaded(info.Version, info.PluginId, out var loadError))
            {
                if (existing is null) _lifecycle.Remove(info.PluginId);
                else _lifecycle[info.PluginId] = existing with { LastError = loadError, UpdatedTs = ScadaTime.NowMs() };
                SaveLifecycleState();
                ReloadLocked();
                if (createdDirectory)
                {
                    try { Directory.Delete(targetDir, recursive: true); } catch { }
                }
                return new(false, action, info.PluginId, _lifecycle.GetValueOrDefault(info.PluginId)?.ActiveVersion,
                    _lifecycle.GetValueOrDefault(info.PluginId)?.PreviousVersion,
                    "插件加载失败，已恢复原状态：" + loadError, precheck, _lifecycle.GetValueOrDefault(info.PluginId));
            }
            return new(true, action, info.PluginId, record.ActiveVersion, record.PreviousVersion,
                action == "upgrade"
                    ? $"插件已升级到 {record.ActiveVersion}（上一版本 {record.PreviousVersion} 保留用于回滚）"
                    : $"插件 {record.PluginId} {record.ActiveVersion} 已安装并激活",
                precheck, record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (createdDirectory)
            {
                try { Directory.Delete(targetDir, recursive: true); } catch { }
            }
            return new(false, action, info.PluginId, existing?.ActiveVersion, existing?.PreviousVersion,
                $"插件安装失败：{ex.Message}", precheck, existing);
        }
    }

    private DriverPluginPrecheckResult PrecheckPackageLocked(string packageDirectory, bool allowUpgrade)
    {
        var result = DriverPluginPackageInspector.Inspect(packageDirectory, _policy, _settings, _log);
        if (!result.Ok || result.Package is null) return result;
        var issues = new List<DriverPluginPrecheckIssue>();
        var candidate = result.Package;
        if (_plugins.Values.FirstOrDefault(x => string.Equals(x.PluginId, candidate.PluginId, StringComparison.OrdinalIgnoreCase)) is { } sameId)
        {
            if (!allowUpgrade)
                issues.Add(new(DriverSdkErrorCodes.VersionConflict,
                    $"插件 {candidate.PluginId} 已安装版本 {sameId.Provider.Version}，升级请使用 UpgradePackage"));
            else if (sameId.Provider.Protocol != candidate.Protocol)
                issues.Add(new(DriverSdkErrorCodes.VersionConflict,
                    $"插件 {candidate.PluginId} 升级不能改变协议（{sameId.Provider.Protocol} → {candidate.Protocol}）"));
        }
        foreach (var existing in _plugins.Values.Where(x => !string.Equals(x.PluginId, candidate.PluginId, StringComparison.OrdinalIgnoreCase)))
        {
            if (existing.Provider.Protocol == candidate.Protocol)
                issues.Add(new("driver.protocol_conflict",
                    $"协议 {candidate.Protocol} 已由插件 {existing.PluginId}（{existing.AssemblyPath}）提供"));
            foreach (var dependency in candidate.Dependencies.Where(x => !x.IsHostProvided))
            {
                var conflict = existing.Dependencies.FirstOrDefault(x =>
                    !x.IsHostProvided
                    && string.Equals(x.Name, dependency.Name, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(x.Version, dependency.Version, StringComparison.OrdinalIgnoreCase));
                if (conflict is not null)
                    issues.Add(new(DriverSdkErrorCodes.DependencyConflict,
                        $"依赖 {dependency.Name} 版本冲突：候选 {dependency.Version} / 已装插件 {existing.PluginId} 使用 {conflict.Version}"));
            }
        }
        return issues.Count == 0 ? result : new DriverPluginPrecheckResult(false, null, issues);
    }

    private void LoadLifecycleState()
    {
        if (_statePath is null || !File.Exists(_statePath)) return;
        try
        {
            var file = JsonSerializer.Deserialize<LifecycleFile>(File.ReadAllText(_statePath), LifecycleJson);
            if (file?.Plugins is null) return;
            foreach (var (pluginId, entry) in file.Plugins)
            {
                if (string.IsNullOrWhiteSpace(pluginId) || entry is null) continue;
                _lifecycle[pluginId] = entry with { InstalledVersions = entry.InstalledVersions ?? [] };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _failures.Add(new DriverPluginLoadFailure(_statePath, "驱动插件生命周期状态文件损坏：" + ex.Message, "driver.lifecycle_state_invalid"));
            _log.LogWarning(ex, "读取驱动插件生命周期状态失败：{File}", _statePath);
        }
    }

    private void SaveLifecycleState()
    {
        if (_statePath is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        var temp = _statePath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(
                new LifecycleFile(1, _lifecycle.ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase)),
                LifecycleJson));
            File.Move(temp, _statePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    private string PackageDirectory(string pluginId, string version) =>
        Path.Combine(_root!, "packages", SafeSegment(pluginId), SafeSegment(version));

    private static string SafeSegment(string value)
    {
        var chars = value.Trim().Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray();
        var text = new string(chars).Trim('.');
        return string.IsNullOrWhiteSpace(text) || text is "." or ".." ? "plugin" : text[..Math.Min(text.Length, 80)];
    }

    private static void CopyPackageFiles(string sourceDir, string targetDir)
    {
        var sourceRoot = Path.GetFullPath(sourceDir) + Path.DirectorySeparatorChar;
        var targetRoot = Path.GetFullPath(targetDir);
        Directory.CreateDirectory(targetRoot);
        foreach (var source in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var full = Path.GetFullPath(source);
            if (!full.StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("插件包文件路径越界");
            var relative = Path.GetRelativePath(sourceDir, source);
            if (relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
                    .Any(part => part is "." or ".." || part.StartsWith('.')))
                throw new InvalidOperationException("插件包不允许隐藏目录或路径穿越文件");
            if (DriverPluginPackageInspector.IsHostAssembly(full)) continue;
            var destination = Path.GetFullPath(Path.Combine(targetRoot, relative));
            if (!destination.StartsWith(targetRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("插件包目标路径越界");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(full, destination, overwrite: false);
        }
    }

    private bool IsLoaded(string version, string pluginId, out string error)
    {
        if (_plugins.Values.Any(x => string.Equals(x.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)
                                     && string.Equals(x.Provider.Version, version, StringComparison.OrdinalIgnoreCase)))
        {
            error = "";
            return true;
        }
        var failure = _failures.FirstOrDefault(x =>
            x.AssemblyPath.Contains(Path.Combine("packages", SafeSegment(pluginId), SafeSegment(version)), StringComparison.OrdinalIgnoreCase)
            || x.Reason.Contains(pluginId, StringComparison.OrdinalIgnoreCase));
        error = failure is null ? $"插件 {pluginId} {version} 未被加载" : failure.Reason;
        return false;
    }

    private bool ReloadLocked()
    {
        var newPlugins = new Dictionary<ProtocolType, PluginEntry>();
        var newIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var newFailures = new List<DriverPluginLoadFailure>();
        var usedContexts = new HashSet<PluginLoadContext>();
        if (_root is not null && Directory.Exists(_root))
        {
            foreach (var record in _lifecycle.Values.Where(x => x.Enabled && x.ActiveVersion is not null)
                         .OrderBy(x => x.PluginId, StringComparer.OrdinalIgnoreCase))
            {
                var version = record.InstalledVersions.FirstOrDefault(x => string.Equals(x.Version, record.ActiveVersion, StringComparison.OrdinalIgnoreCase));
                if (version is null)
                {
                    newFailures.Add(new(_statePath ?? _root, $"插件 {record.PluginId} 活动版本 {record.ActiveVersion} 缺少安装记录", DriverSdkErrorCodes.PackageInvalid));
                    continue;
                }
                var packageDir = PackageDirectory(record.PluginId, version.Version);
                var mainPath = Path.Combine(packageDir, version.AssemblyFile);
                if (!File.Exists(mainPath))
                {
                    newFailures.Add(new(mainPath, $"插件 {record.PluginId} {version.Version} 程序集不存在", DriverSdkErrorCodes.PackageInvalid));
                    continue;
                }
                var sha = DriverPluginPolicy.FileSha256(mainPath);
                if (!_policy.AllowsFile(sha, out var reason))
                {
                    newFailures.Add(new(mainPath, reason!, "driver.sha256_not_allowed"));
                    continue;
                }
                if (!_policy.AllowsSignature(mainPath, out var signatureVerified, out reason))
                {
                    newFailures.Add(new(mainPath, reason!, "driver.signature_invalid"));
                    continue;
                }
                var context = new PluginLoadContext(packageDir, _policy, _log);
                var added = new List<PluginEntry>();
                try
                {
                    LoadAssembly(context, mainPath, sha, signatureVerified, newPlugins, newIds, newFailures, added,
                        expectedPluginId: record.PluginId, expectedVersion: version.Version);
                    if (added.Count > 0) usedContexts.Add(context);
                    else context.Unload();
                }
                catch (Exception ex)
                {
                    newFailures.Add(new(mainPath, LoadError(ex), null));
                    _log.LogError(ex, "加载托管插件 {File} 失败：{Reason}", mainPath, LoadError(ex));
                    context.Unload();
                }
            }

            var legacyContext = new PluginLoadContext(_root, _policy, _log);
            var legacyAdded = new List<PluginEntry>();
            foreach (var file in Directory.EnumerateFiles(_root, "*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (DriverPluginPackageInspector.IsHostAssembly(file)) continue;
                var sha256 = DriverPluginPolicy.FileSha256(file);
                if (!_policy.AllowsFile(sha256, out var reason))
                {
                    newFailures.Add(new DriverPluginLoadFailure(file, reason!, "driver.sha256_not_allowed"));
                    _log.LogWarning("拒绝加载驱动插件 {File}：{Reason}", file, reason);
                    continue;
                }
                if (!_policy.AllowsSignature(file, out var signatureVerified, out reason))
                {
                    newFailures.Add(new DriverPluginLoadFailure(file, reason!, "driver.signature_invalid"));
                    _log.LogWarning("拒绝加载驱动插件 {File}：{Reason}", file, reason);
                    continue;
                }
                var addedBefore = legacyAdded.Count;
                try
                {
                    LoadAssembly(legacyContext, file, sha256, signatureVerified, newPlugins, newIds, newFailures, legacyAdded);
                }
                catch (Exception ex)
                {
                    var loadReason = LoadError(ex);
                    newFailures.Add(new DriverPluginLoadFailure(file, loadReason));
                    _log.LogError(ex, "加载驱动插件 {File} 失败：{Reason}", file, loadReason);
                }
                if (legacyAdded.Count > addedBefore) usedContexts.Add(legacyContext);
            }
            if (!usedContexts.Contains(legacyContext)) legacyContext.Unload();
        }

        var oldEntries = _plugins.Values.Distinct().ToList();
        _plugins.Clear();
        foreach (var pair in newPlugins) _plugins[pair.Key] = pair.Value;
        _pluginIds.Clear();
        foreach (var id in newIds) _pluginIds.Add(id);
        _failures.Clear();
        _failures.AddRange(newFailures);
        foreach (var old in oldEntries)
        {
            old.Retired = true;
            if (!_retiredEntries.Contains(old)) _retiredEntries.Add(old);
        }
        RetireIdleContextsLocked();
        return true;
    }

    private static string LoadError(Exception ex) => ex is ReflectionTypeLoadException types
        ? string.Join("; ", types.LoaderExceptions.Where(x => x is not null).Select(x => x!.Message).Distinct())
        : ex.Message;

    private void LoadAssembly(
        PluginLoadContext context,
        string path,
        string sha256,
        bool signatureVerified,
        Dictionary<ProtocolType, PluginEntry> newPlugins,
        HashSet<string> newIds,
        List<DriverPluginLoadFailure> newFailures,
        List<PluginEntry> added,
        string? expectedPluginId = null,
        string? expectedVersion = null)
    {
        var assembly = context.LoadFromAssemblyPath(path);
        foreach (var type in assembly.GetTypes())
        {
            if (!type.IsClass || type.IsAbstract
                || (!typeof(IDeviceDriverProvider).IsAssignableFrom(type) && !typeof(IScadaDriverPlugin).IsAssignableFrom(type))) continue;
            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                newFailures.Add(new DriverPluginLoadFailure(path, $"{type.FullName} 缺少公开无参构造器", "driver.constructor_missing"));
                _log.LogWarning("驱动插件类型 {Type} 缺少公开无参构造器，已跳过", type.FullName);
                continue;
            }

            IDeviceDriverProvider provider;
            string pluginId;
            int sdkVersion;
            int protocolVersion;
            string minimumRuntime;
            DriverPluginRuntimeGuard? sdkGuard = null;
            if (typeof(IScadaDriverPlugin).IsAssignableFrom(type))
            {
                var prototype = (IScadaDriverPlugin)Activator.CreateInstance(type)!;
                var violations = DriverSdkValidation.ValidatePlugin(prototype);
                if (violations.Count > 0)
                {
                    var violation = violations[0];
                    newFailures.Add(new DriverPluginLoadFailure(path, $"{violation.Code}: {violation.Message}", violation.Code));
                    _log.LogWarning("拒绝注册驱动 SDK 插件 {Name}（{File}）：{Reason}", prototype.PluginId, path, violation.Message);
                    continue;
                }
                var protocol = Enum.Parse<ProtocolType>(prototype.Protocol, ignoreCase: true);
                sdkGuard = new DriverPluginRuntimeGuard(prototype.PluginId, prototype.Version, protocol, _quota, _clock);
                provider = new SdkPluginProvider(type, prototype, sdkGuard);
                pluginId = prototype.PluginId;
                sdkVersion = prototype.SdkVersion;
                protocolVersion = prototype.ProtocolVersion;
                minimumRuntime = prototype.MinimumRuntimeVersion;
            }
            else
            {
                provider = (IDeviceDriverProvider)Activator.CreateInstance(type)!;
                var capabilityViolations = DriverCapabilityCatalog.Validate(provider.Capabilities ?? DriverCapabilities.Default);
                if (capabilityViolations.Count > 0)
                {
                    var violation = capabilityViolations[0];
                    newFailures.Add(new DriverPluginLoadFailure(path, $"{violation.Code}: {violation.Message}", violation.Code));
                    _log.LogWarning("拒绝注册驱动插件 {Name}（{File}）：{Reason}", provider.Name, path, violation.Message);
                    continue;
                }
                pluginId = provider.PluginId;
                sdkVersion = provider.SdkVersion;
                protocolVersion = provider.ProtocolVersion;
                minimumRuntime = provider.MinimumRuntimeVersion;
            }
            if (expectedPluginId is not null && !string.Equals(pluginId, expectedPluginId, StringComparison.OrdinalIgnoreCase))
            {
                newFailures.Add(new DriverPluginLoadFailure(path,
                    $"插件包声明 {expectedPluginId} 与实际入口 {pluginId} 不一致", DriverSdkErrorCodes.PackageInvalid));
                continue;
            }
            if (expectedVersion is not null && !string.Equals(provider.Version, expectedVersion, StringComparison.OrdinalIgnoreCase))
            {
                newFailures.Add(new DriverPluginLoadFailure(path,
                    $"插件包版本 {expectedVersion} 与程序集声明 {provider.Version} 不一致", DriverSdkErrorCodes.PackageInvalid));
                continue;
            }
            if (newIds.Contains(pluginId))
            {
                var reason = $"插件编号 {pluginId} 已存在，忽略 {path}";
                newFailures.Add(new DriverPluginLoadFailure(path, reason, "driver.plugin_id_duplicate"));
                _log.LogWarning("驱动插件编号冲突：{Reason}", reason);
                continue;
            }
            if (!_policy.AllowsProtocol(provider.Protocol, out var protocolReason))
            {
                newFailures.Add(new DriverPluginLoadFailure(path, protocolReason!, "driver.protocol_override_required"));
                _log.LogWarning("拒绝注册驱动插件 {Name}（{File}）：{Reason}", provider.Name, path, protocolReason);
                continue;
            }
            var capabilities = provider.Capabilities ?? DriverCapabilities.Default;
            if (!capabilities.SupportsCurrentPlatform)
            {
                var supportedPlatforms = string.Join("/", capabilities.SupportedPlatforms);
                var platformReason = $"插件声明的支持平台为 {supportedPlatforms}，当前平台 {DriverCapabilities.CurrentPlatform} 不受支持";
                newFailures.Add(new DriverPluginLoadFailure(path, platformReason, "driver.platform_unsupported"));
                _log.LogWarning("拒绝注册驱动插件 {Name}（{File}）：{Reason}", provider.Name, path, platformReason);
                continue;
            }
            if (newPlugins.TryGetValue(provider.Protocol, out var existing))
            {
                var reason = $"协议 {provider.Protocol} 已由 {existing.Provider.Name}（{existing.AssemblyPath}）提供，忽略 {provider.Name}（{path}）";
                newFailures.Add(new DriverPluginLoadFailure(path, reason, "driver.protocol_conflict"));
                _log.LogWarning("驱动插件协议冲突：{Reason}", reason);
                continue;
            }
            var dependencies = DriverPluginPackageInspector.ReadDependencies(assembly, context.RootPath);
            var dependencyConflict = false;
            foreach (var dependency in dependencies.Where(x => !x.IsHostProvided))
            {
                if (newPlugins.Values.Any(entry => !string.Equals(entry.PluginId, pluginId, StringComparison.OrdinalIgnoreCase)
                        && entry.Dependencies.Any(x => !x.IsHostProvided
                            && string.Equals(x.Name, dependency.Name, StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(x.Version, dependency.Version, StringComparison.OrdinalIgnoreCase))))
                {
                    dependencyConflict = true;
                    break;
                }
            }
            if (dependencyConflict)
            {
                var reason = $"依赖版本冲突：插件 {pluginId} 与已加载插件使用不同版本的同名依赖";
                newFailures.Add(new DriverPluginLoadFailure(path, reason, DriverSdkErrorCodes.DependencyConflict));
                _log.LogWarning("驱动插件依赖冲突：{Reason}", reason);
                continue;
            }
            var guard = sdkGuard ?? new DriverPluginRuntimeGuard(pluginId, provider.Version, provider.Protocol, _quota, _clock);
            var entry = new PluginEntry
            {
                Provider = provider,
                AssemblyPath = path,
                PluginId = pluginId,
                SdkVersion = sdkVersion,
                ProtocolVersion = protocolVersion,
                MinimumRuntimeVersion = minimumRuntime,
                Sha256 = sha256,
                SignatureVerified = signatureVerified,
                Context = context,
                Guard = guard,
                Dependencies = dependencies
            };
            newIds.Add(pluginId);
            newPlugins[provider.Protocol] = entry;
            added.Add(entry);
            _log.LogInformation("已加载驱动插件 {Name} {Version}（协议 {Protocol}，程序集 {File}）", provider.Name, provider.Version, provider.Protocol, path);
        }
    }

    private void ReleaseLease(PluginEntry entry)
    {
        PluginLoadContext? toUnload = null;
        lock (_gate)
        {
            if (entry.ActiveLeases > 0) entry.ActiveLeases--;
            if (entry.Retired && entry.ActiveLeases == 0)
            {
                var sameContext = _retiredEntries.Where(x => ReferenceEquals(x.Context, entry.Context)).ToList();
                if (sameContext.All(x => x.ActiveLeases == 0))
                {
                    foreach (var old in sameContext) _retiredEntries.Remove(old);
                    _pendingContexts.Remove(entry.Context);
                    toUnload = entry.Context;
                }
            }
        }
        if (toUnload is not null)
        {
            try { toUnload.Unload(); } catch { }
        }
    }

    private void RetireIdleContextsLocked()
    {
        foreach (var context in _retiredEntries.Select(x => x.Context).Distinct().ToList())
        {
            var entries = _retiredEntries.Where(x => ReferenceEquals(x.Context, context)).ToList();
            if (entries.All(x => x.ActiveLeases == 0))
            {
                foreach (var entry in entries) _retiredEntries.Remove(entry);
                _pendingContexts.Remove(context);
                try { context.Unload(); } catch { }
            }
            else _pendingContexts.Add(context);
        }
    }

    private static DriverPluginOperationResult OperationFailed(string action, string pluginId, string message, DriverPluginPrecheckResult? precheck = null) =>
        new(false, action, pluginId, null, null, message, precheck);
}
