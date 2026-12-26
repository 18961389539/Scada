using Microsoft.Extensions.Options;
using Scada.Core.Scripting;
using Scada.Engine.Calculations;

namespace Scada.Engine.Tests;

public sealed class ScriptOsIsolationAcceptanceTests
{
    private static CSharpScriptHost Host(int timeoutMs = 5000, int memoryMb = 512, int cpuMs = 1500, bool namedPipes = false)
    {
        var worker = Path.Combine(AppContext.BaseDirectory, "ScriptWorker", "Scada.ScriptWorker.dll");
        return new(Options.Create(new CSharpScriptOptions
        {
            Enabled = true, WorkerPath = worker, TimeoutMs = timeoutMs, CpuTimeMs = cpuMs,
            MemoryLimitMb = memoryMb, MaxChildProcesses = 0, AllowNetwork = false, WorkerCount = 1,
            UseNamedPipeTransport = namedPipes
        }));
    }

    [Theory]
    [InlineData("var t = typeof(object).Assembly.GetType(\"System.IO.File\"); context.Output(\"ok\", t == null ? 1 : 0);", "outside the script sandbox")]
    [InlineData("var t = ((object)context).GetType(); context.Output(\"ok\", t == null ? 1 : 0);", "outside the script sandbox")]
    [InlineData("dynamic value = context; context.Output(\"ok\", 1);", "dynamic is not allowed")]
    [InlineData("System.AppDomain.CurrentDomain.Load(new byte[] { 1 }); context.Output(\"ok\", 1);", "outside the script sandbox")]
    [InlineData("System.Activator.CreateInstance(typeof(object)); context.Output(\"ok\", 1);", "outside the script sandbox")]
    [InlineData("System.Linq.Expressions.Expression.Constant(1).Compile(); context.Output(\"ok\", 1);", "outside the script sandbox")]
    [InlineData("System.IO.File.WriteAllText(\"outside.txt\", \"x\"); context.Output(\"ok\", 1);", "outside the script sandbox")]
    [InlineData("using var reader = new System.IO.StreamReader(\"outside.txt\"); context.Output(\"ok\", 1);", "outside the script sandbox")]
    [InlineData("System.IO.Compression.ZipFile.OpenRead(\"outside.zip\"); context.Output(\"ok\", 1);", "outside the script sandbox")]
    [InlineData("context.Log(System.IO.Path.GetTempFileName()); context.Output(\"ok\", 1);", "outside the script sandbox")]
    [InlineData("using var client = new System.Net.Sockets.TcpClient(); context.Output(\"ok\", 1);", "outside the script sandbox")]
    [InlineData("System.Xml.Linq.XDocument.Load(\"outside.xml\"); context.Output(\"ok\", 1);", "outside the script sandbox")]
    [InlineData("[System.Runtime.InteropServices.DllImport(\"libc\")] static extern int system(string command); context.Output(\"ok\", 1);", "DllImport")]
    [InlineData("extern int Native(); context.Output(\"ok\", 1);", "DllImport")]
    [InlineData("var handle = typeof(object).TypeHandle; context.Output(\"ok\", 1);", "outside the script sandbox")]
    public async Task ReflectionDynamicLoadingFileNetworkAndNativeInteropCannotBypassPolicy(string source, string expected)
    {
        using var host = Host();
        var reply = await host.CompileAsync(source);
        Assert.False(reply.Success);
        Assert.Contains(reply.Diagnostics, message => message.Contains(expected, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ScriptTerminationReasons.PolicyRejected, reply.TerminationReason);
    }

    [Fact]
    public async Task InfiniteLoopIsTerminatedAndWorkerRecovers()
    {
        using var host = Host(timeoutMs: 250, cpuMs: 5000);
        var error = await Assert.ThrowsAsync<CSharpScriptException>(() => host.RunAsync(new("", "run", "while (true) { }")));
        Assert.Equal(ScriptProtocol.ErrorTimeout, error.Code);
        Assert.Equal(ScriptTerminationReasons.Timeout, error.TerminationReason);

        var recovered = await host.RunAsync(new("", "run", "context.Output(\"answer\", 42);"));
        Assert.True(recovered.Success, recovered.Error);
        Assert.Equal(42, recovered.Outputs["answer"]);
    }

    [Fact]
    public async Task CancellationAwareInfiniteWaitIsClosedAsTimeout()
    {
        using var host = Host(timeoutMs: 250, cpuMs: 5000);
        try
        {
            var reply = await host.RunAsync(new("", "run", "await Task.Delay(Timeout.Infinite, cancellationToken);"));
            Assert.False(reply.Success);
            Assert.Equal(ScriptProtocol.ErrorTimeout, reply.ErrorDetail?.Code);
            Assert.Equal(ScriptTerminationReasons.Timeout, reply.TerminationReason);
        }
        catch (CSharpScriptException exception)
        {
            Assert.Equal(ScriptProtocol.ErrorTimeout, exception.Code);
            Assert.Equal(ScriptTerminationReasons.Timeout, exception.TerminationReason);
        }
    }

    [Fact]
    public async Task AccessControlledNamedPipeTransportRunsWithoutInheritedPipeHandles()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var host = Host(namedPipes: true);
        var reply = await host.RunAsync(new("", "run", "context.Output(\"answer\", context.Read(1) * 2);", new() { [1] = new(21, true, 0) }));
        Assert.True(reply.Success, reply.Error);
        Assert.Equal(42, reply.Outputs["answer"]);
    }

