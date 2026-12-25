using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;
using Scada.Engine.Control;
using System.Text.Json;
using Scada.Server.Control.Dtos;

namespace Scada.Server.Control.Validators;

public static class ControlRules
{
    public static string? ValidateModeRequest(DeviceControlMode mode, string? reason)
    {
        if (!Enum.IsDefined(mode))
        {
            var modeOptions = string.Join("/", Enum.GetNames<DeviceControlMode>());
            return $"模式无效：{mode}（可选 {modeOptions}）";
        }
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 200) return "请填写切换原因（最多 200 字）";
        return null;
    }

    public static string? ValidatePointRequest(ControlPointRequest request, Tag tag, Func<int, bool> tagExists)
    {
        if (tag.Kind != TagKind.Physical || !tag.Writable) return "只有可写的采集测点可以配置控制策略";
        if (tag.DataType == TagDataType.String && (request.LimitMin is not null || request.LimitMax is not null || request.MaxStep is not null))
            return "字符串测点不支持数值限幅与变化率";
        if (request.LimitMin is double a && request.LimitMax is double b && a > b) return "限幅下限不能大于上限";
        if (request.MaxStep is double step && (!double.IsFinite(step) || step <= 0)) return "单次变化限制须为正数";
        if (request.ApprovalTimeoutSec is < 30 or > 3600) return "复核有效期须为 30～3600 秒";
        if (request.FeedbackTimeoutMs is < 100 or > 600_000) return "反馈超时须为 100～600000 毫秒";
        foreach (var (label, expr) in new[] { ("许可条件", request.PermitExpression), ("反馈条件", request.FeedbackExpression) })
            if (ControlCommandService.ValidateExpression(expr, tagExists) is string error) return $"{label}：{error}";
        return null;
    }

    // 顺控步骤图校验（接口与工程导入共用）。
    public static string? ValidateSteps(IReadOnlyList<ControlSequenceStep> steps, IReadOnlyDictionary<int, Tag> tags) =>
        SequenceGraph.Validate(steps, expr => ControlCommandService.ValidateExpression(expr, tags.ContainsKey), step =>
        {
            if (!tags.TryGetValue(step.TagId!.Value, out var tag) || tag.Kind != TagKind.Physical || !tag.Writable) return "测点不存在或不可写";
            return CommandValuePolicy.TryGetRawValue(tag, step.Value, out _, out var error) ? null : error;
        });

    public static bool TryReadExternalWrite(string? details, out string origin, out string? source)
    {
        origin = "";
        source = null;
        if (string.IsNullOrWhiteSpace(details)) return false;
        try
        {
            using var doc = JsonDocument.Parse(details);
            origin = doc.RootElement.TryGetProperty("origin", out var o) ? o.GetString() ?? "" : "";
            source = doc.RootElement.TryGetProperty("source", out var s) ? s.GetString() : null;
        }
        catch (JsonException) { return false; }
        if (string.Equals(origin, "External", StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrEmpty(source) && (source.StartsWith("外部", StringComparison.Ordinal) || source.Contains("MCP", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }
}
