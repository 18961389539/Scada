using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Scada.Core.Scripting;

namespace Scada.ScriptWorker;

/// <summary>执行侧：装载程序集、跑脚本、把异常翻译成带位置的错误。</summary>
internal static class ScriptRunner
{
    public sealed class Execution
    {
        public ScriptContext? Context { get; set; }
    }

    public static async Task<CSharpScriptReply> RunAsync(CSharpScriptRequest request, CompiledScript compiled,
        Func<string, string, int, CancellationToken, Task<string>> serial, Execution execution)
    {
        var loader = new AssemblyLoadContext("script-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            using var image = new MemoryStream(compiled.Image);
            using var pdb = new MemoryStream(compiled.Pdb);
            var assembly = loader.LoadFromStream(image, pdb);
            var script = (IScadaScript)Activator.CreateInstance(assembly.GetType("Scada.Generated.Script", throwOnError: true)!)!;
            using var timeout = new CancellationTokenSource();
            if (request.TimeoutMs > 0) timeout.CancelAfter(request.TimeoutMs);
            // 单次脚本 CPU 时间、内存与输出大小上限（Host 在请求里下发，缺省用共享常量）。
            var cpuLimitMs = Math.Clamp(request.CpuTimeMs > 0 ? request.CpuTimeMs : CSharpScriptLimits.DefaultCpuTimeMs,
                CSharpScriptLimits.MinCpuTimeMs, CSharpScriptLimits.MaxCpuTimeMs);
            var maxOutputBytes = Math.Clamp(request.MaxOutputBytes > 0 ? request.MaxOutputBytes : CSharpScriptLimits.DefaultMaxOutputBytes,
                CSharpScriptLimits.MinMaxOutputBytes, CSharpScriptLimits.MaxMaxOutputBytes);
            var memoryLimitMb = Math.Clamp(request.MemoryLimitMb > 0 ? request.MemoryLimitMb : 512,
                CSharpScriptLimits.MinMemoryLimitMb, CSharpScriptLimits.MaxMemoryLimitMb);
            var wallLimitMs = request.TimeoutMs > 0 ? request.TimeoutMs : 3_000;
            // 串口等待也观察这个令牌：脚本超时不再依赖宿主杀进程，未完成的读会被取消并回滚端口。
            var context = new ScriptContext(request, compiled.Outputs, serial, timeout.Token);
            execution.Context = context;

            // 0=正常，1=墙钟超时，2=CPU 超限，3=内存超限。看门狗用独立线程，
            // 避免脚本阻塞线程池后看门狗无法调度；同步死循环在宽限期内不退出时直接结束 Worker 进程。
            var reason = 0;
            var started = Stopwatch.GetTimestamp();
            using var watchdogStop = new ManualResetEventSlim(false);
            var watchdog = new Thread(() =>
            {
                using var process = Process.GetCurrentProcess();
                try
                {
                    process.Refresh();
                    var cpuBaseline = process.TotalProcessorTime;
                    var graceDeadline = 0L;
                    var pendingReason = 0;
                    while (true)
                    {
                        if (watchdogStop.Wait(20)) break;
                        if (pendingReason != 0)
                        {
                            if (Stopwatch.GetTimestamp() < graceDeadline) continue;
                            reason = pendingReason;
                            break;
                        }
                        process.Refresh();
                        var usedCpu = (process.TotalProcessorTime - cpuBaseline).TotalMilliseconds;
                        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                        var managedBytes = GC.GetTotalMemory(forceFullCollection: false);
                        pendingReason = elapsed >= wallLimitMs ? 1
                            : usedCpu > cpuLimitMs + 50 ? 2
                            : managedBytes > (long)memoryLimitMb * 1024 * 1024 ? 3 : 0;
                        if (pendingReason == 0) continue;
                        Interlocked.Exchange(ref reason, pendingReason);
                        try { timeout.Cancel(); } catch (ObjectDisposedException) { }
                        graceDeadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.15);
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException or NotSupportedException) { }
                finally
                {
                    var finalReason = Volatile.Read(ref reason);
                    if (finalReason != 0 && !watchdogStop.IsSet)
                    {
                        var code = finalReason == 1 ? 4 : finalReason == 2 ? 3 : 5;
                        WorkerLog.Write("warn", $"script {request.Id} exceeded {(code == 4 ? "time limit" : code == 3 ? "cpu limit" : "memory limit")}, terminating worker");
                        WorkerTerminationSignal.Write(request.Id, code == 4 ? "timeout" : code == 3 ? "cpu_limit" : "memory_limit");
                        Environment.Exit(code);
                    }
                }
            }) { IsBackground = true, Name = "scada-script-watchdog" };
            watchdog.Start();
            try
            {
                await script.ExecuteAsync(context, timeout.Token);
            }
            catch (OutOfMemoryException)
            {
                Interlocked.CompareExchange(ref reason, 3, 0);
                throw new WorkerRequestException(ScriptProtocol.ErrorMemoryLimit, $"脚本内存超过限制（{memoryLimitMb} MB）。");
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested || Volatile.Read(ref reason) != 0)
            {
                var current = Volatile.Read(ref reason);
                if (current == 0) current = 1;
                throw current switch
                {
                    1 => new WorkerRequestException(ScriptProtocol.ErrorTimeout, $"脚本执行时间超过限制（{wallLimitMs} ms）。"),
                    2 => new WorkerRequestException(ScriptProtocol.ErrorCpuLimit, $"脚本 CPU 时间超过限制（{cpuLimitMs} ms）。"),
                    _ => new WorkerRequestException(ScriptProtocol.ErrorMemoryLimit, $"脚本内存超过限制（{memoryLimitMb} MB）。")
                };
            }
            finally
            {
                watchdogStop.Set();
                if (watchdog.Join(250) == false) WorkerLog.Write("warn", "watchdog did not stop within 250 ms");
            }
            if (Volatile.Read(ref reason) == 2)
                throw new WorkerRequestException(ScriptProtocol.ErrorCpuLimit, $"脚本 CPU 时间超过限制（{cpuLimitMs} ms）。");
            if (Volatile.Read(ref reason) == 3)
                throw new WorkerRequestException(ScriptProtocol.ErrorMemoryLimit, $"脚本内存超过限制（{memoryLimitMb} MB）。");
            if (Volatile.Read(ref reason) == 1)
                throw new WorkerRequestException(ScriptProtocol.ErrorTimeout, $"脚本执行时间超过限制（{wallLimitMs} ms）。");

            var snapshot = context.Snapshot();
            if (snapshot.Outputs.Count > CSharpScriptLimits.MaxOutputs || snapshot.Writes.Count > CSharpScriptLimits.MaxWritableTags || snapshot.Logs.Length > CSharpScriptLimits.MaxLogs)
                throw new WorkerRequestException(ScriptProtocol.ErrorLimits, "脚本结果超出限制。");
            var outputBytes = JsonSerializer.SerializeToUtf8Bytes(new { snapshot.Outputs, snapshot.Writes, snapshot.Logs, snapshot.Trace, snapshot.SerialUses }).Length;
            if (outputBytes > maxOutputBytes)
                throw new WorkerRequestException(ScriptProtocol.ErrorLimits, $"脚本输出大小 {outputBytes} 字节超过上限 {maxOutputBytes} 字节。");
            return new(request.Id, true, compiled.Outputs,
                new Dictionary<string, double>(snapshot.Outputs), new Dictionary<int, double>(snapshot.Writes), [],
                Logs: snapshot.Logs, Trace: snapshot.Trace, SerialUses: snapshot.SerialUses);
        }
        finally { loader.Unload(); }
    }

