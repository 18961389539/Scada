using System.Text.Json;
using Scada.Engine.History;

// SQLite 历史库 → PostgreSQL 迁移工具（原型）。目标连接串只从 SCADA_HISTORY_MIGRATE_TARGET 读取，避免进入进程命令行。
// 用法：
//   Scada.HistoryMigrate preview --source <historyRoot>
//   Scada.HistoryMigrate migrate --source <historyRoot> --run-id <id> [--resume]
//   Scada.HistoryMigrate verify  --source <historyRoot> --run-id <id>
//   Scada.HistoryMigrate rollback --source <historyRoot> --run-id <id>
Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.Error.WriteLine("用法：preview|migrate|verify|rollback --source <historyRoot> [--run-id <id>] [--resume]");
    Console.Error.WriteLine("目标 PostgreSQL 连接串通过环境变量 SCADA_HISTORY_MIGRATE_TARGET 提供。");
    return 2;
}
var command = args[0];
string? source = null, runId = null;
var resume = false;
for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--source" when i + 1 < args.Length: source = args[++i]; break;
        case "--run-id" when i + 1 < args.Length: runId = args[++i]; break;
        case "--resume": resume = true; break;
        default: Console.Error.WriteLine("无法识别的参数：" + args[i]); return 2;
    }
}
var target = Environment.GetEnvironmentVariable("SCADA_HISTORY_MIGRATE_TARGET");
if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
{
    Console.Error.WriteLine("缺少 --source 或环境变量 SCADA_HISTORY_MIGRATE_TARGET");
    return 2;
}
try
{
    var service = new HistoryMigrationService(source, target);
    object result;
    switch (command)
    {
        case "preview": result = await service.PreviewAsync(); break;
        case "migrate":
            if (string.IsNullOrWhiteSpace(runId)) { Console.Error.WriteLine("migrate 需要 --run-id"); return 2; }
            result = await service.MigrateAsync(runId, resume); break;
        case "verify":
            if (string.IsNullOrWhiteSpace(runId)) { Console.Error.WriteLine("verify 需要 --run-id"); return 2; }
            result = await service.VerifyAsync(runId); break;
        case "rollback":
            if (string.IsNullOrWhiteSpace(runId)) { Console.Error.WriteLine("rollback 需要 --run-id"); return 2; }
            await service.RollbackAsync(runId); result = new { runId, status = "RolledBack" }; break;
        default: Console.Error.WriteLine("未知命令：" + command); return 2;
    }
    Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
    return command == "migrate" && result is HistoryMigrationReport report && report.Status != "Completed" ? 1 : 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("迁移失败：" + ex.Message);
    return 1;
}
