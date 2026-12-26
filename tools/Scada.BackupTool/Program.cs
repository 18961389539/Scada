using System.Text.Json;
using System.Text.Encodings.Web;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scada.Core.Options;
using Scada.Engine.Maintenance;

// 离线备份工具：在停机窗口内校验、预演、演练与还原完整备份，不依赖正在运行的服务。
// 用法：
//   Scada.BackupTool verify  --backup <full_*.zip | full_*.zip.enc> [--password <口令>]
//   Scada.BackupTool plan    --backup <full_*.zip | full_*.zip.enc> [--target <目录>] [--password <口令>] [--report <结果.json>]
//   Scada.BackupTool drill   --backup <full_*.zip | full_*.zip.enc> [--password <口令>] [--report <结果.json>]
//   Scada.BackupTool restore --backup <full_*.zip | full_*.zip.enc> --target <目录> [--replace] [--password <口令>] [--report <结果.json>]
//   Scada.BackupTool keycheck --backup <full_*.zip.enc> [--password <当前口令>] [--previous-password <旧口令>] [--report <结果.json>]
//   Scada.BackupTool reencrypt --backup <full_*.zip.enc> [--target <新包路径>] [--password <旧口令>] --new-password <新口令>

// Windows 控制台默认不是 UTF-8，不显式设置会把中文输出成乱码。
Console.OutputEncoding = System.Text.Encoding.UTF8;

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    PrintUsage();
    return 2;
}

var command = args[0];
var promptPassword = false;
var promptNewPassword = false;
var replaceTarget = false;
string? backupPath = null, targetPath = null, reportPath = null, password = Environment.GetEnvironmentVariable("SCADA_BACKUP_PASSWORD"), newPassword = null,
    previousPassword = Environment.GetEnvironmentVariable("SCADA_BACKUP_PASSWORD_PREVIOUS");
for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--prompt-password": promptPassword = true; break;
        case "--prompt-new-password": promptNewPassword = true; break;
        case "--replace": replaceTarget = true; break;
        case "--new-password" when i + 1 < args.Length: newPassword = args[++i]; break;
        case "--backup" when i + 1 < args.Length: backupPath = args[++i]; break;
        case "--target" when i + 1 < args.Length: targetPath = args[++i]; break;
        case "--report" when i + 1 < args.Length: reportPath = args[++i]; break;
        // 口令也可以从 SCADA_BACKUP_PASSWORD 读：命令行参数会进进程列表与运维记录。
        case "--password" when i + 1 < args.Length: password = args[++i]; break;
        // 口令轮换期间仅用于确认旧包可解；与 Scada:BackupPasswordPrevious 语义一致。
        case "--previous-password" when i + 1 < args.Length: previousPassword = args[++i]; break;
        default:
            Console.Error.WriteLine($"无法识别的参数：{args[i]}");
            PrintUsage();
            return 2;
    }
}

if (string.IsNullOrWhiteSpace(backupPath))
{
    Console.Error.WriteLine("缺少 --backup 参数");
    return 2;
}

if (promptPassword)
{
    if (Console.IsInputRedirected) { Console.Error.WriteLine("Password prompt requires an interactive console."); return 2; }
    var entered = ReadHidden("Backup password (hidden): ");
    if (entered is null) return 2;
    password = entered;
}

if (promptNewPassword)
{
    if (Console.IsInputRedirected) { Console.Error.WriteLine("New password prompt requires an interactive console."); return 2; }
    var first = ReadHidden("New backup password (hidden): ");
    var second = first is null ? null : ReadHidden("Repeat new backup password: ");
    if (first is null || second is null) return 2;
    if (!string.Equals(first, second, StringComparison.Ordinal))
    {
        Console.Error.WriteLine("两次输入的新口令不一致，未做任何改动。");
        return 2;
    }
    newPassword = first;
}

var full = Path.GetFullPath(backupPath);
if (!File.Exists(full))
{
    Console.Error.WriteLine($"备份不存在：{full}");
    return 1;
}

var service = new BackupService(
    Options.Create(new ScadaSettings
    {
        BackupRoot = Path.GetDirectoryName(full)!,
        ConfigDbPath = Path.Combine(Path.GetDirectoryName(full)!, "unused.db"),
        BackupPassword = password
    }),
    NullLogger<BackupService>.Instance);

