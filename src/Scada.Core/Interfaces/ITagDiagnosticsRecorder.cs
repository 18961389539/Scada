using Scada.Core.Models;

namespace Scada.Core.Interfaces;

/// <summary>
/// 测点诊断旁路记录口。采集/历史/推送链路只在 <see cref="HasActiveSessions"/> 为真时才做测点级判断，
/// 没有打开的诊断会话或临时跟踪时只多一次布尔读取，不产生对象分配、队列或额外读取。
/// 所有方法都不得反向影响调用方流程：实现方吞掉自身异常，调用方也只把它当只读观测。
/// </summary>
public interface ITagDiagnosticsRecorder
{
    /// <summary>当前是否存在任何打开的诊断会话或临时跟踪；关闭/过期后回到 false。</summary>
    bool HasActiveSessions { get; }

    /// <summary>指定测点当前是否在录制窗口内（滑动查看会话或临时跟踪未过期）。</summary>
    bool IsRecording(int tagId);

    /// <summary>记录一次采集结果（成功、通信失败、转换失败或质量异常均记录）。</summary>
    void RecordSample(TagDiagnosticsSampleDraft sample);

    /// <summary>回填样本的历史归档结果；状态取 <see cref="TagDiagnosticsArchiveStatus"/>。</summary>
    void RecordArchive(int tagId, long ts, string status, long? archiveTs, string? error, string? detail = null);

    /// <summary>回填样本的 Web 实时推送结果；状态取 <see cref="TagDiagnosticsPushStatus"/>。</summary>
    void RecordPush(int tagId, long ts, string status, int subscribers, long? pushTs, string? error);
}