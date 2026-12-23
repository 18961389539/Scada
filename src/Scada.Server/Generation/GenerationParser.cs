using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClosedXML.Excel;

namespace Scada.Server.Generation;

/// <summary>
/// 批量生成输入解析器：支持 PLC 变量表/点位表/IO 分配表/报警清单/设备 BOM/工艺流程表的
/// XLSX/CSV/JSON 表格，以及 OPC UA 的 JSON 节点清单与 UANodeSet XML。
/// 表头支持中英文别名；无法识别的列忽略并在预览中给出警告。
/// </summary>
internal static class GenerationParser
{
    private sealed record TableSheet(string Name, int HeaderRow, List<(int Index, string Header)> Headers, List<(int Row, List<string> Cells)> Rows);

    private static readonly Dictionary<string, string[]> PointAliases = new(StringComparer.Ordinal)
    {
        ["device"] = ["设备名称", "设备", "设备名", "device", "devicename", "device_name", "站", "工位"],
        ["name"] = ["测点名称", "测点", "变量名", "变量名称", "变量", "点位名称", "点位", "名称", "显示名称", "节点名称", "name", "tagname", "tag_name", "tag", "variable", "variablename", "displayname", "browsename"],
        ["description"] = ["描述", "注释", "说明", "备注", "comment", "description", "desc", "remarks", "中文描述"],
        ["area"] = ["区域", "存储区", "寄存器类型", "area", "memoryarea", "areatype"],
        ["address"] = ["地址", "变量地址", "点位地址", "寄存器地址", "寄存器", "通信地址", "偏移地址", "io地址", "信号地址", "address", "register", "registernumber", "addr", "offsetaddress"],
        ["dataType"] = ["数据类型", "类型", "数据类型名", "datatype", "data_type", "type", "valuetype"],
        ["dbNumber"] = ["db编号", "db号", "db", "dbnumber", "block", "块号", "数据块"],
        ["bitOffset"] = ["位偏移", "位号", "bit", "bitoffset", "bit_offset", "位索引"],
        ["nodeId"] = ["nodeid", "node_id", "nodeid/地址", "节点id", "节点", "节点编号", "opcnodeid", "opcua节点", "nodeid地址"],
        ["scale"] = ["系数", "倍率", "缩放系数", "比例", "scale", "factor"],
        ["offset"] = ["偏移", "偏移量", "工程量偏移", "offset", "offsetvalue"],
        ["unit"] = ["单位", "工程单位", "unit", "units"],
        ["writable"] = ["可写", "是否可写", "读写", "读写属性", "writable", "writeable", "access", "rw"],
        ["archiveMode"] = ["存储方式", "归档方式", "存储模式", "archivemode", "archive"],
        ["deadband"] = ["死区", "deadband", "dead_band"],
        ["archivePeriod"] = ["存储周期(秒)", "存储周期", "归档周期", "archiveperiod", "archiveperiodsec", "periodsec"],
        ["minValue"] = ["最小值", "下限", "量程下限", "min", "minvalue", "lowlimit", "minimum"],
        ["maxValue"] = ["最大值", "上限", "量程上限", "max", "maxvalue", "highlimit", "maximum"],
        ["scanRate"] = ["采集周期(ms)", "采集周期", "扫描周期", "scanrate", "scanratems", "pollms", "scants"],
        ["textLength"] = ["文本长度(字节)", "文本长度", "字符串长度", "textlength", "textlen"],
        ["ioType"] = ["io类型", "信号类型", "信号", "信号种类", "iotype", "signaltype", "signal", "io"],
        ["protocol"] = ["协议", "驱动协议", "protocol", "driver"],
        ["host"] = ["ip", "ip地址", "主机", "host", "ipaddress"],
        ["port"] = ["端口", "port"],
        ["station"] = ["站号", "从站地址", "站地址", "station", "slaveid", "unitid", "stationnumber"],
        ["enabled"] = ["启用", "是否启用", "enabled", "enable"]
    };

