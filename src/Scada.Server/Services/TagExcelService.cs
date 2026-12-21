using System.Collections.Concurrent;
using System.Globalization;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Calculations;
using Scada.Core.Models;
using Scada.Core.Protocols;
using System.Text.RegularExpressions;
using Scada.Data;
using Scada.Data.Auditing;
using Scada.Engine.Control;
using Scada.Server.Endpoints;
using Scada.Core.Configuration;

namespace Scada.Server.Services;

public sealed record ImportResult(int Created, int Updated, int Skipped, IReadOnlyList<string> Errors, int Conflicts = 0);

public sealed record ExcelImportPreview(
    string Id,
    int Created,
    int Updated,
    int Skipped,
    int Conflicts,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    bool CanApply,
    DateTime ExpiresAt,
    IReadOnlyList<ImportIssue>? Issues = null,
    IReadOnlyList<TagImportChange>? Changes = null,
    IReadOnlyList<TagImportDeviceChange>? DeviceChanges = null,
    IReadOnlyList<TagImportRangeImpact>? Impacts = null,
    IReadOnlyList<TagImportSample>? Samples = null);

public static class ExcelImportImpact
{
    public const string ReloadWarning = "导入生效时会重新加载采集配置：期间写值会被拒绝；若设备指纹变化，相关设备可能重连。";
}

public sealed class TagExcelService
{
    private readonly Scada.Core.Options.ScadaSettings _settings;
    private readonly MomentaryControlService? _momentary;

    public TagExcelService(Microsoft.Extensions.Options.IOptions<Scada.Core.Options.ScadaSettings> options, MomentaryControlService? momentary = null)
    {
        _settings = options.Value;
        _momentary = momentary;
    }

    public TagExcelService() : this(Microsoft.Extensions.Options.Options.Create(new Scada.Core.Options.ScadaSettings())) { }

    private sealed record PreviewState(int Owner, byte[] Bytes, string FileName, IReadOnlyDictionary<int, long> Tokens, ExcelImportPreview Preview);
    private readonly ConcurrentDictionary<string, PreviewState> _previews = new();

    private static readonly System.Text.Json.JsonSerializerOptions AuditJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly string[] Headers =
    [
        "设备名称", "测点名称", "描述", "区域", "地址", "数据类型", "系数", "偏移",
        "单位", "可写", "存储方式", "死区", "存储周期(秒)", "最小值", "最大值", "DB编号", "位偏移", "NodeId/地址", "测点ID",
        "采集周期(ms)", "文本长度(字节)", "字节序"
    ];

    public byte[] Export(IReadOnlyList<Device> devices, IReadOnlyList<Tag> tags)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("测点");
        for (var i = 0; i < Headers.Length; i++)
        {
            sheet.Cell(1, i + 1).Value = Headers[i];
        }

        sheet.Row(1).Style.Font.Bold = true;
        sheet.SheetView.FreezeRows(1);
        var deviceById = devices.ToDictionary(x => x.Id);

        var row = 2;
        foreach (var tag in tags.Where(x => x.Kind == TagKind.Physical).OrderBy(x => x.DeviceId).ThenBy(x => x.Address))
        {
            var device = tag.DeviceId is int deviceId && deviceById.TryGetValue(deviceId, out var found) ? found : null;
            sheet.Cell(row, 1).Value = device?.Name ?? (tag.DeviceId is null ? "计算测点" : string.Empty);
            sheet.Cell(row, 2).Value = tag.Name;
            sheet.Cell(row, 3).Value = tag.Description ?? string.Empty;
            sheet.Cell(row, 4).Value = tag.Area.ToString();
            sheet.Cell(row, 5).Value = tag.Address;
            sheet.Cell(row, 6).Value = tag.DataType.ToString();
            sheet.Cell(row, 7).Value = tag.Scale;
            sheet.Cell(row, 8).Value = tag.Offset;
            sheet.Cell(row, 9).Value = tag.Unit ?? string.Empty;
            sheet.Cell(row, 10).Value = tag.Writable ? "是" : "否";
            sheet.Cell(row, 11).Value = tag.ArchiveMode.ToString();
            sheet.Cell(row, 12).Value = tag.Deadband;
            sheet.Cell(row, 13).Value = tag.ArchivePeriodSec;
            sheet.Cell(row, 16).Value = tag.DbNumber;
            sheet.Cell(row, 17).Value = tag.BitOffset;
            sheet.Cell(row, 18).Value = tag.NodeId;
            sheet.Cell(row, 19).Value = tag.Id;
            // 第 20 列：留空表示跟随设备轮询周期，旧模板没有该列时解析为 null。
            if (tag.ScanRateMs is int scanRate) sheet.Cell(row, 20).Value = scanRate;
            if (tag.TextLength > 0) sheet.Cell(row, 21).Value = tag.TextLength;
            // 第 22 列：设备级字节序，导入时据此识别字节序变更；旧模板没有该列时保持设备现值。
            if (device is not null) sheet.Cell(row, 22).Value = device.ByteOrder.ToString();
            if (tag.MinValue is double min)
            {
                sheet.Cell(row, 14).Value = min;
            }

            if (tag.MaxValue is double max)
            {
                sheet.Cell(row, 15).Value = max;
            }

            row++;
        }

