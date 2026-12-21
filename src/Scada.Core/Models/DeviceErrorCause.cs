using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace Scada.Core.Models;

/// <summary>
/// 运维视角的故障三分类：通讯错误、网关队列满、配置不一致（另留存储与其他兜底）。
/// 排障时三者导向完全不同的动作——查线路 / 等队列消化 / 重新下发或重载配置——不能都显示成“通信失败”。
/// </summary>
public enum DeviceErrorCause
{
    None = 0,
    Communication = 1,
    GatewayQueueFull = 2,
    ConfigurationMismatch = 3,
    Storage = 4,
    Other = 5,
}

/// <summary>
/// 把错误文本或异常归到 <see cref="DeviceErrorCause"/>。规则与 <see cref="CollectorErrorClassifier"/> 一致：
/// 先看明确关键字与异常类型，拿不准归 Other，不把配置/存储问题误报成通讯错误。
/// </summary>
public static class DeviceErrorClassifier
{
    public const string GatewaySpoolFullMarker = "网关持久队列已满";
    public const string GatewayCommandLogFullMarker = "网关命令日志已满";
    public const string WaitingGatewayConfigMarker = "等待网关确认当前配置";
    public const string CommandConfigMismatchMarker = "命令与当前可写配置不一致";
    public const string ConfigReloadingMarker = "采集配置正在重新加载";

    public static string NameOf(DeviceErrorCause cause) => cause switch
    {
        DeviceErrorCause.Communication => "communication",
        DeviceErrorCause.GatewayQueueFull => "gateway_queue_full",
        DeviceErrorCause.ConfigurationMismatch => "configuration_mismatch",
        DeviceErrorCause.Storage => "storage",
        DeviceErrorCause.Other => "other",
        _ => "none",
    };

    public static DeviceErrorCause Classify(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return DeviceErrorCause.None;
        return MatchKeywords(message) ?? DeviceErrorCause.Other;
    }

    public static DeviceErrorCause Classify(Exception? exception)
    {
        if (exception is null) return DeviceErrorCause.None;
        DeviceErrorCause? fallback = null;
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current.GetType().Name.Contains("GatewaySpoolFull", StringComparison.Ordinal)) return DeviceErrorCause.GatewayQueueFull;
            if (MatchKeywords(current.Message) is DeviceErrorCause keyword) return keyword;
            var byType = ClassifyType(current);
            if (byType is DeviceErrorCause typeCause) fallback ??= typeCause;
        }
        return fallback ?? DeviceErrorCause.Other;
    }

    /// <summary>与采集器错误分类对齐：采集器把配置类异常归为 Configuration，这里落到“配置不一致”桶。</summary>
    public static DeviceErrorCause Classify(CollectorErrorKind kind, string? message = null)
    {
        if (kind == CollectorErrorKind.None) return Classify(message);
        if (message is not null && MatchKeywords(message) is DeviceErrorCause keyword) return keyword;
        return kind switch
        {
            CollectorErrorKind.Configuration => DeviceErrorCause.ConfigurationMismatch,
            CollectorErrorKind.Timeout or CollectorErrorKind.Connection or CollectorErrorKind.Protocol
                or CollectorErrorKind.Authorization or CollectorErrorKind.Io or CollectorErrorKind.Unknown => DeviceErrorCause.Communication,
            _ => DeviceErrorCause.Other,
        };
    }

    private static DeviceErrorCause? ClassifyType(Exception exception) => exception switch
    {
        TimeoutException or OperationCanceledException or SocketException or IOException or HttpRequestException or UnauthorizedAccessException => DeviceErrorCause.Communication,
        FormatException or NotSupportedException or ArgumentException => DeviceErrorCause.ConfigurationMismatch,
        _ => null,
    };

    private static DeviceErrorCause? MatchKeywords(string message)
    {
        // 顺序不能换：队列满的提示里也可能带“配置/写入失败”等字样，必须先判队列满。
        if (ContainsAny(message, "网关持久队列已满", "网关命令日志已满", "网关队列已满", "网关命令队列已满", "中心持久收件箱已满", GatewaySpoolFullMarker)
            || (message.Contains("网关", StringComparison.Ordinal) && ContainsAny(message, "队列已满", "队列满", "缓冲已满")))
            return DeviceErrorCause.GatewayQueueFull;
        if (ContainsAny(message, WaitingGatewayConfigMarker, CommandConfigMismatchMarker, "配置不一致", "配置已变化", "设备配置已变化",
                "配置正在重新加载", ConfigReloadingMarker, "等待网关应用配置", "网关尚未应用当前配置", "地址格式无效", "此协议不支持该数据类型"))
            return DeviceErrorCause.ConfigurationMismatch;
        if (ContainsAny(message, "采集持久记录失败", "采集日志写入失败", "采集日志", "持久记录", "磁盘", "disk full", "database is locked", "database or disk is full", "No space left"))
            return DeviceErrorCause.Storage;
        if (ContainsAny(message, "超时", "timeout", "timed out", "连接", "拒绝", "断开", "不可达", "unreachable",
                "socket", "CRC", "响应异常", "无响应", "异常码", "离线", "网络", "通信", "通讯", "网关未连接或租约已过期", "租约已过期", "串口", "端口", "IO", "I/O"))
            return DeviceErrorCause.Communication;
        if (message.Contains("配置", StringComparison.Ordinal))
            return DeviceErrorCause.ConfigurationMismatch;
        return null;
    }

    private static bool ContainsAny(string text, params string[] needles)
    {
        foreach (var needle in needles)
            if (text.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}