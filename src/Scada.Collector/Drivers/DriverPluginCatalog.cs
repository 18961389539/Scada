using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Protocols;

namespace Scada.Collector.Drivers;

/// <summary>
/// 外部驱动插件目录的扫描与注册表。默认不加载任何外部程序集。
/// 配置 <see cref="ScadaSettings.DriverPluginRoot"/> 后，仍须把 DLL 的 SHA-256 写入允许列表才会加载；
/// 覆盖内置协议还须在 <see cref="ScadaSettings.DriverPluginOverrideProtocols"/> 中显式声明。
/// 单个程序集加载失败只记录原因，不影响其余插件与主程序启动。
/// </summary>
public sealed class DriverPluginCatalog : IProtocolDriverAvailability
{
    private readonly ILogger<DriverPluginCatalog> _log;
    private readonly DriverHostContext _context;
    private readonly DriverPluginPolicy _policy;
    private readonly Dictionary<ProtocolType, PluginEntry> _plugins = [];
    private readonly HashSet<string> _pluginIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DriverPluginLoadFailure> _failures = [];
    private readonly string? _root;

    private sealed record PluginEntry(
        IDeviceDriverProvider Provider,
        string AssemblyPath,
        string PluginId,
        int SdkVersion,
        int ProtocolVersion,
        string MinimumRuntimeVersion,
        string Sha256,
        bool SignatureVerified);

    private sealed class SdkPluginProvider : IDeviceDriverProvider
    {
        private readonly Type _pluginType;

