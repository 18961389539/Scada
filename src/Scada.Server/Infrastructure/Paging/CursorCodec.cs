using System.Globalization;
using System.Text;

namespace Scada.Server.Infrastructure.Paging;

/// <summary>
/// 稳定键集游标：把排序键（时间戳 + 主键）编码成不透明 Base64Url 字符串。
/// 时间序列统一以 (Ts, Id) 作为游标，避免新数据插入或旧数据删除导致翻页漂移。
/// </summary>
public static class CursorCodec
{
    public static string Encode(long ts, long id) => Encode(ts, id.ToString(CultureInfo.InvariantCulture));

    public static string Encode(long ts, Guid id) => Encode(ts, id.ToString("N"));

    public static string Encode(long ts, string id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{ts}|{id}"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static bool TryDecode(string? cursor, out long ts, out string id)
    {
        ts = 0;
        id = string.Empty;
        if (string.IsNullOrWhiteSpace(cursor)) return false;
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            var split = text.IndexOf('|');
            if (split <= 0 || split == text.Length - 1) return false;
            if (!long.TryParse(text.AsSpan(0, split), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out ts) || ts < 0) return false;
            id = text[(split + 1)..];
            return id.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static bool TryDecodeLong(string? cursor, out long ts, out long id)
    {
        id = 0;
        return TryDecode(cursor, out ts, out var text)
            && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out id)
            && id > 0;
    }

    public static bool TryDecodeGuid(string? cursor, out long ts, out Guid id)
    {
        id = Guid.Empty;
        return TryDecode(cursor, out ts, out var text) && Guid.TryParse(text, out id) && id != Guid.Empty;
    }
}
