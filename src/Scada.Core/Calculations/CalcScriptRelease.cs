using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Calculations;

/// <summary>
/// 一份脚本发布快照。草稿、已发布列和发布历史都从这里进出，避免保存、发布、回退和运行时各抄一份。
/// </summary>
public sealed record CalcScriptRelease(
    string Script,
    string ReadTags,
    string WriteTags,
    int HistoryWindowSec,
    bool AlarmSnapshot,
    long Revision,
    string Libraries,
    string LibrarySource,
    CalcTrigger Trigger,
    int IntervalMs,
    double ChangeDeadband,
    int ChangeCooldownMs,
    AlarmLevel AlarmMinLevel,
    bool AlarmOnRaise,
    bool AlarmOnAck,
    bool AlarmOnRecover)
{
    public static CalcScriptRelease FromDraft(CalcJob job, long revision, string librarySource) => new(
        job.Script, job.ReadTags, job.WriteTags, job.HistoryWindowSec, job.AlarmSnapshot,
        revision, job.Libraries, librarySource,
        job.Trigger, job.IntervalMs, job.ChangeDeadband, job.ChangeCooldownMs,
        job.AlarmMinLevel, job.AlarmOnRaise, job.AlarmOnAck, job.AlarmOnRecover);

    public static CalcScriptRelease FromPublished(CalcJob job) => new(
        job.PublishedScript, job.PublishedReadTags, job.PublishedWriteTags,
        job.PublishedHistoryWindowSec, job.PublishedAlarmSnapshot, job.PublishedRevision,
        job.PublishedLibraries, job.PublishedLibrarySource,
        job.PublishedTrigger, job.PublishedIntervalMs, job.PublishedChangeDeadband, job.PublishedChangeCooldownMs,
        job.PublishedAlarmMinLevel, job.PublishedAlarmOnRaise, job.PublishedAlarmOnAck, job.PublishedAlarmOnRecover);

    public static CalcScriptRelease FromHistory(CalcJobPublication row) => new(
        row.Script, row.ReadTags, row.WriteTags, row.HistoryWindowSec, row.AlarmSnapshot, row.Revision,
        row.Libraries, row.LibrarySource,
        row.Trigger, row.IntervalMs, row.ChangeDeadband, row.ChangeCooldownMs,
        row.AlarmMinLevel, row.AlarmOnRaise, row.AlarmOnAck, row.AlarmOnRecover);

    /// <summary>写回草稿。不改任务版本号，库源码只存在于已发布副本。</summary>
    public void WriteDraft(CalcJob job)
    {
        job.Script = Script;
        job.ReadTags = ReadTags;
        job.WriteTags = WriteTags;
        job.HistoryWindowSec = HistoryWindowSec;
        job.AlarmSnapshot = AlarmSnapshot;
        job.Libraries = Libraries;
        job.Trigger = Trigger;
        job.IntervalMs = IntervalMs;
        job.ChangeDeadband = ChangeDeadband;
        job.ChangeCooldownMs = ChangeCooldownMs;
        job.AlarmMinLevel = AlarmMinLevel;
        job.AlarmOnRaise = AlarmOnRaise;
        job.AlarmOnAck = AlarmOnAck;
        job.AlarmOnRecover = AlarmOnRecover;
    }

    /// <summary>写回已发布列，列名保持不变，旧库不用迁移。</summary>
    public void WritePublished(CalcJob job)
    {
        job.PublishedScript = Script;
        job.PublishedReadTags = ReadTags;
        job.PublishedWriteTags = WriteTags;
        job.PublishedHistoryWindowSec = HistoryWindowSec;
        job.PublishedAlarmSnapshot = AlarmSnapshot;
        job.PublishedRevision = Revision;
        job.PublishedLibraries = Libraries;
        job.PublishedLibrarySource = LibrarySource;
        job.PublishedTrigger = Trigger;
        job.PublishedIntervalMs = IntervalMs;
        job.PublishedChangeDeadband = ChangeDeadband;
        job.PublishedChangeCooldownMs = ChangeCooldownMs;
        job.PublishedAlarmMinLevel = AlarmMinLevel;
        job.PublishedAlarmOnRaise = AlarmOnRaise;
        job.PublishedAlarmOnAck = AlarmOnAck;
        job.PublishedAlarmOnRecover = AlarmOnRecover;
    }

    /// <summary>旧工程包没有已发布调度字段时，只补触发、周期、死区和报警边沿。</summary>
    public void WriteSchedule(CalcJob job)
    {
        job.PublishedTrigger = Trigger;
        job.PublishedIntervalMs = IntervalMs;
        job.PublishedChangeDeadband = ChangeDeadband;
        job.PublishedChangeCooldownMs = ChangeCooldownMs;
        job.PublishedAlarmMinLevel = AlarmMinLevel;
        job.PublishedAlarmOnRaise = AlarmOnRaise;
        job.PublishedAlarmOnAck = AlarmOnAck;
        job.PublishedAlarmOnRecover = AlarmOnRecover;
    }

    public CalcJobPublication ToPublication(int jobId, string userName, long ts) => new()
    {
        JobId = jobId,
        Revision = Revision,
        Script = Script,
        ReadTags = ReadTags,
        WriteTags = WriteTags,
        HistoryWindowSec = HistoryWindowSec,
        AlarmSnapshot = AlarmSnapshot,
        Trigger = Trigger,
        IntervalMs = IntervalMs,
        ChangeDeadband = ChangeDeadband,
        ChangeCooldownMs = ChangeCooldownMs,
        AlarmMinLevel = AlarmMinLevel,
        AlarmOnRaise = AlarmOnRaise,
        AlarmOnAck = AlarmOnAck,
        AlarmOnRecover = AlarmOnRecover,
        Libraries = Libraries,
        LibrarySource = LibrarySource,
        Ts = ts,
        UserName = userName
    };

    public bool MatchesDraft(CalcJob job, string librarySource) => this == FromDraft(job, Revision, librarySource);
}
