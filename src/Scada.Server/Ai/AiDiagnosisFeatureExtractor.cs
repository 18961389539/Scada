using Microsoft.EntityFrameworkCore;
using Scada.Data;

namespace Scada.Server.Ai;

/// <summary>
/// 相似案例检索的结构化特征提取：设备类型/型号取资产台账（Asset.DeviceId 关联；无台账时设备类型回退为协议名），
/// 故障码取诊断引擎给出的原因编码（报警规则 Key / 停机原因 Code），动作特征取建议检查步骤的动作文本。
/// 提取只读配置库，不修改任何设备或配置。
/// </summary>
public static class AiDiagnosisFeatureExtractor
{
    private const string ProductionLineRole = "production-line";

    /// <summary>不依赖配置库的纯文本特征：故障码与动作特征；设备特征为空（用于旧案例回填与合成报告）。</summary>
    public static AiDiagnosisCaseFeatures ExtractFromReport(AiFaultDiagnosisReport report, string? extraDeviceModel = null)
    {
        var models = new List<string>();
        if (!string.IsNullOrWhiteSpace(extraDeviceModel)) AddDistinct(models, extraDeviceModel.Trim());
        return new AiDiagnosisCaseFeatures([], models, FaultCodes(report), ActionFeatures(report));
    }

    public static async Task<AiDiagnosisCaseFeatures> ExtractAsync(
        AiFaultDiagnosisReport report, int? requestDeviceId, string? extraDeviceModel,
        IDbContextFactory<ConfigDbContext> factory, CancellationToken ct)
    {
        var ids = DeviceIds(report, requestDeviceId);
        var types = new List<string>();
        var models = new List<string>();
        if (ids.Count > 0)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var devices = await db.Devices.AsNoTracking().Where(x => ids.Contains(x.Id))
                .Select(x => new { x.Id, x.Protocol }).ToListAsync(ct);
            var assets = await db.Assets.AsNoTracking().Where(x => x.DeviceId != null && ids.Contains(x.DeviceId.Value))
                .Select(x => new { DeviceId = x.DeviceId!.Value, x.Model, x.Category }).ToListAsync(ct);
            CollectDeviceFeatures(ids, devices.Select(x => (x.Id, x.Protocol.ToString())).ToList(),
                assets.Select(x => (x.DeviceId, x.Model, x.Category)).ToList(), types, models);
        }
        if (!string.IsNullOrWhiteSpace(extraDeviceModel)) AddDistinct(models, extraDeviceModel.Trim());
        return new AiDiagnosisCaseFeatures(types, models, FaultCodes(report), ActionFeatures(report));
    }

    /// <summary>同步版本，供诊断请求内（FindSimilar）解析查询报告的设备特征。</summary>
    public static AiDiagnosisCaseFeatures ExtractForReport(
        AiFaultDiagnosisReport report, IDbContextFactory<ConfigDbContext> factory, string? extraDeviceModel = null)
    {
        var ids = DeviceIds(report, null);
        var types = new List<string>();
        var models = new List<string>();
        if (ids.Count > 0)
        {
            using var db = factory.CreateDbContext();
            var devices = db.Devices.AsNoTracking().Where(x => ids.Contains(x.Id))
                .Select(x => new { x.Id, x.Protocol }).ToList();
            var assets = db.Assets.AsNoTracking().Where(x => x.DeviceId != null && ids.Contains(x.DeviceId.Value))
                .Select(x => new { DeviceId = x.DeviceId!.Value, x.Model, x.Category }).ToList();
            CollectDeviceFeatures(ids, devices.Select(x => (x.Id, x.Protocol.ToString())).ToList(),
                assets.Select(x => (x.DeviceId, x.Model, x.Category)).ToList(), types, models);
        }
        if (!string.IsNullOrWhiteSpace(extraDeviceModel)) AddDistinct(models, extraDeviceModel.Trim());
        return new AiDiagnosisCaseFeatures(types, models, FaultCodes(report), ActionFeatures(report));
    }

    public static string NormalizeAction(string? text) => AiDiagnosisCauseMatcher.Normalize(text);

    public static bool ActionMatches(string? left, string? right)
    {
        var a = NormalizeAction(left);
        var b = NormalizeAction(right);
        if (a.Length < 2 || b.Length < 2) return false;
        if (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal)) return true;
        return BigramOverlap(a, b) >= 2;
    }

    public static int BigramOverlap(string left, string right)
    {
        if (left.Length < 2 || right.Length < 2) return 0;
        var grams = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < right.Length - 1; i++) grams.Add(right.Substring(i, 2));
        var overlap = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < left.Length - 1; i++)
        {
            var gram = left.Substring(i, 2);
            if (grams.Contains(gram)) overlap.Add(gram);
        }
        return overlap.Count;
    }

    private static List<int> DeviceIds(AiFaultDiagnosisReport report, int? requestDeviceId)
    {
        var ids = new List<int>();
        if (requestDeviceId is > 0) ids.Add(requestDeviceId.Value);
        foreach (var device in report.Devices)
        {
            if (device.Id is not int id || id <= 0) continue;
            // 产线类诊断的 Device.Id 是状态测点编号而不是设备编号，不能拿去查设备/资产台账。
            if (string.Equals(device.Role, ProductionLineRole, StringComparison.OrdinalIgnoreCase)) continue;
            if (!ids.Contains(id)) ids.Add(id);
        }
        return ids;
    }

    private static void CollectDeviceFeatures(
        IReadOnlyList<int> orderedDeviceIds,
        IReadOnlyList<(int Id, string Protocol)> devices,
        IReadOnlyList<(int DeviceId, string Model, string Category)> assets,
        List<string> types, List<string> models)
    {
        foreach (var id in orderedDeviceIds)
        {
            var deviceAssets = assets.Where(x => x.DeviceId == id).ToList();
            var categories = deviceAssets.Select(x => (x.Category ?? "").Trim())
                .Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (categories.Count > 0) AddRangeDistinct(types, categories);
            else
            {
                var protocol = devices.FirstOrDefault(x => x.Id == id).Protocol;
                if (!string.IsNullOrWhiteSpace(protocol)) AddDistinct(types, protocol);
            }
            AddRangeDistinct(models, deviceAssets.Select(x => (x.Model ?? "").Trim()).Where(x => x.Length > 0));
        }
    }

    private static List<string> FaultCodes(AiFaultDiagnosisReport report) =>
        report.PossibleCauses.Select(x => (x.Code ?? "").Trim()).Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static List<string> ActionFeatures(AiFaultDiagnosisReport report) =>
        report.CheckSteps.Select(x => (x.Action ?? "").Trim()).Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();

    private static void AddRangeDistinct(List<string> target, IEnumerable<string> values)
    {
        foreach (var value in values) AddDistinct(target, value);
    }

    private static void AddDistinct(List<string> target, string value)
    {
        if (value.Length == 0) return;
        if (!target.Any(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase))) target.Add(value);
    }
}