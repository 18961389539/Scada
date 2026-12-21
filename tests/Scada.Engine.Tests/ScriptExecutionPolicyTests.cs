using Microsoft.Extensions.Options;
using Scada.Core.Scripting;
using Scada.Engine.Calculations;

namespace Scada.Engine.Tests;

// 部署期脚本策略：策略版本/执行器版本进入缓存键，串口/写点/工作目录与受限身份显式授权。
public sealed class ScriptExecutionPolicyTests
{
    private static CSharpScriptHost Host(string cacheDirectory, string workRoot, string policyVersion = "1",
        string[]? deniedTypes = null, string[]? authorizedSerials = null, int[]? authorizedWrites = null, int timeoutMs = 5000)
        => new(Options.Create(new CSharpScriptOptions
        {
            Enabled = true,
            WorkerPath = Path.Combine(AppContext.BaseDirectory, "ScriptWorker", "Scada.ScriptWorker.dll"),
            TimeoutMs = timeoutMs,
            WorkerCount = 1,
            CacheDirectory = cacheDirectory,
            WorkingDirectoryRoot = workRoot,
            PolicyVersion = policyVersion,
            DeniedTypes = deniedTypes,
            AuthorizedSerialProfiles = authorizedSerials,
            AuthorizedWriteTags = authorizedWrites
        }));

    [Fact]
    public async Task PolicyVersionOnlyChangeForcesRevalidationEvenWhenSourceIsUnchanged()
    {
        var cache = Path.Combine(Path.GetTempPath(), "script-policy-cache-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(Path.GetTempPath(), "script-policy-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string source = "context.Output(\"ok\", DateTime.UtcNow.Ticks > 0 ? 1 : 0);";
            using (var first = Host(cache, root, policyVersion: "p1"))
            {
                var reply = await first.RunAsync(new("", "run", source));
                Assert.True(reply.Success, reply.Error);
                Assert.Equal(1, reply.Outputs["ok"]);
                Assert.Equal(ScriptTerminationReasons.Completed, reply.TerminationReason);
                Assert.NotEmpty(reply.ExecutorVersion);
                Assert.Contains("p1", first.PolicyVersion);
            }
            Assert.Single(Directory.GetFiles(cache, "*.dll"));

            // 仅变更策略版本、源码不变：新策略键必须未命中旧产物，首次调用重新编译/校验。
            using (var second = Host(cache, root, policyVersion: "p2"))
            {
                var reply = await second.RunAsync(new("", "run", source));
                Assert.True(reply.Success, reply.Error);
                Assert.Equal(1, reply.Outputs["ok"]);
                Assert.Contains("p2", second.PolicyVersion);
            }
            Assert.Equal(2, Directory.GetFiles(cache, "*.dll").Length);
        }
        finally { Cleanup(cache, root); }
    }

    [Fact]
    public async Task PolicyRuleChangeBlocksPreviouslyCompiledSourceOnFirstCall()
    {
        var cache = Path.Combine(Path.GetTempPath(), "script-policy-rule-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(Path.GetTempPath(), "script-policy-rule-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string source = "context.Output(\"ok\", DateTime.UtcNow.Ticks > 0 ? 1 : 0);";
            using (var first = Host(cache, root, policyVersion: "p1"))
            {
                var reply = await first.RunAsync(new("", "run", source));
                Assert.True(reply.Success, reply.Error);
            }
            Assert.Single(Directory.GetFiles(cache, "*.dll"));

            // 策略新增禁用类型；同一源码第一次调用不得复用旧缓存，必须重新校验并失败。
            using (var second = Host(cache, root, policyVersion: "p1", deniedTypes: ["System.DateTime"]))
            {
                var reply = await second.RunAsync(new("", "run", source));
                Assert.False(reply.Success);
                Assert.Equal(ScriptTerminationReasons.PolicyRejected, reply.TerminationReason);
                Assert.Contains(reply.Diagnostics, message => message.Contains("outside the script sandbox", StringComparison.OrdinalIgnoreCase));
            }
            Assert.Single(Directory.GetFiles(cache, "*.dll"));
        }
        finally { Cleanup(cache, root); }
    }

    [Fact]
    public async Task DeploymentPolicyRestrictsWritesSerialProfilesAndWorkingDirectory()
    {
        var cache = Path.Combine(Path.GetTempPath(), "script-policy-auth-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(Path.GetTempPath(), "script-policy-auth-work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var host = Host(cache, root, authorizedSerials: ["scanner"], authorizedWrites: [2]);
        try
        {
            var deniedWrite = await Assert.ThrowsAsync<CSharpScriptException>(() =>
                host.RunAsync(new("", "run", "context.Output(\"x\", 1);", WritableTags: [1])));
            Assert.Equal("policy", deniedWrite.Code);
            Assert.Equal(ScriptTerminationReasons.PolicyRejected, deniedWrite.TerminationReason);

            var allowed = await host.RunAsync(new CSharpScriptRequest("", "run", "context.Output(\"x\", 1); context.Write(2, 5);", WritableTags: [2]));
            Assert.True(allowed.Success, allowed.Error);
            Assert.Equal(5, allowed.Writes[2]);

            var serial = await host.RunAsync(new("", "run", "context.Log(context.Serial(\"other\", \"x\"));"));
            Assert.False(serial.Success);
            Assert.Contains("未在部署策略中授权", serial.Error);

            var workerDirectories = Directory.GetDirectories(root, "scada-script-*");
            var workerDirectory = Assert.Single(workerDirectories);
            Assert.True(File.Exists(Path.Combine(workerDirectory, "worker.pid")));
            Assert.Equal(Path.GetFullPath(root), host.WorkRoot);
            Assert.Contains("base=", host.PolicyVersion);
            Assert.NotEmpty(host.ExecutorVersion!);
        }
        finally
        {
            host.Dispose();
            Assert.Empty(Directory.Exists(root) ? Directory.GetDirectories(root, "scada-script-*") : []);
            Cleanup(cache, root);
        }
    }

    [Fact]
    public void RestrictedIdentityAndWorkRootAreValidatedAtStartup()
    {
        var missing = new CSharpScriptOptions { Enabled = true, RequireRestrictedIdentity = true };
        Assert.Contains(CSharpScriptOptionsValidation.Validate(missing), error => error.Contains("RunAsUser", StringComparison.Ordinal));
        var noPassword = new CSharpScriptOptions { Enabled = true, RequireRestrictedIdentity = true, RunAsUser = "scada-script" };
        Assert.Contains(CSharpScriptOptionsValidation.Validate(noPassword), error => error.Contains("RunAsPassword", StringComparison.Ordinal));
        var valid = new CSharpScriptOptions
        {
            Enabled = true, RequireRestrictedIdentity = true, RunAsUser = "scada-script", RunAsPassword = "secret",
            WorkingDirectoryRoot = Path.Combine(Path.GetTempPath(), "scada-script-root")
        };
        Assert.Empty(CSharpScriptOptionsValidation.Validate(valid));
        var relative = new CSharpScriptOptions { Enabled = true, WorkingDirectoryRoot = "relative/dir" };
        Assert.Contains(CSharpScriptOptionsValidation.Validate(relative), error => error.Contains("绝对路径", StringComparison.Ordinal));
        var badWrites = new CSharpScriptOptions { Enabled = true, AuthorizedWriteTags = [0] };
        Assert.Contains(CSharpScriptOptionsValidation.Validate(badWrites), error => error.Contains("正整数", StringComparison.Ordinal));
    }

    private static void Cleanup(string cache, string root)
    {
        foreach (var directory in new[] { cache, root })
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
