using Microsoft.Extensions.Logging;
using Npgsql;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;

namespace Scada.Engine.History;

public sealed partial class PostgresHistoryBackend
{
    private sealed record RawRetentionCandidate(PostgresPartitionInfo Partition);
    private sealed record AggregateRetentionAction(PostgresPartitionInfo Partition, string Action, long RowsToDelete, long CutoffTs);

    private sealed class PostgresRetentionPlan
    {
        public DateTimeOffset Now { get; init; }
        public string RawCutoffMonth { get; init; } = "";
        public long Agg5Cutoff { get; init; }
        public long? HourCutoff { get; init; }
        public List<PostgresPartitionInfo> Partitions { get; init; } = [];
        public List<RawRetentionCandidate> RawCandidates { get; init; } = [];
        public List<string> RawDeferred { get; init; } = [];
        public long RawDeferredPendingWindows { get; init; }
        public long RawCandidateBytes { get; init; }
        public long RawCandidateRows { get; init; }
        public List<AggregateRetentionAction> AggregateActions { get; init; } = [];
        public int AggregateFilesScanned { get; init; }
        public List<string> AggregateDeferred { get; init; } = [];
        public long Agg5RowsToDelete => AggregateActions.Where(x => x.Partition.Table == PostgresHistorySchema.Agg5Min).Sum(x => x.RowsToDelete);
        public long AggHourRowsToDelete => AggregateActions.Where(x => x.Partition.Table == PostgresHistorySchema.AggHour).Sum(x => x.RowsToDelete);
        public bool AggregationEnabled { get; init; }
    }

