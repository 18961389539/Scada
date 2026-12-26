using System.Text.Json;
using Microsoft.Extensions.Options;
using Scada.Core.Interfaces;
using Scada.Core.Options;
using Scada.Data.Infrastructure;
using Scada.Engine.History;

namespace ScadaHistoryBenchmark;

/// <summary>
/// 模式 soak：72 小时（可配置）长稳；持续写入原始+5 分钟聚合、回读校验、每 10 轮同值重放、检查点原子落盘并支持 --resume。
/// 完成后可写 field-soak-72h 准入证据；短时 dry-run 用 --duration-hours 0.001 验证流程（证据不会通过 72h 门禁）。
/// </summary>
internal static class SoakCommand
{
    public static async Task<int> RunAsync(CliArgs args)
    {
        var backendName = args.Get("backend", "postgresql").ToLowerInvariant();
        if (backendName is not ("sqlite" or "postgresql"))
        {
            Console.Error.WriteLine("--backend 只支持 sqlite 或 postgresql");
            return 2;
        }
        var durationHours = args.GetDouble("duration-hours", 72d);
        if (!(durationHours > 0))
        {
            Console.Error.WriteLine("--duration-hours 必须大于 0（正式准入要求 ≥72）");
            return 2;
        }
        var reportPath = args.Get("report");
        var resume = args.GetBool("resume", false);
        if (resume && string.IsNullOrWhiteSpace(reportPath))
        {
            Console.Error.WriteLine("--resume 需要 --report <检查点文件>");
            return 2;
        }
        HistorySoakState? resumeState = null;
        if (resume && !string.IsNullOrWhiteSpace(reportPath))
        {
            if (!File.Exists(reportPath)) { Console.Error.WriteLine($"找不到检查点：{reportPath}"); return 2; }
            try
            {
                resumeState = JsonSerializer.Deserialize<HistorySoakState>(await File.ReadAllTextAsync(reportPath),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                Console.Error.WriteLine($"检查点无法读取：{ex.Message}");
                return 2;
            }
            if (resumeState is null) { Console.Error.WriteLine("检查点为空"); return 2; }
        }

        string? cleanupRoot = null;
        IHistoryBackend backend;
        int serverMajor = 0;
        string? serverVersion;
        if (backendName == "sqlite")
        {
            cleanupRoot = Path.Combine(Path.GetTempPath(), "scada-history-soak-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(cleanupRoot);
            var options = BackendFactory.SqliteOptions(cleanupRoot);
            backend = new HistoryStore(new HistoryDbFactory(options), options);
            serverVersion = BackendFactory.SqliteVersion;
        }
        else
        {
            var connection = BackendFactory.PostgresConnection;
            if (string.IsNullOrWhiteSpace(connection))
            {
                Console.Error.WriteLine("PostgreSQL soak 需要设置 SCADA_HISTORY_BENCH_POSTGRES 连接串（请使用专用可清空的历史基准库）。");
                return 2;
            }
            if (args.GetBool("reset", false) && !resume)
            {
                await BackendFactory.TruncatePostgresAsync(connection);
                Console.Error.WriteLine("[soak] 已按 --reset 清空目标历史表");
            }
            var pg = BackendFactory.CreatePostgres(connection);
            backend = pg;
            serverMajor = pg.ServerMajor ?? 0;
            serverVersion = pg.ServerVersion;
        }

        var optionsSoak = new HistorySoakOptions(
            durationHours,
            Tags: Math.Max(1, args.GetInt("tags", 100)),
            RowsPerCycle: Math.Max(1, args.GetInt("rows-per-cycle", 500)),
            BatchSize: Math.Max(1, args.GetInt("batch", 500)),
            CycleIntervalSeconds: Math.Max(0.001, args.GetDouble("interval-seconds", 5d)),
            Backend: backendName,
            ServerMajor: serverMajor,
            ServerVersion: serverVersion,
            Machine: Environment.MachineName,
            Commit: args.Get("commit", "working-tree"),
            BaseTs: args.GetLong("base-ts", BackendFactory.DefaultSoakBaseTs),
            MaxCyclesPerRun: Math.Max(0, args.GetInt("max-cycles", 0)));

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        long lastPrintedCycle = -1;
        async Task SaveAsync(HistorySoakState state)
        {
            if (string.IsNullOrWhiteSpace(reportPath)) return;
            var json = JsonSerializer.Serialize(state, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            var full = Path.GetFullPath(reportPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var temp = full + ".tmp-" + Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(temp, json);
            File.Move(temp, full, overwrite: true);
            if (state.Cycles != lastPrintedCycle && (state.Cycles % 10 == 0 || state.Completed || state.ErrorCount > 0))
            {
                lastPrintedCycle = state.Cycles;
                Console.Error.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"[soak] cycles={state.Cycles} samples={state.SamplesVerified}/{state.SamplesWritten} elapsed={state.CompletedHours:0.000}h/{state.PlannedHours:0.##}h errors={state.ErrorCount} missingOrDup={state.MissingOrDuplicate} p95Write={state.P95WriteMs:0.###}ms"));
            }
        }

        HistorySoakState final;
        try
        {
            final = await HistorySoakRunner.RunAsync(backend, optionsSoak, resumeState, SaveAsync, ct: cts.Token);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine($"[soak] 已取消；检查点{(string.IsNullOrWhiteSpace(reportPath) ? "未配置" : "保留在 " + reportPath)}，可用 --resume 继续。");
            if (cleanupRoot is not null) BackendFactory.TryDeleteDirectory(cleanupRoot);
            return 130;
        }

        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            var json = JsonSerializer.Serialize(final, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            await File.WriteAllTextAsync(reportPath, json);
        }
        var evidenceDir = args.Get("evidence-dir");
        if (!string.IsNullOrWhiteSpace(evidenceDir))
        {
            var evidence = HistorySoakRunner.ToEvidence(final);
            var path = await PostgresProductionReadiness.WriteEvidenceAsync(evidenceDir, evidence);
            Console.Error.WriteLine($"[soak] soak 证据已写入 {path}（ok={evidence.Ok}；门禁会再次复核 72h 与零错误）");
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            generatedAt = DateTimeOffset.UtcNow,
            backend = final.Backend,
            providerId = final.ProviderId,
            serverVersion = final.ServerVersion,
            plannedHours = final.PlannedHours,
            completedHours = final.CompletedHours,
            completed = final.Completed,
            ok = final.Ok,
            cycles = final.Cycles,
            samplesWritten = final.SamplesWritten,
            samplesVerified = final.SamplesVerified,
            aggregatesWritten = final.AggregatesWritten,
            missingOrDuplicate = final.MissingOrDuplicate,
            errorCount = final.ErrorCount,
            queryChecks = final.QueryChecks,
            queryFailures = final.QueryFailures,
            p50WriteMs = final.P50WriteMs,
            p95WriteMs = final.P95WriteMs,
            p99WriteMs = final.P99WriteMs,
            maxWriteMs = final.WriteLatency.MaxMs,
            p95VerifyMs = final.P95VerifyMs,
            peakWorkingSetMb = final.PeakWorkingSetMb,
            peakGcHeapMb = final.PeakGcHeapMb,
            startedAt = final.StartedAt,
            finishedAt = final.FinishedAt,
            lastError = final.LastError
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        if (cleanupRoot is not null) BackendFactory.TryDeleteDirectory(cleanupRoot);
        return final.Ok ? 0 : (final.Completed ? 1 : 3);
    }
}