var encrypted = BackupArchive.IsEncrypted(full);
if (encrypted && string.IsNullOrWhiteSpace(password) && string.IsNullOrWhiteSpace(previousPassword) && command != "keycheck")
{
    Console.Error.WriteLine("这是加密备份包，请用 --password 或环境变量 SCADA_BACKUP_PASSWORD 提供口令。");
    return 2;
}

try
{
    switch (command)
    {
        case "verify":
        {
            var verification = await service.VerifyAsync(Path.GetFileName(full), default);
            if (verification.Valid)
            {
                var manifest = verification.Manifest!;
                Console.WriteLine($"校验通过：{manifest.Devices} 台设备 / {manifest.Tags} 个测点 / {manifest.AlarmRules} 条报警规则 / {manifest.HistoryFiles} 个历史库");
                Console.WriteLine($"生成时间：{manifest.CreatedAt:yyyy-MM-dd HH:mm:ss}Z，应用版本 {manifest.AppVersion}，{(manifest.Encrypted ? "已加密" : "明文")}");
                if (verification.Compatibility is { } compatibility)
                {
                    Console.WriteLine($"包格式 v{manifest.FormatVersion}，兼容性：{compatibility.Status}（{(compatibility.CanRestore ? "可恢复" : "不可恢复")}）");
                    foreach (var reason in compatibility.Reasons) Console.WriteLine("  - " + reason);
                    foreach (var warning in compatibility.Warnings) Console.WriteLine("  ! " + warning);
                }
                return 0;
            }

            Console.Error.WriteLine("校验失败：");
            foreach (var problem in verification.Problems) Console.Error.WriteLine($"  - {problem}");
            return 1;
        }
        case "plan":
        {
            var preview = await service.PlanRestoreAsync(Path.GetFileName(full), targetPath, default);
            Console.WriteLine($"恢复预演{(preview.Ready ? "通过" : "未通过")}：{preview.FileName}");
            if (preview.Compatibility is { } compatibility)
                Console.WriteLine($"兼容性：{compatibility.Status}；当前版本 {compatibility.CurrentProductVersion}；备份版本 {compatibility.BackupProductVersion ?? "旧包未记录"}");
            if (preview.Plan is { } plan)
            {
                Console.WriteLine($"计划 {plan.PlanId}：{plan.Steps.Count} 个步骤，{plan.Mappings.Count} 项映射");
                foreach (var step in plan.Steps) Console.WriteLine($"  {step.Order,2}. {step.Title} — {step.Description}");
                foreach (var db in plan.Compatibility.Databases.Where(x => x.PendingMigrations.Count > 0))
                    Console.WriteLine($"待迁移：{db.Database} {db.PendingMigrations.Count} 项（最新 {db.PendingMigrations[^1]}）");
            }
            foreach (var problem in preview.Problems) Console.Error.WriteLine("  - " + problem);
            if (reportPath is not null) WriteReport(reportPath, preview);
            return preview.Ready ? 0 : 1;
        }
        case "drill":
        {
            var drill = await service.DrillAsync(Path.GetFileName(full), default);
            Console.WriteLine($"恢复演练{(drill.Ok ? "通过" : "失败")}：{drill.FileName}（耗时 {drill.DurationMs} ms）");
            Console.WriteLine($"设备 {drill.Devices} 台，测点 {drill.Tags} 个，历史库 {drill.HistoryFiles} 个；恢复到的数据时间点：{FormatDataThrough(drill.DataThroughTs)}");
            if (drill.SpotChecks is { } spot)
            {
                Console.WriteLine("备份后抽查：");
                Console.WriteLine(spot.History is null
                    ? "  - 历史趋势：无样本（跳过）"
                    : $"  - 历史趋势：测点 #{spot.History.TagId}，窗口内 {spot.History.Points} 点，{(spot.History.Ok ? "通过" : "失败：" + spot.History.Detail)}");
                Console.WriteLine(spot.Report is null
                    ? "  - 签批报告：无样本（跳过）"
                    : $"  - 签批报告：报表 #{spot.Report.RunId}（{spot.Report.Status}，审批 {spot.Report.Approvals} 条），归档哈希/签名/审批 {(spot.Report.Ok ? "全部通过" : "失败：" + spot.Report.Detail)}");
                Console.WriteLine(spot.Traceability is null
                    ? "  - SN 链路：无样本（跳过）"
                    : $"  - SN 链路：{spot.Traceability.Sn}（任务 #{spot.Traceability.JobId}，扫码流水 {spot.Traceability.ScanEvents} 条），{(spot.Traceability.Ok ? "完整" : "不完整：" + spot.Traceability.Detail)}");
                if (spot.Recovery is { } recovery)
                    Console.WriteLine($"  - 画面/权限：画面 {recovery.PublishedScreens}/{recovery.Screens} 已发布，布局 {recovery.PublishedLayouts}/{recovery.Layouts} 已发布，用户 {recovery.Users}，角色 {recovery.Roles}，角色分配 {recovery.RoleAssignments}，{(recovery.Ok ? "通过" : "失败：" + recovery.Detail)}");
            }
            PrintRemaining(drill.DeploymentRemaining);
            if (reportPath is not null) WriteReport(reportPath, drill);
            if (!drill.Ok)
            {
                Console.Error.WriteLine("演练失败：");
                foreach (var problem in drill.Problems) Console.Error.WriteLine($"  - {problem}");
                return 1;
            }
            return 0;
        }
        case "restore":
        {
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                Console.Error.WriteLine("还原需要 --target 参数");
                return 2;
            }

            var output = new SynchronousProgress(p =>
                Console.WriteLine($"[{p.Order,2}/12] {p.Title}：{p.Status} — {p.Detail}"));
            var report = await service.RestoreWithRecoveryAsync(
                Path.GetFileName(full), targetPath,
                new RestoreExecutionOptions
                {
                    AllowNonEmptyTarget = replaceTarget,
                    ReportPath = reportPath is null ? null : Path.GetFullPath(reportPath)
                },
                output, default);
            Console.WriteLine($"还原{(report.Ok ? "完成" : "失败")}：{report.TargetRoot}");
            Console.WriteLine($"文件 {report.Files} 个，设备 {report.Devices} 台，测点 {report.Tags} 个，报警规则 {report.AlarmRules} 条");
            Console.WriteLine($"耗时 {report.DurationMs} ms；恢复到的数据时间点：{FormatDataThrough(report.DataThroughTs)}");
            if (report.Health is { } health)
                Console.WriteLine($"自动健康检查：{(health.Ok ? "通过" : "失败")}（{health.Checks.Count} 项）");
            if (report.RollbackBackupPath is not null)
                Console.WriteLine($"恢复前环境回滚点：{report.RollbackBackupPath}");
            if (report.RolledBack) Console.WriteLine("恢复失败后已回滚到恢复前环境。");
            if (!string.IsNullOrWhiteSpace(report.LogPath)) Console.WriteLine($"恢复报告：{report.LogPath}");
            PrintRemaining(report.DeploymentRemaining);
            if (!report.Ok)
            {
                Console.Error.WriteLine("恢复失败：" + (report.Error ?? "未知错误"));
                return 1;
            }
            return 0;
        }
        case "keycheck":
        {
            var check = await BackupKeyRecovery.CheckAsync(full, password, previousPassword, default);
            Console.WriteLine($"备份加密：{(check.Encrypted ? "是" : "否")}；当前口令已配置：{(check.CurrentPasswordConfigured ? "是" : "否")}（可解开：{(check.CurrentKeyWorks ? "是" : "否")}）；旧口令已配置：{(check.PreviousPasswordConfigured ? "是" : "否")}（可解开：{(check.PreviousKeyWorks ? "是" : "否")}）");
            Console.WriteLine($"结论：{(check.Ok ? "可恢复" : "不可恢复")} — {check.Detail}");
            if (reportPath is not null) WriteReport(reportPath, check);
            return check.Ok ? 0 : 1;
        }
        case "reencrypt":
        {
            if (string.IsNullOrWhiteSpace(password))
            {
                Console.Error.WriteLine("重新加密需要旧口令：--password、SCADA_BACKUP_PASSWORD 或 --prompt-password。");
                return 2;
            }

            if (string.IsNullOrWhiteSpace(newPassword))
            {
                Console.Error.WriteLine("重新加密需要新口令：--new-password 或 --prompt-new-password。");
                return 2;
            }

            var target = string.IsNullOrWhiteSpace(targetPath)
                ? Path.Combine(Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full) + ".reenc" + BackupService.EncryptedSuffix)
                : Path.GetFullPath(targetPath);
            var result = await BackupReencrypt.RunAsync(full, target, password, newPassword, default);
            Console.WriteLine($"重新加密完成：{result.TargetPath}（{result.Bytes} 字节）");
            Console.WriteLine($"旧包保持原样：{result.SourcePath}");
            Console.WriteLine("请先用 verify 校验新包并确认能还原，再手动删除旧包；保留策略不会替你判断口令是否已交接。");
            return 0;
        }
        default:
            Console.Error.WriteLine($"未知命令：{command}");
            PrintUsage();
            return 2;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"执行失败：{ex.Message}");
    return 1;
}

