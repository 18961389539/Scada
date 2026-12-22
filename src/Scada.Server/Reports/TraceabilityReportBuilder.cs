using System.Globalization;
using Scada.Engine.Traceability;

namespace Scada.Server.Reports;

/// <summary>单件产品质量报告：将单件生产全过程视图的各维度展开为 PDF/Excel 共用的报表分段。</summary>
public static class TraceabilityReportBuilder
{
    public static List<OeeExport.Section> Sections(TraceabilityProductOverview overview, TimeZoneInfo zone)
    {
        var sections = new List<OeeExport.Section>();
        string Ts(long? value) => value is null
            ? "—"
            : TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(value.Value), zone)
                .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string Num(double? value, string format = "0.###") => value?.ToString(format, CultureInfo.InvariantCulture) ?? "—";
        string Text(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();
        string Params(IReadOnlyList<TraceabilityParameterView> parameters) => parameters.Count == 0
            ? "—"
            : string.Join("；", parameters.Select(item =>
                $"{item.Name}={Num(item.Value)}{item.Unit}{(string.IsNullOrEmpty(item.Outcome) ? "" : $"[{item.Outcome}]")}"));

        void Emit(string title, string[] headers, List<object?[]> rows)
        {
            if (rows.Count == 0)
            {
                var empty = new object?[headers.Length];
                empty[0] = "无记录";
                rows.Add(empty);
            }
            for (var offset = 0; offset < rows.Count; offset += 60)
            {
                var chunk = rows.Skip(offset).Take(60).Select(row => (IReadOnlyList<object?>)row).ToList();
                var suffix = rows.Count > 60 ? $" ({offset / 60 + 1})" : "";
                sections.Add(new OeeExport.Section(title + suffix, headers, chunk));
            }
        }

        var summary = overview.Summary;
        Emit("基本信息", ["项目", "内容"],
        [
            ["SN", overview.Sn],
            ["产品型号", Text(overview.Product.ProductModel)],
            ["产品编码", Text(overview.Product.ProductCode)],
            ["最终判定", summary.FinalResult],
            ["生产批次", Text(overview.Product.BindingBatchNo)],
            ["产线单元", Text(overview.Batch?.UnitName)],
            ["配方", Text(overview.Batch?.RecipeName)],
            ["配方版本", overview.Batch is null ? "—" : overview.Batch.RecipeVersion.ToString(CultureInfo.InvariantCulture)],
            ["批次状态", Text(overview.Batch?.Status)],
            ["首次记录时间", Ts(summary.FirstTs)],
            ["最近记录时间", Ts(summary.LastTs)],
            ["工站数", summary.StationCount],
            ["工站记录数", summary.RecordCount],
            ["合格记录数", summary.PassedRecordCount],
            ["不合格记录数", summary.FailedRecordCount],
            ["返工次数", summary.ReworkCount],
            ["复测次数", summary.RetestCount],
            ["原材料批次数", summary.MaterialLotCount],
            ["检验记录数", summary.InspectionCount],
            ["复检记录数", summary.RecheckCount],
            ["设备报警数", summary.AlarmCount],
            ["操作人员数", summary.OperatorCount],
            ["曲线数", summary.CurveCount]
        ]);

        Emit("原材料批次", ["批次号", "物料编码", "物料名称", "供应商", "工站", "用量", "单位", "绑定时间", "操作人", "备注"],
            overview.MaterialLots.Select(row => new object?[]
            {
                row.LotNo, row.MaterialCode, row.MaterialName, row.Supplier, row.JobName, Num(row.Quantity),
                row.Unit, Ts(row.BoundTs), row.Operator, row.Note
            }).ToList());

        Emit("工站经过记录", ["序号", "时间", "工站", "采集类型", "判定", "循环号", "采集版本", "原始记录", "PLC应答", "参数摘要"],
            overview.Stations.Select((row, index) => new object?[]
            {
                index + 1, Ts(row.Ts), row.StationName, row.RunKind, row.Outcome, row.CycleNo, row.JobRevision,
                row.OriginalRecordId is null ? "—" : $"#{row.OriginalRecordId}", row.Acknowledged ? "已应答" : "未应答",
                Params(row.Parameters)
            }).ToList());

        Emit("PLC 关键参数", ["时间", "工站", "参数", "值", "单位", "判定", "质量", "仿真"],
            overview.Stations.SelectMany(station => station.Parameters.Select(parameter => new object?[]
            {
                Ts(station.Ts), station.StationName, parameter.Name, Num(parameter.Value), parameter.Unit ?? "",
                parameter.Outcome ?? "—", parameter.Quality ?? "—", parameter.Simulated ? "是" : "否"
            })).ToList());

        var visualRows = new List<object?[]>();
        foreach (var capture in overview.VisionResults.Where(row => row.Source == "Capture"))
        {
            visualRows.Add([
                Ts(capture.Ts), "工站采集", capture.StationName, "—", capture.Instrument ?? "—", capture.Result,
                "—", "—", "—", capture.Note ?? "—",
                capture.Parameters.Count == 0 ? "—" : Params(capture.Parameters)
            ]);
        }
        foreach (var row in overview.Inspections)
        {
            visualRows.Add([
                Ts(row.Ts), "质量检验", row.AreaName, row.Inspector, row.Instrument, row.Result, row.StandardVersion ?? 0,
                row.RecheckOfId is null ? "—" : $"#{row.RecheckOfId}", row.DefectName ?? "—", row.Note,
                row.Items.Count == 0 ? "—" : string.Join("；", row.Items.Select(item =>
                    $"{item.Name}={Num(item.MeasuredValue)}{item.Unit}({(item.Passed ? "合格" : "不合格")})"))
            ]);
        }
        Emit("视觉与质量检验", ["时间", "来源", "区域/工站", "检验员", "仪器", "结果", "标准版本", "复检原记录", "缺陷", "备注", "项目摘要"],
            visualRows);

        Emit("检测项目明细", ["时间", "检验ID", "项目", "测量值", "名义值", "公差下限", "公差上限", "单位", "判定", "仪器", "原始读数"],
            overview.Inspections.SelectMany(inspection => inspection.Items.Select(item => new object?[]
            {
                Ts(inspection.Ts), $"#{inspection.Id}", item.Name, Num(item.MeasuredValue), Num(item.Nominal),
                Num(item.LowerTolerance), Num(item.UpperTolerance), item.Unit, item.Passed ? "合格" : "不合格",
                item.Instrument, Num(item.RawReading)
            })).ToList());

        Emit("测试数据与曲线", ["时间", "工站", "参数", "采集值", "单位", "曲线点数", "最小值", "最大值", "平均值", "来源", "窗口起", "窗口止"],
            overview.CurvesOrTestData().SelectMany(row => row.Curves.Select(curve => new object?[]
            {
                Ts(row.Ts), row.StationName, curve.Name, Num(curve.CapturedValue), curve.Unit ?? "",
                curve.PointCount, Num(curve.Min), Num(curve.Max), Num(curve.Avg), curve.Source,
                Ts(curve.FromTs), Ts(curve.ToTs)
            })).ToList());

        Emit("操作人员", ["姓名", "角色", "来源", "事件数", "首次时间", "最近时间"],
            overview.Operators.Select(row => new object?[]
            {
                row.Name, string.Join(",", row.Roles), string.Join(",", row.Sources), row.EventCount,
                Ts(row.FirstTs), Ts(row.LastTs)
            }).ToList());

        Emit("配方版本", ["配方", "版本", "状态", "下发单", "下发人", "审批人", "下发时间", "写入数", "来源"],
            overview.Recipes.Select(row => new object?[]
            {
                row.RecipeName, row.Version, row.Status, row.DownloadId is null ? "—" : $"#{row.DownloadId}",
                row.RequestedBy, row.ApprovedBy ?? "—", Ts(row.CreatedTs), row.Written, row.Source
            }).ToList());

        Emit("设备报警", ["开始", "结束", "设备", "报警", "级别", "类别", "状态", "数值", "确认人", "确认时间", "关联工站"],
            overview.Alarms.Select(row => new object?[]
            {
                Ts(row.StartTs), Ts(row.EndTs), row.DeviceName ?? "—", row.Message, row.Level, row.Category,
                row.State, Num(row.Value), row.AckUser ?? "—", Ts(row.AckTs), row.StationName ?? "—"
            }).ToList());

        Emit("返工及复测记录", ["时间", "工站", "类型", "来源", "判定", "原始记录", "原始判定", "第几轮", "循环号", "操作人", "备注"],
            overview.ReworkRetests.Select(row => new object?[]
            {
                Ts(row.Ts), row.StationName, row.Type, row.Source, row.Result,
                row.OriginalRecordId is null ? "—" : $"#{row.OriginalRecordId}",
                row.OriginalResult ?? "—", row.Round, row.CycleNo, row.Operator ?? "—", row.Note ?? "—"
            }).ToList());

        Emit("人工补录", ["时间", "工站", "判定", "操作人", "原因", "来源", "参数摘要"],
            overview.ManualRecords.Select(row => new object?[]
            {
                Ts(row.Ts), row.JobName, row.Outcome, row.Operator, row.Reason, row.Source, Params(row.Parameters)
            }).ToList());

        Emit("不合格处置", ["打开时间", "状态", "处置方式", "责任人", "检验ID", "轮次", "关闭时间", "关闭人", "结论", "事件数"],
            overview.Dispositions.Select(row => new object?[]
            {
                Ts(row.OpenedTs), row.Status, row.Method, row.Owner, $"#{row.InspectionId}", row.Round,
                Ts(row.ClosedTs), row.ClosedBy, row.CloseNote, row.Events.Count
            }).ToList());

        return sections;
    }
}

internal static class TraceabilityOverviewReportExtensions
{
    public static IReadOnlyList<TraceabilityTestDataView> CurvesOrTestData(this TraceabilityProductOverview overview) =>
        overview.TestData;
}