        sheet.Columns().AdjustToContents();
        var calculations = tags.Where(x => x.Kind == TagKind.Calculated).OrderBy(x => x.Id).ToArray();
        if (calculations.Length > 0)
        {
            var calculated = workbook.Worksheets.Add("计算测点");
            var headers = new[] { "原测点ID", "名称", "表达式", "描述", "单位", "启用", "计算周期(ms)", "输入有效期(ms)", "存储方式", "死区", "存储周期(秒)" };
            for (var i = 0; i < headers.Length; i++) calculated.Cell(1, i + 1).Value = headers[i];
            calculated.Row(1).Style.Font.Bold = true; calculated.SheetView.FreezeRows(1); var index = 2;
            foreach (var tag in calculations)
            {
                calculated.Cell(index, 1).Value = tag.Id; calculated.Cell(index, 2).Value = tag.Name; calculated.Cell(index, 3).Value = tag.Expression;
                calculated.Cell(index, 4).Value = tag.Description ?? ""; calculated.Cell(index, 5).Value = tag.Unit ?? ""; calculated.Cell(index, 6).Value = tag.CalculationEnabled ? "是" : "否";
                calculated.Cell(index, 7).Value = tag.CalculationIntervalMs; calculated.Cell(index, 8).Value = tag.InputMaxAgeMs; calculated.Cell(index, 9).Value = tag.ArchiveMode.ToString();
                calculated.Cell(index, 10).Value = tag.Deadband; calculated.Cell(index, 11).Value = tag.ArchivePeriodSec; index++;
            }
            calculated.Columns().AdjustToContents();
        }
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

private sealed record ImportPlan(
        int Created,
        int Updated,
        int Skipped,
        int Conflicts,
        List<string> Errors,
        List<ImportIssue> Issues,
        List<TagImportChange> Changes,
        List<TagImportDeviceChange> DeviceChanges,
        List<TagImportRangeImpact> Impacts,
        List<TagImportSample> Samples);

    public async Task<ImportResult> ImportAsync(
        Stream stream,
        IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken cancellationToken, int? userId = null, string userName = "system", string? fileName = null, bool dryRun = false)
    {
        var plan = await ImportCoreAsync(stream, contextFactory, runtimeFactory, cancellationToken, userId, userName, fileName, dryRun);
        return new ImportResult(plan.Created, plan.Updated, plan.Skipped, plan.Errors, plan.Conflicts);
    }