    private static readonly Dictionary<string, string[]> BomAliases = new(StringComparer.Ordinal)
    {
        ["device"] = ["设备名称", "设备", "设备名", "名称", "device", "devicename", "name"],
        ["code"] = ["设备编码", "资产编码", "编码", "编号", "code", "assetcode"],
        ["category"] = ["类别", "分类", "设备类别", "类型", "category", "categoryname"],
        ["model"] = ["型号", "规格型号", "model"],
        ["manufacturer"] = ["制造商", "厂家", "品牌", "生产厂家", "manufacturer", "brand", "vendor"],
        ["serialNumber"] = ["序列号", "出厂编号", "serial", "serialnumber", "sn"],
        ["location"] = ["位置", "安装位置", "location"],
        ["description"] = ["描述", "说明", "备注", "description", "desc"],
        ["area"] = ["区域", "area"],
        ["protocol"] = ["协议", "protocol", "driver"],
        ["host"] = ["ip", "ip地址", "主机", "host", "ipaddress"],
        ["port"] = ["端口", "port"],
        ["station"] = ["站号", "从站地址", "station", "slaveid", "unitid"],
        ["intervalDays"] = ["保养周期(天)", "维护周期(天)", "保养周期", "维护周期", "周期(天)", "intervaldays", "pmdays", "maintenanceinterval"],
        ["owner"] = ["责任人", "负责人", "维护责任人", "owner", "responsible"],
        ["enabled"] = ["启用", "是否启用", "enabled"]
    };

    private static readonly Dictionary<string, string[]> AlarmAliases = new(StringComparer.Ordinal)
    {
        ["device"] = ["设备名称", "设备", "设备名", "device", "devicename", "device_name"],
        ["name"] = ["测点名称", "测点", "变量名", "变量名称", "点位名称", "名称", "tagname", "tag_name", "tag", "variable", "variablename", "name"],
        ["alarmType"] = ["报警类型", "类型", "规则类型", "报警方式", "alarmtype", "ruletype", "type"],
        ["threshold"] = ["阈值", "设定值", "限值", "报警值", "设定阈值", "threshold", "limit", "setpoint", "value"],
        ["level"] = ["等级", "级别", "报警等级", "优先级", "level", "priority", "severity"],
        ["message"] = ["报警信息", "报警文本", "信息", "报警描述", "报警内容", "消息", "message", "text", "alarmtext"],
        ["cause"] = ["原因", "报警原因", "cause", "reason"],
        ["action"] = ["处置", "处置措施", "措施", "处理建议", "action", "response"],
        ["category"] = ["报警类别", "类别", "category"],
        ["consequence"] = ["后果", "consequence"],
        ["delaySec"] = ["触发延时(秒)", "延时(秒)", "报警延时", "触发延时", "延时", "delay", "delaysec"],
        ["recoverDeadband"] = ["恢复死区", "死区", "回差", "deadband", "hysteresis", "recoverdeadband"],
        ["offDelaySec"] = ["恢复延时(秒)", "恢复延时", "offdelay", "offdelaysec"],
        ["enabled"] = ["启用", "是否启用", "enabled"],
        ["bitIndex"] = ["位号", "位索引", "bitindex", "bit"],
        ["activeWhen"] = ["触发条件", "activewhen"],
        ["expression"] = ["表达式", "expression"],
        ["description"] = ["说明", "描述", "备注", "description", "desc"]
    };

    private static readonly Dictionary<string, string[]> FlowAliases = new(StringComparer.Ordinal)
    {
        ["order"] = ["序号", "步序", "顺序", "步骤号", "stepno", "order", "seq", "steporder"],
        ["stepName"] = ["工序", "工序名称", "步骤名称", "工艺步骤", "步骤", "工步", "stepname", "step", "process", "operation"],
        ["device"] = ["设备名称", "设备", "设备名", "device", "devicename"],
        ["tags"] = ["关联测点", "相关测点", "测点", "监控测点", "测点列表", "tags", "points", "taglist"],
        ["description"] = ["工艺要求", "描述", "说明", "备注", "description", "requirement", "note"],
        ["trend"] = ["是否趋势", "趋势", "trend"]
    };

    private static readonly Dictionary<string, Dictionary<string, string>> Maps = new()
    {
        [GenerationSourceKinds.PlcVariables] = BuildAliasMap(PointAliases),
        [GenerationSourceKinds.PointTable] = BuildAliasMap(PointAliases),
        [GenerationSourceKinds.OpcNodes] = BuildAliasMap(PointAliases),
        [GenerationSourceKinds.IoList] = BuildAliasMap(PointAliases),
        [GenerationSourceKinds.Bom] = BuildAliasMap(BomAliases),
        [GenerationSourceKinds.AlarmList] = BuildAliasMap(AlarmAliases),
        [GenerationSourceKinds.ProcessFlow] = BuildAliasMap(FlowAliases)
    };

