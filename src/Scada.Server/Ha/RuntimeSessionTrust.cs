namespace Scada.Server.Ha;

/// <summary>
/// 主备监视会话信任：升主时若运行库有缺口则暂停下发，追平或操作员确认后恢复。
/// 信任位写入节点状态文件，避免进程重启后在缺口仍在时默认放开下发。
/// </summary>
public static class RuntimeSessionTrust
{
    /// <summary>未持久化过的旧状态视为已信任；显式 false 表示仍有未确认的升主缺口。</summary>
    public static bool Initial(bool? persisted) => persisted ?? true;

    /// <summary>
    /// 升主时：运行库仍落后则不信任。内存中落后为 0 不能单独用来恢复信任，
    /// 因为新主进程重启后落后计数会从 0 开始，并不代表尾段已经补齐。
    /// </summary>
    public static bool AfterPromote(long runtimeRowsBehind, bool currentlyTrusted) =>
        runtimeRowsBehind <= 0 && currentlyTrusted;

    /// <summary>备机完成一次运行库同步且落后为 0 时，可以恢复信任。</summary>
    public static bool AfterReplicationCatchUp(long runtimeRowsBehind, bool currentlyTrusted, bool observedSync) =>
        currentlyTrusted || (observedSync && runtimeRowsBehind <= 0);
}
