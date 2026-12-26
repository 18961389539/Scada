using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Scada.Core.Scripting;
using Scada.ScriptWorker;

var parentArgument = args.FirstOrDefault(argument => argument.StartsWith("--parent=", StringComparison.Ordinal));
if (parentArgument is not null && int.TryParse(parentArgument[9..], out var parentId))
{
    try { _ = ExitWithParentAsync(Process.GetProcessById(parentId)); }
    catch (ArgumentException) { return; }
}
var stdioTransport = args.Contains("--stdio", StringComparer.Ordinal)
    || args.Contains("--systemd-socket", StringComparer.Ordinal)
    || string.Equals(Environment.GetEnvironmentVariable("SCADA_SCRIPT_TRANSPORT"), "stdio", StringComparison.OrdinalIgnoreCase);
// systemd Accept=yes 把已接受的连接同时交给 stdin/stdout；必须在重定向 Console 之前保存原始流。
Stream? stdioInput = null;
Stream? stdioOutput = null;
if (stdioTransport)
{
    stdioInput = Console.OpenStandardInput();
    stdioOutput = Console.OpenStandardOutput();
}
WorkerLog.Open();
var isolationErrors = WorkerIsolation.ValidateStartup();
if (isolationErrors.Count > 0) Fatal("Scada.ScriptWorker isolation self-check failed: " + string.Join("; ", isolationErrors));
// stdout/stderr 都不承载协议：脚本里的 Console 输出（以及反射绕过的写入）只会流进宿主丢弃的排水口，
// 污染不了通道；诊断信息走 WorkerLog 文件和 stderr 尾部捕获。
Console.SetOut(TextWriter.Null);
Console.SetError(TextWriter.Null);
AppDomain.CurrentDomain.ProcessExit += static (_, _) => SerialGateway.DisposeAll();
AppDomain.CurrentDomain.UnhandledException += static (_, e) => WorkerLog.Write("fatal", e.ExceptionObject as Exception);
var inputHandle = Argument(args, "--in=");
var outputHandle = Argument(args, "--out=");
var inPipeName = Argument(args, "--in-pipe=");
var outPipeName = Argument(args, "--out-pipe=");
var namedPipeTransport = !stdioTransport && !string.IsNullOrWhiteSpace(inPipeName) && !string.IsNullOrWhiteSpace(outPipeName);
if (!stdioTransport && !namedPipeTransport && (inputHandle is null || outputHandle is null))
    Fatal("Scada.ScriptWorker must be started by the server: --in/--out pipe handles are missing.");
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var roslynVersion = typeof(CSharpCompilation).Assembly.GetName().Version?.ToString() ?? "unknown";
// 执行器版本：Worker 程序集内容标识，进入编译缓存键与执行记录；升级 Worker 后旧缓存自动失效。
var executorVersion = typeof(ScriptPolicy).Assembly.ManifestModule.ModuleVersionId.ToString("N");
var trustedAssemblies = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
if (string.IsNullOrEmpty(trustedAssemblies))
    Fatal("ScriptWorker requires a framework-dependent deployment: TRUSTED_PLATFORM_ASSEMBLIES is unavailable (single-file or trimmed publish is unsupported).");
var references = trustedAssemblies!.Split(Path.PathSeparator)
    .Append(typeof(ScriptContext).Assembly.Location).Where(File.Exists).Where(IsScriptReference).Distinct()
    .Select(path => MetadataReference.CreateFromFile(path)).ToArray();
var cache = new CompileCache(ResolveCacheDirectory());
var compiler = new ScriptCompiler(references, cache, executorVersion);
WorkerLog.Write("info", $"start pid={Environment.ProcessId} protocol={ScriptProtocol.Version} executor={executorVersion} runtime={Environment.Version} roslyn={roslynVersion} references={references.Length} cache={cache.Directory}");
// 预热放在握手之前：宿主读握手时顺带把 Roslyn 的装配与 JIT 等掉，第一个业务请求不必再付这笔钱。
WarmupCompilation();
using Stream input = stdioTransport ? stdioInput!
    : namedPipeTransport ? ConnectNamedPipe(inPipeName!, PipeDirection.In)
    : new AnonymousPipeClientStream(PipeDirection.In, inputHandle!);
