using Scada.Core.Models;

namespace Scada.Server.Generation;

/// <summary>根据生成的测点与工艺流程构建诊断画面、基础 HMI 与趋势总览（只使用已验证的内置图元类型）。</summary>
internal static class GenerationScreenBuilder
{
    internal sealed record ScreenTag(int Id, string Name, string Unit, double Min, double Max, bool IsBool, string Device, string Description);
    internal sealed record FlowStep(int Order, string Name, string Device, string Description);

    public static ScreenDocument BuildDeviceDiagnostic(string deviceName, IReadOnlyList<ScreenTag> tags)
    {
        var document = NewDocument();
        var analog = tags.Where(x => !x.IsBool).ToList();
        AddTitle(document, $"{deviceName} · 设备诊断画面");
        var kpis = tags.Take(4).ToList();
        for (var i = 0; i < kpis.Count; i++)
        {
            var tag = kpis[i];
            document.Nodes.Add(new ScreenNode
            {
                Id = $"kpi-{i + 1}", Type = "kpi", Text = tag.Name, TagId = tag.Id, Unit = tag.Unit,
                X = 24 + i * 290, Y = 66, Width = 272, Height = 92, Min = tag.Min, Max = tag.Max, Decimals = 1
            });
        }
        if (analog.Count > 0)
        {
            var first = analog[0];
            document.Nodes.Add(new ScreenNode
            {
                Id = "gauge-main", Type = "gauge", Text = first.Name, TagId = first.Id, Unit = first.Unit,
                X = 24, Y = 170, Width = 260, Height = 200, Min = first.Min, Max = first.Max
            });
            document.Nodes.Add(new ScreenNode
            {
                Id = "trend-main", Type = "chart-line", Text = "趋势曲线", Tags = analog.Take(8).Select(x => x.Id).ToList(),
                X = 304, Y = 170, Width = 872, Height = 200, WindowSec = 3600, Min = 0, Max = 100
            });
        }
        document.Nodes.Add(new ScreenNode
        {
            Id = "alarm-list", Type = "alarm-list", Text = "活动报警",
            X = 24, Y = 386, Width = 360, Height = 300, Min = 0, Max = 100
        });
        if (tags.Count > 0)
        {
            document.Nodes.Add(new ScreenNode
            {
                Id = "tag-table", Type = "table", Text = "测点明细", Tags = tags.Take(10).Select(x => x.Id).ToList(),
                X = 404, Y = 386, Width = 772, Height = 300, Min = 0, Max = 100,
                TableColumns = ["name", "value", "unit"]
            });
        }
        return document;
    }

    public static ScreenDocument BuildOverview(IReadOnlyList<FlowStep> steps, IReadOnlyList<ScreenTag> tags)
    {
        var document = NewDocument();
        AddTitle(document, "基础 HMI · 工艺总览");
        document.Nodes.Add(new ScreenNode { Id = "clock", Type = "clock", Text = "当前时间", X = 1000, Y = 12, Width = 176, Height = 42 });
        var analog = tags.Where(x => !x.IsBool).ToList();
        var kpis = (analog.Count > 0 ? analog : tags).Take(4).ToList();
        for (var i = 0; i < kpis.Count; i++)
        {
            var tag = kpis[i];
            document.Nodes.Add(new ScreenNode
            {
                Id = $"kpi-{i + 1}", Type = "kpi", Text = tag.Name, TagId = tag.Id, Unit = tag.Unit,
                X = 24 + i * 290, Y = 66, Width = 272, Height = 92, Min = tag.Min, Max = tag.Max, Decimals = 1
            });
        }
        var shownSteps = steps.Take(5).ToList();
        if (shownSteps.Count == 0)
        {
            document.Nodes.Add(new ScreenNode
            {
                Id = "step-empty", Type = "text", Text = "未导入工艺流程表", X = 24, Y = 174, Width = 330, Height = 42,
                FontSize = 14, Color = "#9fb3c8"
            });
        }
        for (var i = 0; i < shownSteps.Count; i++)
        {
            var step = shownSteps[i];
            var text = $"#{step.Order} {step.Name}" + (string.IsNullOrWhiteSpace(step.Device) ? "" : $" · {step.Device}");
            document.Nodes.Add(new ScreenNode
            {
                Id = $"step-{i + 1}", Type = "text", Text = Truncate(text, 80),
                X = 24, Y = 174 + i * 56, Width = 330, Height = 46, FontSize = 14, Color = "#dce6f0"
            });
        }
        document.Nodes.Add(new ScreenNode
        {
            Id = "alarm-list", Type = "alarm-list", Text = "活动报警",
            X = 24, Y = 500, Width = 330, Height = 198, Min = 0, Max = 100
        });
        var trendIds = tags.Where(x => !x.IsBool).Select(x => x.Id).Distinct().Take(8).ToList();
        if (trendIds.Count > 0)
        {
            document.Nodes.Add(new ScreenNode
            {
                Id = "trend-main", Type = "chart-line", Text = "关键参数趋势", Tags = trendIds,
                X = 374, Y = 170, Width = 802, Height = 220, WindowSec = 3600, Min = 0, Max = 100
            });
        }
        if (tags.Count > 0)
        {
            document.Nodes.Add(new ScreenNode
            {
                Id = "tag-table", Type = "table", Text = "关键测点", Tags = tags.Take(10).Select(x => x.Id).ToList(),
                X = 374, Y = 410, Width = 802, Height = 288, Min = 0, Max = 100,
                TableColumns = ["name", "value", "unit"]
            });
        }
        return document;
    }

    public static ScreenDocument BuildTrend(IReadOnlyList<(string DeviceName, ScreenTag Tag)> tags)
    {
        var document = NewDocument();
        AddTitle(document, "趋势曲线总览");
        var groups = tags.GroupBy(x => x.DeviceName, StringComparer.OrdinalIgnoreCase).Take(6).ToList();
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            var ids = group.Select(x => x.Tag.Id).Distinct().Take(6).ToList();
            if (ids.Count == 0) continue;
            document.Nodes.Add(new ScreenNode
            {
                Id = $"trend-{i + 1}", Type = "chart-line", Text = Truncate(group.Key + " 趋势", 60), Tags = ids,
                X = 24 + (i % 2) * 584, Y = 66 + (i / 2) * 214, Width = 568, Height = 200,
                WindowSec = 3600, Min = 0, Max = 100
            });
        }
        return document;
    }

    private static ScreenDocument NewDocument() => new() { Width = 1200, Height = 720 };

    private static void AddTitle(ScreenDocument document, string text)
    {
        document.Nodes.Add(new ScreenNode
        {
            Id = "title", Type = "text", Text = Truncate(text, 80), X = 24, Y = 12, Width = 1152, Height = 42,
            FontSize = 22, Color = "#dce6f0", Bold = true
        });
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