static void PrintUsage()
{
    Console.WriteLine("""
        Scada.BackupTool —— 离线校验、预演、演练、还原与轮换完整备份

          Scada.BackupTool verify  --backup <full_*.zip | full_*.zip.enc> [--password <口令>]
          Scada.BackupTool plan    --backup <full_*.zip | full_*.zip.enc> [--target <目录>] [--password <口令>] [--report <结果.json>]
          Scada.BackupTool drill   --backup <full_*.zip | full_*.zip.enc> [--password <口令>] [--report <结果.json>]
          Scada.BackupTool restore --backup <full_*.zip | full_*.zip.enc> --target <目录> [--replace] [--password <口令>] [--report <结果.json>]
          Scada.BackupTool keycheck --backup <full_*.zip.enc> [--password <当前口令>] [--previous-password <旧口令>] [--report <结果.json>]
          Scada.BackupTool reencrypt --backup <full_*.zip.enc> [--target <新包路径>] [--password <旧口令>] --new-password <新口令>

        加密包（.zip.enc）必须提供口令；也可用环境变量 SCADA_BACKUP_PASSWORD，避免口令进命令历史。使用 --prompt-password 可在交互控制台隐藏输入口令。
        默认只允许还原到空目录；--replace 明确允许替换非空目标，会先把当前环境打包到回滚点，失败时自动回滚，执行前请先停止服务。
        plan 读取 manifest → 校验版本/数据库兼容/文件完整性 → 输出 12 步恢复计划、文件映射、待执行迁移和健康检查项。
        drill 在离线环境完整走一遍校验→还原到临时目录→完整性/数量/结构检查→抽查历史趋势、签批报告、SN 链路与画面/权限，并列出空白机仍需补齐的部署配置。
        restore/drill 的 --report 把耗时、恢复到的数据时间点与仍需补齐的部署配置写成 JSON，作为空白机恢复验收记录；站点恢复清单默认读取备份包旁的 recovery-checklist.json（见 docs/recovery-checklist.md）。
        keycheck 只验证当前/旧口令能否解开加密包（不写出明文、不记录口令），用于口令轮换后的密钥恢复核对；必要时再用 reencrypt 轮换。
        reencrypt 用新口令重写一份同目录新包，旧包保持不变；新包必须通过回读比对才会留下，确认无误后再手动删除旧包。
        reencrypt 的新口令用 --prompt-new-password 隐藏输入并要求二次确认，避免打错后新包永久不可解。
        """);
}