    [Theory]
    [InlineData(128)]
    [InlineData(256)]
    public async Task MemoryBombIsTerminatedByMemoryLimitAndWorkerRecovers(int memoryMb)
    {
        using var host = Host(timeoutMs: 8000, memoryMb: memoryMb, cpuMs: 7000);
        const string source = "var keep = new List<byte[]>(); while (true) keep.Add(new byte[8 * 1024 * 1024]);";
        string code;
        try
        {
            var reply = await host.RunAsync(new("", "run", source));
            Assert.False(reply.Success);
            code = reply.ErrorDetail?.Code ?? "";
            Assert.Equal(ScriptTerminationReasons.MemoryLimit, reply.TerminationReason);
        }
        catch (CSharpScriptException exception)
        {
            code = exception.Code;
            Assert.Equal(ScriptTerminationReasons.MemoryLimit, exception.TerminationReason);
        }
        Assert.Equal(ScriptProtocol.ErrorMemoryLimit, code);

        var recovered = await host.RunAsync(new("", "run", "context.Output(\"answer\", 42);"));
        Assert.True(recovered.Success, recovered.Error);
        Assert.Equal(42, recovered.Outputs["answer"]);
    }

    [Fact]
    public void ScriptPublicationSignatureRejectsTamperingAndWrongKeys()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        using var other = System.Security.Cryptography.RSA.Create(2048);
        var privatePem = key.ExportPkcs8PrivateKeyPem();
        var publicPem = key.ExportSubjectPublicKeyInfoPem();
        var manifest = new ScriptPublicationManifest(7, 3, new string('a', 64), new string('b', 64),
            "1", "2", "", "[]", "supervisor", 1234);
        var signature = ScriptPublicationSignature.Sign(manifest, privatePem);
        Assert.True(ScriptPublicationSignature.Verify(manifest, signature, [publicPem]));
        Assert.False(ScriptPublicationSignature.Verify(manifest with { Revision = 4 }, signature, [publicPem]));
        Assert.False(ScriptPublicationSignature.Verify(manifest, signature, [other.ExportSubjectPublicKeyInfoPem()]));
    }

    [Fact]
    public async Task SignatureRequiredHostRejectsUnsignedRunBeforeStartingWorker()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var worker = Path.Combine(AppContext.BaseDirectory, "ScriptWorker", "Scada.ScriptWorker.dll");
        using var host = new CSharpScriptHost(Options.Create(new CSharpScriptOptions
        {
            Enabled = true, WorkerPath = worker, TimeoutMs = 5000, WorkerCount = 1,
            RequireScriptSignature = true, ScriptTrustedPublicKeys = [rsa.ExportSubjectPublicKeyInfoPem()]
        }));
        var rejected = await Assert.ThrowsAsync<CSharpScriptException>(() =>
            host.RunAsync(new("", "run", "context.Output(\"answer\", 42);")));
        Assert.Equal("policy", rejected.Code);
        Assert.Equal(ScriptTerminationReasons.PolicyRejected, rejected.TerminationReason);

        var preview = await host.RunAsync(new CSharpScriptRequest("", "run", "context.Output(\"answer\", 42);") { PreviewOnly = true });
        Assert.True(preview.Success, preview.Error);
        Assert.Equal(42, preview.Outputs["answer"]);
    }

    [Fact]
    public void IsolationAndSignatureOptionsAreValidatedAtStartup()
    {
        var missingKeys = new CSharpScriptOptions { Enabled = true, RequireScriptSignature = true };
        Assert.Contains(CSharpScriptOptionsValidation.Validate(missingKeys), error => error.Contains("RequireScriptSignature", StringComparison.Ordinal));
        var badChildren = new CSharpScriptOptions { Enabled = true, MaxChildProcesses = -1 };
        Assert.Contains(CSharpScriptOptionsValidation.Validate(badChildren), error => error.Contains("MaxChildProcesses", StringComparison.Ordinal));
        var badMemory = new CSharpScriptOptions { Enabled = true, MemoryLimitMb = 64 };
        Assert.Contains(CSharpScriptOptionsValidation.Validate(badMemory), error => error.Contains("MemoryLimitMb", StringComparison.Ordinal));
        var relativeDirectory = new CSharpScriptOptions { Enabled = true, AllowedDirectories = ["relative/work"] };
        Assert.Contains(CSharpScriptOptionsValidation.Validate(relativeDirectory), error => error.Contains("AllowedDirectories", StringComparison.Ordinal));
        var valid = new CSharpScriptOptions
        {
            Enabled = true, MaxChildProcesses = 2, MemoryLimitMb = 256, AllowNetwork = false,
            AllowedDirectories = [Path.Combine(Path.GetTempPath(), "scada-allowed")]
        };
        Assert.Empty(CSharpScriptOptionsValidation.Validate(valid));
    }
}
