using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Collector.Drivers;
using Scada.Core;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Core.Protocols;
using Scada.Protocols;
using Scada.Tests;

namespace Scada.Collector.Tests;

public sealed class DriverSdkPluginTests
{
    [Fact]
    public void SdkValidationEnforcesVersionRuntimeCapabilitiesTimeoutsReconnectBatchAndConcurrency()
    {
        var plugin = new ValidationPlugin();
        Assert.Empty(DriverSdkValidation.ValidatePlugin(plugin));

        Assert.Equal(DriverSdkErrorCodes.SdkVersionUnsupported,
            DriverSdkValidation.ValidatePlugin(plugin with { SdkVersion = 2 }).Single().Code);
        Assert.Equal(DriverSdkErrorCodes.ProtocolVersionUnsupported,
            DriverSdkValidation.ValidatePlugin(plugin with { ProtocolVersion = 2 }).Single().Code);
        Assert.Equal(DriverSdkErrorCodes.RuntimeVersionUnsupported,
            DriverSdkValidation.ValidatePlugin(plugin with { MinimumRuntimeVersion = "9999.1" }).Single().Code);
        Assert.Equal(DriverSdkErrorCodes.ProtocolInvalid,
            DriverSdkValidation.ValidatePlugin(plugin with { Protocol = "not-a-protocol" }).Single().Code);

        Assert.Equal(DriverSdkErrorCodes.ConcurrencyInvalid,
            DriverSdkValidation.ValidateCapabilities(Capabilities() with { MaxConcurrency = 0 }).Single().Code);
        Assert.Equal(DriverSdkErrorCodes.BatchInvalid,
            DriverSdkValidation.ValidateCapabilities(Capabilities() with { MaxBatchSize = 0 }).Single().Code);
        Assert.Equal(DriverSdkErrorCodes.TimeoutInvalid,
            DriverSdkValidation.ValidateCapabilities(Capabilities() with { ReadTimeoutMs = 0 }).Single().Code);
        Assert.Equal(DriverSdkErrorCodes.ReconnectInvalid,
            DriverSdkValidation.ValidateCapabilities(Capabilities() with
            {
                Reconnect = new DriverReconnectPolicy { InitialDelayMs = 1000, MaxDelayMs = 100 }
            }).Single().Code);
        Assert.Equal(DriverSdkErrorCodes.CapabilityInvalid,
            DriverSdkValidation.ValidateCapabilities(Capabilities() with { SupportedDataTypes = [] }).Single().Code);
        Assert.Equal(DriverSdkErrorCodes.CapabilityInvalid,
            DriverSdkValidation.ValidateCapabilities(Capabilities() with { SupportedPlatforms = null! }).Single().Code);
        Assert.Equal(DriverSdkErrorCodes.CapabilityInvalid,
            DriverSdkValidation.ValidateCapabilities(Capabilities() with { SupportedDataTypes = null! }).Single().Code);
        Assert.Equal(DriverSdkErrorCodes.CapabilityInvalid,
            DriverSdkValidation.ValidateCapabilities(Capabilities() with { SupportedByteOrders = null! }).Single().Code);
        Assert.Equal(DriverSdkErrorCodes.CapabilityInvalid,
            DriverSdkValidation.ValidatePlugin(plugin with { Capabilities = null! }).Single().Code);

        Assert.Equal(DriverSdkErrorCodes.AddressInvalid,
            DriverDataMapper.ValidateAddress(1, -1, null, Capabilities())?.Code);
        Assert.Equal(DriverSdkErrorCodes.DataTypeUnsupported,
            DriverDataMapper.ValidateReadRequest(new ReadRequest(1, 10, TagDataType.String), Capabilities())?.Code);
        Assert.Equal(DriverSdkErrorCodes.ByteOrderInvalid,
            DriverDataMapper.ValidateReadRequest(new ReadRequest(1, 10, TagDataType.UInt16, (ByteOrder)99), Capabilities())?.Code);
        Assert.Equal(TagQuality.Uncertain, DriverDataMapper.NormalizeQuality(TagQuality.Uncertain));
        Assert.Equal(TagQuality.Bad, DriverDataMapper.NormalizeQuality((TagQuality)99));

        var wire = DriverDataMapper.EncodeRegister(0x1234, TagDataType.UInt16, ByteOrder.BADC);
        Assert.Equal(new byte[] { 0x34, 0x12 }, wire);
        Assert.Equal(0x1234, DriverDataMapper.DecodeRegister(wire, 0, TagDataType.UInt16, ByteOrder.BADC));
    }

