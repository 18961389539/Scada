using System.Globalization;
using Scada.Server.Ha;

namespace Scada.Server.Tests;

public sealed class HaTakeoverJournalTests
{
    [Fact]
    public void JournalPersistsRecordsAndAttachesFirstWriteOnlyToLatestOpenTakeover()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ha-takeover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var journal = new HaTakeoverJournal(dir).Load();
            var first = journal.Record(new HaTakeoverRecord
            {
                Ts = 1_000, NodeId = "A", Term = 1, ReasonKind = "initial_election", Reason = "初始选主", GapFromTs = 1_000
            });
            Assert.Equal("1", first.Id);
            Assert.Equal(first.Id, journal.PendingFirstWrite?.Id);
            Assert.True(journal.RecordFirstWrite(1_500, "LocalControlCommands", 42));
            Assert.False(journal.RecordFirstWrite(1_600, "AlarmEvents", 43));

            var second = journal.Record(new HaTakeoverRecord
            {
                Ts = 2_000, NodeId = "B", Term = 2, ReasonKind = "lease_expired", Reason = "租约过期自动切换",
                LastHistorySyncTs = 1_800, GapFromTs = 1_800,
                SyncCursors = new Dictionary<string, long>(StringComparer.Ordinal) { ["runtime"] = 41, ["h1|t1"] = 90 }
            });
            Assert.Equal("2", second.Id);
            Assert.Equal(second.Id, journal.PendingFirstWrite?.Id);

            var reloaded = new HaTakeoverJournal(dir).Load();
            Assert.Equal(2, reloaded.Records.Count);
            Assert.Equal(1_500, reloaded.Records[0].FirstWriteTs);
            Assert.Equal("LocalControlCommands", reloaded.Records[0].FirstWriteTable);
            Assert.Equal(42, reloaded.Records[0].FirstWriteWatermark);
            Assert.Equal(1_500, reloaded.Records[0].GapToTs);
            Assert.Null(reloaded.Records[1].FirstWriteTs);
            Assert.Equal(90, reloaded.Records[1].SyncCursors["h1|t1"]);

            reloaded.RecordFirstWrite(2_500, "AlarmEvents", 77);
            var final = new HaTakeoverJournal(dir).Load();
            Assert.Equal(1_500, final.Records[0].FirstWriteTs);
            Assert.Equal(2_500, final.Records[1].FirstWriteTs);
            Assert.Equal("AlarmEvents", final.Records[1].FirstWriteTable);
            Assert.Equal(77, final.Records[1].FirstWriteWatermark);
            Assert.Equal(2_500, final.Records[1].GapToTs);
            Assert.Equal("2", final.Records[1].Id);
            Assert.Null(final.PendingFirstWrite);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void JournalTrimsOldRecordsAndToleratesCorruptFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ha-takeover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "takeover-log.json"), "{ not json");
            var recovered = new HaTakeoverJournal(dir).Load();
            Assert.Empty(recovered.Records);
            Assert.Equal("1", recovered.Record(new HaTakeoverRecord { Ts = 1, ReasonKind = "initial_election" }).Id);

            for (var i = 0; i < HaTakeoverJournal.MaxRecords + 3; i++)
                recovered.Record(new HaTakeoverRecord { Ts = 100 + i, ReasonKind = "initial_election" });
            var reloaded = new HaTakeoverJournal(dir).Load();
            Assert.Equal(HaTakeoverJournal.MaxRecords, reloaded.Records.Count);
            Assert.Equal(100 + HaTakeoverJournal.MaxRecords + 2, reloaded.Records[^1].Ts);
            Assert.Equal((HaTakeoverJournal.MaxRecords + 4).ToString(CultureInfo.InvariantCulture), reloaded.Records[^1].Id);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}