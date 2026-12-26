using System.Globalization;

namespace ScadaHistoryBenchmark;

/// <summary>轻量命令行解析：--key value、可重复参数（--metric/--fact）与布尔开关（--resume/--reset/--help）。</summary>
internal sealed class CliArgs
{
    private static readonly HashSet<string> BooleanKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "help", "resume", "reset", "dry-run", "no-truncate"
    };

    private readonly Dictionary<string, List<string>> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

    public string? FirstPositional { get; private set; }

    public static CliArgs Parse(string[] args)
    {
        var parsed = new CliArgs();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "--help" or "-?") { parsed._flags.Add("help"); continue; }
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                parsed.FirstPositional ??= arg;
                continue;
            }
            var key = arg[2..];
            if (BooleanKeys.Contains(key)) { parsed._flags.Add(key); continue; }
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                parsed._flags.Add(key);
                continue;
            }
            if (!parsed._values.TryGetValue(key, out var list)) parsed._values[key] = list = [];
            list.Add(args[++i]);
        }
        return parsed;
    }

    public bool Has(string key) => _flags.Contains(key) || _values.ContainsKey(key);

    public string? Get(string key) => _values.TryGetValue(key, out var list) && list.Count > 0 ? list[^1] : null;

    public string Get(string key, string fallback) => Get(key) ?? fallback;

    public IReadOnlyList<string> GetAll(string key) => _values.TryGetValue(key, out var list) ? list : [];

    public int GetInt(string key, int fallback) =>
        int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    public long GetLong(string key, long fallback) =>
        long.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    public double GetDouble(string key, double fallback) =>
        double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    public bool GetBool(string key, bool fallback)
    {
        if (_flags.Contains(key)) return true;
        var raw = Get(key);
        if (raw is null) return fallback;
        return raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1" || raw.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    public string? Mode => Get("mode") ?? FirstPositional;
}
