using System.Text.Json;
using System.Text.Json.Serialization;
using Scada.Core.Models;

namespace Scada.Engine.ActionTiming;

/// <summary>
/// 动作健康基准服务：按“设备型号 / 配方 / 负载 / 运行工况”分别建立并持久化基准。
/// 基准值使用 MAD 剔除离群点后的中位数，同时保留 P95/P99 作为尾部参照；
/// 解析时按精确工况 → 设备型号逐级放宽 → 动作任意基准 → 配置标准时间的顺序回退，
/// 并显式返回匹配级别，绝不把配置标准时间冒充为实测基准。
/// </summary>
public sealed class ActionBaselineService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _gate = new();
    private readonly string? _path;
    private readonly ActionPredictionOptions _options;
    private readonly Dictionary<string, ActionBaselineProfile> _profiles = new(StringComparer.Ordinal);

    public ActionBaselineService(string? path = null, ActionPredictionOptions? options = null)
    {
        _path = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        _options = options ?? new ActionPredictionOptions();
        if (_path is not null)
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            LoadLocked();
        }
    }

    public string? ConfigPath => _path;
    public ActionPredictionOptions Options => _options;

    public IReadOnlyList<ActionBaselineProfile> List(string? actionId = null)
    {
        lock (_gate)
        {
            return _profiles.Values
                .Where(p => string.IsNullOrWhiteSpace(actionId) ||
                            string.Equals(p.ActionId, actionId.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.ActionId, StringComparer.Ordinal)
                .ThenByDescending(p => p.UpdatedTs)
                .ToArray();
        }
    }

    public ActionBaselineProfile? Find(string actionId, ActionOperatingContext? context = null)
    {
        var key = CompositeKey(actionId, (context ?? ActionOperatingContext.Empty).Normalized());
        lock (_gate) return _profiles.TryGetValue(key, out var profile) ? profile : null;
    }

    /// <summary>从一组实测耗时样本建立（或覆盖）某个工况的基准。</summary>
    public ActionBaselineProfile Establish(
        string actionId,
        string actionName,
        ActionOperatingContext? context,
        IReadOnlyList<double> samplesMs,
        double? standardMs = null,
        long? nowTs = null,
        string source = ActionBaselineProfile.SourceMeasured)
    {
        if (string.IsNullOrWhiteSpace(actionId)) throw new ArgumentException("动作编号不能为空", nameof(actionId));
        var ctx = (context ?? ActionOperatingContext.Empty).Normalized();
        var contextError = ctx.Validate();
        if (contextError.Length > 0) throw new ArgumentException(contextError, nameof(context));
        var valid = (samplesMs ?? []).Where(v => double.IsFinite(v) && v > 0).ToArray();
        if (valid.Length == 0) throw new ArgumentException("基准样本不能为空");
        var minimum = Math.Max(2, _options.MinBaselineSamples);
        if (valid.Length < minimum)
            throw new ArgumentException($"基准样本不足：至少需要 {minimum} 个有效样本");

        var robust = ActionTrendAnalyzer.RobustStats(valid, _options.MadOutlierZ);
        var inliers = robust.Inliers;
        var mean = inliers.Average();
        var stdDev = inliers.Count > 1
            ? Math.Sqrt(inliers.Sum(x => (x - mean) * (x - mean)) / (inliers.Count - 1))
            : 0;
        var now = nowTs ?? ScadaTime.NowMs();
        var key = CompositeKey(actionId, ctx);
        lock (_gate)
        {
            var establishedTs = _profiles.TryGetValue(key, out var existing) ? existing.EstablishedTs : now;
            var profile = new ActionBaselineProfile(
                actionId.Trim(),
                string.IsNullOrWhiteSpace(actionName) ? actionId.Trim() : actionName.Trim(),
                ctx,
                robust.Median,
                mean,
                stdDev,
                robust.Mad,
                ActionTrendAnalyzer.Percentile(inliers, 0.95),
                ActionTrendAnalyzer.Percentile(inliers, 0.99),
                valid.Length,
                robust.OutlierIndices.Count,
                string.IsNullOrWhiteSpace(source) ? ActionBaselineProfile.SourceMeasured : source.Trim(),
                establishedTs,
                now,
                standardMs);
            _profiles[key] = profile;
            SaveLocked();
            return profile;
        }
    }

    /// <summary>导入已有基准（离线试算用，不触碰磁盘）。</summary>
    public void Import(IEnumerable<ActionBaselineProfile>? profiles)
    {
        if (profiles is null) return;
        lock (_gate)
        {
            foreach (var profile in profiles)
            {
                if (profile is null || string.IsNullOrWhiteSpace(profile.ActionId)) continue;
                var normalized = profile with { Context = (profile.Context ?? ActionOperatingContext.Empty).Normalized() };
                _profiles[CompositeKey(normalized.ActionId, normalized.Context)] = normalized;
            }
        }
    }

    /// <summary>
    /// 解析动作在给定工况下的基准。优先精确工况，其次同设备型号逐级放宽，最后退回配置标准时间
    /// （此时返回 <see cref="ActionBaselineMatchLevel.Standard"/>，调用方可知基准并非实测）。
    /// </summary>
    public ActionBaselineResolution Resolve(
        string actionId,
        ActionOperatingContext? context,
        double standardMs,
        string actionName = "",
        long? nowTs = null)
    {
        var ctx = (context ?? ActionOperatingContext.Empty).Normalized();
        lock (_gate)
        {
            var candidates = _profiles.Values
                .Where(p => string.Equals(p.ActionId, actionId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.UpdatedTs)
                .ToArray();

            var exact = candidates.FirstOrDefault(p => string.Equals(p.Context.Key, ctx.Key, StringComparison.Ordinal));
            if (exact is not null) return new ActionBaselineResolution(exact, ActionBaselineMatchLevel.Exact);

            if (ctx.DeviceModel is not null)
            {
                var sameModel = candidates
                    .Where(p => Same(p.Context.DeviceModel, ctx.DeviceModel))
                    .ToArray();
                var modelLoadCondition = sameModel.FirstOrDefault(p =>
                    Same(p.Context.LoadLevel, ctx.LoadLevel) && Same(p.Context.Condition, ctx.Condition));
                if (modelLoadCondition is not null)
                    return new ActionBaselineResolution(modelLoadCondition, ActionBaselineMatchLevel.DeviceModelLoadCondition);
                var modelCondition = sameModel.FirstOrDefault(p => Same(p.Context.Condition, ctx.Condition));
                if (modelCondition is not null)
                    return new ActionBaselineResolution(modelCondition, ActionBaselineMatchLevel.DeviceModelCondition);
                if (sameModel.Length > 0)
                    return new ActionBaselineResolution(sameModel[0], ActionBaselineMatchLevel.DeviceModel);
            }

            if (candidates.Length > 0)
                return new ActionBaselineResolution(candidates[0], ActionBaselineMatchLevel.AnyForAction);
        }

        var now = nowTs ?? ScadaTime.NowMs();
        var fallback = new ActionBaselineProfile(
            actionId,
            string.IsNullOrWhiteSpace(actionName) ? actionId : actionName,
            ctx,
            standardMs,
            standardMs,
            0,
            0,
            standardMs,
            standardMs,
            0,
            0,
            ActionBaselineProfile.SourceConfiguredStandard,
            now,
            now,
            standardMs);
        return new ActionBaselineResolution(fallback, ActionBaselineMatchLevel.Standard);
    }

    public bool Remove(string actionId, ActionOperatingContext? context = null)
    {
        var key = CompositeKey(actionId, (context ?? ActionOperatingContext.Empty).Normalized());
        lock (_gate)
        {
            if (!_profiles.Remove(key)) return false;
            SaveLocked();
            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _profiles.Clear();
            SaveLocked();
        }
    }

    private void LoadLocked()
    {
        if (_path is null || !File.Exists(_path)) return;
        try
        {
            var json = File.ReadAllText(_path);
            var loaded = JsonSerializer.Deserialize<List<ActionBaselineProfile>>(json, JsonOptions) ?? [];
            foreach (var profile in loaded)
            {
                if (profile is null || string.IsNullOrWhiteSpace(profile.ActionId)) continue;
                var normalized = profile with { Context = (profile.Context ?? ActionOperatingContext.Empty).Normalized() };
                _profiles[CompositeKey(normalized.ActionId, normalized.Context)] = normalized;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // 损坏或不可读的基准文件不应阻止服务启动；保持空基准，调用方回退配置标准时间。
            _profiles.Clear();
        }
    }

    private void SaveLocked()
    {
        if (_path is null) return;
        var json = JsonSerializer.Serialize(_profiles.Values
            .OrderBy(p => p.ActionId, StringComparer.Ordinal)
            .ThenBy(p => p.Context.Key, StringComparer.Ordinal)
            .ToArray(), JsonOptions);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, _path, overwrite: true);
    }

    private static string CompositeKey(string actionId, ActionOperatingContext normalizedContext) =>
        actionId.Trim().ToLowerInvariant() + "\u001F" + normalizedContext.Key;

    private static bool Same(string? left, string? right) =>
        string.Equals(string.IsNullOrWhiteSpace(left) ? null : left.Trim(), string.IsNullOrWhiteSpace(right) ? null : right.Trim(),
            StringComparison.OrdinalIgnoreCase);
}