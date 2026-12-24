using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Options;
using Scada.Core.Enums;
using Scada.Core.Interfaces;
using Scada.Core.Models;
using Scada.Core.Options;
using Scada.Data.Infrastructure;

namespace Scada.Engine.History;

public partial class SqliteHistoryBackend : IHistoryBackend, IHistoryAggregateStreamReader, IHistoryBatchWriter
{
    // 单条 INSERT 携带的行数：每行 4 个参数，200 行 800 个参数，低于 SQLite 的绑定上限，
    // 同时避免一个采集周期上千点时的往返次数（原先每点一次 ExecuteNonQuery）。
    private const int RowsPerInsert = 200;
    // 聚合行每行 7 个参数，100 行 700 个参数，同样留在绑定上限以内。
    private const int AggregateRowsPerInsert = 100;
    // 语句只随行数变化，按行数留下。并发下偶发各拼一次，两条字符串等价。
    private static readonly string?[] HistoryInsertByCount = new string?[RowsPerInsert + 1];
    private static readonly string?[] Aggregate5InsertByCount = new string?[AggregateRowsPerInsert + 1];
    private static readonly string?[] AggregateHourInsertByCount = new string?[AggregateRowsPerInsert + 1];

    private readonly IHistoryDbFactory _factory;
    private readonly IHistoryArchive _archive;
    private readonly IHistoryRetentionPolicy _policy;
    // 三个字面量语句而不是拼接：PRAGMA 不支持参数化，传常量可以避免"用插值拼 SQL"的注入告警。
    private readonly string _synchronousPragma;

    private readonly ScadaSettings _settings;
    private TimeZoneInfo Zone => HistoryCalendar.Resolve(_settings.ShiftTimeZone);
    private readonly ILogger _logger;
    private readonly INodeRole? _explicitRole;
    private readonly IServiceProvider? _services;
    private long _skippedAppliedBatches;
    private INodeRole Role => _explicitRole ?? _services?.GetService<INodeRole>() ?? new StandaloneNodeRole();

    /// <summary>补传重放时因数据库批次账本已存在而跳过的批次数（用于核对幂等生效与诊断）。</summary>
    public long SkippedAppliedBatches => Interlocked.Read(ref _skippedAppliedBatches);

    public SqliteHistoryBackend(
        IHistoryDbFactory factory,
        IOptions<ScadaSettings>? settings = null,
        ILogger<SqliteHistoryBackend>? logger = null,
        INodeRole? role = null,
        IServiceProvider? services = null,
        IHistoryArchive? archive = null,
        IHistoryRetentionPolicy? policy = null)
    {
        _factory = factory;
        _settings = settings?.Value ?? factory.Settings ?? new ScadaSettings();
        _logger = logger ?? NullLogger<SqliteHistoryBackend>.Instance;
        _explicitRole = role;
        _services = services;
        _policy = policy ?? new ConfigurableHistoryRetentionPolicy(_settings);
        _archive = archive ?? new SqliteHistoryArchive(_factory, Options.Create(_settings), _policy);
        _synchronousPragma = _settings.HistorySynchronous switch
        {
            HistorySyncMode.Full => "PRAGMA synchronous=FULL",
            HistorySyncMode.Off => "PRAGMA synchronous=OFF",
            _ => "PRAGMA synchronous=NORMAL"
        };
    }

