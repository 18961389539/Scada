using System.Reflection;
using Scada.Core.Calculations;
using Scada.Core.Entities;
using Scada.Core.Enums;

namespace Scada.Core.Tests;

/// <summary>
/// 发布列、草稿和发布历史共用 <see cref="CalcScriptRelease"/>。
/// 新增 Published* 列或历史字段却没进这份快照时，这里会失败。
/// </summary>
public class CalcScriptReleaseTests
{
    [Fact]
    public void PublishedColumnsRoundTripThroughOneRelease()
    {
        var source = new CalcJob();
        Stamp(source, published: true);
        var blank = PoisonedJob();
        CalcScriptRelease.FromPublished(source).WritePublished(blank);
        foreach (var property in PublishedProperties())
            Assert.Equal(property.GetValue(source), property.GetValue(blank));
    }

    [Fact]
    public void DraftFieldsBecomeEveryPublishedColumn()
    {
        var source = new CalcJob();
        Stamp(source, published: false);
        var blank = PoisonedJob();
        CalcScriptRelease.FromDraft(source, revision: 77, librarySource: "bundled-source").WritePublished(blank);
        Assert.Equal(77, blank.PublishedRevision);
        Assert.Equal("bundled-source", blank.PublishedLibrarySource);
        foreach (var published in PublishedProperties())
        {
            var draft = DraftTwin(published.Name);
            if (draft is null) continue;
            Assert.Equal(draft.GetValue(source), published.GetValue(blank));
        }
    }

    [Fact]
    public void HistoryRoundTripsOntoDraftAndPublishedColumns()
    {
        var row = new CalcJobPublication { JobId = 4, Ts = 9, UserName = "kept" };
        StampPublication(row);
        var draft = PoisonedJob();
        var release = CalcScriptRelease.FromHistory(row);
        release.WriteDraft(draft);
        foreach (var published in PublishedProperties())
        {
            var twin = DraftTwin(published.Name);
            if (twin is null) continue;
            Assert.Equal(HistoryProperty(published.Name).GetValue(row), twin.GetValue(draft));
        }

        var publishedJob = PoisonedJob();
        release.WritePublished(publishedJob);
        foreach (var published in PublishedProperties())
            Assert.Equal(HistoryProperty(published.Name).GetValue(row), published.GetValue(publishedJob));
    }

    [Fact]
    public void PublicationCarriesEveryHistoryPayloadField()
    {
        var source = new CalcJob();
        Stamp(source, published: true);
        var row = CalcScriptRelease.FromPublished(source).ToPublication(3, "operator", 11);
        Assert.Equal(3, row.JobId);
        Assert.Equal("operator", row.UserName);
        Assert.Equal(11, row.Ts);
        foreach (var property in typeof(CalcJobPublication).GetProperties().Where(x => x.CanWrite))
        {
            if (property.Name is nameof(CalcJobPublication.Id) or nameof(CalcJobPublication.JobId)
                or nameof(CalcJobPublication.Ts) or nameof(CalcJobPublication.UserName) || IsPublicationMetadata(property.Name))
                continue;
            var published = typeof(CalcJob).GetProperty(PublishedName(property.Name));
            Assert.NotNull(published);
            Assert.Equal(published!.GetValue(source), property.GetValue(row));
        }
    }

    private static IEnumerable<PropertyInfo> PublishedProperties() =>
        typeof(CalcJob).GetProperties().Where(x => x.CanWrite && x.Name.StartsWith("Published", StringComparison.Ordinal));

    private static PropertyInfo? DraftTwin(string publishedName) => publishedName switch
    {
        nameof(CalcJob.PublishedRevision) or nameof(CalcJob.PublishedLibrarySource) => null,
        _ => typeof(CalcJob).GetProperty(publishedName["Published".Length..])
    };

    private static PropertyInfo HistoryProperty(string publishedName) =>
        typeof(CalcJobPublication).GetProperty(publishedName["Published".Length..])
        ?? throw new InvalidOperationException(publishedName);

    private static string PublishedName(string historyName) => "Published" + historyName;

    private static CalcJob PoisonedJob()
    {
        var job = new CalcJob();
        Stamp(job, published: true, poison: true);
        Stamp(job, published: false, poison: true);
        return job;
    }

    private static void Stamp(CalcJob job, bool published, bool poison = false)
    {
        foreach (var publishedProperty in PublishedProperties())
        {
            var target = published
                ? publishedProperty
                : DraftTwin(publishedProperty.Name);
            if (target is null) continue;
            target.SetValue(job, Sample(target.PropertyType, poison));
        }
    }

    private static void StampPublication(CalcJobPublication row)
    {
        foreach (var property in typeof(CalcJobPublication).GetProperties().Where(x => x.CanWrite))
        {
            if (property.Name is nameof(CalcJobPublication.Id) or nameof(CalcJobPublication.JobId)
                or nameof(CalcJobPublication.Ts) or nameof(CalcJobPublication.UserName) || IsPublicationMetadata(property.Name))
                continue;
            property.SetValue(row, Sample(property.PropertyType, poison: false));
        }
    }

    // 发布审计元数据由发布流程单独写入（审批人/库版本/耗时/上一版本），不属于脚本快照载荷。
    // 完整性与签名字段（哈希/签名/密钥/审批状态）同样由发布流程单独回填，不随 CalcScriptRelease 往返。
    private static bool IsPublicationMetadata(string name) => name is nameof(CalcJobPublication.Approver)
        or nameof(CalcJobPublication.ApprovedTs) or nameof(CalcJobPublication.LibraryVersions)
        or nameof(CalcJobPublication.CompileMs) or nameof(CalcJobPublication.PreviousPublicationId)
        or nameof(CalcJobPublication.PreviousGoodPublicationId)
        or nameof(CalcJobPublication.ScriptHash) or nameof(CalcJobPublication.LibraryHash)
        or nameof(CalcJobPublication.Signature) or nameof(CalcJobPublication.SigningKeyId)
        or nameof(CalcJobPublication.ApprovalStatus);

    private static object Sample(Type type, bool poison)
    {
        if (type == typeof(string)) return poison ? "poison" : "released";
        if (type == typeof(int)) return poison ? -1 : 4242;
        if (type == typeof(long)) return poison ? -2L : 99L;
        if (type == typeof(double)) return poison ? -3d : 1.25d;
        if (type == typeof(bool)) return !poison;
        if (type == typeof(CalcTrigger)) return poison ? CalcTrigger.Periodic : CalcTrigger.OnAlarm;
        if (type == typeof(AlarmLevel)) return poison ? AlarmLevel.Info : AlarmLevel.Critical;
        throw new InvalidOperationException(type.Name);
    }
}
