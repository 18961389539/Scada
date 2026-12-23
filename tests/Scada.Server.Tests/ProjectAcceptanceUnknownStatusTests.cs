using ClosedXML.Excel;
using Scada.Server.Services;

namespace Scada.Server.Tests;

/// <summary>
/// B0-1 回归：未知/空验收状态不得被兜底成“通过”，也不能被 Worst/Rank 吞掉或签收。
/// 覆盖状态帮助方法、Excel 导出的文案与色标（PDF 色标与 Excel 共用同一映射）。
/// </summary>
public sealed class ProjectAcceptanceUnknownStatusTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("mystery")]
    [InlineData("PASS")]
    [InlineData("unknown")]
    [InlineData("passed")]
    public void UnknownOrUnrecognizedStatusIsNeverPass(string? status)
    {
        Assert.False(ProjectAcceptanceStatus.IsKnown(status));
        Assert.False(ProjectAcceptanceStatus.IsPass(status));
        Assert.False(ProjectAcceptanceStatus.CanSignOff(status));
        Assert.Equal(2, ProjectAcceptanceStatus.ExitCode(status));
        Assert.Equal("未知状态", ProjectAcceptanceStatus.ResultText(status));
        Assert.Contains("未知状态", ProjectAcceptanceStatus.Label(status));
    }

    [Fact]
    public void KnownStatusesKeepExistingLabelsAndSignOffRule()
    {
        Assert.Equal("通过", ProjectAcceptanceStatus.ResultText(ProjectAcceptanceStatus.Pass));
        Assert.Equal("通过", ProjectAcceptanceStatus.Label(ProjectAcceptanceStatus.Pass));
        Assert.Equal(0, ProjectAcceptanceStatus.ExitCode(ProjectAcceptanceStatus.Pass));
        Assert.True(ProjectAcceptanceStatus.CanSignOff(ProjectAcceptanceStatus.Pass));
        // 不适用只是不计入失败，不能算作正式签收通过。
        Assert.True(ProjectAcceptanceStatus.IsPass(ProjectAcceptanceStatus.NotApplicable));
        Assert.False(ProjectAcceptanceStatus.CanSignOff(ProjectAcceptanceStatus.NotApplicable));
        Assert.False(ProjectAcceptanceStatus.CanSignOff(ProjectAcceptanceStatus.NotExecuted));
        Assert.False(ProjectAcceptanceStatus.CanSignOff(ProjectAcceptanceStatus.Warning));
        Assert.False(ProjectAcceptanceStatus.CanSignOff(ProjectAcceptanceStatus.Fail));
        Assert.Equal("不通过", ProjectAcceptanceStatus.Label(ProjectAcceptanceStatus.Fail));
        Assert.Equal("未执行", ProjectAcceptanceStatus.Label(ProjectAcceptanceStatus.NotExecuted));
        Assert.Equal("未知状态（mystery）", ProjectAcceptanceStatus.Label("mystery"));
    }

    [Fact]
    public void WorstRanksUnknownAboveNotExecutedAndBelowFail()
    {
        Assert.True(ProjectAcceptanceStatus.Rank("mystery") > ProjectAcceptanceStatus.Rank(ProjectAcceptanceStatus.NotExecuted));
        Assert.True(ProjectAcceptanceStatus.Rank("mystery") > ProjectAcceptanceStatus.Rank(ProjectAcceptanceStatus.Warning));
        Assert.True(ProjectAcceptanceStatus.Rank(ProjectAcceptanceStatus.Fail) > ProjectAcceptanceStatus.Rank("mystery"));

        // 未知状态不能被“通过”或空值吞掉，原始状态码要保留下来。
        Assert.Equal("mystery", ProjectAcceptanceStatus.Worst(ProjectAcceptanceStatus.Pass, "mystery"));
        Assert.Equal("mystery", ProjectAcceptanceStatus.Worst("mystery", ProjectAcceptanceStatus.Pass));
        Assert.Equal("mystery", ProjectAcceptanceStatus.Worst(ProjectAcceptanceStatus.NotApplicable, "mystery"));
        Assert.Equal(ProjectAcceptanceStatus.Fail, ProjectAcceptanceStatus.Worst("mystery", ProjectAcceptanceStatus.Fail));
        Assert.Equal(ProjectAcceptanceStatus.Unknown, ProjectAcceptanceStatus.Worst(ProjectAcceptanceStatus.Pass, null));
        Assert.Equal(ProjectAcceptanceStatus.Unknown, ProjectAcceptanceStatus.Worst(null, ProjectAcceptanceStatus.NotApplicable));
    }

    [Fact]
    public void ExcelExportShowsUnknownStatusWithRawCodeAndNonPassFill()
    {
        var checks = new[]
        {
            new ProjectAcceptanceCheckResult("rule-pass", "cat", "正常检查项", "desc",
                ProjectAcceptanceStatus.Pass, "ok", 1, true, []),
            new ProjectAcceptanceCheckResult("rule-mystery", "cat", "未知检查项", "desc",
                "mystery", "???", 1, true, []),
            new ProjectAcceptanceCheckResult("rule-blank", "cat", "空状态检查项", "desc",
                "", "???", 0, true, [])
        };
        var category = new ProjectAcceptanceCategoryResult("cat", "验收大类", "desc", "mystery", 1, 0, 0, checks);
        var summary = new ProjectAcceptanceSummary("mystery", "未知状态", 1, checks.Length, 1, 0, 0, 0, 0);
        var report = new ProjectAcceptanceReport(
            "AR-unknown", 1, "acceptance", "未知状态测试工程", "2026.12", "cfg-1",
            1_700_000_000_000, 5, "admin", "snap", "cfg", "data", "res", true,
            summary, [category], [], null);

        var bytes = ProjectAcceptanceExport.Xlsx(report);
        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheet("验收报告");

        var rows = sheet.RowsUsed().ToList();
        var passRow = rows.Single(row => row.Cell(2).GetString() == "正常检查项");
        var mysteryRow = rows.Single(row => row.Cell(2).GetString() == "未知检查项");
        var blankRow = rows.Single(row => row.Cell(2).GetString() == "空状态检查项");

        Assert.Equal("通过", passRow.Cell(3).GetString());
        Assert.Equal(XLColor.FromHtml("#E8F7EE").Color, passRow.Cell(3).Style.Fill.BackgroundColor.Color);

        Assert.Equal("未知状态（mystery）", mysteryRow.Cell(3).GetString());
        Assert.DoesNotContain("通过", mysteryRow.Cell(3).GetString());
        Assert.Equal(XLColor.FromHtml("#E5E7EB").Color, mysteryRow.Cell(3).Style.Fill.BackgroundColor.Color);

        Assert.Equal("未知状态（空）", blankRow.Cell(3).GetString());
        Assert.Equal(XLColor.FromHtml("#E5E7EB").Color, blankRow.Cell(3).Style.Fill.BackgroundColor.Color);
    }
}
