using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Data;

namespace Scada.Engine.Control;

public static class ProcessUnitRules
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public const int MaxModules = 50;

    public static string? ValidateName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length is < 1 or > 100) return "过程单元名称须为 1～100 个字符";
        return null;
    }

    public static (string Json, string? Error) SerializeModules(IEnumerable<string>? names)
    {
        var list = new List<string>();
        foreach (var raw in names ?? [])
        {
            var name = raw.Trim();
            if (name.Length is < 1 or > 80) return ("[]", "设备模块名称须为 1～80 个字符");
            if (list.Contains(name, StringComparer.OrdinalIgnoreCase)) return ("[]", "设备模块名称不能重复");
            list.Add(name);
            if (list.Count > MaxModules) return ("[]", "一个过程单元最多 50 个设备模块");
        }
        return (JsonSerializer.Serialize(list, Json), null);
    }

    public static IReadOnlyList<string> ParseModules(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    public static async Task<(ProcessUnit? Unit, string? Error)> LoadBoundAsync(
        ConfigDbContext db, int? unitId, int areaId, CancellationToken ct)
    {
        if (unitId is null or <= 0) return (null, null);
        var unit = await db.ProcessUnits.AsNoTracking().SingleOrDefaultAsync(x => x.Id == unitId, ct);
        if (unit is null) return (null, "过程单元不存在");
        if (unit.AreaId != areaId) return (null, "过程单元必须与配方或顺控属于同一区域");
        return (unit, null);
    }

    public static async Task<(ProcessUnit Unit, string? Error)> RequireAsync(
        ConfigDbContext db, int? unitId, int areaId, int? templateUnitId, int? sequenceUnitId, CancellationToken ct)
    {
        if (unitId is null or <= 0) return (null!, "开批必须指定过程单元");
        var (unit, error) = await LoadBoundAsync(db, unitId, areaId, ct);
        if (error is not null || unit is null) return (null!, error ?? "过程单元不存在");
        if (templateUnitId is int bound && bound != unit.Id)
            return (null!, "开批过程单元必须与配方模板绑定的单元一致");
        if (sequenceUnitId is int seqBound && seqBound != unit.Id)
            return (null!, "开批过程单元必须与顺控绑定的单元一致");
        return (unit, null);
    }
}
