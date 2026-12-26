using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Collector.Drivers;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Protocols;
using Scada.Tests;

namespace Scada.Collector.Tests;

/// <summary>
/// P1-10 驱动插件生命周期：安装预检、依赖冲突、签名验证、热加载/安全卸载、版本回滚、
/// 运行资源配额、异常自动隔离与诊断/能力矩阵快照。
/// </summary>
public sealed class DriverSdkLifecycleTests
{
    [Fact]
    public void PrecheckReportsCompatibilityHashSignatureAndMissingDependency()
    {
        using var dependency = BuildDependency("PluginDep", "1.0.0");
        using var package = BuildPackage("Precheck", "precheck.plugin", "1.0.0", "Iec61850", dependency: dependency);
        var root = TempRoot();

        var wrongHash = Catalog(root, new ScadaSettings
        {
            DriverPluginRoot = root,
            DriverPluginAllowSha256 = [new string('A', 64)]
        });
        var hashResult = wrongHash.PrecheckPackage(package.PackageDir);
        Assert.False(hashResult.Ok);
        Assert.Contains("driver.sha256_not_allowed", hashResult.Codes);

        using var rsa = RSA.Create(2048);
        var publicKey = rsa.ExportSubjectPublicKeyInfoPem();
        var unsigned = Catalog(root, new ScadaSettings
        {
            DriverPluginRoot = root,
            DriverPluginAllowSha256 = package.AllHashes.ToArray(),
            DriverPluginRequireSignature = true,
            DriverPluginTrustedPublicKeys = [publicKey]
        });
        var unsignedResult = unsigned.PrecheckPackage(package.PackageDir);
        Assert.False(unsignedResult.Ok);
        Assert.Contains("driver.signature_invalid", unsignedResult.Codes);

        package.SignAll(rsa);
        var signed = Catalog(root, new ScadaSettings
        {
            DriverPluginRoot = root,
            DriverPluginAllowSha256 = package.AllHashes.ToArray(),
            DriverPluginRequireSignature = true,
            DriverPluginTrustedPublicKeys = [publicKey]
        });
        var signedResult = signed.PrecheckPackage(package.PackageDir);
        Assert.True(signedResult.Ok, string.Join("；", signedResult.Issues.Select(x => x.Message)));
        Assert.NotNull(signedResult.Package);
        Assert.True(signedResult.Package!.SignatureVerified);
        Assert.Equal(ProtocolType.Iec61850, signedResult.Package.Protocol);
        Assert.NotEmpty(signedResult.Package.Capabilities.SupportedDataTypes);
        Assert.Contains(signedResult.Package.Dependencies, x => x.Name == "PluginDep" && !x.IsHostProvided);

        using var unsupported = BuildPackage("WrongSdk", "wrong.sdk", "1.0.0", "Iec61850", sdkVersion: 2);
        var unsupportedResult = Catalog(TempRoot(), new ScadaSettings
        {
            DriverPluginAllowSha256 = unsupported.AllHashes.ToArray()
        }).PrecheckPackage(unsupported.PackageDir);
        Assert.False(unsupportedResult.Ok);
        Assert.Contains(DriverSdkErrorCodes.SdkVersionUnsupported, unsupportedResult.Codes);

        using var missingDep = BuildPackage("MissingDep", "missing.dep", "1.0.0", "Iec61850",
            dependency: dependency, includeDependency: false);
        var missingRoot = TempRoot();
        var missingResult = Catalog(missingRoot, new ScadaSettings
        {
            DriverPluginRoot = missingRoot,
            DriverPluginAllowSha256 = missingDep.AllHashes.ToArray()
        }).PrecheckPackage(missingDep.PackageDir);
        Assert.False(missingResult.Ok);
        Assert.Contains(DriverSdkErrorCodes.DependencyMissing, missingResult.Codes);
    }