    public async IAsyncEnumerable<HistoryValue> ReadAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (tagIds.Count == 0 || to < from) yield break;
        if (resolution == HistoryResolution.Raw)
        {
            if (HasArchivesCovering(from, to))
            {
                // 该区间有归档包：在线月库 + 归档只读缓存合并去重后返回（单次结果集有界于查询上限）。
                var mergedRows = await QueryRawRowsIncludingArchiveAsync(tagIds, from, to, cancellationToken);
                foreach (var row in mergedRows) yield return row;
                yield break;
            }
            foreach (var (year, month) in MonthsBetween(from, to))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(_factory.GetRawPath(year, month))) continue;
                await using var db = _factory.CreateRaw(year, month);
                var rows = db.HistoryValues.AsNoTracking()
                    .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                    .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                    .Select(x => new HistoryValue(x.TagId, x.Ts, x.Value, (TagQuality)x.Quality, x.Text, x.Simulated));
                await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(cancellationToken)) yield return row;
            }
            yield break;
        }
        if (resolution is not (HistoryResolution.FiveMinute or HistoryResolution.Hour))
            throw new ArgumentOutOfRangeException(nameof(resolution));
        foreach (var year in YearsBetween(from, to))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(_factory.GetAggregatePath(year))) continue;
            await using var db = _factory.CreateAggregate(year);
            if (resolution == HistoryResolution.FiveMinute)
            {
                // 趋势读取统一闭区间 [from, to]：端点上的原始样本与聚合桶都返回，与原始路径、抽稀和导出分块保持一致。
                var rows = await db.Agg5Min.AsNoTracking().Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                    .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                    .Select(x => new { x.TagId, x.Ts, x.Avg, x.Count, x.BadCount, x.SimulatedCount })
                    .ToListAsync(cancellationToken);
                foreach (var row in rows)
                    if (ToHistoryValue(row.TagId, row.Ts, row.Avg, row.Count, row.BadCount, row.SimulatedCount) is { } value)
                        yield return value;
            }
            else
            {
                var rows = await db.AggHour.AsNoTracking().Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                    .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                    .Select(x => new { x.TagId, x.Ts, x.Avg, x.Count, x.BadCount, x.SimulatedCount })
                    .ToListAsync(cancellationToken);
                foreach (var row in rows)
                    if (ToHistoryValue(row.TagId, row.Ts, row.Avg, row.Count, row.BadCount, row.SimulatedCount) is { } value)
                        yield return value;
            }
        }
    }

    public async IAsyncEnumerable<AggregatePoint> ReadAggregatePointsAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (tagIds.Count == 0 || to < from) yield break;
        if (resolution is not (HistoryResolution.FiveMinute or HistoryResolution.Hour))
            throw new ArgumentOutOfRangeException(nameof(resolution));
        foreach (var year in YearsBetween(from, to))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(_factory.GetAggregatePath(year))) continue;
            await using var db = _factory.CreateAggregate(year);
            var rows = resolution == HistoryResolution.FiveMinute
                ? db.Agg5Min.AsNoTracking()
                    .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                    .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                    .Select(x => new AggregatePoint(x.TagId, x.Ts, x.Avg, x.Min, x.Max, x.Count, x.SimulatedCount, x.BadCount))
                    .AsAsyncEnumerable()
                : db.AggHour.AsNoTracking()
                    .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                    .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                    .Select(x => new AggregatePoint(x.TagId, x.Ts, x.Avg, x.Min, x.Max, x.Count, x.SimulatedCount, x.BadCount))
                    .AsAsyncEnumerable();
            await foreach (var row in rows.WithCancellation(cancellationToken))
                yield return row;
        }
    }

    public async Task<IReadOnlyList<HistoryValue>> LastBeforeAsync(IReadOnlyCollection<int> tagIds, long ts, CancellationToken cancellationToken)
    {
        if (tagIds.Count == 0) return [];
        var best = new Dictionary<int, HistoryValue>();
        var remaining = tagIds.ToHashSet();
        var seen = new HashSet<(int Year, int Month)>();
        var cursor = ts;
        // 原始库按月分片，且读取时要同时兼容 UTC 月和历史班次时区月；
        // 逐月回退（在线月库优先，已归档月库从只读缓存补全），直到所有测点都找到或达到回看上限。
        for (var months = 0; months < 24 && remaining.Count > 0 && cursor > 0; months++)
        {
            foreach (var (year, month) in HistoryCalendar.MonthsOverlapping(cursor, cursor, Zone))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!seen.Add((year, month))) continue;
                var (monthFrom, monthTo) = MonthBounds(year, month);
                var upper = Math.Min(ts, monthTo);
                if (upper < monthFrom) continue;
                if (File.Exists(_factory.GetRawPath(year, month)))
                {
                    await using var db = _factory.CreateRaw(year, month);
                    var maxes = await db.HistoryValues.AsNoTracking()
                        .Where(x => remaining.Contains(x.TagId) && x.Ts <= ts)
                        .GroupBy(x => x.TagId)
                        .Select(group => new { TagId = group.Key, Ts = group.Max(x => x.Ts) })
                        .ToListAsync(cancellationToken);
                    foreach (var item in maxes)
                    {
                        var row = await db.HistoryValues.AsNoTracking()
                            .Where(x => x.TagId == item.TagId && x.Ts == item.Ts)
                            .Select(x => new HistoryValue(x.TagId, x.Ts, x.Value, (TagQuality)x.Quality, x.Text, x.Simulated))
                            .FirstOrDefaultAsync(cancellationToken);
                        if (row is not null) ConsiderLastBefore(best, remaining, row);
                    }
                }
                if (_archive.FindArchiveIdsCovering(monthFrom, upper).Count > 0)
                {
                    var archived = await ReadRawRowsFromArchivesAsync(remaining, monthFrom, upper, cancellationToken);
                    foreach (var row in archived) ConsiderLastBefore(best, remaining, row);
                }
            }
            foreach (var found in best.Keys.ToArray()) remaining.Remove(found);
            var utc = DateTimeOffset.FromUnixTimeMilliseconds(cursor);
            var monthStart = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
            cursor = monthStart.AddMilliseconds(-1).ToUnixTimeMilliseconds();
        }
        return best.Values.OrderBy(x => x.TagId).ToArray();
    }

    private static void ConsiderLastBefore(Dictionary<int, HistoryValue> best, HashSet<int> remaining, HistoryValue row)
    {
        if (!remaining.Contains(row.TagId)) return;
        if (!best.TryGetValue(row.TagId, out var existing) || row.Ts > existing.Ts) best[row.TagId] = row;
    }

    public async Task WriteRawAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken)
    {
        if (values.Count == 0 || !Role.IsActive)
        {
            return;
        }

        // 同一批次的同一 (TagId, Ts) 保留最后一条。质量取舍不在这里做：
        // 跨批次谁覆盖谁，由 INSERT 的 ON CONFLICT 决定。spool 重放也走这里，去重必须留在这个入口。
        await WriteGatewayHistoryAsync(KeepLastPerTimestamp(values), cancellationToken);
    }

    // 暂存补传入口：BatchId 与样本写入在同一数据库事务内提交，批次账本只记录补传批次，
    // 不参与稳态直写，避免每日直写批次无限膨胀账本。样本级现有去重/质量覆盖规则保持不变。
    public async Task WriteRawBatchAsync(string batchId, IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken)
    {
        if (values.Count == 0 || !Role.IsActive)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(batchId))
        {
            await WriteRawAsync(values, cancellationToken);
            return;
        }
        await WriteGatewayHistoryCoreAsync(KeepLastPerTimestamp(values), batchId, cancellationToken);
    }

    public Task WriteGatewayHistoryAsync(IReadOnlyCollection<HistoryValue> values, CancellationToken cancellationToken)
        => WriteGatewayHistoryCoreAsync(values, batchId: null, cancellationToken);

    private async Task WriteGatewayHistoryCoreAsync(
        IReadOnlyCollection<HistoryValue> values, string? batchId, CancellationToken cancellationToken)
    {
        if (values.Count == 0) return;
        // 稳态刷盘整批落在同一个月，先确认再整批写入，避免为分组再分配一轮。
        (int Year, int Month)? month = null;
        var singleMonth = true;
        foreach (var value in values)
        {
            var key = MonthOf(value.Ts);
            if (month is null) month = key;
            else if (month.Value != key) { singleMonth = false; break; }
        }
        if (month is null) return;
        if (singleMonth)
        {
            await WriteMonthAsync(month.Value.Year, month.Value.Month, values, batchId, cancellationToken);
            return;
        }

        var groups = new Dictionary<(int Year, int Month), List<HistoryValue>>();
        foreach (var value in values)
        {
            var key = MonthOf(value.Ts);
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<HistoryValue>();
            list.Add(value);
        }
        foreach (var (key, rows) in groups)
            await WriteMonthAsync(key.Year, key.Month, rows, batchId, cancellationToken);
    }

    private async Task WriteMonthAsync(
        int year, int month, IReadOnlyCollection<HistoryValue> values, string? batchId, CancellationToken cancellationToken)
    {
        var rows = values as IReadOnlyList<HistoryValue> ?? values.ToArray();
        if (rows.Count == 0) return;
        await using var db = _factory.CreateRaw(year, month);
        await db.Database.OpenConnectionAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync(_synchronousPragma, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var connection = db.Database.GetDbConnection();
        if (batchId is not null)
        {
            // 按月库各记一份批次账本：跨月批次逐月提交，崩溃后重放时已提交的月份按 BatchId 跳过，
            // 未提交的月份继续落库，同一事务保证数据与账本同生共死。
            await using (var ledger = connection.CreateCommand())
            {
                ledger.Transaction = transaction.GetDbTransaction();
                ledger.CommandText = "CREATE TABLE IF NOT EXISTS HistoryAppliedBatch (BatchId TEXT PRIMARY KEY NOT NULL, AppliedAt INTEGER NOT NULL) WITHOUT ROWID";
                await ledger.ExecuteNonQueryAsync(cancellationToken);
            }
            await using (var exists = connection.CreateCommand())
            {
                exists.Transaction = transaction.GetDbTransaction();
                exists.CommandText = "SELECT 1 FROM HistoryAppliedBatch WHERE BatchId = $batch LIMIT 1";
                AddParameter(exists, "$batch", batchId);
                var found = await exists.ExecuteScalarAsync(cancellationToken);
                if (found is not null)
                {
                    Interlocked.Increment(ref _skippedAppliedBatches);
                    await transaction.CommitAsync(cancellationToken);
                    return;
                }
            }
        }
        // 整月一次事务、分块多值 INSERT：原先每点一次 ExecuteNonQuery，万点周期是一万次语句往返。
        // A spool replay may include a month already committed before a crash.
        // Keep the original sample and continue inserting the rest of the batch.
        for (var offset = 0; offset < rows.Count; offset += RowsPerInsert)
        {
            var count = Math.Min(RowsPerInsert, rows.Count - offset);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction.GetDbTransaction();
            command.CommandText = CachedHistoryInsert(count);
            for (var index = 0; index < count; index++)
            {
                var value = rows[offset + index];
                AddParameter(command, "$tag" + index, value.TagId);
                AddParameter(command, "$ts" + index, value.Ts);
                AddParameter(command, "$value" + index, value.Value);
                AddParameter(command, "$quality" + index, (int)value.Quality);
                AddParameter(command, "$text" + index, value.Text);
                AddParameter(command, "$simulated" + index, value.Simulated ? 1 : 0);
            }
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        if (batchId is not null)
        {
            await using var mark = connection.CreateCommand();
            mark.Transaction = transaction.GetDbTransaction();
            mark.CommandText = "INSERT INTO HistoryAppliedBatch (BatchId, AppliedAt) VALUES ($batch, $at)";
            AddParameter(mark, "$batch", batchId);
            AddParameter(mark, "$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await mark.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    // 无重复时直接沿用原列表。出现重复才复制，后到的样本盖住同一位置。
    private static IReadOnlyList<HistoryValue> KeepLastPerTimestamp(IReadOnlyCollection<HistoryValue> values)
    {
        if (values.Count <= 1)
            return values as IReadOnlyList<HistoryValue> ?? values.ToArray();

        var index = new Dictionary<(int TagId, long Ts), int>(values.Count);
        List<HistoryValue>? collapsed = null;
        var seen = 0;
        foreach (var value in values)
        {
            var key = (value.TagId, value.Ts);
            if (index.TryGetValue(key, out var at))
            {
                collapsed ??= CopyPrefix(values, seen);
                collapsed[at] = value;
            }
            else if (collapsed is not null)
            {
                index[key] = collapsed.Count;
                collapsed.Add(value);
            }
            else
            {
                index[key] = seen;
            }
            seen++;
        }
        return collapsed ?? values as IReadOnlyList<HistoryValue> ?? values.ToArray();
    }

    private static List<HistoryValue> CopyPrefix(IReadOnlyCollection<HistoryValue> values, int count)
    {
        var rows = new List<HistoryValue>(values.Count);
        foreach (var value in values)
        {
            if (rows.Count == count) break;
            rows.Add(value);
        }
        return rows;
    }

    // 更差的质量覆盖先到的点。质量相同保持先写入的值，重放不会改历史。更好的质量不能把坏点洗成好点。
    // 正式样本覆盖同时间戳的仿真样本并清除仿真标记；仿真不得改写已落盘的正式点。
    private static string BuildHistoryInsert(int rows)
    {
        var sql = new StringBuilder("INSERT INTO HistoryValue (TagId,Ts,Value,Quality,Text,Simulated) VALUES ");
        for (var index = 0; index < rows; index++)
        {
            if (index > 0) sql.Append(',');
            sql.Append("($tag").Append(index).Append(",$ts").Append(index).Append(",$value").Append(index)
               .Append(",$quality").Append(index).Append(",$text").Append(index).Append(",$simulated").Append(index).Append(')');
        }
        // 正式点不得被仿真覆盖；同一时间戳上正式覆盖仿真并清除标记。同类样本仍按质量优先级：更差才覆盖先到的点。
        sql.Append(SqliteHistoryReplica.HistoryValueOnConflict(hasSimulated: true).Replace("ON CONFLICT(TagId, Ts)", "ON CONFLICT(TagId,Ts)", StringComparison.Ordinal));
        return sql.ToString();
    }

    private static string CachedHistoryInsert(int rows)
    {
        var cached = HistoryInsertByCount[rows];
        if (cached is not null) return cached;
        cached = BuildHistoryInsert(rows);
        HistoryInsertByCount[rows] = cached;
        return cached;
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    public async Task<IReadOnlyList<HistorySeries>> QueryRawAsync(
        IReadOnlyCollection<int> tagIds,
        long from,
        long to,
        CancellationToken cancellationToken)
    {
        if (tagIds.Count == 0 || to < from)
        {
            return Array.Empty<HistorySeries>();
        }

        var result = new Dictionary<int, HistorySeries>();
        if (HasArchivesCovering(from, to))
        {
            var merged = await QueryRawRowsIncludingArchiveAsync(tagIds, from, to, cancellationToken);
            foreach (var row in merged)
                AddPoint(result, row.TagId, new HistoryPoint(row.Ts, row.Value, (TagQuality)row.Quality, row.Text, row.Simulated));
            return result.Values.OrderBy(x => x.TagId).ToList();
        }
        foreach (var (year, month) in MonthsBetween(from, to))
        {
            if (!File.Exists(_factory.GetRawPath(year, month)))
            {
                continue;
            }

            await using var db = _factory.CreateRaw(year, month);
            var rows = await db.HistoryValues.AsNoTracking()
                .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                .ToListAsync(cancellationToken);

            foreach (var row in rows)
            {
                AddPoint(result, row.TagId, new HistoryPoint(row.Ts, row.Value, (TagQuality)row.Quality, row.Text, row.Simulated));
            }
        }

        return result.Values.OrderBy(x => x.TagId).ToList();
    }

    public Task WriteAggregate5MinAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) =>
        WriteAggregatesAsync(values, aggregate5Min: true, cancellationToken);

    public Task WriteAggregateHourAsync(IReadOnlyCollection<AggregateValue> values, CancellationToken cancellationToken) =>
        WriteAggregatesAsync(values, aggregate5Min: false, cancellationToken);

    public async Task<IReadOnlyList<HistorySeries>> QueryAggregate5MinAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken)
    {
        var result = new Dictionary<int, HistorySeries>();
        foreach (var year in YearsBetween(from, to))
        {
            if (!File.Exists(_factory.GetAggregatePath(year)))
            {
                continue;
            }

            await using var db = _factory.CreateAggregate(year);
            var rows = await db.Agg5Min.AsNoTracking()
                .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                .ToListAsync(cancellationToken);

            foreach (var row in rows)
                AddAggregatePoint(result, row.TagId, row.Ts, row.Avg, row.Count, row.BadCount, row.SimulatedCount);
        }

        return result.Values.OrderBy(x => x.TagId).ToList();
    }

    public async Task<IReadOnlyList<HistorySeries>> QueryAggregateHourAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken)
    {
        var result = new Dictionary<int, HistorySeries>();
        foreach (var year in YearsBetween(from, to))
        {
            if (!File.Exists(_factory.GetAggregatePath(year)))
            {
                continue;
            }

            await using var db = _factory.CreateAggregate(year);
            var rows = await db.AggHour.AsNoTracking()
                .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                .ToListAsync(cancellationToken);

            foreach (var row in rows)
                AddAggregatePoint(result, row.TagId, row.Ts, row.Avg, row.Count, row.BadCount, row.SimulatedCount);
        }

        return result.Values.OrderBy(x => x.TagId).ToList();
    }

    public async Task<IReadOnlyList<AggregateValue>> QueryRawAggregatesAsync(long from, long to, CancellationToken cancellationToken)
    {
        var partials = new List<AggregateValue>();
        foreach (var (year, month) in MonthsBetween(from, to))
        {
            if (!File.Exists(_factory.GetRawPath(year, month)))
            {
                continue;
            }

            await using var db = _factory.CreateRaw(year, month);
            var rows = await db.HistoryValues.AsNoTracking()
                .Where(x => x.Ts >= from && x.Ts < to && x.Text == null)
                .GroupBy(x => x.TagId)
                .Select(g => new
                {
                    TagId = g.Key,
                    Avg = g.Where(x => x.Quality == (int)TagQuality.Good && !x.Simulated).Average(x => (double?)x.Value),
                    Min = g.Where(x => x.Quality == (int)TagQuality.Good && !x.Simulated).Min(x => (double?)x.Value),
                    Max = g.Where(x => x.Quality == (int)TagQuality.Good && !x.Simulated).Max(x => (double?)x.Value),
                    Count = g.Count(x => x.Quality == (int)TagQuality.Good && !x.Simulated),
                    BadCount = g.Count(x => x.Quality != (int)TagQuality.Good),
                    SimulatedCount = g.Count(x => x.Simulated)
                })
                .ToListAsync(cancellationToken);

            // Count==0 且仅有仿真样本时仍落窗（保留 SimulatedCount），均/最小/最大占位 0，读路径不得当作数值点输出。
            partials.AddRange(rows.Where(x => x.Count > 0 || x.SimulatedCount > 0)
                .Select(x => new AggregateValue(
                    x.TagId, to,
                    x.Count == 0 ? 0 : x.Avg ?? 0, x.Count == 0 ? 0 : x.Min ?? 0, x.Count == 0 ? 0 : x.Max ?? 0,
                    x.Count, x.BadCount, x.SimulatedCount)));
        }

        return Combine(partials, AlignTo5Min(from));
    }

    public async Task<IReadOnlyList<AggregateValue>> Query5MinAggregatesAsync(long from, long to, CancellationToken cancellationToken)
    {
        var partials = new List<AggregateValue>();
        foreach (var year in YearsBetween(from, to))
        {
            if (!File.Exists(_factory.GetAggregatePath(year)))
            {
                continue;
            }

            await using var db = _factory.CreateAggregate(year);
            var rows = await db.Agg5Min.AsNoTracking()
                .Where(x => x.Ts >= from && x.Ts < to)
                .Select(x => new { x.TagId, x.Avg, x.Min, x.Max, x.Count, x.BadCount, x.SimulatedCount })
                .ToListAsync(cancellationToken);

            partials.AddRange(rows.Select(x => new AggregateValue(x.TagId, from, x.Avg, x.Min, x.Max, x.Count, x.BadCount, x.SimulatedCount)));
        }

        return Combine(partials, AlignToHour(from));
    }

    public Task<IReadOnlyList<AggregatePoint>> QueryHourAggregatePointsAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, CancellationToken cancellationToken) =>
        QueryAggregatePointsAsync(tagIds, from, to, HistoryResolution.Hour, cancellationToken);

    public async Task<IReadOnlyList<AggregatePoint>> QueryAggregatePointsAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken)
    {
        if (resolution is not (HistoryResolution.FiveMinute or HistoryResolution.Hour))
            throw new ArgumentOutOfRangeException(nameof(resolution));
        var points = new List<AggregatePoint>();
        foreach (var year in YearsBetween(from, to))
        {
            if (!File.Exists(_factory.GetAggregatePath(year)))
            {
                continue;
            }

            await using var db = _factory.CreateAggregate(year);
            var rows = resolution == HistoryResolution.FiveMinute
                ? await db.Agg5Min.AsNoTracking()
                    .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                    .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                    .Select(x => new AggregatePoint(x.TagId, x.Ts, x.Avg, x.Min, x.Max, x.Count, x.SimulatedCount, x.BadCount))
                    .ToListAsync(cancellationToken)
                : await db.AggHour.AsNoTracking()
                    .Where(x => tagIds.Contains(x.TagId) && x.Ts >= from && x.Ts <= to)
                    .OrderBy(x => x.TagId).ThenBy(x => x.Ts)
                    .Select(x => new AggregatePoint(x.TagId, x.Ts, x.Avg, x.Min, x.Max, x.Count, x.SimulatedCount, x.BadCount))
                    .ToListAsync(cancellationToken);
            points.AddRange(rows);
        }

        return points.OrderBy(x => x.TagId).ThenBy(x => x.Ts).ToList();
    }

    private async Task WriteAggregatesAsync(
        IReadOnlyCollection<AggregateValue> values,
        bool aggregate5Min,
        CancellationToken cancellationToken)
    {
        if (values.Count == 0)
        {
            return;
        }

        foreach (var yearGroup in values.GroupBy(x => DateTimeOffset.FromUnixTimeMilliseconds(x.Ts).UtcDateTime.Year))
        {
            var rows = yearGroup as IReadOnlyList<AggregateValue> ?? yearGroup.ToArray();
            await using var db = _factory.CreateAggregate(yearGroup.Key);
            var connection = db.Database.GetDbConnection();
            await connection.OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            for (var offset = 0; offset < rows.Count; offset += AggregateRowsPerInsert)
            {
                var count = Math.Min(AggregateRowsPerInsert, rows.Count - offset);
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = CachedAggregateInsert(aggregate5Min, count);
                for (var index = 0; index < count; index++)
                {
                    var value = rows[offset + index];
                    AddParameter(command, "$tagId" + index, value.TagId);
                    AddParameter(command, "$ts" + index, value.Ts);
                    AddParameter(command, "$avg" + index, value.Avg);
                    AddParameter(command, "$min" + index, value.Min);
                    AddParameter(command, "$max" + index, value.Max);
                    AddParameter(command, "$count" + index, value.Count);
                    AddParameter(command, "$bad" + index, value.BadCount);
                    AddParameter(command, "$sim" + index, value.SimulatedCount);
                }
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            await RecordAggregateStateAsync(connection, transaction, aggregate5Min ? (int)HistoryResolution.FiveMinute : (int)HistoryResolution.Hour, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
    }

    // 聚合更新时间：随聚合行同一事务写入，读取端据此显示“聚合更新时间”，旧分片没有该表时返回 null。
    private static async Task RecordAggregateStateAsync(System.Data.Common.DbConnection connection,
        System.Data.Common.DbTransaction transaction, int resolution, CancellationToken cancellationToken)
    {
        await using (var create = connection.CreateCommand())
        {
            create.Transaction = transaction;
            create.CommandText = "CREATE TABLE IF NOT EXISTS AggregateState (Resolution INTEGER PRIMARY KEY, UpdatedTs INTEGER NOT NULL)";
            await create.ExecuteNonQueryAsync(cancellationToken);
        }
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO AggregateState (Resolution, UpdatedTs) VALUES ($resolution, $ts) ON CONFLICT(Resolution) DO UPDATE SET UpdatedTs = $ts";
        command.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("$resolution", resolution));
        command.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<long?> GetAggregateUpdatedTsAsync(
        IReadOnlyCollection<int> tagIds, long from, long to, HistoryResolution resolution, CancellationToken cancellationToken)
    {
        if (resolution is not (HistoryResolution.FiveMinute or HistoryResolution.Hour) || to < from) return null;
        long? latest = null;
        foreach (var year in YearsBetween(from, to))
        {
            if (!File.Exists(_factory.GetAggregatePath(year))) continue;
            try
            {
                await using var db = _factory.CreateAggregate(year);
                var connection = db.Database.GetDbConnection();
                var openedHere = connection.State != System.Data.ConnectionState.Open;
                if (openedHere) await connection.OpenAsync(cancellationToken);
                try
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = "SELECT UpdatedTs FROM AggregateState WHERE Resolution = $resolution";
                    command.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("$resolution", (int)resolution));
                    var value = await command.ExecuteScalarAsync(cancellationToken);
                    if (value is long ts) latest = latest is null ? ts : Math.Max(latest.Value, ts);
                }
                finally { if (openedHere) await connection.CloseAsync(); }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 旧分片没有 AggregateState 表或处于只读挂载：返回 null，不影响报表生成。
            }
        }
        return latest;
    }

    private static string BuildAggregateInsert(string table, int rows)
    {
        var sql = new StringBuilder($"INSERT OR REPLACE INTO {table} (TagId, Ts, Avg, Min, Max, Count, BadCount, SimulatedCount) VALUES ");
        for (var index = 0; index < rows; index++)
        {
            if (index > 0) sql.Append(',');
            sql.Append("($tagId").Append(index).Append(",$ts").Append(index).Append(",$avg").Append(index)
               .Append(",$min").Append(index).Append(",$max").Append(index).Append(",$count").Append(index)
               .Append(",$bad").Append(index).Append(",$sim").Append(index).Append(')');
        }
        return sql.ToString();
    }

    private static string CachedAggregateInsert(bool aggregate5Min, int rows)
    {
        var cache = aggregate5Min ? Aggregate5InsertByCount : AggregateHourInsertByCount;
        var cached = cache[rows];
        if (cached is not null) return cached;
        cached = BuildAggregateInsert(aggregate5Min ? "Agg5Min" : "AggHour", rows);
        cache[rows] = cached;
        return cached;
    }

    private static HistoryValue? ToHistoryValue(int tagId, long ts, double avg, int count, int badCount, int _)
    {
        if (count <= 0) return null;
        return new HistoryValue(tagId, ts, avg, badCount > 0 ? TagQuality.Uncertain : TagQuality.Good, null, false);
    }

    private static void AddAggregatePoint(Dictionary<int, HistorySeries> result, int tagId, long ts, double avg, int count, int badCount, int _)
    {
        EnsureSeries(result, tagId);
        if (count <= 0) return;
        AddPoint(result, tagId, new HistoryPoint(ts, avg, badCount > 0 ? TagQuality.Uncertain : TagQuality.Good));
    }

    private static void EnsureSeries(Dictionary<int, HistorySeries> result, int tagId)
    {
        if (!result.ContainsKey(tagId))
            result[tagId] = new HistorySeries { TagId = tagId };
    }

    private static void AddPoint(Dictionary<int, HistorySeries> result, int tagId, HistoryPoint point)
    {
        if (!result.TryGetValue(tagId, out var series))
        {
            series = new HistorySeries { TagId = tagId };
            result[tagId] = series;
        }

        series.Points.Add(point);
    }

    private static IReadOnlyList<AggregateValue> Combine(List<AggregateValue> partials, long ts)
    {
        return partials
            .GroupBy(x => x.TagId)
            .Select(g =>
            {
                var totalCount = g.Sum(x => x.Count);
                var valued = g.Where(x => x.Count > 0).ToList();
                var avg = totalCount == 0 ? 0 : valued.Sum(x => x.Avg * x.Count) / totalCount;
                var min = valued.Count == 0 ? 0 : valued.Min(x => x.Min);
                var max = valued.Count == 0 ? 0 : valued.Max(x => x.Max);
                return new AggregateValue(g.Key, ts, avg, min, max, totalCount, g.Sum(x => x.BadCount), g.Sum(x => x.SimulatedCount));
            })
            .ToList();
    }

    private static long AlignTo5Min(long ts)
    {
        var dto = DateTimeOffset.FromUnixTimeMilliseconds(ts);
        var aligned = new DateTimeOffset(dto.Year, dto.Month, dto.Day, dto.Hour, dto.Minute / 5 * 5, 0, TimeSpan.Zero);
        return aligned.ToUnixTimeMilliseconds();
    }

    private static long AlignToHour(long ts)
    {
        var dto = DateTimeOffset.FromUnixTimeMilliseconds(ts);
        var aligned = new DateTimeOffset(dto.Year, dto.Month, dto.Day, dto.Hour, 0, 0, TimeSpan.Zero);
        return aligned.ToUnixTimeMilliseconds();
    }

    private (int Year, int Month) MonthOf(long ts) => HistoryCalendar.WriteMonth(ts, Zone);

    private IEnumerable<(int Year, int Month)> MonthsBetween(long from, long to) => HistoryCalendar.MonthsOverlapping(from, to, Zone);

    private static IEnumerable<int> YearsBetween(long from, long to)
    {
        var start = DateTimeOffset.FromUnixTimeMilliseconds(from).UtcDateTime.Year;
        var end = DateTimeOffset.FromUnixTimeMilliseconds(to).UtcDateTime.Year;
        for (var year = start; year <= end; year++)
        {
            yield return year;
        }
    }
}
