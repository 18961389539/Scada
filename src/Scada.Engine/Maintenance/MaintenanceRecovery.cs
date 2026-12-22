using Scada.Core.Options;

namespace Scada.Engine.Maintenance;

/// <summary>数据库维护失败后的可执行恢复路径（固定顺序，按失败操作补充现场信息）。</summary>
public static class MaintenanceRecovery
{
    public static IReadOnlyList<string> Guide(
        string operation,
        string stage,
        ScadaSettings settings,
        string? lastBackupFile = null,
        DateTimeOffset? lastBackupAt = null,
        string? extraContext = null)
    {
        var steps = new List<string>
        {
            "保留现场：不要删除 data 目录，不要手工改写正在使用的 .db / .db-wal / .db-shm 文件。",
            $"查看服务日志和“维护中心 → 数据库异常处理报告”（操作：{operation}；阶段：{stage}），确认是磁盘空间、文件权限、数据库被占用还是文件损坏。",
            $"确认历史盘（{settings.HistoryRoot}）和配置库所在盘仍有足够可用空间；若空间不足，先清理磁盘或迁移历史目录后重试。",
            "采集服务无需停机：确认磁盘与权限正常后，在维护中心再次点击“立即维护”或对应操作即可重试；只读核验可先执行“完整性检查”。"
        };
        if (extraContext is not null) steps.Insert(2, extraContext);
        if (!string.IsNullOrWhiteSpace(lastBackupFile))
        {
            steps.Add($"若确认数据库文件损坏且重试无效：停止服务，先复制当前 data 目录留档，再用发布包中的 BackupTool 与 Restore-ScadaService.ps1 / restore.sh 从最近一次成功完整备份 {lastBackupFile}（{lastBackupAt:yyyy-MM-dd HH:mm:ss} UTC）恢复；恢复后执行一次完整性检查。");
        }
        else
        {
            steps.Add("若确认数据库文件损坏且重试无效：停止服务，先复制当前 data 目录留档，再用最近一次成功完整备份配合发布包中的 BackupTool 与 Restore-ScadaService.ps1 / restore.sh 恢复；恢复后执行一次完整性检查。");
        }
        steps.Add("恢复后核对历史缺口与报警残留，并在“维护中心”确认预计删除量预览正常后再开启自动清理。");
        return steps;
    }
}