    private async Task<PostgresRetentionPlan> BuildRetentionPlanAsync(DateTimeOffset now, CancellationToken ct)
    {
        var (cutoffYear, cutoffMonth) = _policy.RawCutoff(now);
        var (rawCutoffTs, _) = PostgresHistorySchema.MonthBounds(cutoffYear, cutoffMonth);
        var (agg5Cutoff, hourCutoff) = _policy.AggregateCutoffs(now);
        var partitions = new List<PostgresPartitionInfo>();
        var statuses = (await Archive.ListStatusesAsync(ct)).ToDictionary(x => x.ArchiveId, StringComparer.Ordinal);
        var manifests = new Dictionary<string, PostgresHistoryArchiveManifest>(StringComparer.Ordinal);
        foreach (var status in statuses.Values)
        {
            if (status.Status is not (PostgresHistoryArchive.StatusVerified or PostgresHistoryArchive.StatusRestored)) continue;
            var manifest = await Archive.ReadManifestAsync(status.ArchiveId, ct);
            if (manifest is not null) manifests[status.ArchiveId] = manifest;
        }
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        partitions = await PostgresHistorySchema.ListAllPartitionsAsync(connection, null, exactRows: true, ct);

        bool CoveredByArchive(PostgresPartitionInfo partition, string table, string archiveId)
        {
            if (!manifests.TryGetValue(archiveId, out var manifest)) return false;
            var meta = manifest.Tables.FirstOrDefault(x => x.Table == table);
            if (meta is null) return false;
            // 归档后在线分区已被移出；若又出现同月分区（恢复或迟到写入），只有行数与归档完全一致且状态为已恢复/已验证时才认为已被归档覆盖。
            return partition.Rows == meta.RowCount;
        }

        var rawCandidates = new List<RawRetentionCandidate>();
        var rawDeferred = new List<string>();
        long deferredPending = 0;
        var candidateMonths = new HashSet<(int Year, int Month)>();
        var statusById = statuses;
        await using (var pendingCmd = new NpgsqlCommand("""
            SELECT count(*) FROM "PendingAggregation" WHERE "WindowMs" = 300000 AND "Ts" >= @from AND "Ts" < @to
            """, connection))
        {
            foreach (var partition in partitions.Where(p => p.Table == PostgresHistorySchema.HistoryValue && p.ToTs <= rawCutoffTs))
            {
                ct.ThrowIfCancellationRequested();
                if (_settings.AggregationEnabled)
                {
                    pendingCmd.Parameters.Clear();
                    pendingCmd.Parameters.AddWithValue("from", partition.FromTs);
                    pendingCmd.Parameters.AddWithValue("to", partition.ToTs);
                    var pending = Convert.ToInt64(await pendingCmd.ExecuteScalarAsync(ct));
                    if (pending > 0)
                    {
                        rawDeferred.Add(partition.Name);
                        deferredPending += pending;
                        continue;
                    }
                }
                var month = partition.FromMonth;
                var archiveId = PostgresHistoryArchive.ArchiveIdFor(month.Year, month.Month);
                if (statusById.TryGetValue(archiveId, out var status) && manifests.ContainsKey(archiveId))
                {
                    // 已有归档却仍存在在线分区：若行数与归档一致且状态为已恢复，保留给后续聚合动作/清理评估；否则视为迟到数据，绝不删除。
                    if (!CoveredByArchive(partition, PostgresHistorySchema.HistoryValue, archiveId) || status.Status != PostgresHistoryArchive.StatusRestored)
                    {
                        rawDeferred.Add(partition.Name);
                        continue;
                    }
                    // 已恢复的归档月：在线分区等同于归档数据，可进入清理候选（再次归档幂等或直接删除都安全）。
                    rawCandidates.Add(new RawRetentionCandidate(partition));
                    candidateMonths.Add(month);
                    continue;
                }
                if (!_settings.HistoryArchiveEnabled)
                {
                    rawDeferred.Add(partition.Name);
                    continue;
                }
                rawCandidates.Add(new RawRetentionCandidate(partition));
                candidateMonths.Add(month);
            }
        }

        var aggCandidates = new List<AggregateRetentionAction>();
        var aggDeferred = new List<string>();
        var aggScanned = 0;
        foreach (var partition in partitions.Where(p => p.Table is PostgresHistorySchema.Agg5Min or PostgresHistorySchema.AggHour))
        {
            ct.ThrowIfCancellationRequested();
            aggScanned++;
            var month = partition.FromMonth;
            if (candidateMonths.Contains(month))
            {
                // 原始月已进入自动归档候选：归档包同时包含 5 分钟/小时表并移出这三个月分区（含按策略永久保留的小时聚合，归档仍长期可查）。
                var actionCutoff = partition.Table == PostgresHistorySchema.Agg5Min ? agg5Cutoff : hourCutoff ?? 0;
                aggCandidates.Add(new AggregateRetentionAction(partition, "DropWithArchive", partition.Rows, actionCutoff));
                continue;
            }
            var cutoff = partition.Table == PostgresHistorySchema.Agg5Min ? agg5Cutoff : hourCutoff;
            if (cutoff is null || partition.FromTs >= cutoff.Value) continue; // 0 天=永久保留，或分区整体仍新于截止点
            var archiveId = PostgresHistoryArchive.ArchiveIdFor(month.Year, month.Month);
            var hasVerifiedArchive = statusById.TryGetValue(archiveId, out var status)
                && status.Status is PostgresHistoryArchive.StatusVerified or PostgresHistoryArchive.StatusRestored
                && CoveredByArchive(partition, partition.Table, archiveId);
            if (!hasVerifiedArchive)
            {
                aggDeferred.Add(partition.Name); // 未归档（或归档后又有变化）的聚合数据不删除
                continue;
            }
            if (partition.ToTs <= cutoff.Value)
            {
                aggCandidates.Add(new AggregateRetentionAction(partition, "Drop", partition.Rows, cutoff.Value));
            }
            else
            {
                await using var count = new NpgsqlCommand($"SELECT count(*) FROM {PostgresHistorySchema.Quote(partition.Name)} WHERE \"Ts\" < @cutoff", connection);
                count.Parameters.AddWithValue("cutoff", cutoff.Value);
                var rows = Convert.ToInt64(await count.ExecuteScalarAsync(ct));
                if (rows > 0) aggCandidates.Add(new AggregateRetentionAction(partition, "DeletePartial", rows, cutoff.Value));
            }
        }

        // 已归档但未移出在线分区的月份（仅可能来自恢复后）：若 .Net 清理仍看到它们，按归档校验后删除。
        var rawCandidateList = rawCandidates;
        return new PostgresRetentionPlan
        {
            Now = now,
            RawCutoffMonth = $"{cutoffYear:0000}-{cutoffMonth:00}",
            Agg5Cutoff = agg5Cutoff,
            HourCutoff = hourCutoff,
            Partitions = partitions,
            RawCandidates = rawCandidateList,
            RawDeferred = rawDeferred.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            RawDeferredPendingWindows = deferredPending,
            RawCandidateBytes = rawCandidateList.Sum(x => x.Partition.Bytes),
            RawCandidateRows = rawCandidateList.Sum(x => x.Partition.Rows),
            AggregateActions = aggCandidates,
            AggregateFilesScanned = aggScanned,
            AggregateDeferred = aggDeferred,
            AggregationEnabled = _settings.AggregationEnabled
        };
    }

