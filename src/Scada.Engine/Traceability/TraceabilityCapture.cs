using System.Globalization;
using System.Text;
using Scada.Core.Entities;
using Scada.Core.Enums;
using Scada.Core.Models;

namespace Scada.Engine.Traceability;

public sealed record TraceabilityCycleResult(TraceabilityRecord? Record, int Reply, string? Error, string? ReplyError,
    TraceabilityFailureKind FailureKind = TraceabilityFailureKind.None, long? DuplicateOfRecordId = null);

public sealed record TraceabilitySnResult(string Raw, string Normalized, string Path);

public sealed class TraceabilityFailureException(TraceabilityFailureKind kind, string message, long? duplicateOfRecordId = null) : InvalidOperationException(message)
{
    public TraceabilityFailureKind Kind { get; } = kind;
    public long? DuplicateOfRecordId { get; } = duplicateOfRecordId;
}

// 同工位循环号重试：复用已入库记录，不重复采集/入库，仅补做回写并留下重试尝试。
public sealed class TraceabilityCycleReuseException(TraceabilityRecord record)
    : InvalidOperationException($"相同循环重试，找回原记录 #{record.Id}")
{
    public TraceabilityRecord Record { get; } = record;
}

public static class TraceabilityCapture
{
    public static string ReadSn(IReadOnlyList<TagValue> registers, TraceabilitySnFormat format) =>
        ReadSnResult(registers, format).Normalized;

    public static TraceabilitySnResult ReadSnResult(IReadOnlyList<TagValue> registers, TraceabilitySnFormat format)
    {
        if (registers.Count == 0) throw new InvalidOperationException("未配置 SN 寄存器。");
        for (var index = 0; index < registers.Count; index++)
            if (registers[index].Quality != TagQuality.Good || !double.IsFinite(registers[index].Value))
                throw new InvalidOperationException(
                    $"SN 寄存器 #{registers[index].TagId}（第 {index + 1} 个）质量为 {registers[index].Quality} 或数值无效。");
        if (format == TraceabilitySnFormat.Numeric)
        {
            if (registers.Count != 1 || registers[0].Value < 0 || registers[0].Value != Math.Truncate(registers[0].Value))
                throw new InvalidOperationException(
                    $"数值型 SN 需要且仅需要一个非负整数寄存器（当前 {registers.Count} 个，首个值为 {registers[0].Value}）。");
            var raw = registers[0].Value.ToString("0", CultureInfo.InvariantCulture);
            return new(raw, raw, "Numeric");
        }
        if (format is not (TraceabilitySnFormat.AsciiLowByteFirst or TraceabilitySnFormat.AsciiHighByteFirst))
            throw new InvalidOperationException($"不支持的 SN 格式：{format}。");
        var bytes = new List<byte>();
        for (var index = 0; index < registers.Count; index++)
        {
            var register = registers[index];
            if (register.Value < 0 || register.Value > ushort.MaxValue || register.Value != Math.Truncate(register.Value))
                throw new InvalidOperationException(
                    $"ASCII SN 寄存器 #{register.TagId}（第 {index + 1} 个）值 {register.Value} 无效，须为 0～65535 的整数。");
            var word = (ushort)register.Value;
            var first = (byte)(format == TraceabilitySnFormat.AsciiLowByteFirst ? word & 255 : word >> 8);
            var second = (byte)(format == TraceabilitySnFormat.AsciiLowByteFirst ? word >> 8 : word & 255);
            bytes.Add(first); bytes.Add(second);
        }
        var end = bytes.IndexOf(0);
        var payload = bytes.Take(end < 0 ? bytes.Count : end).ToArray();
        foreach (var octet in payload)
            if (octet is < 32 or > 126)
                throw new InvalidOperationException(
                    $"SN 含非 ASCII 字符（字节 0x{octet:X2}），无法按 ASCII 解码。");
        // 文本路径：保留解码出的原始值（含前导零/超长文本），规范化仅裁剪首尾空白。
        var rawText = Encoding.ASCII.GetString(payload);
        return new(rawText, ValidateSn(rawText), "Text");
    }