    [Fact]
    public async Task InstallUpgradeRollbackHotUnloadAndDiagnosticsKeepVersionAndCapabilityMatrix()
    {
        var root = TempRoot();
        using var v1 = BuildPackage("LifecycleV1", "lifecycle.plugin", "1.0.0", "Iec61850");
        using var v2 = BuildPackage("LifecycleV2", "lifecycle.plugin", "2.0.0", "Iec61850");
        var settings = new ScadaSettings
        {
            DriverPluginRoot = root,
            DriverPluginAllowSha256 = [.. v1.AllHashes, .. v2.AllHashes]
        };
        var catalog = Catalog(root, settings);
        var changed = 0;
        catalog.Changed += () => Interlocked.Increment(ref changed);

        var installed = catalog.InstallPackage(v1.PackageDir);
        Assert.True(installed.Ok, installed.Message);
        Assert.Equal("1.0.0", installed.ActiveVersion);
        var snapshot = catalog.Snapshot([]);
        var registration = Assert.Single(snapshot.Drivers);
        Assert.Equal("1.0.0", registration.Version);
        Assert.Equal("lifecycle.plugin", registration.PluginId);
        Assert.True(registration.IsPlugin);
        Assert.NotNull(registration.Capabilities);
        Assert.Empty(registration.Dependencies!);
        Assert.Single(catalog.Snapshot([]).Lifecycle!.Single().InstalledVersions);
        Assert.True(catalog.TryCreate(ProtocolType.Iec61850, out var v1Driver, out _));

        var upgraded = catalog.UpgradePackage(v2.PackageDir);
        Assert.True(upgraded.Ok, upgraded.Message);
        Assert.Equal("2.0.0", upgraded.ActiveVersion);
        Assert.Equal("1.0.0", upgraded.PreviousVersion);
        Assert.Equal("2.0.0", catalog.Snapshot([]).Drivers.Single().Version);
        Assert.True(catalog.PendingUnloadContexts > 0); // 旧实例仍持有 1.0.0 上下文
        Assert.True(changed >= 2);
        await v1Driver!.DisposeAsync();
        Assert.Equal(0, catalog.PendingUnloadContexts);

        var rolled = catalog.RollbackPlugin("lifecycle.plugin");
        Assert.True(rolled.Ok, rolled.Message);
        Assert.Equal("1.0.0", rolled.ActiveVersion);
        Assert.Equal("2.0.0", rolled.PreviousVersion);
        Assert.Equal("1.0.0", catalog.Snapshot([]).Drivers.Single().Version);
        Assert.True(catalog.TryCreate(ProtocolType.Iec61850, out var activeDriver, out _));

        var unloaded = catalog.UnloadPlugin("lifecycle.plugin");
        Assert.True(unloaded.Ok, unloaded.Message);
        Assert.False(catalog.HasPlugin(ProtocolType.Iec61850));
        Assert.True(catalog.PendingUnloadContexts > 0);
        await activeDriver!.DisposeAsync();
        Assert.Equal(0, catalog.PendingUnloadContexts);
        Assert.False(catalog.TryCreate(ProtocolType.Iec61850, out _, out _));

        var activated = catalog.ActivatePlugin("lifecycle.plugin");
        Assert.True(activated.Ok, activated.Message);
        Assert.True(catalog.HasPlugin(ProtocolType.Iec61850));
        Assert.True(catalog.TryCreate(ProtocolType.Iec61850, out var reactivated, out _));
        var runtime = catalog.Snapshot([]).Drivers.Single().Runtime;
        Assert.NotNull(runtime);
        Assert.Equal("lifecycle.plugin", runtime!.PluginId);
        Assert.Equal(1, runtime.ActiveLeases);
        await reactivated!.DisposeAsync();
    }

    [Fact]
    public void DependencyVersionConflictIsRejectedBeforeInstallingSecondPlugin()
    {
        var root = TempRoot();
        using var dep1 = BuildDependency("PluginDep", "1.0.0");
        using var dep2 = BuildDependency("PluginDep", "2.0.0");
        using var first = BuildPackage("DepFirst", "dep.first", "1.0.0", "Iec61850", dependency: dep1);
        using var second = BuildPackage("DepSecond", "dep.second", "1.0.0", "ModbusTcp", dependency: dep2);
        var settings = new ScadaSettings
        {
            DriverPluginRoot = root,
            DriverPluginAllowSha256 = [.. first.AllHashes, .. second.AllHashes],
            DriverPluginOverrideProtocols = ["ModbusTcp"]
        };
        var catalog = Catalog(root, settings);
        var installed = catalog.InstallPackage(first.PackageDir);
        Assert.True(installed.Ok, installed.Message);

        var precheck = catalog.PrecheckPackage(second.PackageDir);
        Assert.False(precheck.Ok);
        Assert.Contains(DriverSdkErrorCodes.DependencyConflict, precheck.Codes);
        var rejected = catalog.InstallPackage(second.PackageDir);
        Assert.False(rejected.Ok);
        Assert.Contains(DriverSdkErrorCodes.DependencyConflict, rejected.Precheck!.Codes);
        Assert.False(catalog.HasPlugin(ProtocolType.ModbusTcp));
        Assert.Equal("dep.first", catalog.Snapshot([]).Drivers.Single().PluginId);
    }