    private static Dictionary<string, string> BuildAliasMap(Dictionary<string, string[]> aliases)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (field, values) in aliases)
            foreach (var value in values)
            {
                var normalized = Normalize(value);
                if (!map.ContainsKey(normalized)) map[normalized] = field;
            }
        return map;
    }

    private static string Normalize(string value) =>
        Regex.Replace(value.Trim().Trim('\uFEFF'), @"\s+", "").Replace('（', '(').Replace('）', ')').ToLowerInvariant();

    private static string Canonical(string kind, string header)
    {
        var map = Maps[kind];
        var normalized = Normalize(header);
        if (map.TryGetValue(normalized, out var field)) return field;
        // 少量特定列名仅在某类输入中有意义。
        if (kind == GenerationSourceKinds.IoList && normalized is "位号" or "点位号") return "name";
        if (kind == GenerationSourceKinds.PointTable && normalized == "位号") return "name";
        return "";
    }

    public static IReadOnlyList<GenerationTemplate> Templates() =>
    [
        new(GenerationSourceKinds.PlcVariables, "PLC 变量表", "plc-variables.csv",
            ["设备名称", "变量名", "数据类型", "地址", "注释", "单位", "可写", "存储方式"],
            ["1#电机", "运行状态", "Bool", "M0.0", "电机运行反馈", "", "否", "OnChange"],
            "支持 S7 地址（DB1.DBW0、MW10、I0.0、Q0.1）与普通寄存器地址；可用设备名区分多台设备。"),
        new(GenerationSourceKinds.PointTable, "Excel 点位表", "point-table.csv",
            ["设备名称", "测点名称", "描述", "区域", "地址", "数据类型", "系数", "偏移", "单位", "可写", "存储方式", "死区", "存储周期(秒)", "最小值", "最大值", "DB编号", "位偏移", "NodeId/地址", "采集周期(ms)", "文本长度(字节)"],
            ["1#电机", "电流", "电机电流", "HoldingRegister", "0", "Float", "1", "0", "A", "否", "OnChange", "0.1", "600", "0", "100", "1", "0", "", "", ""],
            "兼容系统导出的测点 Excel 模板；区域留空时按地址与设备协议自动推断。"),
        new(GenerationSourceKinds.OpcNodes, "OPC UA 节点", "opc-nodes.csv",
            ["设备名称", "节点ID", "显示名称", "数据类型", "单位", "描述"],
            ["OPC UA 服务器", "ns=2;s=Line1.Motor.Current", "电机电流", "Float", "A", "OPC UA 节点"],
            "支持 CSV/JSON 节点清单与 UANodeSet XML；JSON 字段为 nodeId/displayName/dataType/device。"),
        new(GenerationSourceKinds.Bom, "设备 BOM", "device-bom.csv",
            ["设备名称", "设备编码", "类别", "型号", "制造商", "序列号", "位置", "区域", "协议", "IP", "端口", "站号", "保养周期(天)", "责任人"],
            ["1#电机", "MTR-001", "电机", "YE3-132M-4", "某电机厂", "SN20260001", "1#工位", "默认区域", "ModbusTcp", "127.0.0.1", "502", "1", "90", "张工"],
            "生成设备配置、设备资产与维护计划；保养周期缺省 90 天。"),
        new(GenerationSourceKinds.IoList, "IO 分配表", "io-list.csv",
            ["设备名称", "点位名称", "IO类型", "IO地址", "数据类型", "单位", "描述", "量程下限", "量程上限"],
            ["1#电机", "启动按钮", "DI", "I0.0", "Bool", "", "现场启动按钮", "0", "1"],
            "IO 类型支持 DI/DO/AI/AO；DI/DO 生成 Bool 测点，DO/AO 默认可写。"),
        new(GenerationSourceKinds.AlarmList, "报警清单", "alarm-list.csv",
            ["设备名称", "测点名称", "报警类型", "阈值", "等级", "报警信息", "原因", "处置", "触发延时(秒)", "恢复死区", "位号", "启用"],
            ["1#电机", "电流", "High", "100", "Critical", "电机过载：检查负载与散热", "负载过大", "检查电机负载并复位", "2", "0.5", "", "是"],
            "报警类型支持 High/HighHigh/Low/LowLow/Discrete/BadQuality/Expression；阈值按测点工程量填写。"),
        new(GenerationSourceKinds.ProcessFlow, "工艺流程表", "process-flow.csv",
            ["序号", "工序名称", "设备名称", "关联测点", "工艺要求", "是否趋势"],
            ["1", "上料检测", "1#电机", "电流;运行状态", "确认物料到位后启动", "是"],
            "关联测点用 ; 或 , 分隔；工艺流程用于生成基础 HMI、趋势曲线与设备离线测试用例。")
    ];

    public static ParsedSources Parse(IReadOnlyList<GenerationInputFile> files)
    {
        var parsed = new ParsedSources();
        foreach (var file in files)
        {
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            try
            {
                if (extension == ".xml")
                {
                    ParseOpcXml(file, parsed);
                    continue;
                }
                if (extension is ".json")
                {
                    ParseJson(file, parsed);
                    continue;
                }
                var sheets = extension switch
                {
                    ".xlsx" or ".xlsm" => ReadXlsx(file.Content),
                    ".csv" or ".tsv" or ".txt" => ReadDelimited(file.Content, extension),
                    _ => throw new GenerationParserException($"不支持的文件类型：{extension}（支持 .xlsx/.csv/.tsv/.json/.xml）")
                };
                if (sheets.Count == 0)
                {
                    parsed.Conflicts.Add(new("empty-file", "error", file.FileName, "文件为空或没有可读取的数据表"));
                    parsed.Summaries.Add(new(file.FileName, file.KindHint ?? "", GenerationSourceKinds.Label(file.KindHint ?? ""), 0, 0, 0, 1));
                    continue;
                }
                foreach (var sheet in sheets)
                {
                    AddTable(file, sheet, parsed);
                }
            }
            catch (Exception ex) when (ex is GenerationParserException or InvalidDataException or IOException or ArgumentException or FormatException or System.Xml.XmlException)
            {
                parsed.Conflicts.Add(new("parse-error", "error", file.FileName, $"解析失败：{ex.Message}"));
                parsed.Summaries.Add(new(file.FileName, file.KindHint ?? "", GenerationSourceKinds.Label(file.KindHint ?? ""), 0, 0, 0, 1));
            }
        }
        return parsed;
    }

    private static void AddTable(GenerationInputFile file, TableSheet sheet, ParsedSources parsed)
    {
        if (sheet.Headers.Count == 0) return;
        var kind = ResolveKind(file.FileName, file.KindHint, sheet.Headers.Select(x => x.Header).ToList());
        if (kind == "") return;
        if (!GenerationSourceKinds.IsKnown(kind))
        {
            parsed.Conflicts.Add(new("unknown-kind", "error", file.FileName, $"不支持的输入类型：{kind}"));
            return;
        }
        var columnFields = sheet.Headers.Select(h => (h.Index, Canonical(kind, h.Header))).ToList();
        var recognized = columnFields.Where(x => x.Item2 != "").Select(x => x.Item2).ToHashSet();
        if (recognized.Count == 0)
        {
            parsed.Conflicts.Add(new("unknown-columns", "error", file.FileName,
                $"无法识别表头（第 {sheet.HeaderRow} 行）：{string.Join("、", sheet.Headers.Take(12).Select(x => x.Header))}"));
            return;
        }
        // 兼容 PLC 导出用 Offset 表示地址：地址列缺失时把 offset/偏移列当作地址。
        if (kind is GenerationSourceKinds.PlcVariables or GenerationSourceKinds.PointTable or GenerationSourceKinds.OpcNodes or GenerationSourceKinds.IoList
            && !recognized.Contains("address") && !recognized.Contains("nodeId") && recognized.Contains("offset"))
        {
            columnFields = columnFields.Select(x => (x.Item1, x.Item2 == "offset" ? "address" : x.Item2)).ToList();
        }
        var warnings = 0;
        var errors = 0;
        var accepted = 0;
        foreach (var (rowNumber, cells) in sheet.Rows)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (index, field) in columnFields)
            {
                if (field == "") continue;
                var value = index >= 0 && index < cells.Count ? cells[index].Trim() : "";
                if (value.Length > 0) fields.TryAdd(field, value);
            }
            if (fields.Count == 0) continue;
            var row = new RawRow { FileName = file.FileName, Row = rowNumber, Kind = kind, Fields = fields };
            if (!ValidateRowShape(row, parsed, ref errors)) continue;
            var existingCount = TargetList(parsed, kind).Count;
            Dispatch(kind, row, parsed);
            if (TargetList(parsed, kind).Count > existingCount) accepted++;
        }
        if (recognized.Count < sheet.Headers.Count(x => !string.IsNullOrWhiteSpace(x.Header)))
            warnings++;
        parsed.Summaries.Add(new GenerationSourceSummary(file.FileName, kind, GenerationSourceKinds.Label(kind),
            sheet.Rows.Count, accepted, warnings, errors));
    }

    private static List<RawRow> TargetList(ParsedSources parsed, string kind) => kind switch
    {
        GenerationSourceKinds.PlcVariables or GenerationSourceKinds.PointTable or GenerationSourceKinds.OpcNodes or GenerationSourceKinds.IoList => parsed.Points,
        GenerationSourceKinds.Bom => parsed.Bom,
        GenerationSourceKinds.AlarmList => parsed.Alarms,
        GenerationSourceKinds.ProcessFlow => parsed.Flow,
        _ => parsed.Points
    };

    private static bool ValidateRowShape(RawRow row, ParsedSources parsed, ref int errors)
    {
        if (row.Kind is GenerationSourceKinds.ProcessFlow)
        {
            if (row.Get("stepName") == "" && row.Get("device") == "" && row.Get("tags") == "")
            {
                parsed.Conflicts.Add(new("invalid-row", "error", $"{row.FileName} 第 {row.Row} 行", "工艺步骤缺少工序名称、设备或关联测点"));
                errors++;
                return false;
            }
            return true;
        }
        if (row.Kind == GenerationSourceKinds.Bom)
        {
            if (row.Get("device") == "")
            {
                parsed.Conflicts.Add(new("invalid-row", "error", $"{row.FileName} 第 {row.Row} 行", "设备 BOM 行缺少设备名称"));
                errors++;
                return false;
            }
            return true;
        }
        if (row.Get("name") == "")
        {
            parsed.Conflicts.Add(new("missing-name", "error", $"{row.FileName} 第 {row.Row} 行",
                row.Kind == GenerationSourceKinds.AlarmList ? "报警行缺少测点名称" : "缺少测点/变量名称"));
            errors++;
            return false;
        }
        if (row.Kind != GenerationSourceKinds.AlarmList && row.Get("address") == "" && row.Get("nodeId") == "")
        {
            parsed.Conflicts.Add(new("missing-address", "error", $"{row.FileName} 第 {row.Row} 行", $"“{row.Get("name")}”缺少地址或 NodeId"));
            errors++;
            return false;
        }
        if (row.Kind == GenerationSourceKinds.AlarmList && row.Get("alarmType") == "" && row.Get("threshold") == "")
        {
            parsed.Conflicts.Add(new("missing-alarm-type", "error", $"{row.FileName} 第 {row.Row} 行", $"报警“{row.Get("name")}”缺少报警类型或阈值"));
            errors++;
            return false;
        }
        return true;
    }

    private static void Dispatch(string kind, RawRow row, ParsedSources parsed)
    {
        switch (kind)
        {
            case GenerationSourceKinds.Bom: parsed.Bom.Add(row); break;
            case GenerationSourceKinds.AlarmList: parsed.Alarms.Add(row); break;
            case GenerationSourceKinds.ProcessFlow: parsed.Flow.Add(row); break;
            default: parsed.Points.Add(row); break;
        }
    }

    private static string ResolveKind(string fileName, string? hint, List<string> headers)
    {
        if (!string.IsNullOrWhiteSpace(hint) && GenerationSourceKinds.IsKnown(hint.Trim())) return hint.Trim();
        var lowerName = Path.GetFileName(fileName).ToLowerInvariant();
        if (lowerName.Contains("opc") || lowerName.Contains("node")) return GenerationSourceKinds.OpcNodes;
        if (lowerName.Contains("bom") || lowerName.Contains("设备清单"))
        {
            if (headers.Any(h => PointScoreHeader(h) && !BomScoreHeader(h))) return DetectByHeaders(headers, lowerName);
            return GenerationSourceKinds.Bom;
        }
        if (lowerName.Contains("io") || lowerName.Contains("分配")) return GenerationSourceKinds.IoList;
        if (lowerName.Contains("alarm") || lowerName.Contains("报警")) return GenerationSourceKinds.AlarmList;
        if (lowerName.Contains("flow") || lowerName.Contains("工艺") || lowerName.Contains("流程")) return GenerationSourceKinds.ProcessFlow;
        if (lowerName.Contains("plc") || lowerName.Contains("变量")) return GenerationSourceKinds.PlcVariables;
        return DetectByHeaders(headers, lowerName);
    }

    private static bool PointScoreHeader(string header) => Canonical(GenerationSourceKinds.PointTable, header) != "";
    private static bool BomScoreHeader(string header) => Canonical(GenerationSourceKinds.Bom, header) != "";

    private static string DetectByHeaders(List<string> headers, string lowerName)
    {
        var pointHits = headers.Count(h => Canonical(GenerationSourceKinds.PointTable, h) is "device" or "name" or "address" or "dataType" or "nodeId");
        var alarmHits = headers.Count(h => Canonical(GenerationSourceKinds.AlarmList, h) is "alarmType" or "threshold" or "level" or "message");
        var flowHits = headers.Count(h => Canonical(GenerationSourceKinds.ProcessFlow, h) is "order" or "stepName" or "tags");
        var bomHits = headers.Count(h => Canonical(GenerationSourceKinds.Bom, h) is "code" or "model" or "manufacturer" or "serialNumber" or "intervalDays");
        var ioHits = headers.Any(h => Canonical(GenerationSourceKinds.IoList, h) == "ioType") ? 2 : 0;
        if (alarmHits >= 2 && alarmHits >= pointHits) return GenerationSourceKinds.AlarmList;
        if (flowHits >= 2 && headers.Any(h => Normalize(h) is "工序" or "工序名称" or "步骤名称" or "工艺步骤" or "工步")) return GenerationSourceKinds.ProcessFlow;
        if (bomHits >= 1 && pointHits == 0) return GenerationSourceKinds.Bom;
        if (bomHits >= 2 && headers.All(h => Canonical(GenerationSourceKinds.PointTable, h) != "address" || BomScoreHeader(h))) return GenerationSourceKinds.Bom;
        if (ioHits > 0) return GenerationSourceKinds.IoList;
        if (pointHits >= 2) return lowerName.Contains("plc") ? GenerationSourceKinds.PlcVariables : GenerationSourceKinds.PointTable;
        if (headers.Any(h => Normalize(h) == "nodeid") && headers.Any(h => Normalize(h) is "displayname" or "browsename")) return GenerationSourceKinds.OpcNodes;
        return "";
    }

    private static List<TableSheet> ReadXlsx(byte[] bytes)
    {
        var result = new List<TableSheet>();
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        foreach (var worksheet in workbook.Worksheets)
        {
            var used = worksheet.RowsUsed().Take(2000).ToList();
            if (used.Count == 0) continue;
            // 有些导出模板首行是大标题或空行：在前 10 个非空行里挑表头识别最多的一行。
            var headerCandidate = used.Take(10).OrderByDescending(row => HeaderScore(row)).First();
            if (HeaderScore(headerCandidate) == 0) headerCandidate = used[0];
            var lastColumn = Math.Max(1, headerCandidate.LastCellUsed()?.Address.ColumnNumber ?? 1);
            var headers = Enumerable.Range(1, lastColumn)
                .Select(col => headerCandidate.Cell(col).GetString().Trim())
                .Select((text, index) => (Index: index, Header: text))
                .Where(x => x.Header.Length > 0)
                .ToList();
            if (headers.Count == 0) continue;
            var rows = new List<(int Row, List<string> Cells)>();
            foreach (var row in used.Where(x => x.RowNumber() > headerCandidate.RowNumber()))
            {
                var cells = new List<string>(lastColumn);
                var any = false;
                for (var col = 1; col <= lastColumn; col++)
                {
                    var value = row.Cell(col).GetString().Trim();
                    if (value.Length > 0) any = true;
                    cells.Add(value);
                }
                if (any) rows.Add((row.RowNumber(), cells));
            }
            if (rows.Count == 0) continue;
            result.Add(new TableSheet(worksheet.Name, headerCandidate.RowNumber(), headers, rows));
            break;
        }
        return result;
    }

    private static int HeaderScore(IXLRow row)
    {
        var count = 0;
        foreach (var cell in row.CellsUsed())
        {
            var text = cell.GetString();
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (GenerationSourceKinds.All.Any(kind => Canonical(kind, text) != "")) count++;
        }
        return count;
    }

    private static List<TableSheet> ReadDelimited(byte[] bytes, string extension)
    {
        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        var firstLine = text.Split('\n', 2)[0];
        var delimiter = extension == ".tsv" ? '\t'
            : firstLine.Contains('\t') && !firstLine.Contains(',') ? '\t'
            : firstLine.Contains(';') && !firstLine.Contains(',') ? ';' : ',';
        var records = ParseDelimited(text, delimiter);
        if (records.Count < 2) return [];
        var headerRowIndex = 0;
        var bestScore = 0;
        for (var i = 0; i < Math.Min(5, records.Count); i++)
        {
            var score = records[i].Count(cell => GenerationSourceKinds.All.Any(kind => Canonical(kind, cell) != ""));
            if (score > bestScore) { bestScore = score; headerRowIndex = i; }
        }
        var headers = records[headerRowIndex].Select((cell, index) => (Index: index, Header: cell.Trim())).Where(x => x.Header.Length > 0).ToList();
        if (headers.Count == 0) return [];
        var rows = new List<(int Row, List<string> Cells)>();
        for (var i = headerRowIndex + 1; i < records.Count; i++)
        {
            var cells = records[i].Select(x => x.Trim()).ToList();
            if (cells.All(string.IsNullOrEmpty)) continue;
            rows.Add((i + 1, cells));
        }
        return rows.Count == 0 ? [] : [new TableSheet("csv", headerRowIndex + 1, headers, rows)];
    }

    private static List<List<string>> ParseDelimited(string text, char delimiter)
    {
        var records = new List<List<string>>();
        var current = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(ch);
                continue;
            }
            if (ch == '"') { quoted = true; continue; }
            if (ch == delimiter) { current.Add(field.ToString()); field.Clear(); continue; }
            if (ch == '\r') continue;
            if (ch == '\n')
            {
                current.Add(field.ToString()); field.Clear();
                if (current.Any(x => !string.IsNullOrWhiteSpace(x))) records.Add(current);
                current = [];
                continue;
            }
            field.Append(ch);
        }
        if (field.Length > 0 || current.Count > 0)
        {
            current.Add(field.ToString());
            if (current.Any(x => !string.IsNullOrWhiteSpace(x))) records.Add(current);
        }
        return records;
    }

    private static void ParseJson(GenerationInputFile file, ParsedSources parsed)
    {
        using var document = JsonDocument.Parse(file.Content);
        var root = document.RootElement;
        var array = root.ValueKind switch
        {
            JsonValueKind.Array => root,
            JsonValueKind.Object when root.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array => nodes,
            JsonValueKind.Object when root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array => items,
            JsonValueKind.Object when root.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array => rows,
            JsonValueKind.Object when root.TryGetProperty("variables", out var variables) && variables.ValueKind == JsonValueKind.Array => variables,
            JsonValueKind.Object when root.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array => tags,
            JsonValueKind.Object when root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array => data,
            _ => default
        };
        if (array.ValueKind != JsonValueKind.Array)
        {
            parsed.Conflicts.Add(new("parse-error", "error", file.FileName, "JSON 需为对象数组，或包含 nodes/items/rows/variables/tags/data 数组"));
            parsed.Summaries.Add(new(file.FileName, file.KindHint ?? "", GenerationSourceKinds.Label(file.KindHint ?? ""), 0, 0, 0, 1));
            return;
        }
        var objects = array.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToList();
        if (objects.Count == 0)
        {
            parsed.Conflicts.Add(new("empty-file", "error", file.FileName, "JSON 数组为空"));
            parsed.Summaries.Add(new(file.FileName, file.KindHint ?? "", GenerationSourceKinds.Label(file.KindHint ?? ""), 0, 0, 0, 1));
            return;
        }
        var headers = objects.SelectMany(obj => obj.EnumerateObject().Select(p => p.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var kind = ResolveKind(file.FileName, file.KindHint, headers);
        if (kind == "" || !GenerationSourceKinds.IsKnown(kind))
        {
            kind = headers.Any(h => Normalize(h) is "nodeid" or "node_id") ? GenerationSourceKinds.OpcNodes : "";
        }
        if (kind == "")
        {
            parsed.Conflicts.Add(new("unknown-kind", "error", file.FileName, "无法判断 JSON 输入类型，请在上传时指定 kinds 参数"));
            return;
        }
        var warnings = 0;
        var errors = 0;
        var accepted = 0;
        foreach (var obj in objects)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in obj.EnumerateObject())
            {
                var canonical = Canonical(kind, property.Name);
                if (canonical == "") continue;
                var value = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString() ?? "",
                    JsonValueKind.Number => property.Value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Array => string.Join(";", property.Value.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.GetRawText())),
                    _ => ""
                };
                if (value.Length > 0) fields.TryAdd(canonical, value.Trim());
            }
            if (fields.Count == 0) continue;
            // OPC UA NodeId 统一放到 nodeId 字段。
            if (kind == GenerationSourceKinds.OpcNodes && fields.TryGetValue("address", out var addr) && !fields.ContainsKey("nodeId"))
            {
                fields["nodeId"] = addr;
                fields.Remove("address");
            }
            var row = new RawRow { FileName = file.FileName, Row = accepted + errors + 1 + 1, Kind = kind, Fields = fields };
            if (!ValidateRowShape(row, parsed, ref errors)) continue;
            Dispatch(kind, row, parsed);
            accepted++;
        }
        parsed.Summaries.Add(new GenerationSourceSummary(file.FileName, kind, GenerationSourceKinds.Label(kind),
            objects.Count, accepted, warnings, errors));
    }

    private static void ParseOpcXml(GenerationInputFile file, ParsedSources parsed)
    {
        var document = XDocument.Parse(Encoding.UTF8.GetString(file.Content));
        var device = Path.GetFileNameWithoutExtension(file.FileName).Trim();
        if (device.Length == 0) device = "OPC UA 服务器";
        var accepted = 0;
        foreach (var element in document.Descendants())
        {
            var local = element.Name.LocalName;
            if (local is not ("UAVariable" or "UAObject")) continue;
            var nodeId = element.Attribute("NodeId")?.Value?.Trim() ?? "";
            if (nodeId.Length == 0) continue;
            var browseName = element.Attribute("BrowseName")?.Value?.Trim() ?? "";
            var colon = browseName.IndexOf(':');
            var displayName = element.Elements().FirstOrDefault(x => x.Name.LocalName == "DisplayName")?.Value?.Trim() ?? "";
            var browseNameOnly = colon >= 0 ? browseName[(colon + 1)..] : browseName;
            var name = !string.IsNullOrWhiteSpace(displayName) ? displayName : browseNameOnly;
            if (string.IsNullOrWhiteSpace(name)) name = nodeId;
            var dataType = element.Attribute("DataType")?.Value?.Trim() ?? "";
            var description = element.Elements().FirstOrDefault(x => x.Name.LocalName == "Description")?.Value?.Trim() ?? "";
            var fields = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["device"] = device, ["name"] = name, ["nodeId"] = nodeId,
                ["dataType"] = OpcBuiltinDataType(dataType), ["description"] = description
            };
            parsed.Points.Add(new RawRow { FileName = file.FileName, Row = accepted + 1, Kind = GenerationSourceKinds.OpcNodes, Fields = fields });
            accepted++;
        }
        parsed.Summaries.Add(new GenerationSourceSummary(file.FileName, GenerationSourceKinds.OpcNodes, GenerationSourceKinds.Label(GenerationSourceKinds.OpcNodes),
            accepted, accepted, 0, accepted == 0 ? 1 : 0));
        if (accepted == 0) parsed.Conflicts.Add(new("empty-file", "error", file.FileName, "UANodeSet 中没有可识别的 UAVariable 或 UAObject 节点"));
    }

    private static string OpcBuiltinDataType(string value)
    {
        var text = value.StartsWith("i=", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
        return text switch
        {
            "1" => "Bool", "4" => "Int16", "5" => "UInt16", "6" => "Int32", "7" => "UInt32",
            "10" => "Float", "11" => "Double", "12" => "String", _ => "Float"
        };
    }
}