    public static TraceabilitySnResult NormalizeTextSn(string? sn)
    {
        var raw = sn ?? "";
        return new(raw, ValidateSn(raw), "Text");
    }

    // 带前导零或超过安全整数长度的 SN 优先走文本路径，不转数值、不丢前导零。
    public static bool PreferTextPath(string? sn)
    {
        var value = sn?.Trim() ?? "";
        if (value.Length == 0) return false;
        if (value.Length > 18) return true;
        if (value.Length > 1 && value[0] == '0' && value.All(char.IsAsciiDigit)) return true;
        return value.Any(ch => !char.IsAsciiDigit(ch));
    }

    public static string? NormalizeCycleNo(string? cycleNo)
    {
        var value = cycleNo?.Trim() ?? "";
        if (value.Length == 0) return null;
        if (value.Length > 100) throw new InvalidOperationException($"工位循环号/设备事务号过长（最多 100 个字符），当前为 {value.Length} 个。");
        if (value.Any(char.IsControl)) throw new InvalidOperationException("工位循环号/设备事务号不能包含控制字符。");
        return value;
    }

    public static string FormatCycleNo(double value)
    {
        if (!double.IsFinite(value) || value < 0 || value != Math.Truncate(value) || value > 9_000_000_000_000_000d)
            throw new InvalidOperationException($"工位循环号/设备事务号须为非负整数，当前值为 {value}。");
        return value.ToString("0", CultureInfo.InvariantCulture);
    }

    public static TagValue? FirstSimulated(IEnumerable<TagValue> values) =>
        values.FirstOrDefault(value => value.Simulated);

    public static void EnsureOfficial(IEnumerable<TagValue> values, bool allowSimulated)
    {
        if (allowSimulated) return;
        var simulated = FirstSimulated(values);
        if (simulated is not null)
            throw new InvalidOperationException(
                $"采集点 #{simulated.TagId} 为仿真值，默认拒绝作为正式追溯入库，也不应答成功。");
    }

    public static string ValidateSn(string? sn)
    {
        var value = sn?.Trim() ?? "";
        if (value.Length is < 1 or > 200)
        {
            if (value.Length == 0)
                throw new TraceabilityFailureException(TraceabilityFailureKind.MissingSn, "SN 长度须为 1～200 个字符，当前为 0 个。");
            throw new InvalidOperationException($"SN 长度须为 1～200 个字符，当前为 {value.Length} 个。");
        }
        for (var index = 0; index < value.Length; index++)
            if (char.IsControl(value[index]))
                throw new InvalidOperationException(
                    $"SN 第 {index + 1} 个字符是控制字符（0x{(int)value[index]:X2}），须为可打印字符。");
        return value;
    }

    public static async Task<TraceabilityCycleResult> RunAsync(
        Func<CancellationToken, Task<TraceabilityRecord>> acquire,
        Func<TraceabilityRecord, CancellationToken, Task> persist,
        Func<int, CancellationToken, Task> reply,
        CancellationToken ct)
    {
        TraceabilityRecord? record = null;
        string? error = null;
        var code = 3;
        var failureKind = TraceabilityFailureKind.None;
        long? duplicateOfRecordId = null;
        try
        {
            record = await acquire(ct);
            record.Sn = ValidateSn(record.Sn);
            await persist(record, ct);
            code = 2;
        }
        catch (TraceabilityCycleReuseException reuse)
        {
            record = reuse.Record;
            code = 2;
            error = null;
            failureKind = TraceabilityFailureKind.None;
            duplicateOfRecordId = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            record = null;
            error = ex.Message;
            failureKind = ex is TraceabilityFailureException failure ? failure.Kind : TraceabilityFailureKind.ReadFailed;
            duplicateOfRecordId = (ex as TraceabilityFailureException)?.DuplicateOfRecordId;
        }
        string? replyError = null;
        try { await reply(code, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { replyError = ex.Message; }
        return new(record, code, error, replyError, failureKind, duplicateOfRecordId);
    }
}