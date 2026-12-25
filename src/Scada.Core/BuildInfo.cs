using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scada.Core;

/// <summary>
/// 统一构建信息。发行包在程序旁放置 build-info.json 时优先读取该文件；
/// 源码运行或文件缺失时回退到随 Scada.Core 编译的仓库基线。
/// </summary>
public sealed record BuildInfo
{
    public const string FileName = "build-info.json";
    public const string EmbeddedResourceName = "Scada.Core.build-info.json";

    private static readonly Lazy<BuildInfo> Cached = new(() => LoadFromDirectory(AppContext.BaseDirectory));
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    [JsonPropertyName("product")]
    public string Product { get; init; } = "";

    [JsonPropertyName("version")]
    public string Version { get; init; } = "";

    [JsonPropertyName("commit")]
    public string Commit { get; init; } = "";

    [JsonPropertyName("buildTime")]
    public string BuildTime { get; init; } = "";

    [JsonPropertyName("schema")]
    public BuildInfoSchema Schema { get; init; } = new();

    [JsonIgnore]
    public static BuildInfo Current => Cached.Value;

    public static BuildInfo LoadFromDirectory(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        var path = Path.Combine(baseDirectory, FileName);
        return File.Exists(path) ? Parse(File.ReadAllText(path), path) : LoadEmbedded();
    }

    public static BuildInfo Parse(string json, string source = "build-info.json")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        BuildInfo? info;
        try
        {
            info = JsonSerializer.Deserialize<BuildInfo>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{source} 不是有效 JSON：{ex.Message}", ex);
        }

        if (info is null) throw new InvalidDataException($"{source} 内容为空");
        Validate(info, source);
        return info;
    }

    private static BuildInfo LoadEmbedded()
    {
        using var stream = typeof(BuildInfo).Assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException($"缺少嵌入的构建信息资源：{EmbeddedResourceName}");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd(), EmbeddedResourceName);
    }

    private static void Validate(BuildInfo info, string source)
    {
        if (string.IsNullOrWhiteSpace(info.Product))
            throw new InvalidDataException($"{source} 缺少 product");
        if (string.IsNullOrWhiteSpace(info.Version))
            throw new InvalidDataException($"{source} 缺少 version");
        if (!IsCommit(info.Commit))
            throw new InvalidDataException($"{source} 的 commit 必须是 7-40 位十六进制提交号");
        if (!DateTimeOffset.TryParse(info.BuildTime, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
            throw new InvalidDataException($"{source} 的 buildTime 必须是 ISO 8601 时间");
        if (info.Schema is null)
            throw new InvalidDataException($"{source} 缺少 schema");
        if (!IsCount(info.Schema.Config) || !IsCount(info.Schema.Runtime) || !IsCount(info.Schema.History))
            throw new InvalidDataException($"{source} 的 schema.config/runtime/history 必须是非负整数字符串");
    }

    private static bool IsCommit(string value) =>
        value.Length is >= 7 and <= 40 && value.All(char.IsAsciiHexDigit);

    private static bool IsCount(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count >= 0;
}

public sealed record BuildInfoSchema
{
    [JsonPropertyName("config")]
    public string Config { get; init; } = "";

    [JsonPropertyName("runtime")]
    public string Runtime { get; init; } = "";

    [JsonPropertyName("history")]
    public string History { get; init; } = "";
}
