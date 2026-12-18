using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Scripting;
using Scada.Data;
using Scada.Engine.Calculations;

namespace Scada.Engine.Tests;

public sealed class SerialProfileReferenceTests
{
    [Fact]
    public void ScannerFindsLiteralCallsAndFlagsDynamicNames()
    {
        var scan = SerialProfileReferenceScanner.Scan("""
            // context.Serial("commented", "x");
            var text = "context.Serial(\"quoted\", \"x\")";
            context.Serial("scanner", "start\r\n");
            await context.SerialAsync(profile: "printer", "x");
            context.Serial("scan" + "ner2", "x");
            context.Serial(profileName, "x");
            context.Serial($"dynamic", "x");
            """);

        Assert.Contains("scanner", scan.Names);
        Assert.Contains("printer", scan.Names);
        Assert.Contains("scanner2", scan.Names);
        Assert.DoesNotContain("commented", scan.Names);
        Assert.DoesNotContain("quoted", scan.Names);
        Assert.True(scan.HasDynamic);
        Assert.False(SerialProfileReferenceScanner.Scan("context.Serial(\"scanner\", \"x\");").HasDynamic);
    }

    [Fact]
    public async Task SnapshotDistinguishesRunningVersionDraftAndUncertainReferences()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new ConfigDbContext(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.CalcJobs.AddRange(
            new CalcJob
            {
                Name = "扫码任务", Kind = CalcJobKind.CSharp, Script = "context.Serial(\"scanner\", \"x\");",
                PublishedRevision = 1, PublishedScript = "context.Serial(\"scanner\", \"x\");"
            },
            new CalcJob
            {
                Name = "草稿任务", Kind = CalcJobKind.CSharp, Script = "await context.SerialAsync(\"scanner\", \"x\");",
                PublishedRevision = 1, PublishedScript = "context.Output(\"ok\", 1);"
            },
            new CalcJob
            {
                Name = "动态任务", Kind = CalcJobKind.CSharp, Script = "context.Serial(profileName, \"x\");",
                PublishedRevision = 1, PublishedScript = "context.Serial(profileName, \"x\");"
            },
            new CalcJob
            {
                Name = "库任务", Kind = CalcJobKind.CSharp, Script = "await Task.CompletedTask;", Libraries = "scannerLib",
                PublishedRevision = 1, PublishedScript = "await Task.CompletedTask;",
                PublishedLibrarySource = "context.Serial(\"scanner\", \"x\");"
            },
            new CalcJob
            {
                Name = "旧脚本", Kind = CalcJobKind.Script, Script = "context.Serial(\"scanner\", \"x\");"
            });
        db.ScriptLibraries.Add(new ScriptLibrary
        {
            Name = "scannerLib", Source = "context.Serial(\"scanner\", \"x\");",
            PublishedSource = "context.Serial(\"scanner\", \"x\");", PublishedRevision = 1
        });
        await db.SaveChangesAsync();

        var snapshot = await SerialProfileReferenceSnapshot.LoadAsync(db, default);

        var scanner = snapshot.For("scanner");
        Assert.True(scanner.PublishedReferenced);
        Assert.True(scanner.DraftReferenced);
        Assert.True(scanner.Uncertain);
        var scanTask = Assert.Single(scanner.Tasks, task => task.JobName == "扫码任务");
        Assert.True(scanTask.Published);
        Assert.False(scanTask.Draft);
        var draftTask = Assert.Single(scanner.Tasks, task => task.JobName == "草稿任务");
        Assert.False(draftTask.Published);
        Assert.True(draftTask.Draft);
        var libraryTask = Assert.Single(scanner.Tasks, task => task.JobName == "库任务");
        Assert.True(libraryTask.Published);
        Assert.False(libraryTask.Draft);
        var dynamicTask = Assert.Single(scanner.Tasks, task => task.JobName == "动态任务");
        Assert.False(dynamicTask.Published);
        Assert.True(dynamicTask.PublishedUncertain);
        Assert.False(dynamicTask.DraftUncertain);
        Assert.DoesNotContain(scanner.Tasks, task => task.JobName == "旧脚本");

        var summary = snapshot.SummaryFor("scanner");
        Assert.Equal(2, summary.PublishedReferences);
        Assert.Equal(1, summary.DraftReferences);
        Assert.True(summary.Uncertain);

        var unrelated = snapshot.For("printer");
        Assert.True(unrelated.PublishedReferenced);
        Assert.True(unrelated.Uncertain);
        Assert.Equal("动态任务", Assert.Single(unrelated.Tasks).JobName);
    }

    [Fact]
    public async Task DraftOnlyReferenceDoesNotBlockPublishedProtection()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new ConfigDbContext(new DbContextOptionsBuilder<ConfigDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.CalcJobs.Add(new CalcJob
        {
            Name = "只改草稿", Kind = CalcJobKind.CSharp, Script = "context.Serial(\"scanner\", \"x\");",
            PublishedRevision = 1, PublishedScript = "context.Output(\"ok\", 1);"
        });
        await db.SaveChangesAsync();

        var snapshot = await SerialProfileReferenceSnapshot.LoadAsync(db, default);
        var refs = snapshot.For("scanner");

        Assert.False(refs.PublishedReferenced);
        Assert.True(refs.DraftReferenced);
        Assert.False(refs.Uncertain);
        Assert.True(Assert.Single(refs.Tasks).Draft);
    }
}