    [Fact]
    public async Task RuntimeGuardEnforcesQuotaAndQuarantinesRepeatedPluginExceptions()
    {
        var clock = new MutableTimeProvider();
        var quota = new DriverPluginResourceQuota(
            MaxConcurrentOperations: 1,
            MaxOperationsPerSecond: 2,
            FailureThreshold: 2,
            QuarantineMs: 1000);
        var plugin = new RuntimePlugin();
        var guard = new DriverPluginRuntimeGuard("runtime.plugin", "1.0.0", ProtocolType.Iec61850, quota, clock);
        var adapter = new ScadaDriverPluginAdapter(plugin,
            new DriverHostContext(new PlainCredentials(), new NoopLogger()), guard);
        var device = Device();
        var plan = new ReadPlan { DeviceId = 1, Tags = [Tag(1)] };

        await adapter.ConnectAsync(device);
        await adapter.ReadAsync(device, plan);
        var quotaFailure = await Assert.ThrowsAsync<DriverSdkException>(() => adapter.ReadAsync(device, plan));
        Assert.Equal(DriverSdkErrorCodes.QuotaExceeded, quotaFailure.Code);
        Assert.True(quotaFailure.Retryable);
        Assert.Equal(1, plugin.ReadCalls);
        clock.Advance(TimeSpan.FromMilliseconds(600));
        await adapter.ReadAsync(device, plan);
        Assert.Equal(2, plugin.ReadCalls);
        var quotaDiagnostics = guard.Snapshot(0);
        Assert.Equal(3, quotaDiagnostics.Calls);
        Assert.Equal(1, quotaDiagnostics.QuotaRejections);

        var quarantineClock = new MutableTimeProvider();
        var failing = new RuntimePlugin { FailReads = true };
        var qguard = new DriverPluginRuntimeGuard("quarantine.plugin", "1.0.0", ProtocolType.Iec61850,
            new DriverPluginResourceQuota(MaxConcurrentOperations: 1, MaxOperationsPerSecond: 0,
                FailureThreshold: 2, QuarantineMs: 1000), quarantineClock);
        var failingAdapter = new ScadaDriverPluginAdapter(failing,
            new DriverHostContext(new PlainCredentials(), new NoopLogger()), qguard);
        await failingAdapter.ConnectAsync(device);
        await Assert.ThrowsAsync<InvalidOperationException>(() => failingAdapter.ReadAsync(device, plan));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failingAdapter.ReadAsync(device, plan));
        var quarantined = await Assert.ThrowsAsync<DriverSdkException>(() => failingAdapter.ReadAsync(device, plan));
        Assert.Equal(DriverSdkErrorCodes.PluginQuarantined, quarantined.Code);
        Assert.Equal(2, failing.ReadCalls);
        Assert.True(qguard.Snapshot(0).Quarantined);
        Assert.Equal(1, qguard.Snapshot(0).QuarantineRejections);

