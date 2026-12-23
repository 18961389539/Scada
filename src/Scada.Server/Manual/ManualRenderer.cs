using System.Globalization;
using System.Net;
using System.Text;
using SkiaSharp;
using Scada.Server.Reports;

namespace Scada.Server.Manual;

/// <summary>操作手册渲染器：输出自包含离线 HTML（内嵌 SVG 隔离截图）与 PDF（SkiaSharp 嵌入中文字体）。</summary>
public static class ManualRenderer
{
    public static string Html(ManualDocumentView view)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append($"<title>{H(view.Title)}</title>");
        sb.Append("<style>");
        sb.Append("body{margin:0;background:#f3f5f9;color:#1f2937;font-family:'Microsoft YaHei','Noto Sans CJK SC',sans-serif;line-height:1.65}");
        sb.Append(".wrap{max-width:960px;margin:0 auto;padding:28px 20px 48px}");
        sb.Append(".card{background:#fff;border:1px solid #d9e0ea;border-radius:10px;padding:20px 24px;margin-bottom:18px}");
        sb.Append("h1{font-size:24px;margin:0 0 8px}h2{font-size:18px;margin:0 0 10px;border-left:4px solid #2563eb;padding-left:10px}");
        sb.Append(".meta{color:#4b5563;font-size:13px}.muted{color:#6b7280;font-size:12px}");
        sb.Append(".text{white-space:pre-wrap;font-size:14px}.human{margin-top:10px;padding:10px 12px;background:#fff8e6;border:1px solid #f0d58c;border-radius:6px;white-space:pre-wrap;font-size:14px}");
        sb.Append(".tag{display:inline-block;padding:2px 8px;border-radius:10px;background:#e8eef7;color:#1e40af;font-size:12px;margin-right:6px}");
        sb.Append("figure{margin:12px 0 0}figcaption{color:#4b5563;font-size:12px;margin-top:6px}svg{width:100%;height:auto;border:1px solid #cfd8e3;border-radius:6px;display:block}");
        sb.Append("ul{margin:6px 0 0;padding-left:20px;font-size:13px;color:#374151}");
        sb.Append("</style></head><body><div class=\"wrap\">");
        sb.Append("<div class=\"card\">");
        sb.Append($"<h1>{H(view.Title)}</h1>");
        sb.Append($"<div class=\"meta\">适用岗位：{H(view.RoleLabel)}（{H(view.Role)}） · 状态：{H(StatusLabel(view.Status))} · 版本 v{view.Version}</div>");
        sb.Append($"<div class=\"meta\">软件版本：{H(view.ProductVersion)} · 配置版本：{H(view.ConfigVersion)} · 内容摘要：{H(Short(view.SourceHash))}</div>");
        sb.Append("<p class=\"muted\">本手册由系统按当前工程配置自动生成，自动内容与人工补充分开保存；截图均为隔离副本与模拟值标注，不读取现场实时值，不执行控制。</p>");
        sb.Append("</div>");
        foreach (var section in view.Sections.Where(item => !string.IsNullOrWhiteSpace(item.AutoText) || item.HasHumanEdit))
        {
            sb.Append("<div class=\"card\">");
            sb.Append($"<h2>{section.Order}. {H(section.Title)}</h2>");
            sb.Append($"<div class=\"text\">{H(section.AutoText)}</div>");
            if (section.HasHumanEdit)
                sb.Append($"<div class=\"human\"><span class=\"tag\">人工补充</span>{H(section.HumanText)}</div>");
            if (section.VisibleObjects.Count > 0)
            {
                sb.Append("<p class=\"muted\">可见对象：</p><ul>");
                foreach (var item in section.VisibleObjects.Take(30)) sb.Append($"<li>{H(item)}</li>");
                sb.Append("</ul>");
            }
            if (section.Key == "navigation" && view.Screenshots.Count > 0)
            {
                foreach (var shot in view.Screenshots)
                {
                    sb.Append($"<figure>{shot.Svg}<figcaption>{H(shot.Title)} · 区域：{H(shot.Area)} · {H(shot.Note)}");
                    if (shot.SimulatedValues.Count > 0)
                        sb.Append("<br>模拟值：" + string.Join("；", shot.SimulatedValues.Take(8).Select(value => $"{H(value.Name)}={H(value.DisplayValue)}")));
                    sb.Append("</figcaption></figure>");
                }
            }
            else if (section.Key == "overview" && view.Screenshots.Count > 0)
            {
                sb.Append($"<p class=\"muted\">共 {view.Screenshots.Count} 张隔离副本截图，见“画面导航”章节。</p>");
            }
            sb.Append("</div>");
        }
        sb.Append("<p class=\"muted\">由 Scada 生成 · 离线手册 · 不包含现场实时数据与凭据</p>");
        sb.Append("</div></body></html>");
        return sb.ToString();
    }

    public static byte[] Pdf(ManualDocumentView view, string? fontPath)
    {
        using var typeface = ReportPdf.ResolveTypeface(fontPath);
        using var stream = new MemoryStream();
        var metadata = new SKDocumentPdfMetadata
        {
            Title = view.Title, Creator = "Scada", Producer = "Scada / SkiaSharp", Creation = DateTime.UtcNow
        };
        using (var document = SKDocument.CreatePdf(stream, metadata))
        {
            const float width = 595, height = 842, margin = 36;
            using var titleFont = new SKFont(typeface, 15);
            using var headFont = new SKFont(typeface, 11.5f) { Embolden = true };
            using var bodyFont = new SKFont(typeface, 9);
            using var smallFont = new SKFont(typeface, 7.5f);
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var muted = new SKPaint { Color = new SKColor(0x55, 0x60, 0x70), IsAntialias = true };
            using var frame = new SKPaint { Color = new SKColor(0xB0, 0xB8, 0xC4), StrokeWidth = 0.6f, Style = SKPaintStyle.Stroke };
            using var humanFill = new SKPaint { Color = new SKColor(0xFF, 0xF8, 0xE6), Style = SKPaintStyle.Fill };

            var pageNo = 0;
            SKCanvas? canvas = null;
            float y = 0;
            void NewPage()
            {
                canvas = document.BeginPage(width, height);
                pageNo++;
                canvas.DrawText(view.Title, margin, margin + 12, SKTextAlign.Left, titleFont, ink);
                canvas.DrawText($"岗位：{view.RoleLabel} · 版本 v{view.Version} · 软件 {view.ProductVersion} · 配置 {view.ConfigVersion}",
                    margin, margin + 28, SKTextAlign.Left, smallFont, muted);
                canvas.DrawText($"第 {pageNo} 页 · 隔离副本模拟值 · 不可作为现场实时数据",
                    width - margin, height - 20, SKTextAlign.Right, smallFont, muted);
                y = margin + 46;
            }
            void Ensure(float needed)
            {
                if (y + needed <= height - margin) return;
                document.EndPage();
                NewPage();
            }
            List<string> Wrap(string text, SKFont font, float maxWidth)
            {
                var lines = new List<string>();
                foreach (var paragraph in (text ?? "").Replace("\r", "").Split('\n'))
                {
                    var current = "";
                    foreach (var ch in paragraph)
                    {
                        var candidate = current + ch;
                        if (current.Length > 0 && font.MeasureText(candidate) > maxWidth)
                        {
                            lines.Add(current);
                            current = ch.ToString();
                        }
                        else current = candidate;
                    }
                    lines.Add(current);
                }
                return lines.Count == 0 ? [""] : lines;
            }
            void DrawBlock(string text, SKFont font, float lineHeight, SKPaint paint, bool fill = false)
            {
                var lines = Wrap(text, font, width - margin * 2 - 12);
                foreach (var line in lines)
                {
                    Ensure(lineHeight + 4);
                    if (fill) canvas!.DrawRect(margin, y - 1, width - margin * 2, lineHeight + 4, humanFill);
                    canvas!.DrawText(line, margin + 6, y + lineHeight - 2, SKTextAlign.Left, font, paint);
                    y += lineHeight + 4;
                }
            }

            NewPage();
            canvas!.DrawText($"适用岗位：{view.RoleLabel}（{view.Role}） · 状态：{StatusLabel(view.Status)} · 版本 v{view.Version}",
                margin, y, SKTextAlign.Left, bodyFont, ink);
            y += 18;
            canvas.DrawText($"软件版本：{view.ProductVersion} · 配置版本：{view.ConfigVersion} · 内容摘要：{Short(view.SourceHash)}",
                margin, y, SKTextAlign.Left, bodyFont, ink);
            y += 18;
            DrawBlock("本手册由系统按当前工程配置自动生成；自动内容与人工补充分开保存；截图均为隔离副本与模拟值标注，不连接现场、不执行控制。", smallFont, 12, muted);
            y += 8;

            foreach (var section in view.Sections)
            {
                Ensure(40);
                canvas!.DrawText($"{section.Order}. {section.Title}", margin, y + 12, SKTextAlign.Left, headFont, ink);
                y += 24;
                DrawBlock(section.AutoText, bodyFont, 14, ink);
                if (section.HasHumanEdit)
                {
                    y += 4;
                    DrawBlock("人工补充：" + section.HumanText, bodyFont, 14, ink, fill: true);
                }
                y += 10;
            }

            if (view.Screenshots.Count > 0)
            {
                Ensure(50);
                canvas!.DrawText("隔离副本截图与模拟值（详情见离线 HTML）", margin, y + 12, SKTextAlign.Left, headFont, ink);
                y += 26;
                foreach (var shot in view.Screenshots)
                {
                    Ensure(58);
                    canvas!.DrawRect(margin, y, 160, 46, frame);
                    canvas.DrawRect(margin + 1, y + 1, 158, 44, new SKPaint { Color = new SKColor(0x10, 0x1B, 0x2D), Style = SKPaintStyle.Fill });
                    canvas.DrawText("隔离副本", margin + 8, y + 18, SKTextAlign.Left, smallFont, new SKPaint { Color = SKColors.White });
                    canvas.DrawText("模拟值", margin + 8, y + 32, SKTextAlign.Left, smallFont, new SKPaint { Color = new SKColor(0x34, 0xD3, 0x99) });
                    canvas.DrawText(shot.Title, margin + 172, y + 14, SKTextAlign.Left, bodyFont, ink);
                    var values = shot.SimulatedValues.Count == 0
                        ? shot.Note
                        : "模拟值：" + string.Join("；", shot.SimulatedValues.Take(4).Select(value => $"{value.Name}={value.DisplayValue}"));
                    var valueLines = Wrap(values, smallFont, width - margin * 2 - 180);
                    var lineY = y + 28;
                    foreach (var line in valueLines.Take(2))
                    {
                        canvas.DrawText(line, margin + 172, lineY, SKTextAlign.Left, smallFont, muted);
                        lineY += 11;
                    }
                    y += 54;
                }
            }
            if (canvas is not null) document.EndPage();
        }
        return stream.ToArray();
    }

    private static string StatusLabel(string status) => status switch
    {
        "published" => "已发布",
        "draft" => "草稿",
        _ => status
    };

    private static string Short(string hash) => string.IsNullOrWhiteSpace(hash) ? "-" : hash[..Math.Min(12, hash.Length)] + "…";

    private static string H(string? text) => WebUtility.HtmlEncode(text ?? "");
}