    public static ScriptError Describe(Exception exception)
    {
        if (exception is WorkerRequestException requestError) return new(requestError.Code, Truncate(requestError.Message));
        if (exception is OutOfMemoryException)
            return new ScriptError(ScriptProtocol.ErrorMemoryLimit, "脚本内存超过限制。");
        var inner = exception is TargetInvocationException { InnerException: { } nested } ? nested : exception;
        foreach (var frame in new StackTrace(inner, fNeedFileInfo: true).GetFrames() ?? [])
        {
            var name = frame.GetFileName() is { } file ? Path.GetFileName(file) : null;
            if (name is not ("script.cs" or "library.cs")) continue;
            var line = frame.GetFileLineNumber();
            if (line is <= 0 or > 20_000) continue;
            var column = Math.Clamp(frame.GetFileColumnNumber(), 1, 20_000);
            return new ScriptError(ScriptProtocol.ErrorScriptThrew, $"{name}({line},{column}): {inner.GetType().Name}: {Truncate(inner.Message)}", name, line, column);
        }
        return new ScriptError(inner is OperationCanceledException ? ScriptProtocol.ErrorCanceled : ScriptProtocol.ErrorScriptThrew,
            $"{inner.GetType().Name}: {Truncate(inner.Message)}");
    }

    // 失败也回一个 span：前端点击诊断就能跳到出错行，和编译期诊断的体验一致。
    public static ScriptDiagnostic FailureSpan(ScriptError detail, int line)
    {
        var column = Math.Clamp(detail.Column ?? 1, 1, 20_000);
        return new ScriptDiagnostic(detail.Message, detail.File!, Math.Clamp(line, 1, 20_000), column, Math.Clamp(line, 1, 20_000), column + 1);
    }

    private static string Truncate(string text) => text.Length <= CSharpScriptLimits.MaxLogChars ? text : text[..CSharpScriptLimits.MaxLogChars];
}