    public async Task<HistoryRetentionPreview?> PreviewRetentionAsync(CancellationToken ct)
    {
        var now = _clock();
        var plan = await BuildRetentionPlanAsync(now, ct);
        var previewId = Guid.NewGuid().ToString("N");
        var expiresAt = now.AddMinutes(Math.Max(1, _settings.HistoryCleanupPreviewValidMinutes));
        var files = plan.RawCandidates.Select(x => x.Partition.Name).ToList();
        var deferred = plan.RawDeferred.Concat(plan.AggregateDeferred).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        var aggregateFilesToChange = plan.AggregateActions.Select(x => x.Partition.Name).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
        return new HistoryRetentionPreview(
            now,
            _policy.RawRetentionMonths,
            _policy.FiveMinuteRetentionDays,
            _policy.HourRetentionDays,
            plan.RawCutoffMonth,
            files,
            files.Count,
            plan.RawCandidateBytes,
            plan.RawCandidateRows,
            deferred,
            (int)plan.RawDeferredPendingWindows,
            plan.Agg5RowsToDelete,
            plan.AggHourRowsToDelete,
            plan.AggregateFilesScanned,
            true,
            previewId,
            expiresAt,
            _settings.HistoryArchiveEnabled || plan.RawCandidates.Count > 0 ? files : [],
            aggregateFilesToChange,
            0,
            Archive.MeasureArchive().Bytes + plan.RawCandidateBytes);
    }

    public async Task CleanupRetentionAsync(CancellationToken ct) => await CleanupRetentionWithReportAsync(ct);

    public async Task<HistoryRetentionCleanupResult?> CleanupRetentionWithReportAsync(CancellationToken ct)
    {
        var started = _clock();
        var beforeUsage = MeasureUsage();
        var plan = await BuildRetentionPlanAsync(started, ct);
        var archived = new List<HistoryArchiveResult>();
        var failed = new List<string>();
        var rawFilesDeleted = 0;
        long rawBytesDeleted = 0, rawSamplesDeleted = 0, agg5Deleted = 0, aggHourDeleted = 0, freed = 0;
        var complete = true;
        var handledMonths = new HashSet<(int Year, int Month)>();
        var failedMonths = new HashSet<(int Year, int Month)>();

        // 1) 原始月：只有归档已开启、校验通过并成功移出在线分区后才计入删除；归档失败保留在线数据。
        foreach (var candidate in plan.RawCandidates)
        {
            ct.ThrowIfCancellationRequested();
            var month = candidate.Partition.FromMonth;
            var archiveId = PostgresHistoryArchive.ArchiveIdFor(month.Year, month.Month);
            var existing = (await Archive.ListStatusesAsync(ct)).FirstOrDefault(x => x.ArchiveId == archiveId);
            if (existing is not null && existing.Status is PostgresHistoryArchive.StatusVerified or PostgresHistoryArchive.StatusRestored)
            {
                // 已有校验通过的归档（含已恢复的归档月）：移除在线月分区，归档仍可供统一查询。
                await DropMonthPartitionsAsync(month, ct);
                rawFilesDeleted++;
                rawBytesDeleted += candidate.Partition.Bytes;
                rawSamplesDeleted += candidate.Partition.Rows;
                freed += candidate.Partition.Bytes;
                foreach (var aggPart in plan.Partitions.Where(p => p.FromMonth == month && p.Table != PostgresHistorySchema.HistoryValue))
                {
                    if (aggPart.Table == PostgresHistorySchema.Agg5Min) agg5Deleted += aggPart.Rows;
                    else if (aggPart.Table == PostgresHistorySchema.AggHour) aggHourDeleted += aggPart.Rows;
                    freed += aggPart.Bytes;
                }
                handledMonths.Add(month);
                continue;
            }
            if (!_settings.HistoryArchiveEnabled)
            {
                failedMonths.Add(month);
                continue;
            }
            var result = await Archive.ArchiveMonthAsync(month.Year, month.Month, "retention", ct);
            archived.Add(result);
            if (!result.Ok)
            {
                _logger.LogWarning("PostgreSQL 历史月 {Year}-{Month} 归档失败，保留在线分区：{Problems}", month.Year, month.Month, string.Join("；", result.Problems));
                failed.Add(candidate.Partition.Name);
                failedMonths.Add(month);
                complete = false;
                continue;
            }
            handledMonths.Add(month);
            rawFilesDeleted++;
            rawBytesDeleted += candidate.Partition.Bytes;
            rawSamplesDeleted += candidate.Partition.Rows;
            freed += candidate.Partition.Bytes;
            foreach (var aggPart in plan.Partitions.Where(p => p.FromMonth == month && p.Table != PostgresHistorySchema.HistoryValue))
            {
                if (aggPart.Table == PostgresHistorySchema.Agg5Min) agg5Deleted += aggPart.Rows;
                else if (aggPart.Table == PostgresHistorySchema.AggHour) aggHourDeleted += aggPart.Rows;
                freed += aggPart.Bytes;
            }
        }

        // 2) 聚合分区：仅删除已有已校验归档覆盖的分区/行；未归档聚合分区保留。
        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            foreach (var action in plan.AggregateActions)
            {
                ct.ThrowIfCancellationRequested();
                if (action.Action == "DropWithArchive")
                {
                    if (handledMonths.Contains(action.Partition.FromMonth)) continue;
                    // 该月未进入候选（理论上不会出现）或归档失败：保留聚合数据。
                    continue;
                }
                if (action.Action == "Drop")
                {
                    var current = await PostgresHistorySchema.ListPartitionsAsync(connection, null, action.Partition.Table, exactRows: false, ct);
                    var existing = current.FirstOrDefault(p => p.Name == action.Partition.Name);
                    if (existing is null) continue;
                    await PostgresHistorySchema.DropPartitionAsync(connection, null, existing, ct);
                    freed += action.Partition.Bytes;
                }
                else if (action.Action == "DeletePartial")
                {
                    await using var delete = new NpgsqlCommand($"DELETE FROM {PostgresHistorySchema.Quote(action.Partition.Name)} WHERE \"Ts\" < @cutoff", connection);
                    delete.Parameters.AddWithValue("cutoff", action.CutoffTs);
                    var deleted = await delete.ExecuteNonQueryAsync(ct);
                    if (action.Partition.Table == PostgresHistorySchema.Agg5Min) agg5Deleted += deleted;
                    else if (action.Partition.Table == PostgresHistorySchema.AggHour) aggHourDeleted += deleted;
                    continue;
                }
                if (action.Partition.Table == PostgresHistorySchema.Agg5Min) agg5Deleted += action.RowsToDelete;
                else if (action.Partition.Table == PostgresHistorySchema.AggHour) aggHourDeleted += action.RowsToDelete;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "PostgreSQL 聚合分区保留清理失败");
            failed.Add("aggregate-partitions");
            complete = false;
        }