    private async Task<ImportPlan> ImportCoreAsync(
        Stream stream,
        IDbContextFactory<ConfigDbContext> contextFactory, IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken cancellationToken, int? userId = null, string userName = "system", string? fileName = null, bool dryRun = false)
    {
        // 导入是批量写：物理测点逐行审计没有意义，提交成功后由本方法记一条汇总。
        // 计算测点仍按行记录（见 ImportCalculationsAsync），汇总里注明范围，避免再展开一遍。
        using var importAudit = Scada.Core.Security.AuditContext.Suppress();
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheet(1);
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 1;
        var errors = new List<string>();
        var issues = new List<ImportIssue>();
        var changes = new List<TagImportChange>();
        var deviceChanges = new List<TagImportDeviceChange>();
        var samples = new List<TagImportSample>();
        var rangeChanges = new List<(Tag Before, Tag After)>();
        var created = 0;
        var updated = 0;
        var skipped = 0;
        var conflicts = 0;
        var seenKeys = new HashSet<(int DeviceId, string Name)>();

        void Invalid(int row, string field, string message, string? code = null)
        {
            errors.Add($"第 {row} 行「{field}」：{message}");
            issues.Add(new ImportIssue(row, field, message, code));
        }

        ImportPlan Finish(int createdRows, int updatedRows, int skippedRows, int conflictCount, IReadOnlyList<TagImportRangeImpact>? rangeImpacts = null) =>
            new(createdRows, updatedRows, skippedRows, conflictCount,
                errors.Take(50).ToList(), issues.Take(50).ToList(), changes, deviceChanges,
                (rangeImpacts ?? []).ToList(), samples);

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var runtime = await runtimeFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var hasCalculations = workbook.Worksheets.TryGetWorksheet("计算测点", out var calculationSheet);
        var maxRows = Math.Clamp(_settings.TagImportMaxRows, 1, 1_000_000);
        if (lastRow - 1 > maxRows)
        {
            Invalid(0, "整表", $"测点导入超过每表 {maxRows} 行上限", "tag.import.rowLimit");
            return Finish(0, 0, 0, 0);
        }
        if (hasCalculations && (calculationSheet!.LastRowUsed()?.RowNumber() ?? 1) - 1 > maxRows)
        {
            Invalid(0, "计算测点", $"计算测点导入超过每表 {maxRows} 行上限", "tag.import.rowLimit");
            return Finish(0, 0, 0, 0);
        }
        var idMap = new Dictionary<int, Tag>();
        var physicalNames = new HashSet<(int DeviceId, string Name)>();
        var devices = await db.Devices.ToDictionaryAsync(x => x.Name, cancellationToken);
        var originalByteOrders = devices.Values.ToDictionary(x => x.Id, x => x.ByteOrder);
        var requestedByteOrders = new Dictionary<int, (int Row, ByteOrder Value)>();
        var hasByteOrderColumn = sheet.Cell(1, 22).GetString().Trim() == TagImportDiff.FieldByteOrder;
        var tags = await db.Tags.Where(x => x.Kind == TagKind.Physical).ToDictionaryAsync(x => (x.DeviceId!.Value, x.Name), cancellationToken);
        var baseline = tags.Values.Where(x => x.Id != 0).ToDictionary(x => x.Id, x => x.Clone());
        var touchedDevices = new HashSet<int>();
        var rowByTag = new Dictionary<Tag, int>(ReferenceEqualityComparer.Instance);

        bool ReadInt(int rowNo, int column, string field, int fallback, out int value)
        {
            value = fallback;
            var cell = sheet.Cell(rowNo, column);
            if (cell.IsEmpty()) return true;
            if (cell.TryGetValue<int>(out var intValue)) { value = intValue; return true; }
            if (cell.TryGetValue<double>(out var doubleValue) && double.IsFinite(doubleValue) && doubleValue == Math.Truncate(doubleValue)
                && doubleValue >= int.MinValue && doubleValue <= int.MaxValue)
            {
                value = (int)doubleValue;
                return true;
            }
            var text = cell.GetString().Trim();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out doubleValue) && double.IsFinite(doubleValue)
                && doubleValue == Math.Truncate(doubleValue) && doubleValue >= int.MinValue && doubleValue <= int.MaxValue)
            {
                value = (int)doubleValue;
                return true;
            }
            Invalid(rowNo, field, $"须为整数，当前为“{text}”", "tag.import.int");
            return false;
        }

        bool ReadDouble(int rowNo, int column, string field, double fallback, out double value)
        {
            value = fallback;
            var cell = sheet.Cell(rowNo, column);
            if (cell.IsEmpty()) return true;
            if (cell.TryGetValue<double>(out var doubleValue) && double.IsFinite(doubleValue)) { value = doubleValue; return true; }
            var text = cell.GetString().Trim();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out doubleValue) && double.IsFinite(doubleValue))
            {
                value = doubleValue;
                return true;
            }
            Invalid(rowNo, field, $"须为数值，当前为“{text}”", "tag.import.number");
            return false;
        }

        bool ReadNullableDouble(int rowNo, int column, string field, out double? value)
        {
            value = null;
            var cell = sheet.Cell(rowNo, column);
            if (cell.IsEmpty()) return true;
            if (cell.TryGetValue<double>(out var doubleValue) && double.IsFinite(doubleValue)) { value = doubleValue; return true; }
            var text = cell.GetString().Trim();
            if (text.Length == 0) return true;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out doubleValue) && double.IsFinite(doubleValue))
            {
                value = doubleValue;
                return true;
            }
            Invalid(rowNo, field, $"须为数值或留空，当前为“{text}”", "tag.import.number");
            return false;
        }

        bool ReadNullableInt(int rowNo, int column, string field, out int? value)
        {
            value = null;
            var cell = sheet.Cell(rowNo, column);
            if (cell.IsEmpty()) return true;
            var text = cell.GetString().Trim();
            double doubleValue;
            if (cell.TryGetValue<double>(out doubleValue) || (text.Length > 0 && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out doubleValue)))
            {
                if (double.IsFinite(doubleValue) && doubleValue == Math.Truncate(doubleValue) && doubleValue >= 0 && doubleValue <= int.MaxValue)
                {
                    value = doubleValue >= 1 ? (int)doubleValue : null;
                    return true;
                }
            }
            Invalid(rowNo, field, $"须为正整数或留空，当前为“{text}”", "tag.import.int");
            return false;
        }

        bool ReadBool(int rowNo, int column, string field, out bool value)
        {
            value = false;
            var raw = sheet.Cell(rowNo, column).GetString().Trim();
            switch (raw.ToLowerInvariant())
            {
                case "": case "否": case "0": case "false": case "no": case "n": return true;
                case "是": case "1": case "true": case "yes": case "y": value = true; return true;
                default:
                    Invalid(rowNo, field, $"须为是/否（或 true/false、1/0），当前为“{raw}”", "tag.import.bool");
                    return false;
            }
        }

        static bool TryParseByteOrder(string text, out ByteOrder order)
        {
            switch (text.Trim().ToUpperInvariant())
            {
                case "ABCD": order = ByteOrder.ABCD; return true;
                case "BADC": order = ByteOrder.BADC; return true;
                case "CDAB": order = ByteOrder.CDAB; return true;
                case "DCBA": order = ByteOrder.DCBA; return true;
                default: order = ByteOrder.ABCD; return false;
            }
        }

        for (var row = 2; row <= lastRow; row++)
        {
            try
            {
                var deviceName = sheet.Cell(row, 1).GetString().Trim();
                var tagName = sheet.Cell(row, 2).GetString().Trim();
                if (string.IsNullOrWhiteSpace(deviceName) && string.IsNullOrWhiteSpace(tagName))
                {
                    continue;
                }

                if (!devices.TryGetValue(deviceName, out var device))
                {
                    Invalid(row, "设备名称", $"设备“{deviceName}”不存在", "tag.import.device");
                    skipped++;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(tagName))
                {
                    Invalid(row, "测点名称", "测点名称不能为空", "tag.name.required");
                    skipped++;
                    continue;
                }

                var areaText = sheet.Cell(row, 4).GetString().Trim();
                if (!TryParseEnum(areaText, out TagArea area))
                {
                    Invalid(row, "区域", $"区域“{areaText}”无效", "tag.area");
                    skipped++;
                    continue;
                }

                var dataTypeText = sheet.Cell(row, 6).GetString().Trim();
                if (!TryParseEnum(dataTypeText, out TagDataType dataType))
                {
                    Invalid(row, "数据类型", $"数据类型“{dataTypeText}”无效", "tag.dataType");
                    skipped++;
                    continue;
                }

                var archiveText = sheet.Cell(row, 11).GetString().Trim();
                var archiveMode = ArchiveMode.OnChange;
                if (archiveText.Length > 0 && !TryParseEnum(archiveText, out archiveMode))
                {
                    Invalid(row, "存储方式", $"存储方式“{archiveText}”无效", "tag.archiveMode");
                    skipped++;
                    continue;
                }

                ByteOrder? requestedByteOrder = null;
                if (hasByteOrderColumn)
                {
                    var byteOrderText = sheet.Cell(row, 22).GetString().Trim();
                    if (byteOrderText.Length > 0)
                    {
                        if (!TryParseByteOrder(byteOrderText, out var parsedByteOrder))
                        {
                            Invalid(row, TagImportDiff.FieldByteOrder, $"字节序“{byteOrderText}”无效（支持 ABCD、BADC、CDAB、DCBA）", "tag.import.byteOrder");
                            skipped++;
                            continue;
                        }
                        requestedByteOrder = parsedByteOrder;
                    }
                }

                var key = (device.Id, tagName);
                if (hasCalculations && !physicalNames.Add(key))
                {
                    Invalid(row, "测点名称", "含计算定义的工作簿不能包含重复的物理测点名称", "tag.import.duplicate");
                    skipped++;
                    continue;
                }
                if (!seenKeys.Add(key))
                {
                    conflicts++;
                    Invalid(row, "测点名称", $"与前面行重复：设备“{deviceName}”下已出现测点“{tagName}”", "tag.import.duplicate");
                    skipped++;
                    continue;
                }

                var exists = tags.TryGetValue(key, out var existing);
                var original = existing;
                // Validate a detached copy: a skipped invalid row must not change a tracked entity.
                var tag = existing?.Clone() ?? new Tag { DeviceId = device.Id, Name = tagName };

                var rowValid = true;
                tag.Description = EmptyToNull(sheet.Cell(row, 3).GetString());
                tag.Area = area;
                rowValid &= ReadInt(row, 5, TagImportDiff.FieldAddress, 0, out var address);
                tag.Address = address;
                rowValid &= ReadInt(row, 16, "DB编号", 1, out var dbNumber);
                tag.DbNumber = dbNumber;
                rowValid &= ReadInt(row, 17, TagImportDiff.FieldBitOffset, 0, out var bitOffset);
                tag.BitOffset = bitOffset;
                tag.NodeId = sheet.Cell(row, 18).GetString().Trim();
                tag.DataType = dataType;
                rowValid &= ReadDouble(row, 7, TagImportDiff.FieldScale, 1, out var scale);
                tag.Scale = scale;
                rowValid &= ReadDouble(row, 8, TagImportDiff.FieldOffset, 0, out var offset);
                tag.Offset = offset;
                tag.Unit = EmptyToNull(sheet.Cell(row, 9).GetString());
                rowValid &= ReadBool(row, 10, TagImportDiff.FieldWritable, out var writable);
                tag.Writable = writable;
                tag.ArchiveMode = archiveMode;
                rowValid &= ReadDouble(row, 12, "死区", 0, out var deadband);
                tag.Deadband = deadband;
                rowValid &= ReadInt(row, 13, "存储周期(秒)", 600, out var archivePeriod);
                tag.ArchivePeriodSec = archivePeriod;
                rowValid &= ReadNullableDouble(row, 14, "最小值", out var minValue);
                tag.MinValue = minValue;
                rowValid &= ReadNullableDouble(row, 15, "最大值", out var maxValue);
                tag.MaxValue = maxValue;
                rowValid &= ReadNullableInt(row, 20, "采集周期(ms)", out var scanRate);
                tag.ScanRateMs = scanRate;
                rowValid &= ReadInt(row, 21, TagImportDiff.FieldTextLength, 0, out var textLength);
                tag.TextLength = textLength;
                if (!rowValid)
                {
                    skipped++;
                    continue;
                }

                var validated = true;
                if ((tag.Description?.Length ?? 0) > 500)
                {
                    Invalid(row, "描述", "描述不能超过 500 个字符", "tag.description.tooLong");
                    validated = false;
                }
                if ((tag.Unit?.Length ?? 0) > 32)
                {
                    Invalid(row, TagImportDiff.FieldUnit, "单位不能超过 32 个字符", "tag.unit.tooLong");
                    validated = false;
                }
                foreach (var issue in ConfigurationValidator.TagIssues(tag, device))
                {
                    // 这两类由导入侧拆成更精确的字段，避免笼统地只报一个属性名。
                    if (issue.Code == "tag.text.tooLong") continue;
                    if (issue.Code == "tag.address.s7")
                    {
                        if (tag.DbNumber is < 1 or > 65535)
                        {
                            Invalid(row, "DB编号", "DB 编号须为 1～65535", issue.Code);
                            validated = false;
                        }
                        if (tag.BitOffset is < 0 or > 7 || (tag.DataType != TagDataType.Bool && tag.BitOffset != 0))
                        {
                            Invalid(row, TagImportDiff.FieldBitOffset, "位偏移须为 0～7，且非 Bool 测点的位偏移须为 0", issue.Code);
                            validated = false;
                        }
                        continue;
                    }
                    Invalid(row, TagImportDiff.FieldForProperty(issue.Field), issue.Message, issue.Code);
                    validated = false;
                }
                if (!validated)
                {
                    skipped++;
                    continue;
                }

                var sourceId = 0;
                if (hasCalculations)
                {
                    try { sourceId = GetSourceId(sheet.Cell(row, 19)); }
                    catch (TagExpressionException ex)
                    {
                        Invalid(row, "原测点ID", ex.Message, "tag.import.id");
                        skipped++;
                        continue;
                    }
                    if (sourceId < 1 || idMap.ContainsKey(sourceId))
                    {
                        Invalid(row, "原测点ID", "含计算定义的工作簿须为每个物理测点提供唯一的测点ID（第19列）", "tag.import.id");
                        skipped++;
                        continue;
                    }
                }
                else
                {
                    sourceId = GetInt(sheet.Cell(row, 19), 0);
                }

                if (requestedByteOrder is ByteOrder requested)
                {
                    if (requestedByteOrders.TryGetValue(device.Id, out var priorRequest) && priorRequest.Value != requested)
                    {
                        Invalid(row, TagImportDiff.FieldByteOrder,
                            $"同一设备「{device.Name}」的字节序与第 {priorRequest.Row} 行（{priorRequest.Value}）不一致", "tag.import.byteOrder");
                        skipped++;
                        continue;
                    }
                    if (!requestedByteOrders.ContainsKey(device.Id))
                    {
                        requestedByteOrders[device.Id] = (row, requested);
                        if (requested != device.ByteOrder)
                        {
                            deviceChanges.Add(new(row, device.Name, TagImportDiff.FieldByteOrder, device.ByteOrder.ToString(), requested.ToString()));
                            device.ByteOrder = requested;
                        }
                    }
                }

                var byteOrderBefore = originalByteOrders.TryGetValue(device.Id, out var storedByteOrder) ? storedByteOrder.ToString() : device.ByteOrder.ToString();
                var byteOrderAfter = device.ByteOrder.ToString();
                if (exists && original is not null)
                {
                    var fields = TagImportDiff.Build(original, tag, byteOrderBefore, byteOrderAfter);
                    if (fields.Count > 0) changes.Add(new(row, device.Name, tag.Name, "updated", fields));
                }
                else
                {
                    changes.Add(new(row, device.Name, tag.Name, "created", TagImportDiff.Build(null, tag, null, byteOrderAfter)));
                }
                samples.Add(TagImportDiff.Sample(row, device, tag));

                if (exists && original is not null)
                {
                    tag.Id = original.Id;
                    tag.CalculationRevision = ConfigRevision.Next(original.CalculationRevision);
                    if (original.MinValue != tag.MinValue || original.MaxValue != tag.MaxValue)
                        rangeChanges.Add((original.Clone(), tag.Clone()));
                    db.Entry(original).CurrentValues.SetValues(tag);
                    rowByTag[original] = row;
                    updated++;
                }
                else
                {
                    db.Tags.Add(tag);
                    tags[key] = tag;
                    rowByTag[tag] = row;
                    created++;
                }
                if (sourceId > 0) idMap[sourceId] = tags[key];
                touchedDevices.Add(device.Id);
            }
            catch (Exception ex)
            {
                Invalid(row, "整行", ex.Message, "tag.import.row");
                skipped++;
            }
        }

        var laneErrorCount = 0;
        foreach (var deviceId in touchedDevices)
        {
            var device = devices.Values.Single(x => x.Id == deviceId);
            if (ScanCadence.ValidateLaneBudget(device, tags.Values.Where(x => x.DeviceId == deviceId).Select(x => x.ScanRateMs)) is string laneError)
            {
                laneErrorCount++;
                errors.Add(laneError);
                issues.Add(new ImportIssue(0, "采集周期(ms)", laneError, "tag.scanRate.laneBudget"));
            }
        }

        var overlapRows = new List<(int Row, string Message)>();
        foreach (var deviceId in touchedDevices)
        {
            var device = devices.Values.Single(x => x.Id == deviceId);
            var deviceTags = tags.Values.Where(x => x.DeviceId == deviceId && x.Kind == TagKind.Physical).ToList();
            var grand = new HashSet<(int, int)>();
            for (var i = 0; i < deviceTags.Count; i++)
            for (var j = i + 1; j < deviceTags.Count; j++)
            {
                var a = deviceTags[i];
                var b = deviceTags[j];
                if (a.Id == 0 || b.Id == 0) continue;
                if (!baseline.TryGetValue(a.Id, out var pa) || !baseline.TryGetValue(b.Id, out var pb)) continue;
                if (AddressOverlap.UnchangedForCompatibility(a, pa) && AddressOverlap.UnchangedForCompatibility(b, pb)
                    && AddressOverlap.Conflicts(pa, device, [pb]).Count > 0)
                    grand.Add(a.Id < b.Id ? (a.Id, b.Id) : (b.Id, a.Id));
            }
            foreach (var o in AddressOverlap.ConflictsAmong(deviceTags, device, grand))
            {
                var tagA = deviceTags.FirstOrDefault(t => t.Id == o.TagId && t.Name == o.TagName)
                    ?? deviceTags.FirstOrDefault(t => t.Id == o.TagId && o.TagId != 0)
                    ?? deviceTags.FirstOrDefault(t => t.Name == o.TagName);
                var tagB = deviceTags.FirstOrDefault(t => t.Id == o.OtherTagId && t.Name == o.OtherTagName)
                    ?? deviceTags.FirstOrDefault(t => t.Id == o.OtherTagId && o.OtherTagId != 0)
                    ?? deviceTags.FirstOrDefault(t => t.Name == o.OtherTagName);
                var rowA = tagA is not null ? rowByTag.GetValueOrDefault(tagA) : 0;
                var rowB = tagB is not null ? rowByTag.GetValueOrDefault(tagB) : 0;
                var primaryRow = Math.Max(rowA, rowB);
                var otherRow = primaryRow == rowB ? rowA : rowB;
                var primaryName = primaryRow == rowB ? o.OtherTagName : o.TagName;
                var primaryId = primaryRow == rowB ? o.OtherTagId : o.TagId;
                var otherName = primaryRow == rowB ? o.TagName : o.OtherTagName;
                var otherId = primaryRow == rowB ? o.TagId : o.OtherTagId;
                if (primaryRow > 0)
                {
                    var messageForPrimary = otherRow > 0
                        ? $"与第 {otherRow} 行测点「{otherName}」冲突：{o.Reason}"
                        : $"与已有测点「{otherName}」{(otherId > 0 ? $"#{otherId}" : "")}冲突：{o.Reason}";
                    overlapRows.Add((primaryRow, messageForPrimary));
                }
                if (otherRow > 0)
                {
                    var messageForOther = $"与第 {primaryRow} 行测点「{primaryName}」冲突：{o.Reason}";
                    overlapRows.Add((otherRow, messageForOther));
                }
                if (primaryRow == 0 && otherRow == 0)
                {
                    var deviceConflict = $"设备「{device.Name}」地址重叠：与测点「{o.OtherTagName}」{(o.OtherTagId > 0 ? $"#{o.OtherTagId}" : "")}冲突：{o.Reason}";
                    overlapRows.Add((0, deviceConflict));
                }
            }
        }
        foreach (var (overlapRow, overlapMessage) in overlapRows)
        {
            var overlapText = overlapRow > 0
                ? $"第 {overlapRow} 行「{TagImportDiff.FieldAddress}」：{overlapMessage}"
                : overlapMessage;
            errors.Add(overlapText);
            issues.Add(new ImportIssue(overlapRow, overlapRow > 0 ? TagImportDiff.FieldAddress : "地址", overlapMessage, AddressOverlap.IssueCode));
        }

        var rangeImpacts = rangeChanges.Count == 0
            ? []
            : await TagRangeImpactAnalyzer.AnalyzeAsync(db, rangeChanges, cancellationToken);

        if (hasCalculations && errors.Count > 0)
        {
            errors.Insert(0, "含计算定义的工作簿须整体有效，未导入任何行");
            return Finish(0, 0, skipped, conflicts, rangeImpacts);
        }
        // 地址重叠与档位超限是整批约束，失败时整表回滚，不留下半批记录。
        if (overlapRows.Count > 0 || laneErrorCount > 0)
            return Finish(0, 0, skipped + created + updated, conflicts, rangeImpacts);
        if (!dryRun && _momentary is not null)
        {
            var impacted = tags.Values
                .Where(item => item.Id != 0 && baseline.TryGetValue(item.Id, out var prior) && MomentaryLeaseImpact.CutsOrRetargets(prior, item))
                .Select(item => item.Id)
                .Distinct()
                .ToList();
            if (impacted.Count > 0)
            {
                var release = await _momentary.ReleaseBeforeChangeAsync(impacted, "修改", cancellationToken);
                if (!release.Success)
                {
                    var releaseError = release.Error ?? "点动输出尚未释放，请核对现场后再导入";
                    errors.Add(releaseError);
                    issues.Add(new ImportIssue(0, "测点", releaseError, "tag.import.momentary"));
                    await transaction.RollbackAsync(cancellationToken);
                    return Finish(0, 0, skipped + created + updated, conflicts, rangeImpacts);
                }
            }
        }
        if (!dryRun) await db.SaveChangesAsync(cancellationToken);
        var calculationCreated = 0;
        var calculationUpdated = 0;
        var auditRows = new List<AuditOutboxEntry>();
        if (hasCalculations)
        {
            try
            {
                var result = await ImportCalculationsAsync(db, runtime, calculationSheet!, idMap, userId, userName, cancellationToken, dryRun);
                calculationCreated = result.Created;
                calculationUpdated = result.Updated;
                auditRows.AddRange(result.Audits);
                created += result.Created; updated += result.Updated;
            }
            catch (Exception ex) when (ex is TagExpressionException or ArgumentException or DbUpdateException)
            {
                var calcError = $"计算工作簿校验失败，全部回滚：{(ex is DbUpdateException ? "名称或引用冲突" : ex.Message)}";
                errors.Add(calcError);
                issues.Add(new ImportIssue(0, "计算测点", calcError, "tag.calc"));
                return Finish(0, 0, skipped, conflicts, rangeImpacts);
            }
        }
        if (dryRun)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Finish(created, updated, skipped, conflicts, rangeImpacts);
        }
        auditRows.Add(AddImportSummary(db, userId, userName, fileName, created, updated, skipped, errors, calculationCreated + calculationUpdated));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await AuditOutbox.TryDeliverAsync(runtime, auditRows, cancellationToken);
        return Finish(created, updated, skipped, conflicts, rangeImpacts);
    }

        private static AuditOutboxEntry AddImportSummary(ConfigDbContext db, int? userId, string userName, string? fileName, int created, int updated, int skipped, IReadOnlyList<string> errors, int calculationRowLogs)
    {
        object details = calculationRowLogs > 0
            ? new
            {
                file = fileName,
                Created = created,
                Updated = updated,
                Skipped = skipped,
                errors = errors.Take(10).ToArray(),
                calculationRowLogs,
                calculationNote = "计算测点已按行记录，本条仅为整表汇总"
            }
            : new
            {
                file = fileName,
                Created = created,
                Updated = updated,
                Skipped = skipped,
                errors = errors.Take(10).ToArray()
            };
        return AuditOutbox.Enqueue(db, new OperationLog
        {
            UserId = userId,
            UserName = userName,
            Ts = ScadaTime.NowMs(),
            Action = "导入测点 Excel",
            Result = "成功",
            TargetType = "Tag",
            Details = System.Text.Json.JsonSerializer.Serialize(details, AuditJson)
        });
    }

    private static async Task<(int Created, int Updated, List<AuditOutboxEntry> Audits)> ImportCalculationsAsync(ConfigDbContext db, RuntimeDbContext runtime, IXLWorksheet sheet, Dictionary<int, Tag> idMap, int? userId, string userName, CancellationToken ct, bool dryRun = false)
    {
        var audits = new List<AuditOutboxEntry>();
        if (sheet.Cell(1, 1).GetString() != "原测点ID" || sheet.Cell(1, 3).GetString() != "表达式") throw new TagExpressionException("计算工作表表头无效");
        var last = sheet.LastRowUsed()?.RowNumber() ?? 1;
        if (last > 2001) throw new TagExpressionException("计算工作表最多 2000 行");
        var existing = await db.Tags.Where(x => x.Kind == TagKind.Calculated).ToDictionaryAsync(x => x.Name, ct);
        var rows = new List<(Tag Tag, string Expression, string? Before)>(); var names = new HashSet<string>(); var created = 0; var updated = 0;
        for (var row = 2; row <= last; row++)
        {
            var name = sheet.Cell(row, 2).GetString().Trim(); if (name.Length == 0 && sheet.Cell(row, 3).IsEmpty()) continue;
            var oldId = GetSourceId(sheet.Cell(row, 1));
            if (oldId < 1 || idMap.ContainsKey(oldId) || !names.Add(name)) throw new TagExpressionException($"计算第 {row} 行：原编号或名称缺失/重复");
            if (!TryParseEnum(sheet.Cell(row, 9).GetString(), out ArchiveMode mode)) throw new TagExpressionException($"计算第 {row} 行：存储方式无效");
            if (!sheet.Cell(row, 7).TryGetValue<int>(out var interval) || !sheet.Cell(row, 8).TryGetValue<int>(out var age) ||
                !sheet.Cell(row, 10).TryGetValue<double>(out var deadband) || !sheet.Cell(row, 11).TryGetValue<int>(out var period)) throw new TagExpressionException($"计算第 {row} 行：周期、有效期或死区无效");
            var tag = new Tag { Kind = TagKind.Calculated, Name = name, Expression = sheet.Cell(row, 3).GetString().Trim(), Description = EmptyToNull(sheet.Cell(row, 4).GetString()),
                Unit = EmptyToNull(sheet.Cell(row, 5).GetString()), CalculationEnabled = ParseCalculationBool(sheet.Cell(row, 6).GetString()), CalculationIntervalMs = interval, InputMaxAgeMs = age,
                DataType = TagDataType.Double, ArchiveMode = mode, Deadband = deadband, ArchivePeriodSec = period };
            var error = ConfigurationValidator.Tag(tag); if (error is not null) throw new TagExpressionException($"计算第 {row} 行：{error}");
            var expression = tag.Expression; string? before = null;
            if (existing.TryGetValue(name, out var original))
            {
                before = System.Text.Json.JsonSerializer.Serialize(original); tag.Id = original.Id; tag.CalculationRevision = ConfigRevision.Next(original.CalculationRevision);
                db.Entry(original).CurrentValues.SetValues(tag); tag = original; updated++;
            }
            else { db.Tags.Add(tag); created++; }
            idMap.Add(oldId, tag); rows.Add((tag, expression, before));
        }
        // 预览也要走过编号重写与计算图编译，借当前事务拿到临时 Id；预览结束会回滚，不写运行库审计。
        await db.SaveChangesAsync(ct);
        foreach (var row in rows)
            row.Tag.Expression = Regex.Replace(row.Expression, @"#([0-9]+)", match => idMap.TryGetValue(int.Parse(match.Groups[1].Value), out var target) ? $"#{target.Id}" : throw new TagExpressionException($"工作簿缺少输入 {match.Value} 的完整定义，不能按目标库编号猜测绑定"));
        await db.SaveChangesAsync(ct);
        var all = await db.Tags.AsNoTracking().ToListAsync(ct); var plan = CalculationGraph.Compile(all).ToDictionary(x => x.Tag.Id);
        foreach (var row in rows)
        {
            await db.TagDependencies.Where(x => x.TagId == row.Tag.Id).ExecuteDeleteAsync(ct);
            db.TagDependencies.AddRange(plan[row.Tag.Id].Expression.Dependencies.Select(x => new TagDependency { TagId = row.Tag.Id, InputTagId = x }));
            if (!dryRun)
                audits.Add(AuditOutbox.Enqueue(db, new OperationLog { UserId = userId, UserName = userName, TagId = row.Tag.Id, Ts = ScadaTime.NowMs(), Action = $"导入计算测点：{row.Tag.Name}", OldValue = row.Before, NewValue = System.Text.Json.JsonSerializer.Serialize(row.Tag), Result = "成功" }));
        }
        await db.SaveChangesAsync(ct);
        return (created, updated, audits);
    }


    public async Task<ExcelImportPreview> PreviewAsync(
        Stream stream,
        string fileName,
        int owner,
        IDbContextFactory<ConfigDbContext> contextFactory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory,
        CancellationToken cancellationToken)
    {
        PrunePreviews();
        if (_previews.Count >= 128) throw new InvalidOperationException("导入预览已达上限，请等待旧预览过期");
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        var bytes = buffer.ToArray();
        buffer.Position = 0;
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var tokens = await LoadTokensAsync(db, cancellationToken);
        var plan = await ImportCoreAsync(buffer, contextFactory, runtimeFactory, cancellationToken, fileName: fileName, dryRun: true);
        var canApply = plan.Created + plan.Updated > 0;
        var id = Guid.NewGuid().ToString("N");
        var preview = new ExcelImportPreview(id, plan.Created, plan.Updated, plan.Skipped, plan.Conflicts, plan.Errors,
            [ExcelImportImpact.ReloadWarning], canApply, DateTime.UtcNow.AddMinutes(10),
            plan.Issues, plan.Changes, plan.DeviceChanges, plan.Impacts, plan.Samples);
        _previews[id] = new(owner, bytes, fileName, tokens, preview);
        return preview;
    }

    public async Task<ImportResult> ApplyPreviewAsync(
        int owner,
        string previewId,
        IDbContextFactory<ConfigDbContext> contextFactory,
        IDbContextFactory<RuntimeDbContext> runtimeFactory,
        int? userId,
        string userName,
        CancellationToken cancellationToken)
    {
        if (!_previews.TryGetValue(previewId, out var saved) || saved.Owner != owner || saved.Preview.ExpiresAt < DateTime.UtcNow)
            throw new InvalidOperationException("导入预览不存在或已过期，请重新预览");
        if (!saved.Preview.CanApply) throw new InvalidOperationException("导入预览没有可应用的变更");
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await AcceptTokensAsync(db, saved.Tokens, cancellationToken);
        using var buffer = new MemoryStream(saved.Bytes);
        var result = await ImportAsync(buffer, contextFactory, runtimeFactory, cancellationToken, userId, userName, saved.FileName);
        _previews.TryRemove(previewId, out _);
        return result;
    }

    private void PrunePreviews()
    {
        var now = DateTime.UtcNow;
        foreach (var (key, state) in _previews)
            if (state.Preview.ExpiresAt < now) _previews.TryRemove(key, out _);
    }

    private static Task<Dictionary<int, long>> LoadTokensAsync(ConfigDbContext db, CancellationToken ct) =>
        db.Tags.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.CalculationRevision, ct);

    private static async Task AcceptTokensAsync(ConfigDbContext db, IReadOnlyDictionary<int, long> tokens, CancellationToken ct)
    {
        var current = await LoadTokensAsync(db, ct);
        foreach (var (id, expected) in tokens)
        {
            if (!current.TryGetValue(id, out var actual) || !ConfigRevision.TryAccept(actual, expected, out _))
                throw new ConfigRevisionConflictException();
        }
    }

    private static bool TryParseEnum<TEnum>(string text, out TEnum value) where TEnum : struct, Enum
    {
        text = text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            value = default;
            return false;
        }

        var aliases = typeof(TEnum) == typeof(TagArea)
            ? text switch
            {
                "线圈" => nameof(TagArea.Coil),
                "离散输入" => nameof(TagArea.DiscreteInput),
                "保持寄存器" => nameof(TagArea.HoldingRegister),
                "输入寄存器" => nameof(TagArea.InputRegister),
                "文本地址" => nameof(TagArea.Address),
                _ => text
            }
            : typeof(TEnum) == typeof(TagDataType)
                ? text switch
                {
                    "布尔" => nameof(TagDataType.Bool),
                    "16位整数" => nameof(TagDataType.Int16),
                    "16位无符号整数" => nameof(TagDataType.UInt16),
                    "32位整数" => nameof(TagDataType.Int32),
                    "32位无符号整数" => nameof(TagDataType.UInt32),
                    "单精度浮点" => nameof(TagDataType.Float),
                    "双精度浮点" => nameof(TagDataType.Double),
                    _ => text
                }
                : typeof(TEnum) == typeof(ArchiveMode)
                    ? text switch
                    {
                        "不存储" => nameof(ArchiveMode.None),
                        "变化存储" => nameof(ArchiveMode.OnChange),
                        "周期存储" => nameof(ArchiveMode.Periodic),
                        _ => text
                    }
                    : text;

        return Enum.TryParse(aliases, true, out value);
    }

    private static int GetInt(IXLCell cell, int fallback) =>
        cell.TryGetValue<int>(out var value) ? value : fallback;

    private static int GetSourceId(IXLCell cell) =>
        cell.TryGetValue<double>(out var value) && double.IsFinite(value) && value >= 1 && value <= int.MaxValue && value == Math.Truncate(value)
            ? (int)value : throw new TagExpressionException("原测点ID须为正整数");

    private static bool ParseCalculationBool(string text) => text.Trim().ToLowerInvariant() switch
    {
        "是" or "1" or "true" => true,
        "否" or "0" or "false" => false,
        _ => throw new TagExpressionException("计算测点启用须为是/否、true/false 或 1/0")
    };

    private static double GetDouble(IXLCell cell, double fallback) =>
        cell.TryGetValue<double>(out var value) ? value : fallback;

    private static double? GetNullableDouble(IXLCell cell) =>
        cell.TryGetValue<double>(out var value) ? value : null;

    private static int? GetNullableInt(IXLCell cell) =>
        cell.TryGetValue<double>(out var value) && double.IsFinite(value) && value >= 1 && value <= int.MaxValue && value == Math.Truncate(value)
            ? (int)value : null;

    private static bool ParseBool(string text) =>
        text.Trim() is "是" or "1" or "true" or "True" or "TRUE";

    private static string? EmptyToNull(string text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
