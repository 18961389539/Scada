using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Scripting;
using Scada.Data;

namespace Scada.Engine.Calculations;

public sealed record SerialProfileReferenceTask(int JobId, string JobName, bool Published, bool Draft,
    bool PublishedUncertain, bool DraftUncertain);

public sealed record SerialProfileReferencesResponse(string Name, bool PublishedReferenced, bool DraftReferenced,
    bool Uncertain, SerialProfileReferenceTask[] Tasks);

public sealed record SerialProfileReferenceSummary(int PublishedReferences, int DraftReferences, bool Uncertain);

// 扫描所有 C# 计算任务的已发布副本（运行版本）和草稿，找出按名称引用串口配置的任务。
// 动态配置名无法静态确认，会以 Uncertain 标记保留，避免界面误显示“无引用”。
public sealed class SerialProfileReferenceSnapshot
{
    private sealed record ScannedJob(int JobId, string JobName, SerialProfileScan Draft, SerialProfileScan Published,
        bool HasPublished, bool DraftChanged);

    private readonly IReadOnlyList<ScannedJob> _jobs;

    private SerialProfileReferenceSnapshot(IReadOnlyList<ScannedJob> jobs) => _jobs = jobs;

    public static async Task<SerialProfileReferenceSnapshot> LoadAsync(ConfigDbContext db, CancellationToken ct)
    {
        var jobs = await db.CalcJobs.AsNoTracking()
            .Where(job => job.Kind == CalcJobKind.CSharp
                && (job.Script.Contains("Serial") || job.PublishedScript.Contains("Serial")
                    || job.PublishedLibrarySource.Contains("Serial") || job.Libraries != "" || job.PublishedLibraries != ""))
            .Select(job => new
            {
                job.Id, job.Name, job.Script, job.Libraries, job.PublishedRevision,
                job.PublishedScript, job.PublishedLibrarySource
            })
            .ToListAsync(ct);
        var libraryRows = await db.ScriptLibraries.AsNoTracking()
            .Where(library => library.PublishedRevision > 0)
            .Select(library => new { library.Name, library.PublishedSource })
            .ToListAsync(ct);
        var librarySources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var library in libraryRows) librarySources[library.Name] = library.PublishedSource;

        var scanned = new List<ScannedJob>(jobs.Count);
        foreach (var job in jobs)
        {
            var libraryText = string.Join("\n", SplitLibraryNames(job.Libraries)
                .Select(name => librarySources.GetValueOrDefault(name))
                .Where(text => !string.IsNullOrEmpty(text)));
            var draftScript = job.Script ?? "";
            var publishedScript = job.PublishedScript ?? "";
            var publishedLibrary = job.PublishedLibrarySource ?? "";
            var draft = SerialProfileReferenceScanner.Scan(draftScript, libraryText);
            var hasPublished = job.PublishedRevision > 0;
            var published = hasPublished
                ? SerialProfileReferenceScanner.Scan(publishedScript, publishedLibrary)
                : SerialProfileScan.Empty;
            var draftChanged = !hasPublished
                || !string.Equals(draftScript, publishedScript, StringComparison.Ordinal)
                || !string.Equals(libraryText, publishedLibrary, StringComparison.Ordinal);
            if (draft.Names.Count == 0 && !draft.HasDynamic && published.Names.Count == 0 && !published.HasDynamic) continue;
            scanned.Add(new ScannedJob(job.Id, job.Name, draft, published, hasPublished, draftChanged));
        }
        return new SerialProfileReferenceSnapshot(scanned);
    }

    public SerialProfileReferencesResponse For(string name)
    {
        var target = name?.Trim() ?? "";
        var tasks = new List<SerialProfileReferenceTask>();
        foreach (var job in _jobs)
        {
            var published = job.HasPublished && job.Published.Names.Contains(target);
            var publishedUncertain = job.HasPublished && job.Published.HasDynamic;
            var draft = job.DraftChanged && job.Draft.Names.Contains(target);
            var draftUncertain = job.DraftChanged && job.Draft.HasDynamic;
            if (!published && !publishedUncertain && !draft && !draftUncertain) continue;
            tasks.Add(new SerialProfileReferenceTask(job.JobId, job.JobName, published, draft, publishedUncertain, draftUncertain));
        }
        tasks.Sort((left, right) => string.Compare(left.JobName, right.JobName, StringComparison.OrdinalIgnoreCase));
        var array = tasks.ToArray();
        return new SerialProfileReferencesResponse(target,
            array.Any(task => task.Published || task.PublishedUncertain),
            array.Any(task => task.Draft || task.DraftUncertain),
            array.Any(task => task.PublishedUncertain || task.DraftUncertain),
            array);
    }

    public SerialProfileReferenceSummary SummaryFor(string name)
    {
        var target = name?.Trim() ?? "";
        var published = 0;
        var draft = 0;
        var uncertain = false;
        foreach (var job in _jobs)
        {
            if (job.HasPublished && job.Published.Names.Contains(target)) published++;
            if (job.DraftChanged && job.Draft.Names.Contains(target)) draft++;
            if (job.HasPublished && job.Published.HasDynamic || job.DraftChanged && job.Draft.HasDynamic) uncertain = true;
        }
        return new SerialProfileReferenceSummary(published, draft, uncertain);
    }

    private static readonly char[] LibrarySeparators = [',', ' ', ';', '\n', '\t'];

    private static string[] SplitLibraryNames(string? text) =>
        (text ?? "").Split(LibrarySeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
