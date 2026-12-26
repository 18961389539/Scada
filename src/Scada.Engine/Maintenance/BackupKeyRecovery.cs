using System.Security.Cryptography;

namespace Scada.Engine.Maintenance;

/// <summary>
/// 备份加密密钥恢复辅助：只验证“当前口令 / 旧口令”哪个能解开指定加密包，不写回配置、不输出口令明文。
/// 恢复流程：先从凭据保管处取回口令（或备用离线保管），用 BackupTool keycheck 确认；
/// 可用旧口令打开时通过 BackupTool reencrypt 轮换为当前口令，确认新包 verify/drill 通过后再淘汰旧包。
/// </summary>
public static class BackupKeyRecovery
{
    public static async Task<BackupKeyCheck> CheckAsync(string backupPath, string? currentPassword, string? previousPassword, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(backupPath)) throw new FileNotFoundException("备份不存在", backupPath);
        var currentConfigured = !string.IsNullOrWhiteSpace(currentPassword);
        var previousConfigured = !string.IsNullOrWhiteSpace(previousPassword) && !string.Equals(currentPassword, previousPassword, StringComparison.Ordinal);
        if (!BackupArchive.IsEncrypted(backupPath))
            return new BackupKeyCheck(false, currentConfigured, previousConfigured, false, false, true, "备份包为明文 ZIP（未启用加密）；加密恢复流程不适用");

        var currentWorks = false;
        var previousWorks = false;
        if (currentConfigured) currentWorks = await CanDecryptAsync(backupPath, currentPassword!, cancellationToken);
        if (!currentWorks && previousConfigured) previousWorks = await CanDecryptAsync(backupPath, previousPassword!, cancellationToken);
        var ok = currentWorks || previousWorks;
        var detail = ok
            ? currentWorks
                ? "当前口令可打开加密包"
                : "仅旧口令（BackupPasswordPrevious）可打开加密包：请完成轮换确认后用 BackupTool reencrypt 更新为新口令，并核对凭据保管记录"
            : currentConfigured || previousConfigured
                ? "当前口令与旧口令均无法打开加密包：请从凭据保管处/离线介质取回正确口令，不要反复猜测导致误判；取回后用 BackupTool keycheck 验证，再执行 verify/drill"
                : "备份包已加密，但未提供当前口令或旧口令：请从凭据保管人处取回 BackupPassword（或 BackupPasswordPrevious）后再校验/恢复";
        return new BackupKeyCheck(true, currentConfigured, previousConfigured, currentWorks, previousWorks, ok, detail);
    }

    private static async Task<bool> CanDecryptAsync(string path, string password, CancellationToken ct)
    {
        var temp = Path.Combine(Path.GetTempPath(), "scada-keycheck-" + Guid.NewGuid().ToString("N") + BackupService.PlainSuffix);
        try
        {
            await BackupArchive.DecryptAsync(path, temp, password, ct);
            return true;
        }
        catch (Exception ex) when (ex is BackupArchiveException or IOException or UnauthorizedAccessException or CryptographicException)
        {
            return false;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 临时文件清理失败不影响检查结论 */ }
        }
    }
}
