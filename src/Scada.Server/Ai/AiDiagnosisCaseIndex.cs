using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Scada.Server.Ai;

/// <summary>
/// AI 诊断案例的 SQLite 索引与 FTS5 全文检索（{data}/ai-diagnosis/index.db）。
/// JSON 快照文件仍是不可变的原始存档；本索引只是可重建的查询层：
/// 写入案例/回填/验证时同步 upsert，启动后首次访问若发现索引缺失或与 JSON 文件数量不一致则整体重建。
/// case_fts 使用 trigram 分词（中文子串可直接 MATCH），不支持的 SQLite 构建回退为 LIKE 扫描。
/// </summary>
internal sealed class AiDiagnosisCaseIndex(string dbPath, JsonSerializerOptions json, ILogger? logger = null)
{
    private const int SchemaVersion = 1;
    private readonly object _gate = new();
    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = dbPath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = true
    }.ToString();
    private bool _schemaReady;
    private bool _trigram = true;

    public string DbPath => dbPath;

    public void EnsureSchema()
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
        }
    }

    public bool NeedsRebuild(int caseFiles, int outcomeFiles, int verificationFiles)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            var version = ScalarString(conn, "SELECT value FROM meta WHERE key = 'schema_version'");
            if (!string.Equals(version, SchemaVersion.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)) return true;
            return ScalarInt(conn, "SELECT COUNT(*) FROM cases") != caseFiles
                || ScalarInt(conn, "SELECT COUNT(*) FROM outcomes") != outcomeFiles
                || ScalarInt(conn, "SELECT COUNT(*) FROM verifications") != verificationFiles;
        }
    }

    public void Rebuild(
        IReadOnlyList<AiDiagnosisCase> cases,
        IReadOnlyList<AiDiagnosisOutcome> outcomes,
        IReadOnlyList<AiDiagnosisRepairVerification> verifications)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            using var tx = conn.BeginTransaction();
            Exec(conn, tx, "DELETE FROM case_fts; DELETE FROM outcomes; DELETE FROM cases; DELETE FROM verifications;");
            var outcomeByCase = outcomes
                .GroupBy(x => x.CaseId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.RecordedTs).First(), StringComparer.Ordinal);
            foreach (var stored in cases) InsertCase(conn, tx, stored, outcomeByCase.GetValueOrDefault(stored.Id));
            foreach (var outcome in outcomes) InsertOutcomeRow(conn, tx, outcome);
            foreach (var verification in verifications) InsertVerification(conn, tx, verification);
            UpsertMeta(conn, tx, "schema_version", SchemaVersion.ToString(CultureInfo.InvariantCulture));
            tx.Commit();
        }
    }

    public void UpsertCase(AiDiagnosisCase stored)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            using var tx = conn.BeginTransaction();
            InsertCase(conn, tx, stored, null);
            tx.Commit();
        }
    }

    public void UpsertOutcome(AiDiagnosisOutcome outcome, AiDiagnosisCase stored)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            using var tx = conn.BeginTransaction();
            InsertOutcomeRow(conn, tx, outcome);
            var features = stored.Features ?? AiDiagnosisFeatureExtractor.ExtractFromReport(stored.Report);
            InsertFts(conn, tx, stored, outcome, features);
            tx.Commit();
        }
    }

    public void UpsertVerification(AiDiagnosisRepairVerification verification)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            using var tx = conn.BeginTransaction();
            InsertVerification(conn, tx, verification);
            tx.Commit();
        }
    }

    public AiDiagnosisCaseView? GetCaseView(string caseId)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            return ReadCaseView(conn, null, caseId);
        }
    }

    public AiDiagnosisRepairVerification? GetVerification(string caseId)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            using var cmd = Command(conn, null,
                "SELECT verification_json FROM verifications WHERE case_id = @id", ("@id", caseId));
            var value = cmd.ExecuteScalar() as string;
            return value is null ? null : DeserializeString<AiDiagnosisRepairVerification>(value);
        }
    }

    public List<AiDiagnosisCaseView> ListCases(int limit, string? kind, bool? hasOutcome)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            var where = new List<string>();
            var args = new List<(string, object?)>();
            if (!string.IsNullOrWhiteSpace(kind))
            {
                where.Add("c.kind = @kind");
                args.Add(("@kind", kind.Trim().ToLowerInvariant()));
            }
            if (hasOutcome is bool wanted) where.Add(wanted ? "o.case_id IS NOT NULL" : "o.case_id IS NULL");
            var sql = "SELECT c.case_json, o.outcome_json, v.verification_json FROM cases c "
                + "LEFT JOIN outcomes o ON o.case_id = c.id LEFT JOIN verifications v ON v.case_id = c.id "
                + (where.Count > 0 ? "WHERE " + string.Join(" AND ", where) + " " : "")
                + "ORDER BY c.created_ts DESC, c.id DESC LIMIT @limit";
            args.Add(("@limit", limit));
            var result = new List<AiDiagnosisCaseView>();
            using var cmd = Command(conn, null, sql, args.ToArray());
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var view = ReadCaseView(reader);
                if (view is not null) result.Add(view);
            }
            return result;
        }
    }

    public List<AiDiagnosisOutcome> ListOutcomes()
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            var result = new List<AiDiagnosisOutcome>();
            using var cmd = Command(conn, null, "SELECT outcome_json FROM outcomes ORDER BY recorded_ts, case_id");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var outcome = DeserializeString<AiDiagnosisOutcome>(reader.GetString(0));
                if (outcome is not null) result.Add(outcome);
            }
            return result;
        }
    }

    public List<AiDiagnosisCaseOutcomeRow> ListCaseOutcomes()
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            var result = new List<AiDiagnosisCaseOutcomeRow>();
            using var cmd = Command(conn, null,
                "SELECT c.case_json, o.outcome_json, c.device_type, c.engine_version FROM outcomes o "
                + "JOIN cases c ON c.id = o.case_id ORDER BY o.recorded_ts, o.case_id");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var stored = DeserializeString<AiDiagnosisCase>(reader.GetString(0));
                var outcome = DeserializeString<AiDiagnosisOutcome>(reader.GetString(1));
                if (stored is null || outcome is null) continue;
                result.Add(new AiDiagnosisCaseOutcomeRow(stored, outcome, reader.GetString(2), reader.GetString(3)));
            }
            return result;
        }
    }

    /// <summary>相似案例候选：只取 training 分集（独立评测集永不作为候选）；有关键词时先经 FTS5 缩小范围，零命中回退全量。</summary>
    public List<(AiDiagnosisCase Case, AiDiagnosisOutcome Outcome)> SimilarCandidates(string kind, string? ftsMatch, int maxCandidates)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            if (ftsMatch is not null && _trigram)
            {
                var matched = QuerySimilar(conn, kind, ftsMatch, maxCandidates);
                if (matched.Count > 0) return matched;
            }
            return QuerySimilar(conn, kind, null, maxCandidates);
        }
    }

    public List<AiDiagnosisCaseView> SearchCases(string? ftsMatch, string normalizedQuery, int limit, string? kind)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            var ids = new List<string>();
            if (ftsMatch is not null && _trigram) ids = QueryFtsIds(conn, ftsMatch, limit, kind);
            if (ids.Count == 0) ids = QueryLikeIds(conn, normalizedQuery, limit, kind);
            var result = new List<AiDiagnosisCaseView>(ids.Count);
            foreach (var id in ids)
            {
                var view = ReadCaseView(conn, null, id);
                if (view is not null) result.Add(view);
            }
            return result;
        }
    }

    public int CountTrainingRecurrence(string normalizedCode, string? excludeCaseId)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            using var cmd = Command(conn, null,
                "SELECT COUNT(*) FROM outcomes WHERE split = 'training' AND normalized_code = @code "
                + "AND (@exclude IS NULL OR case_id <> @exclude)",
                ("@code", normalizedCode), ("@exclude", excludeCaseId));
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public Dictionary<string, int> TrainingRecurrenceByCode()
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            using var cmd = Command(conn, null,
                "SELECT normalized_code, COUNT(*) FROM outcomes WHERE split = 'training' GROUP BY normalized_code");
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) result[reader.GetString(0)] = reader.GetInt32(1);
            return result;
        }
    }

    /// <summary>独立评测数据进入检索统计的审计计数：评测分集的案例/回填出现在培训检索索引或复发统计里即计为泄漏。</summary>
    public int CountEvaluationLeaks()
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            using var cmd = Command(conn, null,
                "SELECT COUNT(*) FROM case_fts JOIN outcomes o ON o.case_id = case_fts.case_id "
                + "WHERE o.split = 'evaluation' AND (case_fts.split <> 'evaluation' OR case_fts.split IS NULL)");
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public List<string> DueVerificationCaseIds(long now, int limit)
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            var result = new List<string>();
            using var cmd = Command(conn, null,
                "SELECT case_id FROM verifications WHERE status = @status AND window_to <= @now ORDER BY window_to, case_id LIMIT @limit",
                ("@status", AiDiagnosisRepairVerificationStatuses.Scheduled), ("@now", now), ("@limit", limit));
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) result.Add(reader.GetString(0));
            return result;
        }
    }

    public int CountCases()
    {
        lock (_gate)
        {
            using var conn = Open();
            EnsureSchemaLocked(conn);
            return ScalarInt(conn, "SELECT COUNT(*) FROM cases");
        }
    }

    private List<(AiDiagnosisCase Case, AiDiagnosisOutcome Outcome)> QuerySimilar(
        SqliteConnection conn, string kind, string? ftsMatch, int limit)
    {
        var result = new List<(AiDiagnosisCase, AiDiagnosisOutcome)>();
        var sql = ftsMatch is null
            ? "SELECT c.case_json, o.outcome_json FROM outcomes o JOIN cases c ON c.id = o.case_id "
              + "WHERE o.split = 'training' AND c.kind = @kind ORDER BY o.recorded_ts DESC LIMIT @limit"
            : "SELECT c.case_json, o.outcome_json FROM case_fts JOIN cases c ON c.id = case_fts.case_id "
              + "JOIN outcomes o ON o.case_id = c.id WHERE case_fts MATCH @match AND o.split = 'training' AND c.kind = @kind "
              + "ORDER BY bm25(case_fts), o.recorded_ts DESC LIMIT @limit";
        using var cmd = ftsMatch is null
            ? Command(conn, null, sql, ("@kind", kind), ("@limit", limit))
            : Command(conn, null, sql, ("@match", ftsMatch), ("@kind", kind), ("@limit", limit));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var stored = DeserializeString<AiDiagnosisCase>(reader.GetString(0));
            var outcome = DeserializeString<AiDiagnosisOutcome>(reader.GetString(1));
            if (stored is not null && outcome is not null) result.Add((stored, outcome));
        }
        return result;
    }

    private List<string> QueryFtsIds(SqliteConnection conn, string ftsMatch, int limit, string? kind)
    {
        var sql = "SELECT case_fts.case_id FROM case_fts JOIN cases c ON c.id = case_fts.case_id WHERE case_fts MATCH @match"
            + (string.IsNullOrWhiteSpace(kind) ? "" : " AND c.kind = @kind")
            + " ORDER BY bm25(case_fts), c.created_ts DESC LIMIT @limit";
        using var cmd = string.IsNullOrWhiteSpace(kind)
            ? Command(conn, null, sql, ("@match", ftsMatch), ("@limit", limit))
            : Command(conn, null, sql, ("@match", ftsMatch), ("@kind", kind.Trim().ToLowerInvariant()), ("@limit", limit));
        var ids = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetString(0));
        return ids;
    }

    private static List<string> QueryLikeIds(SqliteConnection conn, string normalizedQuery, int limit, string? kind)
    {
        var sql = "SELECT id FROM cases WHERE search_text LIKE @like"
            + (string.IsNullOrWhiteSpace(kind) ? "" : " AND kind = @kind")
            + " ORDER BY created_ts DESC, id DESC LIMIT @limit";
        using var cmd = string.IsNullOrWhiteSpace(kind)
            ? Command(conn, null, sql, ("@like", "%" + normalizedQuery + "%"), ("@limit", limit))
            : Command(conn, null, sql, ("@like", "%" + normalizedQuery + "%"), ("@kind", kind.Trim().ToLowerInvariant()), ("@limit", limit));
        var ids = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetString(0));
        return ids;
    }

    private void InsertCase(SqliteConnection conn, SqliteTransaction tx, AiDiagnosisCase stored, AiDiagnosisOutcome? outcome)
    {
        var features = stored.Features ?? AiDiagnosisFeatureExtractor.ExtractFromReport(stored.Report);
        var normalized = stored.Features is null ? stored with { Features = features } : stored;
        var primaryType = features.DeviceTypes.FirstOrDefault() is { Length: > 0 } type ? type : "unknown";
        var searchText = Normalize(BuildContent(normalized, outcome, features));
        Exec(conn, tx,
            "INSERT OR REPLACE INTO cases(id, created_ts, kind, engine_version, device_type, device_models, fault_codes, "
            + "action_features, citation_passed, search_text, case_json) VALUES (@id, @created, @kind, @engine, @type, "
            + "@models, @codes, @actions, @passed, @search, @json)",
            ("@id", normalized.Id), ("@created", normalized.CreatedTs), ("@kind", normalized.Kind),
            ("@engine", normalized.EngineVersion), ("@type", primaryType),
            ("@models", JsonSerializer.Serialize(features.DeviceModels, json)),
            ("@codes", JsonSerializer.Serialize(features.FaultCodes, json)),
            ("@actions", JsonSerializer.Serialize(features.ActionFeatures, json)),
            ("@passed", normalized.CitationCheck.Passed ? 1 : 0), ("@search", searchText),
            ("@json", JsonSerializer.Serialize(normalized, json)));
        InsertFts(conn, tx, normalized, outcome, features);
    }

    private void InsertFts(SqliteConnection conn, SqliteTransaction tx, AiDiagnosisCase stored, AiDiagnosisOutcome? outcome, AiDiagnosisCaseFeatures features)
    {
        Exec(conn, tx, "DELETE FROM case_fts WHERE case_id = @id", ("@id", stored.Id));
        Exec(conn, tx, "INSERT INTO case_fts(case_id, kind, split, content) VALUES (@id, @kind, @split, @content)",
            ("@id", stored.Id), ("@kind", stored.Kind), ("@split", outcome?.Split ?? ""),
            ("@content", BuildContent(stored, outcome, features)));
    }

    private void InsertOutcomeRow(SqliteConnection conn, SqliteTransaction tx, AiDiagnosisOutcome outcome)
    {
        Exec(conn, tx,
            "INSERT OR REPLACE INTO outcomes(case_id, split, normalized_code, actual_root_cause_code, device_model, "
            + "action_features, recorded_ts, outcome_json) VALUES (@case_id, @split, @code_norm, @code, @model, "
            + "@actions, @ts, @json)",
            ("@case_id", outcome.CaseId), ("@split", outcome.Split),
            ("@code_norm", AiDiagnosisCauseMatcher.Normalize(outcome.ActualRootCauseCode)),
            ("@code", outcome.ActualRootCauseCode), ("@model", outcome.DeviceModel ?? ""),
            ("@actions", JsonSerializer.Serialize(new[] { outcome.Solution }, json)),
            ("@ts", outcome.RecordedTs), ("@json", JsonSerializer.Serialize(outcome, json)));
    }

    private void InsertVerification(SqliteConnection conn, SqliteTransaction tx, AiDiagnosisRepairVerification verification)
    {
        Exec(conn, tx,
            "INSERT OR REPLACE INTO verifications(case_id, status, window_from, window_to, verified_ts, verification_json) "
            + "VALUES (@case_id, @status, @from, @to, @verified, @json)",
            ("@case_id", verification.CaseId), ("@status", verification.Status),
            ("@from", verification.WindowFrom), ("@to", verification.WindowTo),
            ("@verified", verification.VerifiedTs.HasValue ? verification.VerifiedTs.Value : DBNull.Value),
            ("@json", JsonSerializer.Serialize(verification, json)));
    }

    private AiDiagnosisCaseView? ReadCaseView(SqliteConnection conn, SqliteTransaction? tx, string id)
    {
        using var cmd = Command(conn, tx,
            "SELECT c.case_json, o.outcome_json, v.verification_json FROM cases c "
            + "LEFT JOIN outcomes o ON o.case_id = c.id LEFT JOIN verifications v ON v.case_id = c.id WHERE c.id = @id",
            ("@id", id));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadCaseView(reader) : null;
    }

    private AiDiagnosisCaseView? ReadCaseView(SqliteDataReader reader)
    {
        var stored = DeserializeString<AiDiagnosisCase>(reader.GetString(0));
        if (stored is null) return null;
        var outcome = reader.IsDBNull(1) ? null : DeserializeString<AiDiagnosisOutcome>(reader.GetString(1));
        var verification = reader.IsDBNull(2) ? null : DeserializeString<AiDiagnosisRepairVerification>(reader.GetString(2));
        return new AiDiagnosisCaseView(stored, outcome, verification);
    }

    private T? DeserializeString<T>(string value) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(value, json); }
        catch (JsonException ex)
        {
            logger?.LogWarning(ex, "解析 AI 诊断索引记录失败：{Type}", typeof(T).Name);
            return null;
        }
    }

    private static string BuildContent(AiDiagnosisCase stored, AiDiagnosisOutcome? outcome, AiDiagnosisCaseFeatures features)
    {
        var builder = new StringBuilder();
        builder.Append(stored.Question).Append(' ');
        if (stored.Report is { } report)
        {
            builder.Append(report.Title).Append(' ').Append(report.Summary).Append(' ');
            foreach (var finding in report.Findings) builder.Append(finding.Title).Append(' ').Append(finding.Detail).Append(' ');
            foreach (var evidence in report.Evidence) builder.Append(evidence.Statement).Append(' ');
            foreach (var cause in report.PossibleCauses) builder.Append(cause.Code).Append(' ').Append(cause.Cause).Append(' ').Append(cause.Basis).Append(' ');
            foreach (var step in report.CheckSteps) builder.Append(step.Action).Append(' ').Append(step.Purpose).Append(' ').Append(step.Target).Append(' ');
        }
        foreach (var type in features.DeviceTypes) builder.Append(type).Append(' ');
        foreach (var model in features.DeviceModels) builder.Append(model).Append(' ');
        foreach (var code in features.FaultCodes) builder.Append(code).Append(' ');
        foreach (var action in features.ActionFeatures) builder.Append(action).Append(' ');
        if (outcome is not null)
        {
            builder.Append(outcome.ActualRootCauseCode).Append(' ').Append(outcome.ActualRootCause).Append(' ')
                .Append(outcome.Solution).Append(' ').Append(outcome.Notes).Append(' ').Append(outcome.DeviceModel).Append(' ')
                .Append(outcome.WorkOrderNumber);
        }
        return builder.ToString();
    }

    private static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text) if (char.IsLetterOrDigit(ch)) builder.Append(char.ToLowerInvariant(ch));
        return builder.ToString();
    }

    private SqliteConnection Open()
    {
        // SQLite 不会自动创建父目录：先确保 ai-diagnosis/ 存在，否则首次打开 index.db 会报 Error 14。
        var directory = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void EnsureSchemaLocked(SqliteConnection conn)
    {
        if (_schemaReady) return;
        var directory = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        Exec(conn, null, "PRAGMA journal_mode = WAL;");
        Exec(conn, null,
            """
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS cases (
                id TEXT PRIMARY KEY,
                created_ts INTEGER NOT NULL,
                kind TEXT NOT NULL,
                engine_version TEXT NOT NULL,
                device_type TEXT NOT NULL,
                device_models TEXT NOT NULL,
                fault_codes TEXT NOT NULL,
                action_features TEXT NOT NULL,
                citation_passed INTEGER NOT NULL,
                search_text TEXT NOT NULL,
                case_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS outcomes (
                case_id TEXT PRIMARY KEY,
                split TEXT NOT NULL,
                normalized_code TEXT NOT NULL,
                actual_root_cause_code TEXT NOT NULL,
                device_model TEXT NOT NULL,
                action_features TEXT NOT NULL,
                recorded_ts INTEGER NOT NULL,
                outcome_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS verifications (
                case_id TEXT PRIMARY KEY,
                status TEXT NOT NULL,
                window_from INTEGER NOT NULL,
                window_to INTEGER NOT NULL,
                verified_ts INTEGER,
                verification_json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_cases_kind_created ON cases(kind, created_ts);
            CREATE INDEX IF NOT EXISTS ix_cases_device_type ON cases(device_type);
            CREATE INDEX IF NOT EXISTS ix_cases_engine_version ON cases(engine_version);
            CREATE INDEX IF NOT EXISTS ix_outcomes_split_code ON outcomes(split, normalized_code);
            CREATE INDEX IF NOT EXISTS ix_outcomes_recorded_ts ON outcomes(recorded_ts);
            CREATE INDEX IF NOT EXISTS ix_verifications_status_due ON verifications(status, window_to);
            """);
        try
        {
            Exec(conn, null,
                "CREATE VIRTUAL TABLE IF NOT EXISTS case_fts USING fts5(case_id UNINDEXED, kind UNINDEXED, split UNINDEXED, content, tokenize='trigram');");
        }
        catch (SqliteException ex)
        {
            logger?.LogWarning(ex, "SQLite FTS5 trigram 分词不可用，全文检索回退为 LIKE 扫描");
            _trigram = false;
            Exec(conn, null,
                "CREATE VIRTUAL TABLE IF NOT EXISTS case_fts USING fts5(case_id UNINDEXED, kind UNINDEXED, split UNINDEXED, content, tokenize='unicode61');");
        }
        _schemaReady = true;
    }

    private static void UpsertMeta(SqliteConnection conn, SqliteTransaction tx, string key, string value) =>
        Exec(conn, tx, "INSERT OR REPLACE INTO meta(key, value) VALUES (@key, @value)", ("@key", key), ("@value", value));

    private static SqliteCommand Command(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private static void Exec(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = Command(conn, tx, sql, parameters);
        cmd.ExecuteNonQuery();
    }

    private static string? ScalarString(SqliteConnection conn, string sql)
    {
        using var cmd = Command(conn, null, sql);
        return cmd.ExecuteScalar() as string;
    }

    private static int ScalarInt(SqliteConnection conn, string sql)
    {
        using var cmd = Command(conn, null, sql);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}

internal sealed record AiDiagnosisCaseOutcomeRow(AiDiagnosisCase Case, AiDiagnosisOutcome Outcome, string DeviceType, string EngineVersion);