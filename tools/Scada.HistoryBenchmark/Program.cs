using System.Text;
using ScadaHistoryBenchmark;

// 历史后端可复现微基准、72h 长稳、SQLite/PostgreSQL 双写对比、容量推荐与生产可选准入评估的统一工具。
// PostgreSQL 连接串只从 SCADA_HISTORY_BENCH_POSTGRES 读取，避免进入进程命令行。
Console.OutputEncoding = Encoding.UTF8;
var cli = CliArgs.Parse(args);
if (cli.GetBool("help", false) || args.Length == 0)
{
    PrintHelp();
    return args.Length == 0 ? 2 : 0;
}
var mode = (cli.Mode ?? "benchmark").ToLowerInvariant();
try
{
    return mode switch
    {
        "benchmark" => await BenchmarkCommand.RunAsync(cli),
        "soak" => await SoakCommand.RunAsync(cli),
        "dual-write" => await DualWriteCommand.RunAsync(cli),
        "capacity" => CapacityCommand.RunAsync(cli),
        "readiness" => await ReadinessCommand.RunAsync(cli),
        "record-drill" => await RecordDrillCommand.RunAsync(cli),
        _ => Unknown(mode)
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[history-bench] {mode} 失败：{ex.GetType().Name}: {ex.Message}");
    return 1;
}

static int Unknown(string mode)
{
    Console.Error.WriteLine($"无法识别的模式：{mode}");
    PrintHelp();
    return 2;
}

static void PrintHelp()
{
    Console.WriteLine("""
        Scada.HistoryBenchmark — PostgreSQL 历史后端准入工具链

        用法：
          Scada.HistoryBenchmark [benchmark] --backend sqlite|postgresql [--rows 50000 --tags 100 --batch 500 --queries 20]
                                 [--sqlite-root <dir>] [--report <file>] [--evidence-dir <dir>] [--commit <sha>]
             微基准；PostgreSQL + --evidence-dir 写 capacity-calibration 准入证据。

          Scada.HistoryBenchmark soak --backend postgresql|sqlite --duration-hours 72 --tags 100 --rows-per-cycle 500
                                 --batch 500 --interval-seconds 5 --report <checkpoint.json> [--resume] [--reset]
                                 [--evidence-dir <dir>] [--max-cycles <n>] [--base-ts <unix-ms>] [--commit <sha>]
             72h 长稳（可断点续跑）；完成后写 field-soak-72h 准入证据。短时 dry-run 用较小的 --duration-hours 并指向临时证据目录。

          Scada.HistoryBenchmark dual-write --tags 5 --samples-per-tag 40 --batch 500 [--base-ts <unix-ms>]
                                 [--report <file>] [--evidence-dir <dir>] [--commit <sha>]
             同一输入分别写 SQLite 与 PostgreSQL 并逐接口对比；PostgreSQL 目标表会被清空（仅限专用基准库）。

          Scada.HistoryBenchmark capacity [--tags 1000 --sample-seconds 5 --raw-retention-months 12 --agg5-days 180
                                 --agg-hour-days 365 --bytes-per-raw-row 130 --bytes-per-agg-row 140 --wal-factor 0.35
                                 --backup-ratio 0.25 --backup-copies 2 --standbys 1 --wal-archive-days 14 --safety 1.25]
                                 [--report <file>]
             输出生产容量推荐表计算模型（不传 --tags 输出内置 小/中/大 场景）。

          Scada.HistoryBenchmark readiness [--evidence-dir <dir>] [--report <file>] [--server-major 16 --server-version <ver>]
             评估生产可选准入门禁；设置 SCADA_HISTORY_BENCH_POSTGRES 时自动探测服务器主版本。退出码 0=生产可选，3=仍为实验。

          Scada.HistoryBenchmark record-drill --gate replication-failover|pitr-restore --evidence-dir <dir> --ok true|false
                                 --metric k=v ... --fact k=v ... [--started-at <iso>] [--finished-at <iso>]
             把现场真实执行的切换/PITR 演练结果记录为结构化证据（演练本身由 DBA 按运维手册执行）。

        环境变量：
          SCADA_HISTORY_BENCH_POSTGRES  PostgreSQL 连接串（示例：Host=127.0.0.1;Port=5432;Database=scada_history;Username=postgres;Password=...）
        """);
}
