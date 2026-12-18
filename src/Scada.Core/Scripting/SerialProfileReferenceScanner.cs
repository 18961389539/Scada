using System.Globalization;
using System.Text;

namespace Scada.Core.Scripting;

public sealed record SerialProfileScan(IReadOnlySet<string> Names, bool HasDynamic)
{
    public static SerialProfileScan Empty { get; } = new(new HashSet<string>(StringComparer.OrdinalIgnoreCase), false);
}

// 静态扫描 C# 脚本里的 context.Serial / context.SerialAsync 调用：
// 字符串字面量能确认配置名；变量、拼接表达式、插值字符串等无法静态确认的调用标为动态引用。
public static class SerialProfileReferenceScanner
{
    public static SerialProfileScan Scan(string? source, string? librarySource = null)
    {
        var text = string.IsNullOrEmpty(librarySource)
            ? source
            : string.IsNullOrEmpty(source) ? librarySource : source + "\n" + librarySource;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(text)) return new SerialProfileScan(names, false);
        var dynamic = false;
        for (var i = 0; i < text.Length;)
        {
            var skipped = SkipNonCode(text, i);
            if (skipped > i) { i = skipped; continue; }
            if (text[i] == '.' && TryReadCall(text, i, out var argumentStart))
            {
                if (TryReadConstantString(text, argumentStart, out var value))
                {
                    if (!string.IsNullOrWhiteSpace(value)) names.Add(value.Trim());
                }
                else dynamic = true;
                i = argumentStart;
                continue;
            }
            i++;
        }
        return new SerialProfileScan(names, dynamic);
    }

    private static bool TryReadCall(string source, int dot, out int argumentStart)
    {
        argumentStart = dot + 1;
        var i = dot + 1;
        while (i < source.Length && char.IsWhiteSpace(source[i])) i++;
        var matched = false;
        foreach (var candidate in new[] { "SerialAsync", "Serial" })
        {
            if (!source.AsSpan(i).StartsWith(candidate, StringComparison.Ordinal)) continue;
            var after = i + candidate.Length;
            if (after < source.Length && (char.IsLetterOrDigit(source[after]) || source[after] == '_')) continue;
            i = after;
            matched = true;
            break;
        }
        if (!matched) return false;
        while (i < source.Length && char.IsWhiteSpace(source[i])) i++;
        if (i >= source.Length || source[i] != '(') return false;
        argumentStart = i + 1;
        return true;
    }

    private static bool TryReadConstantString(string source, int start, out string value)
    {
        value = "";
        var i = SkipWhitespace(source, start);
        // 支持命名参数 profile: "scanner"
        if (i < source.Length && (char.IsLetter(source[i]) || source[i] == '_'))
        {
            var idStart = i;
            while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) i++;
            var after = SkipWhitespace(source, i);
            i = after < source.Length && source[after] == ':' ? SkipWhitespace(source, after + 1) : idStart;
        }
        var builder = new StringBuilder();
        var any = false;
        while (true)
        {
            i = SkipWhitespace(source, i);
            if (!TryReadLiteral(source, i, out var part, out var next)) return false;
            builder.Append(part);
            any = true;
            i = SkipWhitespace(source, next);
            if (i < source.Length && source[i] == '+') { i++; continue; }
            break;
        }
        if (!any || i >= source.Length || (source[i] != ',' && source[i] != ')')) return false;
        value = builder.ToString();
        return true;
    }

    private static bool TryReadLiteral(string source, int i, out string value, out int next)
    {
        value = "";
        next = i;
        if (i >= source.Length) return false;
        var verbatim = false;
        if (source[i] == '@' && i + 1 < source.Length && source[i + 1] == '"')
        {
            verbatim = true;
            i++;
        }
        else if (source[i] == '$' || source[i] == '@') return false;
        if (i >= source.Length || source[i] != '"') return false;
        if (i + 2 < source.Length && source[i + 1] == '"' && source[i + 2] == '"') return false;
        var builder = new StringBuilder();
        var j = i + 1;
        if (verbatim)
        {
            while (j < source.Length)
            {
                if (source[j] == '"')
                {
                    if (j + 1 < source.Length && source[j + 1] == '"') { builder.Append('"'); j += 2; continue; }
                    value = builder.ToString();
                    next = j + 1;
                    return true;
                }
                builder.Append(source[j]);
                j++;
            }
            return false;
        }
        while (j < source.Length)
        {
            var ch = source[j];
            if (ch == '"')
            {
                value = builder.ToString();
                next = j + 1;
                return true;
            }
            if (ch == '\\' && j + 1 < source.Length)
            {
                var escape = source[j + 1];
                j += 2;
                switch (escape)
                {
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case '\\': builder.Append('\\'); break;
                    case '"': builder.Append('"'); break;
                    case '\'': builder.Append('\''); break;
                    case '0': builder.Append('\0'); break;
                    case 'u' when j + 4 <= source.Length
                        && ushort.TryParse(source.AsSpan(j, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code):
                        builder.Append((char)code);
                        j += 4;
                        break;
                    default: builder.Append(escape); break;
                }
                continue;
            }
            builder.Append(ch);
            j++;
        }
        return false;
    }

    private static int SkipWhitespace(string source, int i)
    {
        while (i < source.Length && char.IsWhiteSpace(source[i])) i++;
        return i;
    }

    private static int SkipNonCode(string source, int i)
    {
        if (i + 1 < source.Length && source[i] == '/' && source[i + 1] == '/')
        {
            var end = source.IndexOf('\n', i);
            return end < 0 ? source.Length : end;
        }
        if (i + 1 < source.Length && source[i] == '/' && source[i + 1] == '*')
        {
            var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
            return end < 0 ? source.Length : end + 2;
        }
        if (source[i] == '@' && i + 1 < source.Length && source[i + 1] == '"') return SkipVerbatim(source, i + 1);
        if ((source[i] == '$' || source[i] == '@') && i + 2 < source.Length
            && (source[i + 1] == '@' || source[i + 1] == '$') && source[i + 2] == '"') return SkipRegular(source, i + 2);
        if (source[i] == '$' && i + 1 < source.Length && source[i + 1] == '"') return SkipRegular(source, i + 1);
        if (source[i] == '"') return SkipRegular(source, i);
        if (source[i] == '\'') return SkipRegular(source, i);
        return i;
    }

    private static int SkipRegular(string source, int quote)
    {
        var mark = source[quote];
        for (var i = quote + 1; i < source.Length; i++)
        {
            if (source[i] == '\\') { i++; continue; }
            if (source[i] == mark) return i + 1;
        }
        return source.Length;
    }

    private static int SkipVerbatim(string source, int quote)
    {
        for (var i = quote + 1; i < source.Length; i++)
        {
            if (source[i] != '"') continue;
            if (i + 1 < source.Length && source[i + 1] == '"') { i++; continue; }
            return i + 1;
        }
        return source.Length;
    }
}
