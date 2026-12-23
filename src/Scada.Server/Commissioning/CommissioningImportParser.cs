using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ClosedXML.Excel;

namespace Scada.Server.Commissioning;

/// <summary>导入解析所需的当前配置快照：测点号/名称索引与默认阈值。</summary>
public sealed class CommissioningImportContext
{
    public Dictionary<int, string> TagNamesById { get; init; } = new();
    public Dictionary<string, List<int>> TagIdsByName { get; init; } = new(StringComparer.Ordinal);
    public int MaxRows { get; init; } = 20_000;
    public long DefaultActionTimeoutMs { get; init; } = 5_000;
    public long DefaultWaitMs { get; init; } = 2_000;
}

public sealed class CommissioningParsedImport
{
    public string Kind { get; set; } = "";
    public List<CommissioningPointRecord> Points { get; } = [];
    public List<CommissioningActionRecord> Actions { get; } = [];
    public List<CommissioningStationRecord> Stations { get; } = [];
    public List<CommissioningImportRowError> Errors { get; } = [];
    public int RowCount { get; set; }
    public int AcceptedCount { get; set; }
    public int RejectedCount { get; set; }
}

public sealed class CommissioningTable
{
    public List<string> Headers { get; init; } = [];
    public List<List<string>> Rows { get; init; } = [];
}

/// <summary>
/// PLC 变量表 / IO 清单 / 动作清单 / 节拍要求的表格解析：支持 CSV、TSV 与 XLSX。
/// 解析是纯函数，不读写任何设备，也不落库；校验失败的行进入错误列表并跳过。
/// </summary>
public static class CommissioningImportParser
{
    private const int MaxCellText = 512;

    // ---------------------------------------------------------------------
    // 表格读取
    // ---------------------------------------------------------------------

    public static byte[] DecodeContent(string? text, string? contentBase64, string? fileName)
    {
        if (!string.IsNullOrWhiteSpace(contentBase64))
        {
            try { return Convert.FromBase64String(contentBase64.Trim()); }
            catch (FormatException) { throw new ArgumentException(CommissioningText.T("error.invalid-base64")); }
        }
        if (text is null) throw new ArgumentException(CommissioningText.T("import.empty"));
        // text 直接按 UTF-8 文本导入（测试与接口最常用）；JSON 字符串中可能带 BOM。
        return Encoding.UTF8.GetBytes(text);
    }

