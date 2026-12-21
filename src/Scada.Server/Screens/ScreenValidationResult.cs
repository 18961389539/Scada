using System.Text.Json.Serialization;
using Scada.Core.Models;

namespace Scada.Server.Screens;

// 单条检查结果：保留旧 ScreenIssue 的 nodeId / message / category 字段，
// 并带出稳定规则编号、规则标题与等级（error / warning），供检查面板分组、双击定位与调用方判断。
public sealed record ScreenValidationItem(
    string RuleId,
    string RuleTitle,
    string Severity,
    string NodeId,
    string Message,
    string? Category = null)
{
    [JsonIgnore] public bool IsError => Severity == ScreenValidationSeverities.Error;

    public ScreenIssue ToIssue() => new(NodeId, Message) { Category = Category };
}

// 发布前检查的完整结果。Issues / Warnings 是旧接口视图（供未升级的调用方读取），Items 是统一明细。
public sealed class ScreenValidationResult
{
    public IReadOnlyList<ScreenValidationItem> Items { get; init; } = [];
    public IReadOnlyList<ScreenIssue> Issues { get; init; } = [];
    public IReadOnlyList<ScreenIssue> Warnings { get; init; } = [];
    public double DurationMs { get; init; }

    // 供发布固化使用的展开后文档：仅当旧校验管线全部通过（没有任何错误）时才有值。
    // 不随接口序列化返回，避免把整份画面文档塞进校验响应。
    [JsonIgnore] public ScreenDocument? Document { get; init; }

    [JsonIgnore] public bool HasErrors => Items.Any(item => item.IsError);
    [JsonIgnore] public bool HasWarnings => Items.Any(item => !item.IsError);

    public static ScreenValidationResult Create(IEnumerable<ScreenValidationItem> items, TimeSpan elapsed, ScreenDocument? document)
    {
        var list = items.ToList();
        return new()
        {
            Items = list,
            Issues = list.Where(item => item.IsError).Select(item => item.ToIssue()).ToList(),
            Warnings = list.Where(item => !item.IsError).Select(item => item.ToIssue()).ToList(),
            DurationMs = Math.Round(elapsed.TotalMilliseconds, 2),
            Document = document
        };
    }
}