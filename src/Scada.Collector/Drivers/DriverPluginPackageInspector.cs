using System.Reflection;
using Microsoft.Extensions.Logging;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Protocols;

namespace Scada.Collector.Drivers;

/// <summary>
/// 安装前只读预检：不把候选程序集放进活动目录，先检查包大小/文件数、全部 DLL 的 SHA-256 与签名、
/// 隔离加载并校验 SDK/协议/运行时/能力/平台/内置覆盖规则、依赖完整性与版本冲突。
/// 检查过程使用 collectible 上下文，结束后卸载，不保留插件对象引用。
/// </summary>
internal static class DriverPluginPackageInspector
{
    public static DriverPluginPrecheckResult Inspect(
        string packageDirectory,
        DriverPluginPolicy policy,
        ScadaSettings settings,
        ILogger log)
    {
        var issues = new List<DriverPluginPrecheckIssue>();
        if (string.IsNullOrWhiteSpace(packageDirectory) || !Directory.Exists(packageDirectory))
        {
            issues.Add(new(DriverSdkErrorCodes.PackageInvalid, "插件包目录不存在"));
            return new(false, null, issues);
        }
        var root = Path.GetFullPath(packageDirectory);
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => new FileInfo(path))
            .ToList();
        var maxFiles = Math.Max(1, settings.DriverPluginMaxPackageFiles);
        var maxBytes = Math.Max(1024L, settings.DriverPluginMaxPackageBytes);
        if (files.Count > maxFiles || files.Sum(file => file.Length) > maxBytes)
        {
            issues.Add(new(DriverSdkErrorCodes.PackageTooLarge,
                $"插件包包含 {files.Count} 个文件/{files.Sum(file => file.Length)} 字节，超过上限 {maxFiles} 个/{maxBytes} 字节"));
            return new(false, null, issues);
        }
        var dlls = files.Where(file => file.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase))
            .Select(file => file.FullName)
            .Where(path => !IsHostAssembly(path))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (dlls.Count == 0)
        {
            issues.Add(new(DriverSdkErrorCodes.PackageInvalid, "插件包中没有可加载的第三方 DLL"));
            return new(false, null, issues);
        }

        var signatureVerified = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var dll in dlls)
        {
            var sha = DriverPluginPolicy.FileSha256(dll);
            if (!policy.AllowsFile(sha, out var reason))
                issues.Add(new("driver.sha256_not_allowed", $"{Path.GetFileName(dll)}: {reason}"));
            if (!policy.AllowsSignature(dll, out var verified, out var signatureReason))
                issues.Add(new("driver.signature_invalid", $"{Path.GetFileName(dll)}: {signatureReason}"));
            else
                signatureVerified[dll] = verified;
        }
        if (issues.Count > 0) return new(false, null, issues);

        var context = new PluginLoadContext(root, policy, log);
        try
        {
            var loaded = new List<Assembly>();
            foreach (var dll in dlls)
            {
                try
                {
                    var already = context.Assemblies.FirstOrDefault(x =>
                        string.Equals(x.Location, dll, StringComparison.OrdinalIgnoreCase));
                    loaded.Add(already ?? context.LoadFromAssemblyPath(dll));
                }
                catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or FileNotFoundException)
                {
                    issues.Add(new(DriverSdkErrorCodes.PackageInvalid, $"{Path.GetFileName(dll)} 无法加载：{ex.Message}"));
                }
            }

            var pluginTypes = new List<(Type Type, Assembly Assembly)>();
            foreach (var assembly in loaded)
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException ex)
                {
                    var details = string.Join("; ", ex.LoaderExceptions
                        .Where(x => x is not null).Select(x => x!.Message).Distinct());
                    issues.Add(new(DriverSdkErrorCodes.DependencyMissing, $"解析插件类型失败：{details}"));
                    continue;
                }
                foreach (var type in types)
                {
                    if (!type.IsClass || type.IsAbstract) continue;
                    if (!typeof(IDeviceDriverProvider).IsAssignableFrom(type)
                        && !typeof(IScadaDriverPlugin).IsAssignableFrom(type)) continue;
                    pluginTypes.Add((type, assembly));
                }
            }
            if (issues.Count > 0) return new(false, null, issues);
            if (pluginTypes.Count == 0)
            {
                issues.Add(new(DriverSdkErrorCodes.PackageInvalid, "插件包中未找到 IScadaDriverPlugin 或 IDeviceDriverProvider 实现"));
                return new(false, null, issues);
            }
            if (pluginTypes.Count > 1)
            {
                issues.Add(new(DriverSdkErrorCodes.PackageMultiplePlugins,
                    $"插件包中存在多个入口类型：{string.Join(", ", pluginTypes.Select(x => x.Type.FullName))}"));
                return new(false, null, issues);
            }

            var (pluginType, mainAssembly) = pluginTypes[0];
            if (pluginType.GetConstructor(Type.EmptyTypes) is null)
            {
                issues.Add(new("driver.constructor_missing", $"{pluginType.FullName} 缺少公开无参构造器"));
                return new(false, null, issues);
            }
            object instance;
            try { instance = Activator.CreateInstance(pluginType)!; }
            catch (Exception ex) when (ex is TargetInvocationException or MissingMethodException or TypeInitializationException)
            {
                issues.Add(new(DriverSdkErrorCodes.PackageInvalid, $"创建插件入口失败：{ex.GetBaseException().Message}"));
                return new(false, null, issues);
            }

            string pluginId;
            string version;
            string protocolText;
            int sdkVersion;
            int protocolVersion;
            string minimumRuntime;
            DriverCapabilities capabilities;
            if (instance is IScadaDriverPlugin sdkPlugin)
            {
                var violations = DriverSdkValidation.ValidatePlugin(sdkPlugin);
                issues.AddRange(violations.Select(v => new DriverPluginPrecheckIssue(v.Code, v.Message)));
                pluginId = sdkPlugin.PluginId;
                version = sdkPlugin.Version;
                protocolText = sdkPlugin.Protocol;
                sdkVersion = sdkPlugin.SdkVersion;
                protocolVersion = sdkPlugin.ProtocolVersion;
                minimumRuntime = sdkPlugin.MinimumRuntimeVersion;
                capabilities = sdkPlugin.Capabilities ?? DriverCapabilities.Default;
            }
            else
            {
                var provider = (IDeviceDriverProvider)instance;
                capabilities = provider.Capabilities ?? DriverCapabilities.Default;
                var violations = DriverCapabilityCatalog.Validate(capabilities);
                issues.AddRange(violations.Select(v => new DriverPluginPrecheckIssue(v.Code, v.Message)));
                pluginId = provider.PluginId;
                version = provider.Version;
                protocolText = provider.Protocol.ToString();
                sdkVersion = provider.SdkVersion;
                protocolVersion = provider.ProtocolVersion;
                minimumRuntime = provider.MinimumRuntimeVersion;
            }
            if (issues.Count > 0) return new(false, null, issues);
            if (!Enum.TryParse<ProtocolType>(protocolText, ignoreCase: true, out var protocol)
                || !Enum.IsDefined(protocol))
            {
                issues.Add(new(DriverSdkErrorCodes.ProtocolInvalid, $"协议标识无效：{protocolText}"));
                return new(false, null, issues);
            }
            if (!policy.AllowsProtocol(protocol, out var protocolReason))
            {
                issues.Add(new("driver.protocol_override_required", protocolReason ?? "覆盖内置协议未显式声明"));
                return new(false, null, issues);
            }
            if (!capabilities.SupportsCurrentPlatform)
            {
                var supportedPlatforms = string.Join("/", capabilities.SupportedPlatforms);
                issues.Add(new("driver.platform_unsupported",
                    $"插件声明的支持平台为 {supportedPlatforms}，当前平台 {DriverCapabilities.CurrentPlatform} 不受支持"));
                return new(false, null, issues);
            }

            var dependencies = ReadDependencies(mainAssembly, root, issues, validateHostVersions: true);
            if (issues.Count > 0) return new(false, null, issues);
            var mainPath = string.IsNullOrWhiteSpace(mainAssembly.Location)
                ? dlls[0]
                : mainAssembly.Location;
            var mainSha = DriverPluginPolicy.FileSha256(mainPath);
            var verifiedMain = signatureVerified.GetValueOrDefault(mainPath);
            var info = new DriverPluginPackageInfo(
                pluginId, version, protocol, root, Path.GetFileName(mainPath), mainSha, verifiedMain,
                sdkVersion, protocolVersion, minimumRuntime, capabilities, dependencies);
            return new(true, info, issues);
        }
        finally
        {
            context.Unload();
        }
    }

    internal static IReadOnlyList<DriverPluginDependency> ReadDependencies(
        Assembly mainAssembly,
        string packageDirectory,
        List<DriverPluginPrecheckIssue>? issues = null,
        bool validateHostVersions = false)
    {
        var dependencies = new List<DriverPluginDependency>();
        foreach (var reference in mainAssembly.GetReferencedAssemblies())
        {
            var name = reference.Name;
            if (string.IsNullOrWhiteSpace(name) || IsFramework(name)) continue;
            var version = reference.Version?.ToString() ?? "";
            var hostPath = Path.Combine(AppContext.BaseDirectory, name + ".dll");
            if (File.Exists(hostPath))
            {
                if (validateHostVersions && reference.Version is not null)
                {
                    try
                    {
                        var hostVersion = AssemblyName.GetAssemblyName(hostPath).Version;
                        if (hostVersion is not null && reference.Version > hostVersion)
                            issues?.Add(new(DriverSdkErrorCodes.DependencyVersionConflict,
                                $"依赖 {name} 要求版本 {reference.Version}，宿主持有版本 {hostVersion}"));
                    }
                    catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or IOException)
                    {
                        issues?.Add(new(DriverSdkErrorCodes.DependencyVersionConflict,
                            $"无法读取宿主依赖 {name} 版本：{ex.Message}"));
                    }
                }
                dependencies.Add(new(name, version, null, true));
                continue;
            }
            var localPath = Path.Combine(packageDirectory, name + ".dll");
            if (!File.Exists(localPath))
            {
                issues?.Add(new(DriverSdkErrorCodes.DependencyMissing,
                    $"缺少依赖程序集 {name} {version}（需与插件 DLL 放在同一目录并列入允许列表）"));
                dependencies.Add(new(name, version, null, false));
                continue;
            }
            dependencies.Add(new(name, version, DriverPluginPolicy.FileSha256(localPath), false));
        }
        return dependencies;
    }

    internal static bool IsHostAssembly(string path) =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, Path.GetFileName(path)));

    private static bool IsFramework(string name) =>
        name is "mscorlib" or "netstandard" or "System" or "Scada.Core"
        || name.StartsWith("System.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.Win32", StringComparison.Ordinal);
}
