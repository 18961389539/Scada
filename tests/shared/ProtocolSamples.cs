using System.Reflection;
using System.Text.Json;

namespace Scada.Tests;

/// <summary>
/// 脱敏协议样本库（<c>tests/fixtures/protocol-samples</c>）的读取器，协议测试与采集测试共用同一份样本。
/// 样本只放合成值：字段名用 <c>id</c> / <c>expect</c> 等固定约定，新增现场样本时不要带真实站名、IP、设备型号。
/// </summary>
internal static class ProtocolSamples
{
    public static string DirectoryPath { get; } = ResolveDirectory();

    public static IReadOnlyList<string> Files() =>
        System.IO.Directory.GetFiles(DirectoryPath, "*.json").OrderBy(x => x, StringComparer.Ordinal).ToArray();

    public static JsonDocument Load(string fileName)
    {
        var path = Path.Combine(DirectoryPath, fileName);
        if (!File.Exists(path)) throw new FileNotFoundException($"协议样本不存在：{path}");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    /// <summary>按 id 取样本，并返回所属文档（调用方负责释放）。找不到时直接断言失败。</summary>
    public static (JsonDocument Document, JsonElement Sample) Get(string fileName, string id)
    {
        var document = Load(fileName);
        foreach (var sample in document.RootElement.GetProperty("samples").EnumerateArray())
            if (sample.GetProperty("id").GetString() == id) return (document, sample);
        document.Dispose();
        throw new Xunit.Sdk.XunitException($"样本 {fileName} 中没有 id={id}");
    }

    /// <summary>把 "0001 0000" / "0001-0000" 这类带分隔的十六进制文本还原成字节；空白与连字符忽略。</summary>
    public static byte[] Hex(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        Span<char> buffer = stackalloc char[text.Length];
        var length = 0;
        foreach (var ch in text)
            if (char.IsAsciiHexDigit(ch)) buffer[length++] = ch;
        if (length % 2 != 0) throw new FormatException($"十六进制文本长度为奇数：{text}");
        return Convert.FromHexString(buffer[..length]);
    }

    public static string HexOf(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes);

    private static string ResolveDirectory()
    {
        var root = typeof(ProtocolSamples).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(x => x.Key == "RepoRoot")?.Value;
        if (!string.IsNullOrEmpty(root))
        {
            var directory = Path.Combine(root, "tests", "fixtures", "protocol-samples");
            if (System.IO.Directory.Exists(directory)) return directory;
        }
        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            var directory = Path.Combine(current.FullName, "tests", "fixtures", "protocol-samples");
            if (System.IO.Directory.Exists(directory)) return directory;
        }
        throw new DirectoryNotFoundException("找不到 tests/fixtures/protocol-samples，无法读取协议脱敏样本。");
    }
}