    [Fact]
    public void CatalogLoadsSdkPluginAndVerifiesSha256AndRsaSignature()
    {
        var compiled = CompileSdkPlugin("SdkSignedPlugin", "sdk.signed", "Iec61850");
        try
        {
            using var rsa = RSA.Create(2048);
            var publicKey = rsa.ExportSubjectPublicKeyInfoPem();
            SignPlugin(compiled.AssemblyPath, rsa);

            var unsignedCatalog = Catalog(new ScadaSettings
            {
                DriverPluginRoot = compiled.Root,
                DriverPluginAllowSha256 = [compiled.Sha256]
            });
            Assert.True(unsignedCatalog.HasPlugin(ProtocolType.Iec61850));
            var unsignedRegistration = Assert.Single(unsignedCatalog.Snapshot([]).Drivers);
            Assert.Equal("sdk.signed", unsignedRegistration.PluginId);
            Assert.Equal(DriverSdkContract.CurrentSdkVersion, unsignedRegistration.SdkVersion);
            Assert.Equal(DriverSdkContract.CurrentProtocolVersion, unsignedRegistration.ProtocolVersion);
            Assert.Equal(DriverSdkContract.MinimumRuntimeVersion, unsignedRegistration.MinimumRuntimeVersion);
            Assert.Equal(compiled.Sha256, unsignedRegistration.Sha256);
            Assert.False(unsignedRegistration.SignatureVerified);
            Assert.True(unsignedCatalog.TryCreate(ProtocolType.Iec61850, out var driver, out var provider));
            Assert.IsType<ScadaDriverPluginAdapter>(driver);
            Assert.Equal("sdk.signed", provider);

            var signedCatalog = Catalog(new ScadaSettings
            {
                DriverPluginRoot = compiled.Root,
                DriverPluginAllowSha256 = [compiled.Sha256],
                DriverPluginRequireSignature = true,
                DriverPluginTrustedPublicKeys = [publicKey]
            });
            Assert.True(signedCatalog.HasPlugin(ProtocolType.Iec61850));
            Assert.True(Assert.Single(signedCatalog.Snapshot([]).Drivers).SignatureVerified);

            File.WriteAllText(compiled.AssemblyPath + ".sig", Convert.ToBase64String(new byte[256]));
            var tampered = Catalog(new ScadaSettings
            {
                DriverPluginRoot = compiled.Root,
                DriverPluginAllowSha256 = [compiled.Sha256],
                DriverPluginTrustedPublicKeys = [publicKey]
            });
            Assert.False(tampered.HasPlugin(ProtocolType.Iec61850));
            var failure = Assert.Single(tampered.Snapshot([]).Failures);
            Assert.Equal("driver.signature_invalid", failure.Code);
            Assert.Contains("签名", failure.Reason);

            File.Delete(compiled.AssemblyPath + ".sig");
            var missing = Catalog(new ScadaSettings
            {
                DriverPluginRoot = compiled.Root,
                DriverPluginAllowSha256 = [compiled.Sha256],
                DriverPluginRequireSignature = true,
                DriverPluginTrustedPublicKeys = [publicKey]
            });
            Assert.False(missing.HasPlugin(ProtocolType.Iec61850));
            Assert.Contains("签名", Assert.Single(missing.Snapshot([]).Failures).Reason);
        }
        finally
        {
            try { Directory.Delete(compiled.Workspace, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CatalogRejectsSdkPluginWithUnsupportedSdkVersion()
    {
        var compiled = CompileSdkPlugin("SdkWrongVersion", "sdk.old", "Iec61850", sdkVersion: 2);
        try
        {
            var catalog = Catalog(new ScadaSettings
            {
                DriverPluginRoot = compiled.Root,
                DriverPluginAllowSha256 = [compiled.Sha256]
            });
            Assert.False(catalog.HasPlugin(ProtocolType.Iec61850));
            var failure = Assert.Single(catalog.Snapshot([]).Failures);
            Assert.Equal(DriverSdkErrorCodes.SdkVersionUnsupported, failure.Code);
            Assert.Contains("SDK", failure.Reason);
        }
        finally
        {
            try { Directory.Delete(compiled.Workspace, recursive: true); } catch { }
        }
    }

    private static DriverCapabilities Capabilities() => new()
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
        RecommendedScanPeriodMs = 1000,
        SupportedDataTypes = DriverCapabilities.DefaultDataTypes,
        SupportedByteOrders = DriverCapabilities.DefaultByteOrders
    };

    private static DriverPluginCatalog Catalog(ScadaSettings settings) =>
        new(Options.Create(settings), new PlainCredentials(), NullLogger<DriverPluginCatalog>.Instance);

    private static void SignPlugin(string assemblyPath, RSA rsa)
    {
        var signature = rsa.SignData(File.ReadAllBytes(assemblyPath), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        File.WriteAllText(assemblyPath + ".sig", Convert.ToBase64String(signature));
    }

    private static CompiledSdkPlugin CompileSdkPlugin(string assemblyName, string pluginId, string protocol, int sdkVersion = 1)
    {
        var workspace = Path.Combine(Path.GetTempPath(), "scada-sdk-plugin-tests", $"{assemblyName}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        TempCleanup.Track(workspace);
        var root = Path.Combine(workspace, "plugins");
        var source = Path.Combine(workspace, "src");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(source);
        var core = Path.Combine(AppContext.BaseDirectory, "Scada.Core.dll");
        File.WriteAllText(Path.Combine(source, "Plugin.cs"), $$"""
            using Scada.Core.Interfaces;
            using Scada.Core.Models;

            public sealed class SdkPlugin : IScadaDriverPlugin
            {
                public string PluginId => "{{pluginId}}";
                public string Version => "1.0.0";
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
                    RecommendedScanPeriodMs = 1000,
                    SupportsText = true
                };
                public Task<DriverConnection> ConnectAsync(DriverConnectionOptions options, CancellationToken cancellationToken) =>
                    Task.FromResult(new DriverConnection("sdk-test"));
                public Task<ReadResult> ReadAsync(IReadOnlyList<ReadRequest> requests, CancellationToken cancellationToken) =>
                    Task.FromResult(ReadResult.Ok(requests.Select(r => new DriverReadValue(r.TagId, r.TagId + 1.0, RequestId: r.RequestId)).ToArray()));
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
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="Scada.Core">
                  <HintPath>{core}</HintPath>
                  <Private>false</Private>
                </Reference>
              </ItemGroup>
            </Project>
            """);
        var start = new ProcessStartInfo("dotnet", "build -c Release -o ../out --nologo")
        {
            WorkingDirectory = source, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动插件编译进程");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"编译 SDK 测试插件失败：\n{stdout}\n{stderr}");
        var assemblyPath = Path.Combine(root, assemblyName + ".dll");
        File.Copy(Path.Combine(workspace, "out", assemblyName + ".dll"), assemblyPath);
        return new CompiledSdkPlugin(workspace, root, assemblyPath, DriverPluginPolicy.FileSha256(assemblyPath));
    }

    private sealed record CompiledSdkPlugin(string Workspace, string Root, string AssemblyPath, string Sha256);

    private sealed record ValidationPlugin : IScadaDriverPlugin
    {
        public string PluginId { get; init; } = "validation.plugin";
        public string Version { get; init; } = "1.0.0";
        public string Protocol { get; init; } = "Iec61850";
        public DriverCapabilities Capabilities { get; init; } = Capabilities();
        public int SdkVersion { get; init; } = DriverSdkContract.CurrentSdkVersion;
        public int ProtocolVersion { get; init; } = DriverSdkContract.CurrentProtocolVersion;
        public string MinimumRuntimeVersion { get; init; } = DriverSdkContract.MinimumRuntimeVersion;
        public Task<DriverConnection> ConnectAsync(DriverConnectionOptions options, CancellationToken cancellationToken) =>
            Task.FromResult(new DriverConnection());
        public Task<ReadResult> ReadAsync(IReadOnlyList<ReadRequest> requests, CancellationToken cancellationToken) =>
            Task.FromResult(ReadResult.Ok([]));
        public Task<WriteResult> WriteAsync(IReadOnlyList<WriteRequest> requests, CancellationToken cancellationToken) =>
            Task.FromResult(WriteResult.Ok([]));
    }

    private sealed class PlainCredentials : IDeviceCredentials
    {
        public string Protect(string password) => password;
        public string Unprotect(string protectedPassword) => protectedPassword;
    }
}