using Stream output = stdioTransport ? stdioOutput!
    : namedPipeTransport ? ConnectNamedPipe(outPipeName!, PipeDirection.Out)
    : new AnonymousPipeClientStream(PipeDirection.Out, outputHandle!);
// 第一帧必须是握手：宿主据此判断通道可用、版本是否匹配，而不是等到第一个请求超时。
await ScriptFrames.WriteAsync(output,
    JsonSerializer.SerializeToUtf8Bytes(new CSharpScriptHello(ScriptProtocol.Version, Environment.Version.ToString(), roslynVersion, executorVersion), json),
    CancellationToken.None);
while (true)
{
    byte[]? frame;
    try { frame = await ScriptFrames.ReadAsync(input, CancellationToken.None); }
    catch (Exception exception) when (exception is InvalidDataException or IOException or ObjectDisposedException)
    {
        // 帧长度非法说明字节流已经错位，继续读只会放大问题：记录后退出，由宿主重建 Worker。
        WorkerLog.Write("warn", $"input channel failed: {exception.Message}");
        break;
    }
    if (frame is null) break;
    var started = Stopwatch.GetTimestamp();
    var reply = await HandleAsync(frame);
    reply = reply with { ElapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds };
    WorkerLog.Write(reply.Success ? "info" : "warn", $"id={reply.Id} ok={reply.Success} ms={reply.ElapsedMs:F1} code={reply.ErrorDetail?.Code ?? "-"}");
    try { await ScriptFrames.WriteAsync(output, JsonSerializer.SerializeToUtf8Bytes(reply, json), CancellationToken.None); }
    catch (Exception exception) when (exception is IOException or ObjectDisposedException)
    {
        WorkerLog.Write("warn", $"reply channel closed: {exception.Message}");
        break;
    }
}
WorkerLog.Write("info", "channel closed, worker exits");

