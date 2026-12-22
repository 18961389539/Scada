using Microsoft.Extensions.Configuration;

namespace Scada.Gateway.Hosting;

public static class GatewayAgentConfiguration
{
    public static bool ValidationRequested(string[] args)
    {
        using var commandLine = new ConfigurationManager(); commandLine.AddCommandLine(args);
        var value = commandLine.GetValue<bool?>("ValidateConfig");
        if (value is null && args.Any(x => x.Equals("--ValidateConfig", StringComparison.OrdinalIgnoreCase) || x.StartsWith("--ValidateConfig=", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("ValidateConfig 须明确指定 true 或 false");
        return value ?? false;
    }

    // 升级前目标机兼容性预检：明确指定 true/false，避免误写参数被当成"没有要求校验"。
    public static bool UpgradeValidationRequested(string[] args)
    {
        using var commandLine = new ConfigurationManager(); commandLine.AddCommandLine(args);
        var value = commandLine.GetValue<bool?>("ValidateUpgrade");
        if (value is null && args.Any(x => x.Equals("--ValidateUpgrade", StringComparison.OrdinalIgnoreCase) || x.StartsWith("--ValidateUpgrade=", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("ValidateUpgrade 须明确指定 true 或 false");
        return value ?? false;
    }

    // 本地异常隔离数据包的人工处理入口：--Quarantine=list 查看；--Quarantine=resolve --QuarantineId=<id> [--QuarantineResolution=说明] 标记已处理。
    public static string? QuarantineAction(string[] args)
    {
        using var commandLine = new ConfigurationManager(); commandLine.AddCommandLine(args);
        var value = commandLine["Quarantine"];
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
    }

    public static long QuarantineId(string[] args)
    {
        using var commandLine = new ConfigurationManager(); commandLine.AddCommandLine(args);
        var value = commandLine["QuarantineId"];
        if (!long.TryParse(value, out var id) || id < 1) throw new ArgumentException("请用 --QuarantineId 指定有效的隔离记录编号");
        return id;
    }

    public static string QuarantineResolution(string[] args)
    {
        using var commandLine = new ConfigurationManager(); commandLine.AddCommandLine(args);
        var value = commandLine["QuarantineResolution"];
        return string.IsNullOrWhiteSpace(value) ? "人工确认已处理" : value.Trim();
    }

    public static GatewayAgentOptions Read(IConfiguration configuration)
    {
        var path = configuration["GatewayConfig"];
        var options = new GatewayAgentOptions();
        if (path is null) configuration.GetSection("GatewayAgent").Bind(options);
        else
        {
            // A service installation is bound to this file; ambient machine environment
            // variables must not silently change its gateway identity or data directory.
            if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("网关服务配置须使用绝对路径");
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length > 64 * 1024) throw new InvalidDataException("网关服务配置过大");
            using var file = new ConfigurationManager(); file.AddJsonStream(input);
            file.GetSection("GatewayAgent").Bind(options);
        }
        options.Validate(); return options;
    }
}