static string FormatDataThrough(long? ts) =>
    ts is null ? "无数据" : $"{DateTimeOffset.FromUnixTimeMilliseconds(ts.Value):yyyy-MM-dd HH:mm:ss}Z";

static void PrintRemaining(IReadOnlyList<string>? remaining)
{
    Console.WriteLine("仍需补齐的部署配置：");
    if (remaining is null || remaining.Count == 0) Console.WriteLine("  - 无");
    else foreach (var item in remaining) Console.WriteLine($"  - {item}");
}

static void WriteReport(string path, object value)
{
    var full = Path.GetFullPath(path);
    var json = JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });
    File.WriteAllText(full, json);
    Console.WriteLine($"验收记录已写入：{full}");
}

// 交互式隐藏输入；Esc 取消返回 null，由调用方决定退出码。
static string? ReadHidden(string label)
{
    Console.Write(label);
    var input = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return input.ToString(); }
        if (key.Key == ConsoleKey.Escape) { Console.WriteLine(); return null; }
        if (key.Key == ConsoleKey.Backspace) { if (input.Length > 0) input.Length--; }
        else if (!char.IsControl(key.KeyChar)) input.Append(key.KeyChar);
    }
}

sealed class SynchronousProgress(Action<RestoreProgress> callback) : IProgress<RestoreProgress>
{
    public void Report(RestoreProgress value) => callback(value);
}
