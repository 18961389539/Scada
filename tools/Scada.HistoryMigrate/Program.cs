using System.Text;
using System.Text.Json;
using Scada.Engine.History;

// SQLite 历史库 → PostgreSQL 迁移工具（用于生产演练与现场切换）。
// 目标连接串只从 SCADA_HISTORY_MIGRATE_TARGET 读取，避免进入进程命令行。
// 用法：
//   Scada.HistoryMigrate preflight --source <historyRoot> [--report <file>]
//   Scada.HistoryMigrate preview   --source <historyRoot> [--report <file>]
//   Scada.HistoryMigrate migrate   --source <historyRoot> --run-id <id> [--resume] [--report <file>] [--evidence-dir <dir>]
//   Scada.HistoryMigrate verify    --source <historyRoot> --run-id <id> [--report <file>] [--evidence-dir <dir>]
//   Scada.HistoryMigrate rollback  --source <historyRoot> --run-id <id> [--report <file>]
// 退出码：0 成功；1 校验失败/迁移失败；2 参数/环境缺失；3 preflight 不能开始。
Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0 || args[0] is "-h" or "--help")
{
    PrintHelp();
    return args.Length == 0 ? 2 : 0;
}
var command = args[0].ToLowerInvariant();
if (command is not ("preflight" or "preview" or "migrate" or "verify" or "rollback"))
{
    Console.Error.WriteLine("未知命令：" + command);
    PrintHelp();
    return 2;
}
string? source = null, runId = null, reportPath = null, evidenceDir = null;
var resume = false;
for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--source" when i + 1 < args.Length: source = args[++i]; break;
        case "--run-id" when i + 1 < args.Length: runId = args[++i]; break;
        case "--report" when i + 1 < args.Length: reportPath = args[++i]; break;
        case "--evidence-dir" when i + 1 < args.Length: evidenceDir = args[++i]; break;
        case "--resume": resume = true; break;
        case "-h" or "--help": PrintHelp(); return 0;
        default: Console.Error.WriteLine("无法识别的参数：" + args[i]); return 2;
    }
}
var target = Environment.GetEnvironmentVariable("SCADA_HISTORY_MIGRATE_TARGET");
if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
{
    Console.Error.WriteLine("缺少 --source 或环境变量 SCADA_HISTORY_MIGRATE_TARGET（目标 PostgreSQL 连接串只从环境变量读取）。");
    return 2;
}
if (command is "migrate" or "verify" or "rollback" && string.IsNullOrWhiteSpace(runId))
{
    Console.Error.WriteLine($"{command} 需要 --run-id");
    return 2;
}
if (command == "rollback" && !string.IsNullOrWhiteSpace(evidenceDir))
    Console.Error.WriteLine("[migrate] 提示：rollback 不会写入 sqlite-migration 准入证据。");
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
try
{
    var service = new HistoryMigrationService(source, target);
    object result;
    int exitCode;
    switch (command)
    {
        case "preflight":
        {
            var preflight = await service.PreflightAsync();
            result = preflight;
            exitCode = preflight.CanStart ? 0 : 3;
            break;
        }
        case "preview":
        {
            var preview = await service.PreviewAsync();
            result = preview;
            exitCode = 0;
            break;
        }
        case "migrate":
        {
            var report = await service.MigrateAsync(runId!, resume, progress: message => Console.Error.WriteLine("[migrate] " + message));
            result = report;
            exitCode = report.Status == "Completed" && report.Verified ? 0 : 1;
            if (!string.IsNullOrWhiteSpace(evidenceDir))
            {
                var path = await PostgresProductionReadiness.WriteEvidenceAsync(evidenceDir, service.CreateEvidence(report));
                Console.Error.WriteLine($"[migrate] sqlite-migration 证据已写入 {path}（ok={report.Status == "Completed" && report.Verified}）");
            }
            break;
        }
        case "verify":
        {
            var report = await service.VerifyAsync(runId!);
            result = report;
            exitCode = report.Verified ? 0 : 1;
            if (!string.IsNullOrWhiteSpace(evidenceDir))
            {
                var path = await PostgresProductionReadiness.WriteEvidenceAsync(evidenceDir, service.CreateEvidence(report));
                Console.Error.WriteLine($"[migrate] sqlite-migration 证据已写入 {path}（ok={report.Verified}）");
            }
            break;
        }
        default:
        {
            await service.RollbackAsync(runId!);
            result = new { runId, status = "RolledBack" };
            exitCode = 0;
            break;
        }
    }
    var text = JsonSerializer.Serialize(result, json);
    Console.WriteLine(text);
    if (!string.IsNullOrWhiteSpace(reportPath))
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        var temp = Path.GetFullPath(reportPath) + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(temp, text);
        File.Move(temp, Path.GetFullPath(reportPath), overwrite: true);
    }
    return exitCode;
}
catch (Exception ex)
{
    Console.Error.WriteLine("迁移失败：" + ex.Message);
    return 1;
}

static void PrintHelp()
{
    Console.WriteLine("""
        Scada.HistoryMigrate — SQLite 历史库 → PostgreSQL 迁移/演练工具

        环境变量：
          SCADA_HISTORY_MIGRATE_TARGET  目标 PostgreSQL 连接串（只从环境变量读取，避免出现在进程命令行）

        命令：
          preflight --source <historyRoot> [--report <file>]
              迁移前只读预检：源分片/指纹/WAL 活跃告警/容量估算、目标服务器版本与建表权限、目标是否为空。
              退出码 0=可开始，3=存在阻断项（--report 输出每项 pass/warn/fail）。
          preview   --source <historyRoot> [--report <file>]
              统计原始/聚合分片与行数、源指纹；目标非空时 CanStart=false。
          migrate   --source <historyRoot> --run-id <id> [--resume] [--report <file>] [--evidence-dir <dir>]
              按 (TagId,Ts) 游标分批写入空目标库，进度表记录最后键；失败/中断保留进度，--resume 续跑；
              结束时比对三张表行数与规范化内容摘要（SHA-256 累加），不一致自动清空目标并回滚。
              --evidence-dir 在结束时写 sqlite-migration 准入证据（成功或失败都会记录）。
          verify    --source <historyRoot> --run-id <id> [--report <file>] [--evidence-dir <dir>]
              重新扫描源库并与目标库三张表逐行数/摘要比对；通过可写 sqlite-migration 证据。
          rollback  --source <historyRoot> --run-id <id> [--report <file>]
              清空目标历史表并标记 RolledBack；已完成（Completed）的运行拒绝自动清除，避免误删已验收数据。

        现场切换顺序：停写源历史库并 checkpoint → preflight → preview → migrate → verify → 切换 History:Backend=postgresql
        → 启动服务并健康检查；保留 SQLite 源目录只读作为回切路径。详见 docs/postgresql-history-operations.md。
        """);
}