    public static CommissioningTable ReadTable(byte[] content, string? fileName)
    {
        if (content.Length == 0) throw new ArgumentException(CommissioningText.T("import.empty"));
        var isZip = content.Length > 4 && content[0] == 0x50 && content[1] == 0x4B;
        var isXlsxName = !string.IsNullOrWhiteSpace(fileName) &&
                         fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase);
        if (isZip || isXlsxName && isZip) return ReadXlsx(content);
        var isUtf16 = content.Length >= 2 && (content[0] == 0xFF && content[1] == 0xFE || content[0] == 0xFE && content[1] == 0xFF);
        string text;
        if (isUtf16) text = content[0] == 0xFF ? Encoding.Unicode.GetString(content, 2, content.Length - 2) : Encoding.BigEndianUnicode.GetString(content, 2, content.Length - 2);
        else text = Encoding.UTF8.GetString(content);
        return ReadDelimited(text);
    }

    private static CommissioningTable ReadXlsx(byte[] content)
    {
        try
        {
            using var stream = new MemoryStream(content);
            using var workbook = new XLWorkbook(stream);
            var sheet = workbook.Worksheets.FirstOrDefault() ?? throw new ArgumentException(CommissioningText.T("import.bad-file", CommissioningText.Args(("reason", "no sheet"))));
            var range = sheet.RangeUsed();
            if (range is null) return new CommissioningTable();
            var firstRow = range.FirstRow().RowNumber();
            var lastRow = range.LastRow().RowNumber();
            var firstCol = range.FirstColumn().ColumnNumber();
            var lastCol = range.LastColumn().ColumnNumber();
            var rows = new List<List<string>>();
            for (var r = firstRow; r <= lastRow; r++)
            {
                var cells = new List<string>(lastCol - firstCol + 1);
                for (var c = firstCol; c <= lastCol; c++)
                {
                    var cell = sheet.Cell(r, c);
                    var value = cell.DataType == XLDataType.Text ? cell.GetString() : cell.Value.ToString(CultureInfo.InvariantCulture);
                    cells.Add(Clean(value));
                }
                if (cells.Any(v => v.Length > 0)) rows.Add(cells);
            }
            if (rows.Count == 0) return new CommissioningTable();
            var headers = rows[0];
            rows.RemoveAt(0);
            return new CommissioningTable { Headers = headers, Rows = rows };
        }
        catch (ArgumentException) { throw; }
        catch (Exception ex) { throw new ArgumentException(CommissioningText.T("import.bad-file", CommissioningText.Args(("reason", ex.Message.Length > 120 ? ex.Message[..120] : ex.Message)))); }
    }

    private static CommissioningTable ReadDelimited(string text)
    {
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        var all = ParseDelimited(text).Where(cells => cells.Any(v => v.Length > 0)).ToList();
        if (all.Count == 0) return new CommissioningTable();
        var headers = all[0];
        var rows = all.Skip(1).ToList();
        return new CommissioningTable { Headers = headers, Rows = rows };
    }

    private static List<List<string>> ParseDelimited(string text)
    {
        var firstLineEnd = text.IndexOfAny(['\r', '\n']);
        var firstLine = firstLineEnd < 0 ? text : text[..firstLineEnd];
        var delimiter = DetectDelimiter(firstLine);
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else inQuotes = false;
                }
                else cell.Append(ch);
                continue;
            }
            if (ch == '"' && cell.Length == 0) { inQuotes = true; continue; }
            if (ch == delimiter) { row.Add(Clean(cell.ToString())); cell.Clear(); continue; }
            if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(Clean(cell.ToString()));
                cell.Clear();
                rows.Add(row);
                row = [];
                continue;
            }
            cell.Append(ch);
        }
        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(Clean(cell.ToString()));
            rows.Add(row);
        }
        return rows;
    }

    private static char DetectDelimiter(string headerLine)
    {
        int tabs = headerLine.Count(c => c == '\t'), semis = headerLine.Count(c => c == ';'), commas = headerLine.Count(c => c == ',');
        if (tabs >= semis && tabs >= commas && tabs > 0) return '\t';
        if (semis > commas) return ';';
        return ',';
    }

    private static string Clean(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var trimmed = value.Trim().TrimStart('\uFEFF');
        return trimmed.Length > MaxCellText ? trimmed[..MaxCellText] : trimmed;
    }

    public static string NormalizeHeader(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return "";
        var s = header.Trim().TrimStart('\uFEFF')
            .Replace('（', '(').Replace('）', ')').Replace('：', ':')
            .Replace(" ", "").Replace("\u3000", "").Replace("\t", "")
            .ToLowerInvariant();
        while (s.EndsWith(':')) s = s[..^1];
        return s;
    }

    // ---------------------------------------------------------------------
    // 表头别名
    // ---------------------------------------------------------------------

    private static Dictionary<string, string[]> Aliases(string kind) => kind switch
    {
        CommissioningImportKinds.Plc => new(StringComparer.Ordinal)
        {
            ["code"] = ["变量名", "变量名称", "符号", "符号名", "名称", "name", "symbol", "code", "tag"],
            ["address"] = ["地址", "逻辑地址", "plc地址", "address"],
            ["dataType"] = ["数据类型", "类型", "datatype", "type"],
            ["description"] = ["注释", "说明", "描述", "注释说明", "comment", "description"],
            ["device"] = ["设备", "所属设备", "plc", "device"],
            ["station"] = ["工站", "工位", "station"],
            ["tagId"] = ["测点id", "测点编号", "tagid", "tag_id"],
            ["tagName"] = ["测点名称", "测点", "tagname", "tag_name"],
            ["unit"] = ["单位", "unit"]
        },
        CommissioningImportKinds.Io => new(StringComparer.Ordinal)
        {
            ["code"] = ["点位编号", "io编号", "编号", "io点", "io", "code", "id"],
            ["name"] = ["名称", "点位名称", "功能", "功能说明", "name", "description"],
            ["direction"] = ["方向", "类型", "io类型", "信号类型", "direction", "type", "iotype"],
            ["address"] = ["地址", "逻辑地址", "plc地址", "address"],
            ["device"] = ["设备", "所属设备", "device"],
            ["station"] = ["工站", "工位", "station"],
            ["tagId"] = ["测点id", "测点编号", "tagid", "tag_id"],
            ["tagName"] = ["测点名称", "测点", "tagname", "tag_name", "tag"],
            ["unit"] = ["单位", "unit"],
            ["expected"] = ["预期", "预期行为", "备注", "expected", "note"]
        },
        CommissioningImportKinds.Actions => new(StringComparer.Ordinal)
        {
            ["code"] = ["动作编号", "编号", "动作号", "code", "id"],
            ["name"] = ["动作名称", "名称", "动作", "name"],
            ["kind"] = ["类型", "动作类型", "kind", "type"],
            ["station"] = ["工站", "工位", "所属工站", "station"],
            ["order"] = ["顺序", "顺序号", "步序", "工序号", "order", "step"],
            ["start"] = ["开始信号", "起始信号", "启动信号", "start"],
            ["done"] = ["到位信号", "完成信号", "done"],
            ["done2"] = ["第二到位信号", "到位信号2", "缩回到位信号", "done2"],
            ["target"] = ["目标位置信号", "目标位置", "target"],
            ["actual"] = ["实际位置信号", "实际位置", "actual"],
            ["busy"] = ["忙碌信号", "busy"],
            ["fault"] = ["异常信号", "故障信号", "fault"],
            ["pressure"] = ["真空压力信号", "压力信号", "真空度", "pressure"],
            ["timeoutMs"] = ["超时(ms)", "超时ms", "超时", "动作超时(ms)", "动作超时", "timeoutms", "timeout"],
            ["taktMs"] = ["节拍要求(ms)", "节拍(ms)", "节拍要求", "标准耗时(ms)", "taktms", "takt"],
            ["tolerance"] = ["允许偏差", "到位偏差", "偏差上限", "tolerance"],
            ["targetValue"] = ["目标位置值", "目标值", "targetvalue"],
            ["pressureMin"] = ["压力下限", "pressuremin"],
            ["pressureMax"] = ["压力上限", "压力达标上限", "pressuremax"],
            ["stabilityBand"] = ["压力波动上限", "波动带宽", "stabilityband"],
            ["establishMs"] = ["建立时间上限(ms)", "真空建立时间(ms)", "建立时间上限", "establishms"]
        },
        CommissioningImportKinds.Takt => new(StringComparer.Ordinal)
        {
            ["station"] = ["工站", "工位", "设备", "station"],
            ["taktMs"] = ["节拍要求(ms)", "节拍(ms)", "目标节拍(ms)", "节拍要求", "taktms", "cyclems", "节拍"],
            ["taktSec"] = ["节拍要求(秒)", "节拍(秒)", "目标节拍(秒)", "takt(s)", "takts", "节拍(秒)"],
            ["maxWaitMs"] = ["最大等待(ms)", "等待上限(ms)", "等待上限", "最大等待", "maxwaitms"],
            ["note"] = ["备注", "说明", "note"]
        },
        _ => []
    };

    private static Dictionary<string, int> ResolveColumns(string kind, List<string> headers)
    {
        var normalized = headers.Select(NormalizeHeader).ToList();
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (field, names) in Aliases(kind))
        {
            var wanted = names.Select(NormalizeHeader).ToHashSet(StringComparer.Ordinal);
            var index = normalized.FindIndex(wanted.Contains);
            if (index >= 0) map[field] = index;
        }
        return map;
    }

    private static string Cell(List<string> row, Dictionary<string, int> map, string field)
    {
        if (!map.TryGetValue(field, out var index) || index < 0 || index >= row.Count) return "";
        return row[index];
    }

    // ---------------------------------------------------------------------
    // 入口：按类型解析
    // ---------------------------------------------------------------------

    public static CommissioningParsedImport Parse(string kind, CommissioningTable table, CommissioningImportContext context)
    {
        if (!CommissioningImportKinds.IsKnown(kind))
            throw new ArgumentException(CommissioningText.T("import.unsupported", CommissioningText.Args(("kind", kind ?? ""))));
        if (table.Rows.Count > context.MaxRows)
            throw new ArgumentException(CommissioningText.T("import.too-many-rows", CommissioningText.Args(("max", context.MaxRows.ToString(CultureInfo.InvariantCulture)))));
        return kind switch
        {
            CommissioningImportKinds.Io => ParsePoints(kind, table, context, isPlc: false),
            CommissioningImportKinds.Plc => ParsePoints(kind, table, context, isPlc: true),
            CommissioningImportKinds.Actions => ParseActions(table, context),
            _ => ParseStations(table)
        };
    }

    private static void RequireColumns(string kind, Dictionary<string, int> map, CommissioningParsedImport result, params string[] required)
    {
        var missing = required.Where(field => !map.ContainsKey(field)).Select(field => field switch
        {
            "code" => kind == CommissioningImportKinds.Plc ? "变量名" : kind == CommissioningImportKinds.Io ? "点位编号" : "动作编号",
            "name" => "名称",
            "kind" => "动作类型",
            "station" => "工站",
            "taktMs" => "节拍要求(ms)",
            _ => field
        }).ToList();
        if (missing.Count > 0)
            throw new ArgumentException(CommissioningText.T("import.header-missing", CommissioningText.Args(("columns", string.Join("、", missing)))));
    }

    private static CommissioningPointRecord? ParsePointRow(string kind, int rowNo, List<string> cells,
        Dictionary<string, int> map, CommissioningImportContext context, CommissioningParsedImport result, HashSet<string> seen)
    {
        var isPlc = kind == CommissioningImportKinds.Plc;
        var code = Cell(cells, map, "code");
        if (code.Length == 0)
        {
            result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "code", Message = CommissioningText.T("import.row-required", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", isPlc ? "变量名" : "点位编号"))) });
            return null;
        }
        var name = Cell(cells, map, "name");
        if (name.Length == 0) name = isPlc ? code : "";
        if (name.Length == 0)
        {
            result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "name", Message = CommissioningText.T("import.row-required", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "名称"))) });
            return null;
        }
        if (!seen.Add(code))
        {
            result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "code", Message = CommissioningText.T("import.row-duplicate", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("code", code))) });
            return null;
        }

        var point = new CommissioningPointRecord
        {
            Key = code,
            Code = code,
            Name = name,
            Source = kind,
            Device = Cell(cells, map, "device"),
            Station = Cell(cells, map, "station"),
            Address = Cell(cells, map, "address"),
            Unit = Cell(cells, map, "unit"),
            Description = Cell(cells, map, "description"),
            Expected = Cell(cells, map, "expected")
        };

        if (isPlc)
        {
            var dataType = NormalizeHeader(Cell(cells, map, "dataType"));
            point.Direction = "VAR";
            point.SignalType = dataType switch
            {
                "bool" or "bit" or "boolean" or "位" => "bool",
                "string" or "字符串" => "text",
                _ => "analog"
            };
        }
        else
        {
            var rawDirection = NormalizeHeader(Cell(cells, map, "direction"));
            var direction = rawDirection switch
            {
                "di" or "数字量输入" or "输入" or "input" or "开关量输入" => "DI",
                "do" or "数字量输出" or "输出" or "output" or "开关量输出" => "DO",
                "ai" or "模拟量输入" or "analoginput" => "AI",
                "ao" or "模拟量输出" or "analogoutput" => "AO",
                "" => InferDirection(Cell(cells, map, "address")),
                _ => ""
            };
            if (direction.Length == 0)
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "direction", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "方向"), ("reason", Cell(cells, map, "direction")))) });
                seen.Remove(code);
                return null;
            }
            point.Direction = direction;
            point.SignalType = direction is "AI" or "AO" ? "analog" : "bool";
        }

        // 测点绑定：优先 测点ID，其次 测点名称（唯一匹配）。
        var rawTagId = Cell(cells, map, "tagId");
        var rawTagName = Cell(cells, map, "tagName");
        if (rawTagId.Length > 0)
        {
            if (int.TryParse(rawTagId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && context.TagNamesById.TryGetValue(id, out var tagName))
            {
                point.TagId = id;
                point.TagName = tagName;
                point.MappingStatus = "mapped";
            }
            else
            {
                point.MappingStatus = "unmapped";
                point.MappingMessage = CommissioningText.T("import.tag-not-found", CommissioningText.Args(("signal", rawTagId)));
            }
        }
        else if (rawTagName.Length > 0)
        {
            var resolved = ResolveTagByName(rawTagName, context);
            if (resolved.TagId is int id)
            {
                point.TagId = id;
                point.TagName = context.TagNamesById[id];
                point.MappingStatus = "mapped";
            }
            else
            {
                point.MappingStatus = "unmapped";
                point.MappingMessage = resolved.Error;
            }
        }
        else
        {
            point.MappingStatus = "unmapped";
            point.MappingMessage = CommissioningText.T("io.unmapped");
        }
        return point;
    }

    private static string InferDirection(string address)
    {
        var a = NormalizeHeader(address);
        if (a.StartsWith('%')) a = a[1..];
        if (a.StartsWith('i') || a.StartsWith('x')) return "DI";
        if (a.StartsWith('q') || a.StartsWith('y') || a.StartsWith('o')) return "DO";
        if (a.StartsWith("iw") || a.StartsWith("ai")) return "AI";
        if (a.StartsWith("qw") || a.StartsWith("aq") || a.StartsWith("ao")) return "AO";
        return "DI";
    }

    private static CommissioningParsedImport ParsePoints(string kind, CommissioningTable table, CommissioningImportContext context, bool isPlc)
    {
        var result = new CommissioningParsedImport { Kind = kind };
        var map = ResolveColumns(kind, table.Headers);
        RequireColumns(kind, map, result, "code");
        if (!isPlc) RequireColumns(kind, map, result, "name");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rowNo = 1;
        foreach (var cells in table.Rows)
        {
            rowNo++;
            result.RowCount++;
            var point = ParsePointRow(kind, rowNo, cells, map, context, result, seen);
            if (point is null) { result.RejectedCount++; continue; }
            result.Points.Add(point);
            result.AcceptedCount++;
        }
        return result;
    }

    private static CommissioningParsedImport ParseActions(CommissioningTable table, CommissioningImportContext context)
    {
        const string kind = CommissioningImportKinds.Actions;
        var result = new CommissioningParsedImport { Kind = kind };
        var map = ResolveColumns(kind, table.Headers);
        RequireColumns(kind, map, result, "code", "name", "kind");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rowNo = 1;
        foreach (var cells in table.Rows)
        {
            rowNo++;
            result.RowCount++;
            var code = Cell(cells, map, "code");
            var name = Cell(cells, map, "name");
            var rawKind = Cell(cells, map, "kind");
            if (code.Length == 0)
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "code", Message = CommissioningText.T("import.row-required", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "动作编号"))) });
                result.RejectedCount++; continue;
            }
            if (name.Length == 0)
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "name", Message = CommissioningText.T("import.row-required", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "动作名称"))) });
                result.RejectedCount++; continue;
            }
            if (!seen.Add(code))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "code", Message = CommissioningText.T("import.row-duplicate", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("code", code))) });
                result.RejectedCount++; continue;
            }
            var actionKind = NormalizeActionKind(rawKind);
            if (actionKind is null)
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "kind", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "动作类型"), ("reason", rawKind))) });
                seen.Remove(code); result.RejectedCount++; continue;
            }

            var action = new CommissioningActionRecord
            {
                Key = code,
                Code = code,
                Name = name,
                Kind = actionKind,
                Station = Cell(cells, map, "station")
            };
            if (!TryInt(Cell(cells, map, "order"), out var order, out var orderError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "order", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "顺序"), ("reason", orderError))) });
                seen.Remove(code); result.RejectedCount++; continue;
            }
            action.Order = Math.Max(0, order);

            if (!TryLong(Cell(cells, map, "timeoutMs"), out var timeout, out var timeoutError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "timeoutMs", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "超时(ms)"), ("reason", timeoutError))) });
                seen.Remove(code); result.RejectedCount++; continue;
            }
            if (!TryLong(Cell(cells, map, "taktMs"), out var takt, out var taktError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "taktMs", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "节拍要求(ms)"), ("reason", taktError))) });
                seen.Remove(code); result.RejectedCount++; continue;
            }
            if (!TryLong(Cell(cells, map, "establishMs"), out var establish, out var establishError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "establishMs", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "建立时间上限(ms)"), ("reason", establishError))) });
                seen.Remove(code); result.RejectedCount++; continue;
            }
            if (!TryDouble(Cell(cells, map, "tolerance"), out var tolerance, out var toleranceError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "tolerance", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "允许偏差"), ("reason", toleranceError))) });
                seen.Remove(code); result.RejectedCount++; continue;
            }
            if (!TryDouble(Cell(cells, map, "targetValue"), out var targetValue, out var targetError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "targetValue", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "目标位置值"), ("reason", targetError))) });
                seen.Remove(code); result.RejectedCount++; continue;
            }
            if (!TryDouble(Cell(cells, map, "pressureMin"), out var pressureMin, out var minError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "pressureMin", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "压力下限"), ("reason", minError))) });
                seen.Remove(code); result.RejectedCount++; continue;
            }
            if (!TryDouble(Cell(cells, map, "pressureMax"), out var pressureMax, out var maxError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "pressureMax", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "压力上限"), ("reason", maxError))) });
                seen.Remove(code); result.RejectedCount++; continue;
            }
            if (!TryDouble(Cell(cells, map, "stabilityBand"), out var band, out var bandError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "stabilityBand", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "压力波动上限"), ("reason", bandError))) });
                seen.Remove(code); result.RejectedCount++; continue;
            }

            action.TimeoutMs = timeout > 0 ? timeout : context.DefaultActionTimeoutMs;
            action.TaktMs = Math.Max(0, takt);
            action.EstablishMs = establish > 0 ? establish : 3_000;
            action.Tolerance = tolerance;
            action.TargetValue = targetValue;
            action.PressureMin = pressureMin;
            action.PressureMax = pressureMax;
            action.StabilityBand = band;

            // 信号解析：按测点ID或唯一测点名称。
            var signalFields = new (string Field, string Label, Action<int?> Assign)[]
            {
                ("start", "开始信号", id => action.StartTagId = id),
                ("done", "到位信号", id => action.DoneTagId = id),
                ("done2", "第二到位信号", id => action.Done2TagId = id),
                ("target", "目标位置信号", id => action.TargetTagId = id),
                ("actual", "实际位置信号", id => action.ActualTagId = id),
                ("busy", "忙碌信号", id => action.BusyTagId = id),
                ("fault", "异常信号", id => action.FaultTagId = id),
                ("pressure", "真空压力信号", id => action.PressureTagId = id)
            };
            foreach (var (field, label, assign) in signalFields)
            {
                var raw = Cell(cells, map, field);
                if (raw.Length == 0) continue;
                var resolved = ResolveSignal(raw, context);
                if (resolved.TagId is int tagId) assign(tagId);
                else action.UnresolvedSignals.Add(raw);
            }
            action.StartSignal = Cell(cells, map, "start");
            action.DoneSignal = Cell(cells, map, "done");
            action.Done2Signal = Cell(cells, map, "done2");
            action.TargetSignal = Cell(cells, map, "target");
            action.ActualSignal = Cell(cells, map, "actual");
            action.BusySignal = Cell(cells, map, "busy");
            action.FaultSignal = Cell(cells, map, "fault");
            action.PressureSignal = Cell(cells, map, "pressure");

            ValidateActionParams(action);
            result.Actions.Add(action);
            result.AcceptedCount++;
        }
        return result;
    }

    /// <summary>按动作类型补齐默认值并记录缺失参数（不拒绝整行，让任务以“无法检查/缺少信号”呈现）。</summary>
    private static void ValidateActionParams(CommissioningActionRecord action)
    {
        switch (action.Kind)
        {
            case CommissioningActionKinds.Servo:
                action.Tolerance ??= 1.0;
                break;
            case CommissioningActionKinds.Vacuum:
                action.TimeoutMs = Math.Max(action.TimeoutMs, action.EstablishMs);
                if (action.PressureMax is null) action.MissingParams.Add("压力上限");
                if (action.PressureMin is not null && action.PressureMax is not null && action.PressureMin > action.PressureMax)
                    action.MissingParams.Add("压力下限大于压力上限");
                break;
            case CommissioningActionKinds.Robot:
                if (action.TimeoutMs < 10_000 && action.TimeoutMs == 5_000) action.TimeoutMs = 10_000;
                break;
        }
    }

    private static string? NormalizeActionKind(string raw)
    {
        var s = NormalizeHeader(raw);
        return s switch
        {
            "气缸" or "cylinder" or "cyl" or "气动" or "气缸动作" => CommissioningActionKinds.Cylinder,
            "伺服" or "servo" or "伺服轴" or "轴" => CommissioningActionKinds.Servo,
            "机器人" or "robot" or "机械手" or "机械臂" => CommissioningActionKinds.Robot,
            "真空" or "vacuum" or "吸盘" or "真空系统" => CommissioningActionKinds.Vacuum,
            "通用" or "generic" or "动作" or "其他" => CommissioningActionKinds.Generic,
            _ => null
        };
    }

    private static CommissioningParsedImport ParseStations(CommissioningTable table)
    {
        const string kind = CommissioningImportKinds.Takt;
        var result = new CommissioningParsedImport { Kind = kind };
        var map = ResolveColumns(kind, table.Headers);
        RequireColumns(kind, map, result, "station");
        if (!map.ContainsKey("taktMs") && !map.ContainsKey("taktSec"))
            throw new ArgumentException(CommissioningText.T("import.header-missing", CommissioningText.Args(("columns", "节拍要求(ms)"))));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rowNo = 1;
        foreach (var cells in table.Rows)
        {
            rowNo++;
            result.RowCount++;
            var station = Cell(cells, map, "station");
            if (station.Length == 0)
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "station", Message = CommissioningText.T("import.row-required", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "工站"))) });
                result.RejectedCount++; continue;
            }
            if (!seen.Add(station))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "station", Message = CommissioningText.T("import.row-duplicate", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("code", station))) });
                result.RejectedCount++; continue;
            }
            if (!TryLong(Cell(cells, map, "taktMs"), out var taktMs, out var taktError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "taktMs", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "节拍要求(ms)"), ("reason", taktError))) });
                seen.Remove(station); result.RejectedCount++; continue;
            }
            if (!TryDouble(Cell(cells, map, "taktSec"), out var taktSec, out var secError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "taktSec", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "节拍要求(秒)"), ("reason", secError))) });
                seen.Remove(station); result.RejectedCount++; continue;
            }
            if (!TryLong(Cell(cells, map, "maxWaitMs"), out var maxWait, out var waitError))
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "maxWaitMs", Message = CommissioningText.T("import.row-invalid", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "最大等待(ms)"), ("reason", waitError))) });
                seen.Remove(station); result.RejectedCount++; continue;
            }
            var target = taktMs > 0 ? taktMs : (long)Math.Round((taktSec ?? 0) * 1000);
            if (target <= 0)
            {
                result.Errors.Add(new CommissioningImportRowError { Row = rowNo, Field = "taktMs", Message = CommissioningText.T("import.row-required", CommissioningText.Args(("row", rowNo.ToString(CultureInfo.InvariantCulture)), ("field", "节拍要求(ms)"))) });
                seen.Remove(station); result.RejectedCount++; continue;
            }
            result.Stations.Add(new CommissioningStationRecord
            {
                Name = station,
                TaktTargetMs = target,
                MaxWaitMs = maxWait > 0 ? maxWait : null,
                Source = CommissioningImportKinds.Takt,
                Note = Cell(cells, map, "note")
            });
            result.AcceptedCount++;
        }
        return result;
    }

    // ---------------------------------------------------------------------
    // 信号解析与数值解析
    // ---------------------------------------------------------------------

    public static (int? TagId, string? Error) ResolveSignal(string raw, CommissioningImportContext context)
    {
        var text = raw.Trim();
        if (text.Length == 0) return (null, null);
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            return context.TagNamesById.ContainsKey(id) ? (id, null) : (null, CommissioningText.T("import.tag-not-found", CommissioningText.Args(("signal", text))));
        return ResolveTagByName(text, context);
    }

    private static (int? TagId, string? Error) ResolveTagByName(string raw, CommissioningImportContext context)
    {
        var name = raw.Trim();
        if (!context.TagIdsByName.TryGetValue(name, out var ids) || ids.Count == 0)
            return (null, CommissioningText.T("import.tag-not-found", CommissioningText.Args(("signal", name))));
        if (ids.Count > 1)
            return (null, CommissioningText.T("import.ambiguous-tag", CommissioningText.Args(("signal", name))));
        return (ids[0], null);
    }

    private static bool TryInt(string raw, out int value, out string error)
    {
        value = 0; error = "";
        if (raw.Length == 0) return true;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
        error = CommissioningText.T("import.invalid-number");
        return false;
    }

    private static bool TryLong(string raw, out long value, out string error)
    {
        value = 0; error = "";
        if (raw.Length == 0) return true;
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0) return true;
        error = CommissioningText.T("import.invalid-number");
        return false;
    }

    private static bool TryDouble(string raw, out double? value, out string error)
    {
        value = null; error = "";
        if (raw.Length == 0) return true;
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && !double.IsNaN(parsed) && !double.IsInfinity(parsed))
        {
            value = parsed;
            return true;
        }
        error = CommissioningText.T("import.invalid-number");
        return false;
    }

    public static string Sha256Hex(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
}