async Task<CSharpScriptReply> HandleAsync(byte[] frame)
{
    CSharpScriptRequest? request = null;
    var execution = new ScriptRunner.Execution();
    try
    {
        request = JsonSerializer.Deserialize<CSharpScriptRequest>(frame, json) ?? throw new WorkerRequestException(ScriptProtocol.ErrorProtocol, "缺少脚本请求。");
        if (request.ProtocolVersion != ScriptProtocol.Version)
            throw new WorkerRequestException(ScriptProtocol.ErrorProtocol,
                $"脚本工作进程协议版本为 {ScriptProtocol.Version}，请求携带的版本为 {request.ProtocolVersion}，请把服务器和 ScriptWorker 从同一发布包重新部署。");
        if (!string.IsNullOrEmpty(request.ExecutorVersion) && !string.Equals(request.ExecutorVersion, executorVersion, StringComparison.Ordinal))
            throw new WorkerRequestException(ScriptProtocol.ErrorProtocol,
                "脚本工作进程执行器版本与服务器不一致，请把服务器和 ScriptWorker 从同一发布包重新部署。");
        var expectedPolicy = Environment.GetEnvironmentVariable("SCADA_SCRIPT_POLICY_VERSION");
        if (!string.IsNullOrWhiteSpace(expectedPolicy))
        {
            try { expectedPolicy = Encoding.UTF8.GetString(Convert.FromBase64String(expectedPolicy)); }
            catch (FormatException) { }
        }
        if (!string.IsNullOrWhiteSpace(expectedPolicy) && !string.Equals(request.PolicyVersion, expectedPolicy, StringComparison.Ordinal))
            throw new WorkerRequestException(ScriptProtocol.ErrorPolicy, "请求策略版本与脚本工作进程隔离策略不一致。");
        if (request.Operation == "warmup") return Warmup(request);
        if (request.Source is null || request.Source.Length is 0 or > CSharpScriptLimits.MaxSourceChars
            || request.LibrarySource?.Length > CSharpScriptLimits.MaxLibraryChars
            || request.Inputs?.Count > CSharpScriptLimits.MaxInputs || request.WritableTags?.Length > CSharpScriptLimits.MaxWritableTags)
            throw new WorkerRequestException(ScriptProtocol.ErrorLimits, "脚本或输入超出限制。");
        if (request.Operation is not ("compile" or "run"))
            throw new WorkerRequestException(ScriptProtocol.ErrorProtocol, "未知操作。");
        if (request.AuthorizedWriteTags is { } allowedWrites && (request.WritableTags ?? []).Any(id => !allowedWrites.Contains(id)))
            throw new WorkerRequestException(ScriptProtocol.ErrorPolicy, "请求包含未在部署策略中授权的可写测点。");
        if (request.RequireSignedExecution)
        {
            var keys = request.TrustedSigningPublicKeys?.Where(key => !string.IsNullOrWhiteSpace(key)).ToArray() ?? [];
            if (keys.Length == 0) keys = WorkerIsolation.ReadTrustedSigningKeys();
            if (!ScriptPublicationSignature.VerifyRequest(request, keys))
                throw new WorkerRequestException(ScriptProtocol.ErrorPolicy, "脚本签名或发布审批状态无效，拒绝执行。");
        }
        var compiled = compiler.Compile(request.Source, request.LibrarySource, request.PolicyVersion, request.DeniedTypes, request.DeniedNamespaces);
        if (compiled.Script is null)
        {
            var policyRejected = compiled.Diagnostics.Messages.Any(message =>
                message.Contains("outside the script sandbox", StringComparison.OrdinalIgnoreCase)
                || message.Contains("unsafe code", StringComparison.OrdinalIgnoreCase)
                || message.Contains("DllImport", StringComparison.OrdinalIgnoreCase)
                || message.Contains("dynamic is not allowed", StringComparison.OrdinalIgnoreCase));
            return new(request.Id, false, [], new(), new(), compiled.Diagnostics.Messages.ToArray(),
                Spans: compiled.Diagnostics.Spans.ToArray(), ErrorDetail: new ScriptError(ScriptProtocol.ErrorCompile, "编译失败。"),
                TerminationReason: policyRejected ? ScriptTerminationReasons.PolicyRejected : ScriptTerminationReasons.CompileError,
                PolicyVersion: request.PolicyVersion, ExecutorVersion: executorVersion);
        }
        if (request.Operation == "compile")
            return new(request.Id, true, compiled.Script.Outputs, new(), new(), [],
                TerminationReason: ScriptTerminationReasons.Completed, PolicyVersion: request.PolicyVersion, ExecutorVersion: executorVersion);
        var reply = await ScriptRunner.RunAsync(request, compiled.Script,
            (profile, command, timeoutMs, token) =>
            {
                if (request.AuthorizedSerialProfiles is { } allowedSerials
                    && !allowedSerials.Contains(profile, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"串口配置「{profile}」未在部署策略中授权。");
                return SerialGateway.ExchangeAsync(request.SerialProfiles, profile, command, timeoutMs, token);
            },
            execution);
        return reply with
        {
            TerminationReason = reply.Success ? ScriptTerminationReasons.Completed : ScriptTerminationReasons.ScriptError,
            PolicyVersion = request.PolicyVersion,
            ExecutorVersion = executorVersion
        };
    }
    catch (Exception exception)
    {
        var detail = ScriptRunner.Describe(exception);
        WorkerLog.Write("warn", $"request failed: {detail.Code} {detail.Message}");
        var reason = detail.Code switch
        {
            ScriptProtocol.ErrorCanceled => ScriptTerminationReasons.Canceled,
            ScriptProtocol.ErrorCompile => ScriptTerminationReasons.CompileError,
            ScriptProtocol.ErrorLimits => ScriptTerminationReasons.Limits,
            ScriptProtocol.ErrorCpuLimit => ScriptTerminationReasons.CpuLimit,
            ScriptProtocol.ErrorTimeout => ScriptTerminationReasons.Timeout,
            ScriptProtocol.ErrorMemoryLimit => ScriptTerminationReasons.MemoryLimit,
            ScriptProtocol.ErrorProtocol => ScriptTerminationReasons.ProtocolError,
            ScriptProtocol.ErrorPolicy => ScriptTerminationReasons.PolicyRejected,
            _ => ScriptTerminationReasons.ScriptError
        };
        return new(request?.Id ?? "", false, [], new(), new(), [], detail.Message,
            Spans: detail.File is not null && detail.Line is { } errorLine ? new[] { ScriptRunner.FailureSpan(detail, errorLine) } : null,
            SerialUses: execution.Context?.Snapshot().SerialUses,
            ErrorDetail: detail, TerminationReason: reason,
            PolicyVersion: request?.PolicyVersion ?? "", ExecutorVersion: executorVersion);
    }
}

// 预热：把 Roslyn 的装配、解析、发射与 JIT 提前到 Worker 启动阶段，
// 避免规则里的第一次真实执行既撞冷启动又撞执行超时。
CSharpScriptReply Warmup(CSharpScriptRequest request)
{
    WarmupCompilation();
    return new(request.Id, true, [], new(), new(), []);
}

// 幂等：重复调用只是再走一遍已经热起来的编译管线，成本可以忽略。
void WarmupCompilation()
{
    var tree = CSharpSyntaxTree.ParseText("using System;\ninternal static class Warm { public static int Run() => 1; }", new CSharpParseOptions(LanguageVersion.CSharp14));
    var compilation = CSharpCompilation.Create("warmup", [tree], references,
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
    using var sink = new MemoryStream();
    compilation.Emit(sink);
}

static string ResolveCacheDirectory()
{
    var configured = Environment.GetEnvironmentVariable("SCADA_SCRIPT_CACHE_DIR");
    return string.IsNullOrWhiteSpace(configured) ? Path.Combine(Path.GetTempPath(), "scada-script-cache") : configured;
}

static bool IsScriptReference(string path)
{
    var name = Path.GetFileName(path);
    if (name.Equals("Scada.Core.dll", StringComparison.OrdinalIgnoreCase)) return true;
    if (name.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Scada.", StringComparison.OrdinalIgnoreCase)) return false;
    return name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
        || name.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase)
        || name.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Microsoft.CSharp.dll", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Microsoft.VisualBasic", StringComparison.OrdinalIgnoreCase);
}

static string? Argument(string[] values, string prefix)
{
    var value = values.FirstOrDefault(item => item.StartsWith(prefix, StringComparison.Ordinal));
    return value?[prefix.Length..];
}

static NamedPipeClientStream ConnectNamedPipe(string name, PipeDirection direction)
{
    var client = new NamedPipeClientStream(".", name, direction, PipeOptions.Asynchronous);
    try
    {
        client.Connect(10_000);
        return client;
    }
    catch (Exception exception) when (exception is TimeoutException or IOException or UnauthorizedAccessException)
    {
        client.Dispose();
        Fatal("Scada.ScriptWorker could not connect to the host pipe: " + exception.Message);
        throw;
    }
}

static void Fatal(string message)
{
    WorkerLog.Write("fatal", message);
    try
    {
        using var stderr = Console.OpenStandardError();
        var bytes = Encoding.UTF8.GetBytes(message + Environment.NewLine);
        stderr.Write(bytes, 0, bytes.Length);
        stderr.Flush();
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException) { }
    Environment.Exit(2);
}

static async Task ExitWithParentAsync(Process parent)
{
    using (parent) await parent.WaitForExitAsync();
    Environment.Exit(0);
}
