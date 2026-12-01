using Microsoft.AspNetCore.Builder;

namespace Scada.Server.Auth;

/// <summary>
/// 非 GET 端点必须显式归类。监视工位、移动端和自助终端只拦截 <see cref="EndpointWriteKind.FieldControl"/>。
/// </summary>
public enum EndpointWriteKind
{
    /// <summary>会改变现场或运行值：写值、下发、确认、切换采集路径等。</summary>
    FieldControl,
    /// <summary>组态、账号、主数据和其他不直接驱动现场设备的写入。</summary>
    Configuration,
    /// <summary>POST 只做计算、预检或预览，不落库、不写现场。</summary>
    ReadOnlyQuery
}

public sealed class EndpointWriteClassification(EndpointWriteKind kind)
{
    public EndpointWriteKind Kind { get; } = kind;
}

public static class EndpointWriteClassificationExtensions
{
    public static TBuilder RequireControlSession<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new EndpointWriteClassification(EndpointWriteKind.FieldControl));

    public static TBuilder MarkConfigurationWrite<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new EndpointWriteClassification(EndpointWriteKind.Configuration));

    public static TBuilder MarkReadOnlyQuery<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new EndpointWriteClassification(EndpointWriteKind.ReadOnlyQuery));
}