        var finished = _clock();
        var afterUsage = MeasureUsage();
        var before = new HistoryCleanupCapacityReport(started, beforeUsage.RawBytes + beforeUsage.AggregateBytes + beforeUsage.ArchiveBytes,
            beforeUsage.RawBytes, beforeUsage.AggregateBytes, beforeUsage.ArchiveBytes, beforeUsage.JournalBytes, 0, 0,
            beforeUsage.RawFiles, beforeUsage.AggregateFiles, beforeUsage.ArchiveFiles, true);
        var after = new HistoryCleanupCapacityReport(finished, afterUsage.RawBytes + afterUsage.AggregateBytes + afterUsage.ArchiveBytes,
            afterUsage.RawBytes, afterUsage.AggregateBytes, afterUsage.ArchiveBytes, afterUsage.JournalBytes, 0, 0,
            afterUsage.RawFiles, afterUsage.AggregateFiles, afterUsage.ArchiveFiles, true);
        return new HistoryRetentionCleanupResult(started, finished, plan.RawCutoffMonth, rawFilesDeleted, rawBytesDeleted, rawSamplesDeleted,
            agg5Deleted, aggHourDeleted, plan.RawDeferred.Concat(plan.AggregateDeferred).Where(x => !handledMonths.Contains(ParsePartitionMonth(x))).Distinct().ToList(),
            failed, complete, freed, before, after, null, archived, null);
    }

    private static (int Year, int Month) ParsePartitionMonth(string name)
    {
        if (PostgresHistorySchema.TryParsePartitionName(name, out _, out var year, out var month)) return (year, month);
        return (0, 0);
    }

    private async Task DropMonthPartitionsAsync((int Year, int Month) month, CancellationToken ct)
    {
        var (fromTs, toTs) = PostgresHistorySchema.MonthBounds(month.Year, month.Month);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var current = await PostgresHistorySchema.ListAllPartitionsAsync(connection, transaction, exactRows: false, ct);
        foreach (var part in current.Where(p => p.FromTs == fromTs && p.ToTs == toTs))
            await PostgresHistorySchema.DropPartitionAsync(connection, transaction, part, ct);
        await transaction.CommitAsync(ct);
    }

    public HistoryStoreUsage MeasureUsage()
    {
        try
        {
            using var connection = Open();
            long rawBytes = 0, aggBytes = 0;
            int rawFiles = 0, aggFiles = 0;
            foreach (var def in PostgresHistorySchema.PartitionedTables)
            {
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT COALESCE(sum(pg_total_relation_size(pt.relid)), 0),
                           count(*) FILTER (WHERE pt.isleaf)
                    FROM pg_partition_tree(@parent) pt
                    """;
                command.Parameters.AddWithValue("parent", PostgresHistorySchema.Quote(def.Name));
                using var reader = command.ExecuteReader();
                if (!reader.Read()) continue;
                if (def.Name == PostgresHistorySchema.HistoryValue) { rawBytes = reader.GetInt64(0); rawFiles = (int)reader.GetInt64(1); }
                else { aggBytes += reader.GetInt64(0); aggFiles += (int)reader.GetInt64(1); }
            }
            long otherBytes = 0;
            foreach (var table in new[] { PostgresHistorySchema.HistoryAppliedBatch, PostgresHistorySchema.PendingAggregation, PostgresHistorySchema.AggregateState })
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COALESCE(pg_total_relation_size(to_regclass(@name)), 0)";
                command.Parameters.AddWithValue("name", PostgresHistorySchema.Quote(table));
                otherBytes += Convert.ToInt64(command.ExecuteScalar());
            }
            var archive = Archive.MeasureArchive();
            return new HistoryStoreUsage(rawBytes, aggBytes, 0, otherBytes, rawFiles, aggFiles, true, archive.Bytes, archive.Files, archive.ScanComplete);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "读取 PostgreSQL 历史库容量失败");
            return new HistoryStoreUsage(0, 0, 0, 0, 0, 0, false);
        }
    }

    public async Task<IReadOnlyList<string>> PackBackupAsync(string stagingHistoryDirectory, CancellationToken ct)
    {
        Directory.CreateDirectory(stagingHistoryDirectory);
        var backup = await Backups.CreateBackupAsync(stagingHistoryDirectory, "history-pg", updateState: true, ct);
        return [backup.FilePath, backup.FilePath + PostgresHistoryBackupService.SidecarSuffix];
    }

    public IReadOnlyList<HistoryReplicaCursor> GetReplicaCursors() => [];
    public HistoryReplicaRows ReadReplica(string file, string table, long after, int limit) =>
        throw new HistoryReplicaException("PostgreSQL 后端不支持 SQLite 文件复制协议；主从复制需由 PostgreSQL 原生流复制承担（应用内未实现）", 409);
    public void ApplyReplica(HistoryReplicaRows batch) =>
        throw new HistoryReplicaException("PostgreSQL 后端不支持 SQLite 文件复制协议；主从复制需由 PostgreSQL 原生流复制承担（应用内未实现）", 409);

    public async Task<IReadOnlyList<HistoryPendingWindow>> ListPendingWindowsAsync(bool raw, long latestStartInclusive, int batchSize, CancellationToken ct)
    {
        var window = raw ? 300_000 : 3_600_000;
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "Ts","Revision" FROM "PendingAggregation" WHERE "WindowMs"=@w AND "Ts"<=@latest ORDER BY "Ts" LIMIT @limit
            """, connection);
        command.Parameters.AddWithValue("w", window);
        command.Parameters.AddWithValue("latest", latestStartInclusive);
        command.Parameters.AddWithValue("limit", Math.Clamp(batchSize, 1, 10000));
        var result = new List<HistoryPendingWindow>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(new HistoryPendingWindow(raw ? "postgres:raw" : "postgres:agg", raw, reader.GetInt64(0), window, reader.GetInt64(1)));
        return result;
    }

    public async Task AcknowledgePendingWindowAsync(HistoryPendingWindow window, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            DELETE FROM "PendingAggregation" WHERE "WindowMs"=@w AND "Ts"=@ts AND "Revision"=@rev
            """, connection);
        command.Parameters.AddWithValue("w", window.WindowMs);
        command.Parameters.AddWithValue("ts", window.Ts);
        command.Parameters.AddWithValue("rev", window.Revision);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> HasPendingRawWindowsAsync(long fromInclusive, long toExclusive, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM "PendingAggregation" WHERE "WindowMs"=300000 AND "Ts">=@from AND "Ts"<@to)
            """, connection);
        command.Parameters.AddWithValue("from", fromInclusive);
        command.Parameters.AddWithValue("to", toExclusive);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }
}