        failing.FailReads = false;
        quarantineClock.Advance(TimeSpan.FromMilliseconds(1100));
        var recovered = await failingAdapter.ReadAsync(device, plan);
        Assert.Equal(TagQuality.Good, Assert.Single(recovered).Quality);
        Assert.False(qguard.Snapshot(0).Quarantined);
        await adapter.DisposeAsync();
        await failingAdapter.DisposeAsync();
    }

    private static DriverPluginCatalog Catalog(string root, ScadaSettings settings) =>
        new(Options.Create(settings), new PlainCredentials(), NullLogger<DriverPluginCatalog>.Instance);

    private static string TempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "scada-plugin-lifecycle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        TempCleanup.Track(root);
        return root;
    }

    private static Device Device() => new()
    {
        Id = 1, Name = "plugin-lifecycle-device", Protocol = ProtocolType.Iec61850,
        Host = "127.0.0.1", Port = 102, TimeoutMs = 500, ByteOrder = ByteOrder.ABCD
    };

    private static Tag Tag(int id) => new()
    {
        Id = id, Name = $"T{id}", Address = 10, DataType = TagDataType.UInt16, Area = TagArea.HoldingRegister
    };

    private sealed class PlainCredentials : IDeviceCredentials
    {
        public string Protect(string password) => password;
        public string Unprotect(string protectedPassword) => protectedPassword;
    }

    private sealed class NoopLogger : IDriverLogger
    {
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warn(string message, Exception? exception = null) { }
        public void Error(string message, Exception? exception = null) { }
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class RuntimePlugin : IScadaDriverPlugin
    {
        private int _readCalls;
        public string PluginId => "runtime.plugin";
        public string Version => "1.0.0";
        public string Protocol => "Iec61850";
        public bool FailReads { get; set; }
        public int ReadCalls => Volatile.Read(ref _readCalls);
        public DriverCapabilities Capabilities { get; } = new()
        {
            MaxAddressRange = 1024, MaxBatchPoints = 4, MaxBatchSize = 4, MaxConcurrency = 1,
            ConnectTimeoutMs = 500, ReadTimeoutMs = 500, WriteTimeoutMs = 500,
            SupportedDataTypes = DriverCapabilities.DefaultDataTypes,
            SupportedByteOrders = DriverCapabilities.DefaultByteOrders
        };

        public Task<DriverConnection> ConnectAsync(DriverConnectionOptions options, CancellationToken cancellationToken) =>
            Task.FromResult(new DriverConnection("runtime-connection"));
        public Task<ReadResult> ReadAsync(IReadOnlyList<ReadRequest> requests, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _readCalls);
            if (FailReads) throw new InvalidOperationException("插件模拟读数异常");
            return Task.FromResult(ReadResult.Ok(requests.Select(r => new DriverReadValue(r.TagId, 1.0, TagQuality.Good, RequestId: r.RequestId)).ToArray()));
        }
        public Task<WriteResult> WriteAsync(IReadOnlyList<WriteRequest> requests, CancellationToken cancellationToken) =>
            Task.FromResult(WriteResult.Ok(requests.Select(r => new DriverWriteValue(r.TagId, true, RequestId: r.RequestId)).ToArray()));
    }

    private sealed class DependencyBuild : IDisposable
    {
        public required string Workspace { get; init; }
        public required string ProjectPath { get; init; }
        public required string DllPath { get; init; }
        public required string Sha256 { get; init; }
        public void Dispose()
        {
            try { Directory.Delete(Workspace, recursive: true); } catch { }
        }
    }

    private static DependencyBuild BuildDependency(string name, string version)
    {
        var workspace = Path.Combine(Path.GetTempPath(), "scada-plugin-dep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        TempCleanup.Track(workspace);
        File.WriteAllText(Path.Combine(workspace, $"{name}.cs"), "public abstract class DepBase { }");
        File.WriteAllText(Path.Combine(workspace, $"{name}.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>{name}</AssemblyName>
                <Version>{version}</Version>
                <AssemblyVersion>{version}.0</AssemblyVersion>
                <FileVersion>{version}.0</FileVersion>
              </PropertyGroup>
            </Project>
            """);
        Build(workspace, "out");
        var dll = Path.Combine(workspace, "out", name + ".dll");
        return new DependencyBuild
        {
            Workspace = workspace,
            ProjectPath = Path.Combine(workspace, name + ".csproj"),
            DllPath = dll,
            Sha256 = DriverPluginPolicy.FileSha256(dll)
        };
    }

    private sealed class BuiltPackage : IDisposable
    {
        public required string Workspace { get; init; }
        public required string PackageDir { get; init; }
        public required string MainAssemblyName { get; init; }
        public required string MainSha256 { get; init; }
        public required IReadOnlyList<string> AllHashes { get; init; }
        public void SignAll(RSA rsa)
        {
            foreach (var dll in Directory.EnumerateFiles(PackageDir, "*.dll", SearchOption.TopDirectoryOnly))
                File.WriteAllText(dll + ".sig", Convert.ToBase64String(
                    rsa.SignData(File.ReadAllBytes(dll), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
        }
        public void Dispose()
        {
            try { Directory.Delete(Workspace, recursive: true); } catch { }
        }
    }

    private static BuiltPackage BuildPackage(
        string assemblyName, string pluginId, string version, string protocol,
        int sdkVersion = 1, DependencyBuild? dependency = null, bool includeDependency = true)
    {
        var workspace = Path.Combine(Path.GetTempPath(), "scada-plugin-package-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(workspace, "src");
        var outDir = Path.Combine(workspace, "out");
        var packageDir = Path.Combine(workspace, "package");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(packageDir);
        TempCleanup.Track(workspace);
        var core = Path.Combine(AppContext.BaseDirectory, "Scada.Core.dll");
        var baseList = dependency is null ? " : IScadaDriverPlugin" : " : DepBase, IScadaDriverPlugin";
        var depReference = dependency is null ? "" : $"""
              <ItemGroup>
                <ProjectReference Include="{dependency.ProjectPath}" />
              </ItemGroup>
            """;
        File.WriteAllText(Path.Combine(source, "Plugin.cs"), $$"""
            using Scada.Core.Interfaces;
            using Scada.Core.Models;

            public sealed class Plugin{{baseList}}
            {
                public string PluginId => "{{pluginId}}";
                public string Version => "{{version}}";
                public string Protocol => "{{protocol}}";
                public int SdkVersion => {{sdkVersion}};
                public DriverCapabilities Capabilities { get; } = new()
                {
                    MaxAddressRange = 1024,
                    MaxReadRegisters = 16,
                    MaxReadBits = 16,
                    MaxReadBytes = 16,
                    MaxReadTags = 16,
                    MaxBatchPoints = 4,
                    MaxBatchSize = 4,
                    MaxConcurrency = 1,
                    ConnectTimeoutMs = 1000,
                    ReadTimeoutMs = 1000,
                    WriteTimeoutMs = 1000,
                    RecommendedScanPeriodMs = 1000
                };
                public Task<DriverConnection> ConnectAsync(DriverConnectionOptions options, CancellationToken cancellationToken) =>
                    Task.FromResult(new DriverConnection("lifecycle-test"));
                public Task<ReadResult> ReadAsync(IReadOnlyList<ReadRequest> requests, CancellationToken cancellationToken) =>
                    Task.FromResult(ReadResult.Ok(requests.Select(r => new DriverReadValue(r.TagId, 1.0, RequestId: r.RequestId)).ToArray()));
                public Task<WriteResult> WriteAsync(IReadOnlyList<WriteRequest> requests, CancellationToken cancellationToken) =>
                    Task.FromResult(WriteResult.Ok(requests.Select(r => new DriverWriteValue(r.TagId, true, RequestId: r.RequestId)).ToArray()));
            }
            """);
        File.WriteAllText(Path.Combine(source, $"{assemblyName}.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <AssemblyName>{assemblyName}</AssemblyName>
                <Version>{version}</Version>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="Scada.Core">
                  <HintPath>{core}</HintPath>
                  <Private>false</Private>
                </Reference>
              </ItemGroup>
              {depReference}
            </Project>
            """);
        Build(source, "../out");
        var mainDll = Path.Combine(outDir, assemblyName + ".dll");
        File.Copy(mainDll, Path.Combine(packageDir, assemblyName + ".dll"), overwrite: true);
        if (dependency is not null && includeDependency)
            File.Copy(dependency.DllPath, Path.Combine(packageDir, Path.GetFileName(dependency.DllPath)), overwrite: true);
        var hashes = Directory.EnumerateFiles(packageDir, "*.dll", SearchOption.TopDirectoryOnly)
            .Select(DriverPluginPolicy.FileSha256).ToArray();
        return new BuiltPackage
        {
            Workspace = workspace,
            PackageDir = packageDir,
            MainAssemblyName = assemblyName,
            MainSha256 = DriverPluginPolicy.FileSha256(mainDll),
            AllHashes = hashes
        };
    }

    private static void Build(string workingDirectory, string output)
    {
        var start = new ProcessStartInfo("dotnet", $"build -c Release -o {output} --nologo")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动插件编译进程");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"编译测试插件失败：\n{stdout}\n{stderr}");
    }
}