        public SdkPluginProvider(Type pluginType, IScadaDriverPlugin prototype)
        {
            _pluginType = pluginType;
            Protocol = Enum.Parse<ProtocolType>(prototype.Protocol, ignoreCase: true);
            Name = prototype.PluginId;
            Version = prototype.Version;
            Capabilities = prototype.Capabilities ?? DriverCapabilities.Default;
            PluginId = prototype.PluginId;
            SdkVersion = prototype.SdkVersion;
            ProtocolVersion = prototype.ProtocolVersion;
            MinimumRuntimeVersion = prototype.MinimumRuntimeVersion;
        }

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
            return new ScadaDriverPluginAdapter(plugin, context);
        }
    }

    public DriverPluginCatalog(IOptions<ScadaSettings> settings, IDeviceCredentials credentials, ILogger<DriverPluginCatalog> log, TimeProvider? clock = null)
    {
        _log = log;
        _policy = DriverPluginPolicy.From(settings.Value, DeviceDriverFactory.BuiltInProtocols);
        _context = new DriverHostContext(credentials, new DriverLoggerAdapter(log), clock);
        var configured = settings.Value.DriverPluginRoot?.Trim();
        if (string.IsNullOrEmpty(configured))
        {
            _log.LogDebug("未配置驱动插件目录，仅使用内置驱动");
            return;
        }

        _root = Path.GetFullPath(configured);
        if (!Directory.Exists(_root))
        {
            _failures.Add(new DriverPluginLoadFailure(_root, "插件目录不存在"));
            _log.LogWarning("驱动插件目录 {Root} 不存在，仅使用内置驱动", _root);
            return;
        }

        LoadDirectory(_root);
    }

    public bool LoadingEnabled => _root is not null;

    public bool HasPlugin(ProtocolType protocol) => _plugins.ContainsKey(protocol);

    public bool IsDriverAvailable(ProtocolType protocol) =>
        DeviceDriverFactory.BuiltInProtocols.Contains(protocol) || _plugins.ContainsKey(protocol);

    public DriverCapabilities Capabilities(ProtocolType protocol)
    {
        DriverCapabilities? declared = _plugins.TryGetValue(protocol, out var entry) ? entry.Provider.Capabilities : null;
        return declared ?? DriverCapabilityCatalog.For(protocol);
    }

    public bool TryCreate(ProtocolType protocol, out IDeviceDriver? driver, out string? providerName)
    {
        driver = null;
        providerName = null;
        if (!_plugins.TryGetValue(protocol, out var entry)) return false;
        providerName = entry.Provider.Name;
        driver = entry.Provider.Create(_context);
        return true;
    }

    public DriverPluginCatalogSnapshot Snapshot(IReadOnlyCollection<(ProtocolType Protocol, string Name, string Version)> builtIns)
    {
        var drivers = new List<DriverRegistration>();
        foreach (var (protocol, name, version) in builtIns)
        {
            drivers.Add(_plugins.TryGetValue(protocol, out var plugin)
                ? new DriverRegistration(protocol, plugin.Provider.Name, plugin.Provider.Version, true, plugin.AssemblyPath, true,
                    plugin.Provider.Capabilities ?? DriverCapabilities.Default)
                    {
                        PluginId = plugin.PluginId, SdkVersion = plugin.SdkVersion,
                        ProtocolVersion = plugin.ProtocolVersion, MinimumRuntimeVersion = plugin.MinimumRuntimeVersion,
                        Sha256 = plugin.Sha256, SignatureVerified = plugin.SignatureVerified
                    }
                : new DriverRegistration(protocol, name, version, false, null, false, DriverCapabilityCatalog.For(protocol)));
        }
        // 只由插件提供的协议（内置不实现，例如 IEC 61850）单独列出。
        foreach (var (protocol, entry) in _plugins.Where(x => builtIns.All(b => b.Protocol != x.Key)))
            drivers.Add(new DriverRegistration(protocol, entry.Provider.Name, entry.Provider.Version, true, entry.AssemblyPath, false,
                entry.Provider.Capabilities ?? DriverCapabilities.Default)
            {
                PluginId = entry.PluginId,
                SdkVersion = entry.SdkVersion,
                ProtocolVersion = entry.ProtocolVersion,
                MinimumRuntimeVersion = entry.MinimumRuntimeVersion,
                Sha256 = entry.Sha256,
                SignatureVerified = entry.SignatureVerified
            });
        return new DriverPluginCatalogSnapshot(ScadaTime.NowMs(), _root, LoadingEnabled,
            drivers.OrderBy(x => x.Protocol).ToList(), _failures.ToList());
    }

    private void LoadDirectory(string root)
    {
        var context = new PluginLoadContext(root, _policy, _log);
        foreach (var file in Directory.EnumerateFiles(root, "*.dll", SearchOption.TopDirectoryOnly).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if (IsHostAssembly(file)) continue;
            var sha256 = DriverPluginPolicy.FileSha256(file);
            if (!_policy.AllowsFile(sha256, out var reason))
            {
                _failures.Add(new DriverPluginLoadFailure(file, reason!, "driver.sha256_not_allowed"));
                _log.LogWarning("拒绝加载驱动插件 {File}：{Reason}", file, reason);
                continue;
            }
            if (!_policy.AllowsSignature(file, out var signatureVerified, out reason))
            {
                _failures.Add(new DriverPluginLoadFailure(file, reason!, "driver.signature_invalid"));
                _log.LogWarning("拒绝加载驱动插件 {File}：{Reason}", file, reason);
                continue;
            }

            try { LoadAssembly(context, file, sha256, signatureVerified); }
            catch (Exception ex)
            {
                var loadReason = ex is ReflectionTypeLoadException types
                    ? string.Join("; ", types.LoaderExceptions.Where(x => x is not null).Select(x => x!.Message).Distinct())
                    : ex.Message;
                _failures.Add(new DriverPluginLoadFailure(file, loadReason));
                _log.LogError(ex, "加载驱动插件 {File} 失败：{Reason}", file, loadReason);
            }
        }
    }

    // 插件目录里若混入了主程序自己的程序集，加载它会创建第二份宿主类型，必须跳过。
    private static bool IsHostAssembly(string path) =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, Path.GetFileName(path)));

    private void LoadAssembly(AssemblyLoadContext context, string path, string sha256, bool signatureVerified)
    {
        var assembly = context.LoadFromAssemblyPath(path);
        foreach (var type in assembly.GetTypes())
        {
            if (!type.IsClass || type.IsAbstract
                || (!typeof(IDeviceDriverProvider).IsAssignableFrom(type) && !typeof(IScadaDriverPlugin).IsAssignableFrom(type))) continue;
            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                _failures.Add(new DriverPluginLoadFailure(path, $"{type.FullName} 缺少公开无参构造器", "driver.constructor_missing"));
                _log.LogWarning("驱动插件类型 {Type} 缺少公开无参构造器，已跳过", type.FullName);
                continue;
            }

            IDeviceDriverProvider provider;
            string pluginId;
            int sdkVersion;
            int protocolVersion;
            string minimumRuntime;
            if (typeof(IScadaDriverPlugin).IsAssignableFrom(type))
            {
                var prototype = (IScadaDriverPlugin)Activator.CreateInstance(type)!;
                var violations = DriverSdkValidation.ValidatePlugin(prototype);
                if (violations.Count > 0)
                {
                    var violation = violations[0];
                    _failures.Add(new DriverPluginLoadFailure(path, $"{violation.Code}: {violation.Message}", violation.Code));
                    _log.LogWarning("拒绝注册驱动 SDK 插件 {Name}（{File}）：{Reason}", prototype.PluginId, path, violation.Message);
                    continue;
                }
                provider = new SdkPluginProvider(type, prototype);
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
                    _failures.Add(new DriverPluginLoadFailure(path, $"{violation.Code}: {violation.Message}", violation.Code));
                    _log.LogWarning("拒绝注册驱动插件 {Name}（{File}）：{Reason}", provider.Name, path, violation.Message);
                    continue;
                }
                pluginId = provider.PluginId;
                sdkVersion = provider.SdkVersion;
                protocolVersion = provider.ProtocolVersion;
                minimumRuntime = provider.MinimumRuntimeVersion;
            }
            if (!_pluginIds.Add(pluginId))
            {
                var reason = $"插件编号 {pluginId} 已存在，忽略 {path}";
                _failures.Add(new DriverPluginLoadFailure(path, reason, "driver.plugin_id_duplicate"));
                _log.LogWarning("驱动插件编号冲突：{Reason}", reason);
                continue;
            }
            if (!_policy.AllowsProtocol(provider.Protocol, out var protocolReason))
            {
                _pluginIds.Remove(pluginId);
                _failures.Add(new DriverPluginLoadFailure(path, protocolReason!, "driver.protocol_override_required"));
                _log.LogWarning("拒绝注册驱动插件 {Name}（{File}）：{Reason}", provider.Name, path, protocolReason);
                continue;
            }
            var capabilities = provider.Capabilities ?? DriverCapabilities.Default;
            if (!capabilities.SupportsCurrentPlatform)
            {
                var platformReason = $"插件声明的支持平台为 {string.Join("/", capabilities.SupportedPlatforms)}，当前平台 {DriverCapabilities.CurrentPlatform} 不受支持";
                _pluginIds.Remove(pluginId);
                _failures.Add(new DriverPluginLoadFailure(path, platformReason, "driver.platform_unsupported"));
                _log.LogWarning("拒绝注册驱动插件 {Name}（{File}）：{Reason}", provider.Name, path, platformReason);
                continue;
            }
            if (_plugins.TryGetValue(provider.Protocol, out var existing))
            {
                var reason = $"协议 {provider.Protocol} 已由 {existing.Provider.Name}（{existing.AssemblyPath}）提供，忽略 {provider.Name}（{path}）";
                _pluginIds.Remove(pluginId);
                _failures.Add(new DriverPluginLoadFailure(path, reason, "driver.protocol_conflict"));
                _log.LogWarning("驱动插件协议冲突：{Reason}", reason);
                continue;
            }

            _plugins[provider.Protocol] = new PluginEntry(provider, path, pluginId, sdkVersion, protocolVersion,
                minimumRuntime, sha256, signatureVerified);
            _log.LogInformation("已加载驱动插件 {Name} {Version}（协议 {Protocol}，程序集 {File}）", provider.Name, provider.Version, provider.Protocol, path);
        }
    }
}
