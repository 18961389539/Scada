using Scada.Core.Calculations;
using Scada.Core.Entities;

namespace Scada.Engine.Calculations;

/// <summary>
/// 运行时只执行已发布副本。字段清单在 <see cref="CalcScriptRelease"/>，这里只决定何时套用。
/// </summary>
public static class CalcJobPublishedSync
{
    public static void UsePublished(CalcJob job)
    {
        if (!job.IsScript || job.PublishedRevision == 0) return;
        CalcScriptRelease.FromPublished(job).WriteDraft(job);
    }
}