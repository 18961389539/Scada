namespace Scada.Core.Scripting;

/// <summary>
/// 握手校验：独立成纯函数，才能在没有真实 Worker 进程的情况下覆盖"版本不匹配"路径。
/// </summary>
public static class ScriptHandshake
{
    public static string? Validate(CSharpScriptHello? hello, int expectedVersion)
    {
        if (hello is null) return "脚本工作进程未报告协议版本。";
        if (hello.ProtocolVersion != expectedVersion)
            return $"脚本工作进程协议版本为 v{hello.ProtocolVersion}，与服务器版本 v{expectedVersion} 不一致，请把服务器和 ScriptWorker 目录一并重新部署。";
        return null;
    }
}
